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
    internal sealed class StatusPipeServer
    {
        private const int AcceptRetryMs = 500;
        private const int HandshakeMs = 5000;
        private const int IdleMs = 10000;
        private const int WriteWaitMs = 1500;
        private const int WatchdogMs = 500;

        private readonly string _name;
        private readonly Func<Dictionary<string, object>> _snapshot;
        private readonly Logger _log;

        private Thread _accept;
        private volatile bool _running;
        private NamedPipeServerStream _active;

        public StatusPipeServer(string name, Func<Dictionary<string, object>> snapshot, Logger log)
        {
            _name = name;
            _snapshot = snapshot;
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
                            string reply = Respond(line, _snapshot);
                            if (reply == null) continue;
                            if (!TryWrite(server, reply)) return;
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
                }
            }
        }

        private void WatchdogTick(object argument)
        {
            SessionState state = (SessionState)argument;
            try
            {
                if (state.Closed) return;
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

            // A side channel that could refresh or write would race the UI and defeat the
            // single-writer/single-client guarantees; only reads are part of this contract.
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

        private static void Close(NamedPipeServerStream server)
        {
            if (server == null) return;
            try { server.Dispose(); } catch { }
        }

        private sealed class SessionState
        {
            public readonly long ConnectedTicks = Stopwatch.GetTimestamp();
            public long LastTicks;
            public volatile bool FirstRequest;
            public volatile bool Closed;
            public volatile NamedPipeServerStream Server;
        }
    }
}
