using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NUCFix.Ui
{
    internal sealed class WriteReply
    {
        public int Id;
        public bool Ok;
        public bool Confirmed;
        public string Item = "";
        public string Requested = "";
        public string Observed = "";
        public string Error = "";
        public long ElapsedMs;
        public bool TimedOut;
        public bool Disconnected;
        public Dictionary<string, object> Snapshot;
    }

    internal interface IWriteClient
    {
        bool SendSet(string item, string value, int timeoutMs, Action<WriteReply> onReply);
        bool Refresh();
    }

    // One pipe connection at a time: subscribe to snapshots, keep requests serialized on the
    // write gate, and retry with backoff. The Core owns the only client slot.
    internal sealed class CorePipeClient : IDisposable, IWriteClient
    {
        private const int BusyRetryMs = 10000;

        private sealed class PendingWrite
        {
            public int Id;
            public Action<WriteReply> Callback;
            public Timer Timer;
            public bool Completed;
        }

        private readonly string _pipeName;
        private readonly int _intervalMs;
        private readonly Action<Dictionary<string, object>, bool, bool> _onSnapshot;
        private readonly Action<string, string> _onPhase;
        private readonly object _writeGate = new object();
        private readonly object _pendingGate = new object();

        private Thread _thread;
        private volatile bool _running;
        private volatile bool _writable;
        private volatile NamedPipeClientStream _pipe;
        private StreamWriter _writer;
        private PendingWrite _pendingWrite;
        private int _nextId = 1;
        private int _failedAttempts;
        // Starts unsignaled so the first timeout actually parks; RetryConnection releases it.
        private readonly ManualResetEventSlim _retryGate = new ManualResetEventSlim(false);
        private const int MaxFailedAttempts = 10;
        private const int StableSessionMs = 10000;

        public int FailedAttempts { get { return _failedAttempts; } }

        // Releases the timeout park and restarts the connect budget from zero.
        public void RetryConnection()
        {
            _failedAttempts = 0;
            _retryGate.Set();
        }

        public CorePipeClient(string pipeName, int intervalMs,
            Action<Dictionary<string, object>, bool, bool> onSnapshot, Action<string, string> onPhase)
        {
            _pipeName = pipeName;
            _intervalMs = intervalMs;
            _onSnapshot = onSnapshot;
            _onPhase = onPhase;
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "nucfix-ui-pipe";
            _thread.Start();
        }

        public bool Refresh()
        {
            lock (_writeGate)
            {
                if (!_writable || _writer == null) return false;
                try
                {
                    _writer.WriteLine("{\"op\":\"refresh\"}");
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool SendSet(string item, string value, int timeoutMs, Action<WriteReply> onReply)
        {
            if (onReply == null) return false;

            int id;
            PendingWrite pending = new PendingWrite();
            lock (_pendingGate)
            {
                if (_pendingWrite != null) return false;
                id = _nextId++;
                pending.Id = id;
                pending.Callback = onReply;
                _pendingWrite = pending;
            }

            lock (_writeGate)
            {
                if (!_writable || _writer == null)
                {
                    CompleteWithError(pending, "not connected", true, false);
                    return false;
                }

                try
                {
                    Dictionary<string, object> request = new Dictionary<string, object>();
                    request["op"] = "set";
                    request["id"] = id;
                    request["item"] = item;
                    request["value"] = value;
                    _writer.WriteLine(new JavaScriptSerializer().Serialize(request));
                }
                catch (Exception)
                {
                    CompleteWithError(pending, "send failed", true, false);
                    return false;
                }
            }

            int timeout = timeoutMs > 0 ? timeoutMs : 10000;
            Timer timer = new Timer(OnWriteTimeout, pending, timeout, Timeout.Infinite);
            lock (_pendingGate)
            {
                if (pending.Completed)
                {
                    try { timer.Dispose(); } catch { }
                }
                else
                {
                    pending.Timer = timer;
                }
            }
            return true;
        }

        private void OnWriteTimeout(object state)
        {
            PendingWrite pending = state as PendingWrite;
            if (pending == null) return;
            CompleteWithError(pending, "timeout", false, true);
        }

        private void CompleteFromMessage(int id, Dictionary<string, object> message)
        {
            PendingWrite pending;
            lock (_pendingGate)
            {
                pending = _pendingWrite;
                if (pending == null || pending.Id != id) pending = null;
            }
            if (pending == null) return;

            WriteReply reply = new WriteReply();
            reply.Id = id;
            reply.Ok = UiState.GetBool(message, "ok");
            reply.Confirmed = UiState.GetBool(message, "confirmed");
            reply.Item = UiState.GetString(message, "item");
            reply.Requested = UiState.GetString(message, "requested");
            reply.Observed = UiState.GetString(message, "observed");
            reply.Error = UiState.GetString(message, "error");
            reply.ElapsedMs = UiState.GetLong(message, "elapsedMs");
            object snapshotValue;
            if (message.TryGetValue("snapshot", out snapshotValue))
            {
                reply.Snapshot = snapshotValue as Dictionary<string, object>;
            }
            CompletePending(pending, reply);
        }

        private void FailPending(string error)
        {
            PendingWrite pending;
            lock (_pendingGate)
            {
                pending = _pendingWrite;
            }
            if (pending != null) CompleteWithError(pending, error, true, false);
        }

        private void CompleteWithError(PendingWrite pending, string error, bool disconnected, bool timedOut)
        {
            WriteReply reply = new WriteReply();
            reply.Id = pending.Id;
            reply.Error = error;
            reply.Disconnected = disconnected;
            reply.TimedOut = timedOut;
            CompletePending(pending, reply);
        }

        private void CompletePending(PendingWrite pending, WriteReply reply)
        {
            Action<WriteReply> callback = null;
            lock (_pendingGate)
            {
                if (pending.Completed) return;
                pending.Completed = true;
                if (ReferenceEquals(_pendingWrite, pending)) _pendingWrite = null;
                if (pending.Timer != null)
                {
                    try { pending.Timer.Dispose(); } catch { }
                    pending.Timer = null;
                }
                callback = pending.Callback;
            }

            if (callback != null)
            {
                try { callback(reply); } catch { }
            }
        }

        private static int? GetId(Dictionary<string, object> message)
        {
            object value;
            if (message == null || !message.TryGetValue("id", out value) || value == null) return null;
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
            catch { return null; }
        }

        private void Loop()
        {
            int backoffMs = 1000;

            while (_running)
            {
                Report("connecting", "");
                NamedPipeClientStream pipe = null;
                StreamReader reader = null;
                StreamWriter writer = null;
                bool sessionReady = false;
                bool busyReject = false;
                string endReason = null;
                DateTime readyAt = DateTime.MinValue;

                try
                {
                    pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                    pipe.Connect(3000);
                    _pipe = pipe;

                    reader = new StreamReader(pipe, new UTF8Encoding(false));
                    writer = new StreamWriter(pipe, new UTF8Encoding(false));
                    writer.AutoFlush = true;

                    Exception watchSendError = null;
                    lock (_writeGate)
                    {
                        _writer = writer;
                        _writable = true;
                        try
                        {
                            writer.WriteLine("{\"op\":\"watch\",\"intervalMs\":" + _intervalMs + ",\"seconds\":0}");
                        }
                        catch (Exception ex)
                        {
                            watchSendError = ex;
                            _writable = false;
                        }
                    }

                    string first;
                    if (watchSendError != null)
                    {
                        // The reject path writes busy and closes at once; the write can lose
                        // that race, but the reply may still be buffered for one read.
                        try { first = reader.ReadLine(); }
                        catch { first = null; }
                    }
                    else
                    {
                        first = reader.ReadLine();
                    }

                    if (first == null)
                    {
                        if (watchSendError != null) throw watchSendError;
                        throw new IOException("管道在订阅前关闭");
                    }

                    Dictionary<string, object> start = Parse(first);
                    if (start == null) throw new IOException("订阅应答无法解析");

                    string startError = UiState.GetString(start, "error");
                    bool busy = !IsOk(start) &&
                        startError.IndexOf("busy", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (watchSendError != null && !busy) throw watchSendError;

                    if (!IsOk(start))
                    {
                        if (busy)
                        {
                            busyReject = true;
                            Report("busy", startError);
                            backoffMs = BusyRetryMs;
                        }
                        else
                        {
                            Report("disconnected", startError.Length > 0 ? startError : "订阅被拒绝");
                            backoffMs = NextBackoff(backoffMs);
                        }
                    }
                    else
                    {
                        sessionReady = true;
                        readyAt = DateTime.UtcNow;
                        Report("watching", "");
                        backoffMs = 1000;

                        string line;
                        while (_running && (line = reader.ReadLine()) != null)
                        {
                            Dictionary<string, object> message = Parse(line);
                            if (message == null) continue;

                            int? replyId = GetId(message);
                            if (replyId.HasValue)
                            {
                                CompleteFromMessage(replyId.Value, message);
                                continue;
                            }

                            string evt = UiState.GetString(message, "event");
                            if (evt == "snapshot")
                            {
                                DispatchSnapshot(message, false, false);
                            }
                            else if (evt == "stopped")
                            {
                                endReason = "订阅已停止";
                                break;
                            }
                            else if (UiState.IsRequestError(message))
                            {
                                string error = UiState.GetString(message, "error");
                                Report("request-error", error.Length > 0 ? error : "请求失败");
                            }
                            else
                            {
                                DispatchSnapshot(message, UiState.GetBool(message, "stale"), true);
                            }
                        }
                    }

                    if (sessionReady && _running) Report("disconnected", endReason != null ? endReason : "管道已关闭");
                }
                catch (Exception ex)
                {
                    if (_running) Report("disconnected", ex.GetType().Name);
                }
                finally
                {
                    _writable = false;
                    FailPending("disconnected");
                    DisposeWriterIfIdle(writer);
                    if (reader != null)
                    {
                        try { reader.Dispose(); } catch { }
                    }
                    if (ReferenceEquals(_pipe, pipe)) _pipe = null;
                    if (pipe != null)
                    {
                        try { pipe.Dispose(); } catch { }
                    }
                }

                if (!_running) break;
                if (!busyReject)
                {
                    // A session that stayed up counts as progress; a flapping one (rejected or
                    // dropped quickly) counts toward the cap so the UI can stop retrying.
                    bool stable = sessionReady &&
                        (DateTime.UtcNow - readyAt).TotalMilliseconds >= StableSessionMs;
                    if (stable) _failedAttempts = 0;
                    else _failedAttempts++;
                    if (_failedAttempts >= MaxFailedAttempts)
                    {
                        Report("timeout", "连续 " + MaxFailedAttempts.ToString(CultureInfo.InvariantCulture) + " 次连接失败");
                        _retryGate.Wait();
                        _retryGate.Reset();
                        _failedAttempts = 0;
                        backoffMs = 1000;
                        continue;
                    }
                }
                Sleep(backoffMs);
            }
        }

        private void DisposeWriterIfIdle(StreamWriter writer)
        {
            if (writer == null) return;
            if (!Monitor.TryEnter(_writeGate, 500)) return;

            try
            {
                if (ReferenceEquals(_writer, writer)) _writer = null;
                try { writer.Dispose(); } catch { }
            }
            finally
            {
                Monitor.Exit(_writeGate);
            }
        }

        private void DispatchSnapshot(Dictionary<string, object> message, bool stale, bool isRefresh)
        {
            object value;
            if (!message.TryGetValue("snapshot", out value)) return;
            Dictionary<string, object> snapshot = value as Dictionary<string, object>;
            if (snapshot == null) return;
            try { _onSnapshot(snapshot, stale, isRefresh); } catch { }
        }

        private void Report(string phase, string detail)
        {
            try { _onPhase(phase, detail); } catch { }
        }

        private void Sleep(int milliseconds)
        {
            int slept = 0;
            while (_running && slept < milliseconds)
            {
                Thread.Sleep(100);
                slept += 100;
            }
        }

        private static int NextBackoff(int backoffMs)
        {
            return Math.Min(backoffMs * 2, 10000);
        }

        private static bool IsOk(Dictionary<string, object> message)
        {
            return UiState.GetBool(message, "ok");
        }

        private static Dictionary<string, object> Parse(string line)
        {
            try
            {
                return new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
            }
            catch
            {
                return null;
            }
        }

        public void Dispose()
        {
            _running = false;
            _retryGate.Set();
            _writable = false;
            FailPending("disconnected");
            NamedPipeClientStream pipe = _pipe;
            if (pipe != null)
            {
                try { pipe.Dispose(); } catch { }
            }
            Thread thread = _thread;
            if (thread != null && thread != Thread.CurrentThread)
            {
                try { thread.Join(2000); } catch { }
            }
            _thread = null;
        }
    }
}
