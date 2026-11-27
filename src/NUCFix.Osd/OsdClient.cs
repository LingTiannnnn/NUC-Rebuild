using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NUCFix.Osd
{
    // Reads the push-only side channel. Core is the single WCF client, so this process never
    // talks to the vendor service; it only renders what Core forwards.
    internal sealed class OsdClient
    {
        public static readonly int[] RetryDelaysMs = { 1000, 2000, 4000, 8000, 10000 };

        private readonly string _name;
        private readonly object _gate = new object();
        private NamedPipeClientStream _current;
        private Thread _thread;
        private volatile bool _running;

        public OsdClient(string name)
        {
            _name = name;
        }

        public event Action<Dictionary<string, object>> Frame;
        public event Action Exhausted;

        public void Start()
        {
            _running = true;
            _thread = new Thread(Run);
            _thread.IsBackground = true;
            _thread.Name = "nucfix-osd-reader";
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;
            NamedPipeClientStream stream;
            lock (_gate)
            {
                stream = _current;
                _current = null;
            }
            if (stream != null)
            {
                try { stream.Dispose(); } catch { }
            }
        }

        // Hotkey intents go back over the same duplex session. The item is one of two literals,
        // so the payload needs no escaping. A failed send is not retried here: the next keypress
        // sends again, and the reconnect loop restores the session.
        public bool SendIntent(string item)
        {
            if (item != "profileNext" && item != "benchmarkToggle") return false;
            NamedPipeClientStream stream;
            lock (_gate) { stream = _current; }
            if (stream == null || !stream.IsConnected) return false;
            byte[] bytes = Encoding.UTF8.GetBytes("{\"event\":\"intent\",\"item\":\"" + item + "\"}\n");
            try
            {
                // The reader is blocked in Read on this same stream, so the write must be
                // overlapped. Completion is not waited on: the pipe's async callback can lag
                // well past the byte landing, and a hotkey is fire-and-forget — delivery is
                // observed as the resulting toast, and a broken session is caught by reconnect.
                lock (_gate)
                {
                    stream.BeginWrite(bytes, 0, bytes.Length, delegate(IAsyncResult ar)
                    {
                        try { stream.EndWrite(ar); } catch { }
                    }, null);
                }
                SendError = "";
                return true;
            }
            catch (Exception ex)
            {
                SendError = ex.GetType().Name;
                return false;
            }
        }

        internal string SendError = "";

        private void Run()
        {
            int attempt = 0;
            while (_running)
            {
                bool healthy = false;
                // Asynchronous is required: the reader blocks in Read while a hotkey intent is
                // written from the UI thread, and a synchronous stream serializes the two.
                NamedPipeClientStream client = new NamedPipeClientStream(".", _name,
                    PipeDirection.InOut, PipeOptions.Asynchronous);
                lock (_gate)
                {
                    if (!_running) { try { client.Dispose(); } catch { } break; }
                    _current = client;
                }

                try
                {
                    client.Connect(1000);
                    healthy = ReadFrames(client);
                }
                catch
                {
                }
                finally
                {
                    lock (_gate) { _current = null; }
                    try { client.Dispose(); } catch { }
                }

                if (!_running) break;

                // Only a session that actually delivered a frame resets the budget, so a
                // backend that accepts and immediately drops cannot keep this process alive.
                if (healthy) attempt = 0;
                if (attempt >= RetryDelaysMs.Length)
                {
                    Action handler = Exhausted;
                    if (handler != null) handler();
                    break;
                }

                Thread.Sleep(RetryDelaysMs[attempt]);
                attempt++;
            }
        }

        private bool ReadFrames(NamedPipeClientStream client)
        {
            bool any = false;
            MemoryStream buffer = new MemoryStream();
            byte[] chunk = new byte[512];

            while (_running)
            {
                int count = client.Read(chunk, 0, chunk.Length);
                if (count == 0) break;

                for (int i = 0; i < count; i++)
                {
                    if (chunk[i] != (byte)'\n')
                    {
                        buffer.WriteByte(chunk[i]);
                        continue;
                    }

                    string line = Encoding.UTF8.GetString(buffer.ToArray());
                    buffer.SetLength(0);
                    Dictionary<string, object> frame = Parse(line);
                    if (frame == null) continue;

                    any = true;
                    Action<Dictionary<string, object>> handler = Frame;
                    if (handler != null) handler(frame);
                }
            }

            return any;
        }

        private static Dictionary<string, object> Parse(string line)
        {
            if (line.Length == 0) return null;
            try
            {
                return new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
            }
            catch
            {
                return null;
            }
        }
    }
}