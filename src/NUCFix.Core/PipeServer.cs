using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NUCFix.Core
{
    internal sealed class PipeServer
    {
        private const int AcceptRetryMs = 500;
        private const int AcceptLogIntervalMs = 10000;
        private const int FrameWaitMs = 200;
        private const int ResponseWaitMs = 3000;
        private const int WatchdogIntervalMs = 500;
        private const int FrameStallMs = 3000;
        private const int HandshakeMs = 10000;

        // A write that never drains, or a client that never asks for anything, must not hold the
        // single client slot forever. A healthy slow reader drains well inside the budget.
        internal static bool ShouldForceClose(long writeInFlightMs, long sinceConnectMs, bool firstRequestSeen)
        {
            if (writeInFlightMs >= FrameStallMs) return true;
            return !firstRequestSeen && sinceConnectMs >= HandshakeMs;
        }

        private readonly string _name;
        private readonly Engine _engine;
        private readonly Logger _log;

        private Thread _accept;
        private volatile bool _running;
        private int _activeClient;

        public PipeServer(string name, Engine engine, Logger log)
        {
            _name = name;
            _engine = engine;
            _log = log;
        }

        public bool Running { get { return _running; } }

        // Listening is proven before the accept thread exists: a name whose instances are all
        // taken must surface as a start failure, not as an endless stream of accept errors.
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
            _accept.Name = "nucfix-core-pipe";
            _accept.Start();
            return true;
        }

        public void Stop()
        {
            _running = false;
            try
            {
                using (NamedPipeClientStream wake = new NamedPipeClientStream(".", _name, PipeDirection.InOut))
                {
                    wake.Connect(300);
                }
            }
            catch
            {
            }
        }

        private void AcceptLoop(object state)
        {
            NamedPipeServerStream server = (NamedPipeServerStream)state;
            int failures = 0;
            DateTime lastLogUtc = DateTime.MinValue;

            while (_running)
            {
                if (server == null)
                {
                    try
                    {
                        server = CreateServer();
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        if (!_running) break;
                        LogAcceptFailure(failures, ex, ref lastLogUtc);
                        Thread.Sleep(AcceptRetryMs);
                        continue;
                    }
                }

                try
                {
                    server.WaitForConnection();
                }
                catch (Exception ex)
                {
                    if (server != null) server.Dispose();
                    server = null;
                    failures++;
                    if (!_running) break;
                    LogAcceptFailure(failures, ex, ref lastLogUtc);
                    Thread.Sleep(AcceptRetryMs);
                    continue;
                }

                failures = 0;
                lastLogUtc = DateTime.MinValue;

                if (!_running)
                {
                    server.Dispose();
                    break;
                }

                ThreadPool.QueueUserWorkItem(HandleClient, server);
                server = null;
            }

            if (server != null) server.Dispose();
        }

        // A permanent failure would otherwise write one ERROR every 500 ms forever. The first
        // failure is always logged; after that one line per 10 s carries the running count.
        private void LogAcceptFailure(int failures, Exception ex, ref DateTime lastLogUtc)
        {
            DateTime now = DateTime.UtcNow;
            if (lastLogUtc != DateTime.MinValue &&
                (now - lastLogUtc).TotalMilliseconds < AcceptLogIntervalMs) return;

            lastLogUtc = now;
            _log.Error("pipe accept (" + failures + " consecutive failures)", ex);
        }

        private NamedPipeServerStream CreateServer()
        {
            PipeSecurity security = new PipeSecurity();
            // An explicit DACL drops the implicit owner full-control right, so the creating
            // identity must be granted it explicitly or creating further instances fails.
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

            // Asynchronous handles are required for real full duplex: synchronous pipe I/O is
            // serialized per file object, so a pending read blocks every write on the same handle.
            return new NamedPipeServerStream(
                _name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
                65536, 65536, security);
        }

        private void HandleClient(object state)
        {
            NamedPipeServerStream server = (NamedPipeServerStream)state;

            if (Interlocked.CompareExchange(ref _activeClient, 1, 0) != 0)
            {
                Reject(server);
                return;
            }

            _log.Write("pipe client connected");
            Session session = null;
            StreamReader reader = null;
            StreamWriter writer = null;

            try
            {
                writer = new StreamWriter(server, new UTF8Encoding(false));
                writer.AutoFlush = true;
                reader = new StreamReader(server, new UTF8Encoding(false));
                session = new Session(this, _engine, _log, writer, server);

                string line;
                while (_running && (line = reader.ReadLine()) != null)
                {
                    if (!session.Handle(line)) break;
                }

                session.StopWatch();
            }
            catch (IOException)
            {
            }
            catch (Exception ex)
            {
                _log.Error("pipe client", ex);
            }
            finally
            {
                // Close first: it sets _closed without taking the write gate, so no new
                // write can start. The writer is then disposed only if no write is in flight.
                if (session != null) session.StopWatchdog();
                if (session != null) session.Close();
                if (session != null && writer != null) session.DisposeWriterIfIdle(writer);
                if (reader != null) reader.Dispose();
                server.Dispose();
                Interlocked.Exchange(ref _activeClient, 0);
                _log.Write("pipe client disconnected");
            }
        }

        private void Reject(NamedPipeServerStream server)
        {
            _log.Write("pipe rejected second client");
            try
            {
                using (StreamWriter busy = new StreamWriter(server, new UTF8Encoding(false)))
                {
                    busy.AutoFlush = true;
                    busy.WriteLine(Error("busy: one client already connected"));
                }
            }
            catch
            {
            }
            server.Dispose();
        }

        private sealed class WatchToken
        {
            public volatile bool Stop;
        }

        // One client connection. Requests are handled on the reader thread; a snapshot stream
        // runs on its own thread so the connection stays usable while watching.
        private sealed class Session
        {
            private readonly PipeServer _owner;
            private readonly Engine _engine;
            private readonly Logger _log;
            private readonly StreamWriter _writer;
            private readonly NamedPipeServerStream _server;
            private readonly object _writeGate = new object();
            private readonly long _connectedTicks;
            private Timer _watchdog;

            private WatchToken _token;
            private Thread _thread;
            private volatile bool _closed;
            private volatile bool _firstRequestSeen;
            private long _writeStartedTicks;

            public Session(PipeServer owner, Engine engine, Logger log, StreamWriter writer,
                NamedPipeServerStream server)
            {
                _owner = owner;
                _engine = engine;
                _log = log;
                _writer = writer;
                _server = server;
                _connectedTicks = Stopwatch.GetTimestamp();
                _watchdog = new Timer(WatchdogTick, null, WatchdogIntervalMs, WatchdogIntervalMs);
            }

            public void StopWatchdog()
            {
                Timer timer = _watchdog;
                _watchdog = null;
                if (timer != null) timer.Dispose();
            }

            // Nothing else can end a session whose client stopped reading: the reader thread is
            // blocked in ReadLine and the watch thread inside WriteLine. Disposing the pipe
            // unblocks both, and HandleClient's finally still owns the slot and the writer.
            private void WatchdogTick(object state)
            {
                try
                {
                    if (_closed) return;
                    long inFlight = WriteInFlightMs();
                    long sinceConnect = (Stopwatch.GetTimestamp() - _connectedTicks) * 1000 / Stopwatch.Frequency;
                    if (!ShouldForceClose(inFlight, sinceConnect, _firstRequestSeen)) return;

                    _closed = true;
                    _log.Write(inFlight > 0
                        ? "watch writer wedged in a write for " + inFlight + " ms, ending the session"
                        : "pipe client sent no request within " + sinceConnect + " ms, ending the session");
                    try { _server.Dispose(); } catch { }
                }
                catch (Exception ex)
                {
                    // A timer callback runs on the thread pool: an escape here kills the process.
                    _log.Error("pipe watchdog", ex);
                }
            }

            public bool Handle(string line)
            {
                _firstRequestSeen = true;
                Dictionary<string, object> request;
                try
                {
                    request = new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
                }
                catch
                {
                    request = null;
                }

                if (request == null) return Respond(Error("malformed request"));

                string op = GetString(request, "op");
                int? id = GetIntOrNull(request, "id");

                if (op == "ping")
                {
                    return Respond(Json(AddId(new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "pong", true }
                    }, id)));
                }

                if (op == "status")
                {
                    return Respond(Json(AddId(new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "snapshot", _engine.Status() }
                    }, id)));
                }

                if (op == "refresh")
                {
                    try
                    {
                        bool stale;
                        Dictionary<string, object> snapshot = _engine.Refresh(5000, out stale);
                        return Respond(Json(AddId(new Dictionary<string, object>
                        {
                            { "ok", true },
                            { "stale", stale },
                            { "snapshot", snapshot }
                        }, id)));
                    }
                    catch (Exception ex)
                    {
                        _log.Error("refresh", ex);
                        return Respond(Error(ex.GetType().Name, id));
                    }
                }

                if (op == "set")
                {
                    string item = GetString(request, "item");
                    object value;
                    request.TryGetValue("value", out value);

                    NUCFix.Core.WriteResult result = _engine.Set(item, value, Engine.SetWaitMs);
                    Dictionary<string, object> payload = new Dictionary<string, object>();
                    payload["ok"] = result.Confirmed;
                    payload["item"] = result.Item;
                    payload["requested"] = result.Requested;
                    payload["observed"] = result.Observed;
                    payload["confirmed"] = result.Confirmed;
                    payload["elapsedMs"] = result.ElapsedMs;
                    if (!string.IsNullOrEmpty(result.Error)) payload["error"] = result.Error;
                    payload["snapshot"] = result.Snapshot != null ? result.Snapshot : _engine.Status();
                    return Respond(Json(AddId(payload, id)));
                }

                if (op == "watch")
                {
                    int intervalMs = GetInt(request, "intervalMs", 1000);
                    if (intervalMs < 200) intervalMs = 200;
                    if (intervalMs > 10000) intervalMs = 10000;
                    int seconds = GetInt(request, "seconds", 0);
                    if (seconds < 0) seconds = 0;

                    if (!StopWatch()) return false;

                    bool started = Respond(Json(AddId(new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "event", "start" },
                        { "intervalMs", intervalMs },
                        { "seconds", seconds }
                    }, id)));
                    if (!started) return false;

                    StartWatch(intervalMs, seconds);
                    return true;
                }

                if (op == "cancel")
                {
                    bool watching = _thread != null && _thread.IsAlive;
                    if (!StopWatch()) return false;
                    return Respond(Json(AddId(new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "event", "stopped" },
                        { "reason", "cancel" },
                        { "watching", watching }
                    }, id)));
                }

                return Respond(Error("unknown op: " + op, id));
            }

            // A wedged writer must never keep the session alive: the reader thread would stay
            // blocked on the write gate and the single client slot would never be released.
            public bool StopWatch()
            {
                WatchToken token = _token;
                Thread thread = _thread;
                _token = null;
                _thread = null;

                if (token != null) token.Stop = true;
                if (thread != null && thread != Thread.CurrentThread)
                {
                    if (!thread.Join(1500))
                    {
                        _log.Write("watch thread wedged in a write, ending the session");
                        return false;
                    }
                }
                return true;
            }

            public void Close()
            {
                StopWatch();
                // No write lock here: a stalled writer may hold it forever, and the slot must
                // still be released.
                _closed = true;
            }

            // Disposing a StreamWriter while a write is still inside WriteLine nulls its
            // internal buffer and crashes the writer thread, so disposal is skipped when the
            // gate cannot be taken: the writer is then left for the process to reclaim.
            public void DisposeWriterIfIdle(StreamWriter writer)
            {
                if (!Monitor.TryEnter(_writeGate, 500))
                {
                    _log.Write("writer left undisposed: a write is still in flight");
                    return;
                }
                try
                {
                    writer.Dispose();
                }
                catch (Exception ex)
                {
                    _log.Error("writer dispose", ex);
                }
                finally
                {
                    Monitor.Exit(_writeGate);
                }
            }

            private void StartWatch(int intervalMs, int seconds)
            {
                WatchToken token = new WatchToken();
                Thread thread = new Thread(delegate() { WatchLoop(token, intervalMs, seconds); });
                thread.IsBackground = true;
                thread.Name = "nucfix-core-watch";

                _token = token;
                _thread = thread;
                thread.Start();
            }

            private void WatchLoop(WatchToken token, int intervalMs, int seconds)
            {
                // Dedicated thread: any escaping exception would terminate the whole process.
                try
                {
                    DateTime deadline = seconds > 0 ? DateTime.UtcNow.AddSeconds(seconds) : DateTime.MaxValue;

                    while (!token.Stop && _owner.Running && DateTime.UtcNow < deadline)
                    {
                        WriteResult result = TryWrite(Json(new Dictionary<string, object>
                        {
                            { "event", "snapshot" },
                            { "snapshot", _engine.Status() }
                        }), FrameWaitMs);

                        if (result == WriteResult.Broken)
                        {
                            _log.Write("watch loop write failed");
                            return;
                        }

                        // Dropped means another write is stalled; the frame is disposable.

                        int slept = 0;
                        while (slept < intervalMs && !token.Stop && _owner.Running && DateTime.UtcNow < deadline)
                        {
                            Thread.Sleep(100);
                            slept += 100;
                        }
                    }

                    if (token.Stop || !_owner.Running) return;

                    // A bounded stream ends with an explicit event and leaves the connection usable.
                    // Closing the pipe from this thread cannot unblock the reader's synchronous read,
                    // so the client owns the close.
                    TryWrite(Json(new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "event", "stopped" },
                        { "reason", "elapsed" }
                    }), FrameWaitMs);
                }
                catch (Exception ex)
                {
                    _log.Error("watch", ex);
                }
            }

            private enum WriteResult
            {
                Written,
                Dropped,
                Broken
            }

            // Responses are not droppable: if one cannot be written the connection is unusable.
            // A response waits longer than a frame because the session slot depends on it, and a
            // stall is reported with how long the blocking write had been in flight.
            private bool Respond(string line)
            {
                WriteResult result = TryWrite(line, ResponseWaitMs);
                if (result == WriteResult.Written) return true;

                if (result == WriteResult.Dropped)
                {
                    long inFlight = WriteInFlightMs();
                    _log.Write(inFlight > 0
                        ? "pipe response stalled (" + inFlight + " ms in flight), ending the session"
                        : "pipe response stalled (write gate released just before timeout), ending the session");
                }
                return false;
            }

            private WriteResult TryWrite(string line, int waitMs)
            {
                if (_closed) return WriteResult.Broken;
                if (!Monitor.TryEnter(_writeGate, waitMs)) return WriteResult.Dropped;

                try
                {
                    if (_closed) return WriteResult.Broken;

                    Interlocked.Exchange(ref _writeStartedTicks, Stopwatch.GetTimestamp());
                    try
                    {
                        _writer.WriteLine(line);
                        return WriteResult.Written;
                    }
                    catch (Exception)
                    {
                        // Contract: write it or report the connection unusable. Disposing the
                        // pipe mid-write can surface as OperationCanceledException, so nothing
                        // here may escape (an escaping exception on the watcher kills the process).
                        return WriteResult.Broken;
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _writeStartedTicks, 0);
                    }
                }
                finally
                {
                    Monitor.Exit(_writeGate);
                }
            }

            private long WriteInFlightMs()
            {
                long started = Interlocked.Read(ref _writeStartedTicks);
                if (started == 0) return 0;

                long elapsed = Stopwatch.GetTimestamp() - started;
                return elapsed * 1000 / Stopwatch.Frequency;
            }
        }

        private static string GetString(Dictionary<string, object> request, string key)
        {
            object value;
            return request.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : "";
        }

        private static int GetInt(Dictionary<string, object> request, string key, int fallback)
        {
            object value;
            if (!request.TryGetValue(key, out value) || value == null) return fallback;
            int parsed;
            return int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out parsed) ? parsed : fallback;
        }

        private static int? GetIntOrNull(Dictionary<string, object> request, string key)
        {
            object value;
            if (!request.TryGetValue(key, out value) || value == null) return null;
            int parsed;
            if (int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out parsed)) return parsed;
            return null;
        }

        private static Dictionary<string, object> AddId(Dictionary<string, object> payload, int? id)
        {
            if (id.HasValue) payload["id"] = id.Value;
            return payload;
        }

        private static string Json(Dictionary<string, object> payload)
        {
            return new JavaScriptSerializer().Serialize(payload);
        }

        private static string Error(string message)
        {
            return Json(new Dictionary<string, object> { { "ok", false }, { "error", message } });
        }

        private static string Error(string message, int? id)
        {
            return Json(AddId(new Dictionary<string, object> { { "ok", false }, { "error", message } }, id));
        }
    }
}
