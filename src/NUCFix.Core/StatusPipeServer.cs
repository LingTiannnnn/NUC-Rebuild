using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NUCFix.Core
{
    // Read-only side channel for the tray: the main pipe is single-client and owned by the
    // console UI, and the vendor states the tray needs (benchmark, fan mode, passive cooling)
    // live only in this process. One client at a time; every answer comes from the cache.
    //
    // The tray holds one persistent session: a `watch` request turns the session into a push
    // channel for keyboard config (switch + idle timers) while the same session keeps serving
    // `status` (panel snapshot) and `idle` (transient brightness intent) requests.
    internal sealed class StatusPipeServer
    {
        private const int AcceptRetryMs = 500;
        private const int HandshakeMs = 5000;
        private const int IdleMs = 10000;
        private const int WriteWaitMs = 1500;
        private const int WatchdogMs = 500;
        private const int WatchPollMs = 1000;

        private readonly string _name;
        private readonly Func<Dictionary<string, object>> _snapshot;
        private readonly StateCache _cache;
        private readonly Logger _log;
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private readonly object _writeGate = new object();

        private Thread _accept;
        private volatile bool _running;
        private NamedPipeServerStream _active;
        private bool _watchRefusedLogged;
        private bool _idleRefusedLogged;

        // The tray's session owns this pipe while it is connected. A diagnostic client of the
        // same process could also connect, so this is an ownership hint, not an identity check.
        public bool HasClient
        {
            get { return _active != null; }
        }

        // The tray's idle monitor is a user-session component that cannot reach the main pipe
        // while the UI holds it. This narrow intent is the only write this side channel accepts;
        // it dims keyboard brightness and never refreshes or persists desired state.
        public Action<bool> IdleIntent;

        public StatusPipeServer(string name, Func<Dictionary<string, object>> snapshot, Logger log)
            : this(name, snapshot, null, log)
        {
        }

        public StatusPipeServer(string name, Func<Dictionary<string, object>> snapshot,
            StateCache cache, Logger log)
        {
            _name = name;
            _snapshot = snapshot;
            _cache = cache;
            _log = log;
        }

        public bool Start(out string error)
        {
            error = null;
            NamedPipeServerStream first;
            try
            {
                first = CreateServer();
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }

            if (_cache != null) _cache.KeyboardChanged += OnKeyboardChanged;

            _running = true;
            _accept = new Thread(delegate() { AcceptLoop(first); });
            _accept.IsBackground = true;
            _accept.Name = "nucfix-status-pipe";
            _accept.Start();
            return true;
        }

        public void Stop()
        {
            _running = false;
            if (_cache != null) _cache.KeyboardChanged -= OnKeyboardChanged;
            _signal.Set();

            NamedPipeServerStream active = Interlocked.Exchange(ref _active, null);
            if (active != null)
            {
                try { active.Dispose(); } catch { }
            }

            try
            {
                using (NamedPipeClientStream wake = new NamedPipeClientStream(".", _name, PipeDirection.In))
                {
                    wake.Connect(300);
                }
            }
            catch
            {
            }

            Thread accept = _accept;
            _accept = null;
            if (accept != null && accept != Thread.CurrentThread) accept.Join(1000);
        }

        private void OnKeyboardChanged()
        {
            _signal.Set();
        }

        private NamedPipeServerStream CreateServer()
        {
            PipeSecurity security = new PipeSecurity();
            WindowsIdentity identity = WindowsIdentity.GetCurrent();
            if (identity.User != null)
            {
                security.AddAccessRule(new PipeAccessRule(
                    identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            }
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                PipeAccessRights.ReadWrite, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));

            // One instance: a second client waits and times out instead of being admitted.
            // The buffer fits a full snapshot (catalog and fan curves included).
            return new NamedPipeServerStream(
                _name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
                65536, 65536, security);
        }

        private void AcceptLoop(NamedPipeServerStream server)
        {
            while (_running)
            {
                if (server == null)
                {
                    try
                    {
                        server = CreateServer();
                    }
                    catch
                    {
                        if (!_running) break;
                        Thread.Sleep(AcceptRetryMs);
                        continue;
                    }
                }

                try
                {
                    server.WaitForConnection();
                }
                catch
                {
                    Close(server);
                    server = null;
                    if (!_running) break;
                    Thread.Sleep(AcceptRetryMs);
                    continue;
                }

                if (!_running)
                {
                    Close(server);
                    break;
                }

                Interlocked.Exchange(ref _active, server);
                try
                {
                    Serve(server);
                }
                finally
                {
                    Interlocked.CompareExchange(ref _active, null, server);
                }

                Close(server);
                server = null;
            }
            Close(server);
        }

        private void Serve(NamedPipeServerStream server)
        {
            SessionState state = new SessionState();

            using (Timer watchdog = new Timer(WatchdogTick, state, WatchdogMs, WatchdogMs))
            {
                state.Server = server;
                try
                {
                    using (StreamReader reader = new StreamReader(server, new UTF8Encoding(false)))
                    {
                        string line;
                        while (_running && (line = reader.ReadLine()) != null)
                        {
                            Interlocked.Exchange(ref state.LastTicks, Stopwatch.GetTimestamp());
                            if (line.Trim().Length == 0) continue;

                            state.FirstRequest = true;

                            object watchId;
                            if (TryParseWatch(line, out watchId))
                            {
                                if (_cache == null)
                                {
                                    LogRefusal(ref _watchRefusedLogged, "watch");
                                    if (!WriteGated(server, Json(Error("unsupported op: watch", watchId)))) return;
                                    continue;
                                }
                                if (!WriteGated(server, "{\"ok\":true,\"event\":\"start\"}")) return;
                                StartWatch(server, state);
                                continue;
                            }

                            bool idleOff;
                            object idleId;
                            string reply;
                            if (TryParseIdleIntent(line, out idleOff, out idleId))
                            {
                                Action<bool> handler = IdleIntent;
                                if (handler == null)
                                {
                                    LogRefusal(ref _idleRefusedLogged, "idle");
                                    reply = Json(Error("unsupported op: idle", idleId));
                                }
                                else
                                {
                                    handler(idleOff);
                                    reply = idleId != null
                                        ? Json(new Dictionary<string, object>
                                            {
                                                { "ok", true },
                                                { "id", idleId }
                                            })
                                        : "{\"ok\":true}";
                                }
                            }
                            else
                            {
                                reply = Respond(line, _snapshot);
                            }

                            if (reply == null) continue;
                            if (!WriteGated(server, reply)) return;
                        }
                    }
                }
                catch (IOException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                catch (Exception ex)
                {
                    _log.Error("status pipe client", ex);
                }
                finally
                {
                    state.Closed = true;
                    StopWatchThread(state);
                }
            }
        }

        private void StartWatch(NamedPipeServerStream server, SessionState state)
        {
            if (state.Watching || _cache == null) return;

            state.Watching = true;
            WatchToken token = new WatchToken();
            state.WatchToken = token;

            Thread thread = new Thread(delegate() { PushLoop(server, token, state); });
            thread.IsBackground = true;
            thread.Name = "nucfix-status-watch";
            state.WatchThread = thread;
            thread.Start();
        }

        // Signal-driven push of the cheap keyboard frame; the 1s wait is only a backstop and
        // never writes unless a field actually changed.
        private void PushLoop(NamedPipeServerStream server, WatchToken token, SessionState state)
        {
            try
            {
                bool first = true;
                bool lastOn = false;
                bool lastOnKnown = false;
                bool lastTimersKnown = false;
                int lastAc = int.MinValue;
                int lastDc = int.MinValue;
                int lastLightSeq = int.MinValue;

                while (_running && !token.Stop && server.IsConnected)
                {
                    Dictionary<string, object> frame = _cache.KeyboardFrame();
                    bool on = frame["keyboardLedsEnabled"] is bool && (bool)frame["keyboardLedsEnabled"];
                    bool onKnown = frame["keyboardLedsEnabledKnown"] is bool
                        && (bool)frame["keyboardLedsEnabledKnown"];
                    int ac = frame["keyboardIdleTimerAc"] is int ? (int)frame["keyboardIdleTimerAc"] : int.MinValue;
                    int dc = frame["keyboardIdleTimerDc"] is int ? (int)frame["keyboardIdleTimerDc"] : int.MinValue;
                    bool timersKnown = frame["keyboardIdleTimerKnown"] is bool
                        && (bool)frame["keyboardIdleTimerKnown"];
                    int lightSeq = frame["keyboardLightSeq"] is int ? (int)frame["keyboardLightSeq"] : int.MinValue;

                    if (first || on != lastOn || onKnown != lastOnKnown
                        || ac != lastAc || dc != lastDc || timersKnown != lastTimersKnown
                        || lightSeq != lastLightSeq)
                    {
                        if (!WriteGated(server, Json(frame)))
                        {
                            // A client that stopped reading: close the whole session so the
                            // read loop unblocks instead of leaving a zombie watcher.
                            token.Stop = true;
                            state.Closed = true;
                            try { server.Dispose(); } catch { }
                            return;
                        }
                        lastOn = on;
                        lastOnKnown = onKnown;
                        lastAc = ac;
                        lastDc = dc;
                        lastTimersKnown = timersKnown;
                        lastLightSeq = lightSeq;
                        first = false;
                    }

                    _signal.WaitOne(WatchPollMs);
                }
            }
            catch (Exception ex)
            {
                _log.Error("status pipe watch", ex);
                // Otherwise the session is half dead: Watching stays true so the watchdog is
                // exempt, the read loop never sees EOF, and the tray never reconnects. Close it
                // the same way a failed frame write does.
                token.Stop = true;
                state.Closed = true;
                try { server.Dispose(); } catch { }
            }
        }

        private void StopWatchThread(SessionState state)
        {
            state.Watching = false;
            WatchToken token = state.WatchToken;
            if (token != null) token.Stop = true;
            _signal.Set();

            Thread thread = state.WatchThread;
            if (thread != null && thread != Thread.CurrentThread)
            {
                try { thread.Join(1500); } catch { }
            }
        }

        private void WatchdogTick(object argument)
        {
            SessionState state = (SessionState)argument;
            try
            {
                if (state.Closed) return;
                // A watch session is a persistent subscription; it ends on read EOF or a write
                // timeout, not on idleness.
                if (state.Watching) return;
                long now = Stopwatch.GetTimestamp();
                long sinceConnect = ElapsedMs(state.ConnectedTicks, now);
                long idle = ElapsedMs(Interlocked.Read(ref state.LastTicks), now);
                bool expired = state.FirstRequest ? idle >= IdleMs : sinceConnect >= HandshakeMs;
                if (!expired) return;

                state.Closed = true;
                NamedPipeServerStream server = state.Server;
                if (server != null)
                {
                    try { server.Dispose(); } catch { }
                }
            }
            catch (Exception ex)
            {
                // A timer callback runs on the thread pool: an escape here kills the process.
                _log.Error("status pipe watchdog", ex);
            }
        }

        private bool WriteGated(NamedPipeServerStream server, string text)
        {
            lock (_writeGate)
            {
                return TryWrite(server, text);
            }
        }

        private bool TryWrite(NamedPipeServerStream server, string reply)
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(reply + "\n");
                IAsyncResult async = server.BeginWrite(bytes, 0, bytes.Length, null, null);
                if (!async.AsyncWaitHandle.WaitOne(WriteWaitMs))
                {
                    _log.Write("status pipe: client did not read within " + WriteWaitMs + "ms");
                    return false;
                }
                server.EndWrite(async);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool NameUsable(string statusPipe, string mainPipe, string osdPipe)
        {
            if (string.IsNullOrEmpty(statusPipe)) return false;
            if (string.Equals(statusPipe, mainPipe, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(osdPipe)
                && string.Equals(statusPipe, osdPipe, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        // The diagnostic and tray pipes must not collide with each other either: both live in the
        // same process, so a shared name would silently hand the tray session to the wrong role.
        internal static bool NameUsable(string statusPipe, string mainPipe, string osdPipe,
            string siblingPipe)
        {
            if (!NameUsable(statusPipe, mainPipe, osdPipe)) return false;
            if (string.IsNullOrEmpty(siblingPipe)) return false;
            return !string.Equals(statusPipe, siblingPipe, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool TryParseWatch(string line, out object id)
        {
            id = null;
            if (string.IsNullOrEmpty(line)) return false;
            try
            {
                Dictionary<string, object> request =
                    new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
                if (request == null) return false;
                object rawOp;
                if (!request.TryGetValue("op", out rawOp) || !(rawOp is string)) return false;
                if ((string)rawOp != "watch") return false;
                request.TryGetValue("id", out id);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // The tray's idle monitor asks for a transient keyboard brightness cut; it must never be
        // mistaken for a normal set, so it is parsed before Respond and kept out of the
        // snapshot contract.
        internal static bool TryParseIdleIntent(string line, out bool off)
        {
            object id;
            return TryParseIdleIntent(line, out off, out id);
        }

        internal static bool TryParseIdleIntent(string line, out bool off, out object id)
        {
            off = false;
            id = null;
            if (string.IsNullOrEmpty(line)) return false;
            try
            {
                Dictionary<string, object> request =
                    new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
                if (request == null) return false;

                object rawOp;
                if (!request.TryGetValue("op", out rawOp) || !(rawOp is string) || (string)rawOp != "idle")
                    return false;

                request.TryGetValue("id", out id);

                object rawOff;
                if (!request.TryGetValue("off", out rawOff)) return false;
                if (rawOff is bool) { off = (bool)rawOff; return true; }
                if (rawOff is string && (string)rawOff == "true") { off = true; return true; }
                if (rawOff is string && (string)rawOff == "false") { off = false; return true; }
                return false;
            }
            catch
            {
                return false;
            }
        }

        // Frame handling is a pure function so the selftest can exercise every branch without a pipe.
        internal static string Respond(string requestLine, Func<Dictionary<string, object>> snapshot)
        {
            if (string.IsNullOrEmpty(requestLine)) return null;

            Dictionary<string, object> request;
            try
            {
                request = new JavaScriptSerializer().DeserializeObject(requestLine) as Dictionary<string, object>;
            }
            catch
            {
                request = null;
            }

            object id = null;
            if (request != null) request.TryGetValue("id", out id);
            if (request == null) return Json(Error("malformed request", id));

            object rawOp;
            request.TryGetValue("op", out rawOp);
            string op = rawOp as string;
            if (op == null) return Json(Error("malformed request", id));

            if (op == "ping")
            {
                return Json(AddId(new Dictionary<string, object>
                {
                    { "ok", true },
                    { "pong", true }
                }, id));
            }

            if (op == "status")
            {
                Dictionary<string, object> snap;
                try
                {
                    snap = snapshot != null ? snapshot() : null;
                }
                catch
                {
                    snap = null;
                }
                if (snap == null) return Json(Error("snapshot unavailable", id));
                return Json(AddId(new Dictionary<string, object>
                {
                    { "ok", true },
                    { "snapshot", snap }
                }, id));
            }

            // Outside the narrow idle intent handled before this parser, refresh and writes
            // would race the UI and defeat the single-writer/single-client guarantees.
            return Json(Error("unsupported op: " + op, id));
        }

        private static Dictionary<string, object> Error(string message, object id)
        {
            return AddId(new Dictionary<string, object>
            {
                { "ok", false },
                { "error", message }
            }, id);
        }

        private static Dictionary<string, object> AddId(Dictionary<string, object> payload, object id)
        {
            if (id != null) payload["id"] = id;
            return payload;
        }

        private static string Json(Dictionary<string, object> payload)
        {
            return new JavaScriptSerializer().Serialize(payload);
        }

        private static long ElapsedMs(long fromTicks, long nowTicks)
        {
            return (nowTicks - fromTicks) * 1000 / Stopwatch.Frequency;
        }

        // A tray pointed at the wrong pipe reconnects about once a second, so log each refusal
        // once per server instance instead of once per request.
        private void LogRefusal(ref bool logged, string op)
        {
            if (logged) return;
            logged = true;
            _log.Write("status pipe " + _name + " refuses op=" + op);
        }

        private static void Close(NamedPipeServerStream server)
        {
            if (server == null) return;
            try { server.Dispose(); } catch { }
        }

        private sealed class WatchToken
        {
            public volatile bool Stop;
        }

        private sealed class SessionState
        {
            public readonly long ConnectedTicks = Stopwatch.GetTimestamp();
            public long LastTicks;
            public volatile bool FirstRequest;
            public volatile bool Closed;
            public volatile NamedPipeServerStream Server;
            public volatile bool Watching;
            public WatchToken WatchToken;
            public Thread WatchThread;
        }
    }
}
