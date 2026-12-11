using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NUCFix.Tray
{
    // One persistent duplex session with Core's status pipe. It holds the `watch` subscription
    // for keyboard-config pushes and multiplexes request/reply frames by id on the same
    // connection: the idle monitor's brightness intents and the panel's status query. Replaces
    // the old 5s poll with event-driven config plus a single long-lived connection.
    internal sealed class StatusPipeClient : IDisposable
    {
        private const int ConnectMs = 600;
        private static readonly int[] BackoffMs = { 1000, 2000, 4000, 8000, 10000 };

        private readonly string _pipeName;
        private readonly Action<TrayIdleConfig> _onConfig;
        private readonly object _gate = new object();
        private readonly object _writeGate = new object();
        private readonly Dictionary<int, Pending> _pending = new Dictionary<int, Pending>();

        private volatile NamedPipeClientStream _client;
        private volatile bool _connected;
        private volatile bool _running;
        private Thread _thread;
        private int _nextId;

        // Reader thread, on every (re)connect before the first frame arrives: lets the listener
        // drop per-session assumptions (the config frame's light counter restarts with Core).
        public Action SessionStarted;

        private sealed class Pending
        {
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public string Line;
        }

        public StatusPipeClient(string pipeName, Action<TrayIdleConfig> onConfig)
        {
            _pipeName = pipeName;
            _onConfig = onConfig;
        }

        public void Start()
        {
            _running = true;
            _thread = new Thread(ReaderLoop);
            _thread.IsBackground = true;
            _thread.Name = "nucfix-status-client";
            _thread.Start();
        }

        // Owns connect + reconnect. On every (re)connect it re-subscribes with `watch`; Core
        // pushes the current keyboard config first, which resynchronises the idle monitor.
        private void ReaderLoop()
        {
            int backoffIndex = 0;
            while (_running)
            {
                NamedPipeClientStream client = null;
                try
                {
                    client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut,
                        PipeOptions.Asynchronous);
                    client.Connect(ConnectMs);
                    _client = client;
                    _connected = true;
                    backoffIndex = 0;

                    Action sessionStarted = SessionStarted;
                    if (sessionStarted != null) sessionStarted();

                    using (StreamReader reader = new StreamReader(client, new UTF8Encoding(false)))
                    {
                        WriteRaw("{\"op\":\"watch\"}");
                        string line;
                        while (_running && (line = reader.ReadLine()) != null)
                        {
                            Dispatch(line);
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    _connected = false;
                    if (client != null) { try { client.Dispose(); } catch { } }
                    _client = null;
                    // This is the reader thread's last statement: an escape here is unhandled on
                    // a background thread and terminates the whole tray, so it must never throw.
                    try { FailPending(); } catch { }
                }

                if (!_running) break;
                int delay = BackoffMs[Math.Min(backoffIndex, BackoffMs.Length - 1)];
                backoffIndex++;
                int slept = 0;
                while (slept < delay && _running) { Thread.Sleep(100); slept += 100; }
            }
        }

        private void Dispatch(string line)
        {
            if (string.IsNullOrEmpty(line)) return;

            Dictionary<string, object> obj;
            try
            {
                obj = new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
            }
            catch
            {
                return;
            }
            if (obj == null) return;

            object rawEvent;
            if (obj.TryGetValue("event", out rawEvent) && rawEvent is string && (string)rawEvent == "config")
            {
                TrayIdleConfig config = StatusSnapshot.ParseConfig(line);
                if (config != null && _onConfig != null) _onConfig(config);
                return;
            }

            // A refused subscription (e.g. the diagnostic-only pipe answering "unsupported op:
            // watch") must not leave the client on a dead session: drop it so the reconnect loop
            // retries instead of waiting forever for a config frame that will never come.
            object rawOk;
            if (obj.TryGetValue("ok", out rawOk) && rawOk is bool && !(bool)rawOk
                && !obj.ContainsKey("id"))
            {
                NamedPipeClientStream refused = _client;
                if (refused != null) { try { refused.Dispose(); } catch { } }
                return;
            }

            object rawId;
            if (!obj.TryGetValue("id", out rawId) || !(rawId is int)) return;
            Pending pending;
            lock (_gate)
            {
                if (!_pending.TryGetValue((int)rawId, out pending)) return;
                _pending.Remove((int)rawId);
                pending.Line = line;
                pending.Done.Set();
            }
        }

        private bool WriteRaw(string line)
        {
            lock (_writeGate)
            {
                NamedPipeClientStream client = _client;
                if (client == null || !_connected) return false;
                try
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
                    client.Write(bytes, 0, bytes.Length);
                    client.Flush();
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        // Synchronous request/reply on the shared session; null on timeout or disconnect.
        public TrayDeviceState RequestStatus(int timeoutMs)
        {
            string line = Exchange("{\"op\":\"status\"", timeoutMs);
            if (line == null) return null;
            TrayDeviceState state = StatusSnapshot.Parse(line);
            return state != null && state.Answered ? state : null;
        }

        public bool SendIdle(string target, bool off, int timeoutMs)
        {
            string line = Exchange("{\"op\":\"idle\",\"target\":\"" + target + "\",\"off\":"
                + (off ? "true" : "false"), timeoutMs);
            return line != null && line.IndexOf("\"ok\":true", StringComparison.Ordinal) >= 0;
        }

        private string Exchange(string prefix, int timeoutMs)
        {
            int id = Interlocked.Increment(ref _nextId);
            if (id == 0) id = Interlocked.Increment(ref _nextId);

            Pending pending = new Pending();
            lock (_gate) { _pending[id] = pending; }
            try
            {
                if (!WriteRaw(prefix + ",\"id\":" + id + "}")) return null;
                if (!pending.Done.WaitOne(timeoutMs)) return null;
                return pending.Line;
            }
            finally
            {
                // Set and Close share _gate: once the entry is removed neither Dispatch nor
                // FailPending can reach this event, so the close cannot race a late set (which
                // used to escape the reader thread's catch and terminate the tray process).
                lock (_gate)
                {
                    _pending.Remove(id);
                    pending.Done.Close();
                }
            }
        }

        private void FailPending()
        {
            lock (_gate)
            {
                foreach (Pending pending in _pending.Values)
                {
                    pending.Line = null;
                    pending.Done.Set();
                }
                _pending.Clear();
            }
        }

        public void Dispose()
        {
            _running = false;
            NamedPipeClientStream client = _client;
            if (client != null) { try { client.Dispose(); } catch { } }

            Thread thread = _thread;
            _thread = null;
            if (thread != null && thread != Thread.CurrentThread)
            {
                try { thread.Join(1500); } catch { }
            }
            FailPending();
        }
    }
}
