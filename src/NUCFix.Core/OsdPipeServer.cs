using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NUCFix.Core
{
    // Side channel for the OSD renderer: frames out, hotkey intents in. The main pipe is
    // single-client and owned by the console UI, so the renderer cannot share it; and Core is the
    // only WCF client, so the renderer must not connect to the vendor service itself. Frames go
    // out the moment a code arrives instead of waiting for the next watch cycle, which would
    // delay key feedback by up to a second.
    internal sealed class OsdPipeServer
    {
        private const int AcceptRetryMs = 500;
        private const int WriteWaitMs = 1500;
        private const int IdlePollMs = 1000;

        private readonly string _name;
        private readonly StateCache _cache;
        private readonly Logger _log;

        private Thread _accept;
        private volatile bool _running;
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private int _activeClient;

        public OsdPipeServer(string name, StateCache cache, Logger log)
        {
            _name = name;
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

            _cache.OsdChanged += OnOsdChanged;
            _running = true;
            _accept = new Thread(delegate() { AcceptLoop(first); });
            _accept.IsBackground = true;
            _accept.Name = "nucfix-osd-pipe";
            _accept.Start();
            return true;
        }

        public void Stop()
        {
            _running = false;
            _cache.OsdChanged -= OnOsdChanged;
            _signal.Set();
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
        }

        private void OnOsdChanged()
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

            return new NamedPipeServerStream(
                _name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
                4096, 4096, security);
        }

        private void AcceptLoop(object state)
        {
            NamedPipeServerStream server = (NamedPipeServerStream)state;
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

                if (!_running) { Close(server); break; }

                // One renderer at a time; a second connection is dropped rather than queued.
                if (Interlocked.CompareExchange(ref _activeClient, 1, 0) != 0)
                {
                    Close(server);
                    server = null;
                    continue;
                }

                Thread reader = new Thread(delegate() { ReadIntents(server); });
                reader.IsBackground = true;
                reader.Name = "nucfix-osd-intents";
                reader.Start();

                PushLoop(server);
                Interlocked.Exchange(ref _activeClient, 0);
                Close(server);
                server = null;
            }
            Close(server);
        }

        private void PushLoop(NamedPipeServerStream server)
        {
            long lastSeq = -1;
            bool lastEnabled = false;
            bool lastKnown = false;
            bool first = true;

            while (_running && server.IsConnected)
            {
                Dictionary<string, object> frame = _cache.OsdFrame();
                long seq = Convert.ToInt64(frame["seq"], System.Globalization.CultureInfo.InvariantCulture);
                bool enabled = (bool)frame["enabled"];
                bool known = (bool)frame["known"];

                // known must be part of the predicate: it can flip while enabled stays false, and
                // the renderer needs that frame to learn the flag is now settled.
                if (first || seq != lastSeq || enabled != lastEnabled || known != lastKnown)
                {
                    if (!TryWrite(server, frame)) return;
                    lastSeq = seq;
                    lastEnabled = enabled;
                    lastKnown = known;
                    first = false;
                }

                // The idle poll only exists to notice an enable/disable change; codes themselves
                // arrive through the signal and are pushed immediately.
                _signal.WaitOne(IdlePollMs);
            }
        }

        private bool TryWrite(NamedPipeServerStream server, Dictionary<string, object> frame)
        {
            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                byte[] bytes = Encoding.UTF8.GetBytes(serializer.Serialize(frame) + "\n");
                IAsyncResult async = server.BeginWrite(bytes, 0, bytes.Length, null, null);
                if (!async.AsyncWaitHandle.WaitOne(WriteWaitMs))
                {
                    _log.Write("osd pipe: renderer did not read within " + WriteWaitMs + "ms, dropping session");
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

        // Hotkey intents come back over the same session. The main pipe stays single-client and
        // owned by the console UI, so the renderer's commands cannot use it; they arrive here and
        // are handed to Engine's normal write entry, keeping the single-writer queue intact.
        public Action<string> Intent;

        private void ReadIntents(NamedPipeServerStream server)
        {
            try
            {
                using (StreamReader reader = new StreamReader(server, Encoding.UTF8, false, 4096, true))
                {
                    while (_running && server.IsConnected)
                    {
                        string line = reader.ReadLine();
                        if (line == null) return;
                        string item = ParseIntent(line);
                        if (item == null) continue;
                        Action<string> handler = Intent;
                        if (handler != null) handler(item);
                    }
                }
            }
            catch
            {
                // A closed or faulted session ends the reader; PushLoop notices IsConnected and
                // releases the slot, so there is nothing to clean up here.
            }
        }

        internal static string ParseIntent(string line)
        {
            if (string.IsNullOrEmpty(line)) return null;
            try
            {
                Dictionary<string, object> map =
                    new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(line);
                if (map == null) return null;
                object kind;
                if (!map.TryGetValue("event", out kind) || !(kind is string) || (string)kind != "intent")
                    return null;
                object raw;
                if (!map.TryGetValue("item", out raw)) return null;
                string item = raw as string;
                return item == "profileNext" || item == "benchmarkToggle" ? item : null;
            }
            catch
            {
                return null;
            }
        }

        private static void Close(NamedPipeServerStream server)
        {
            if (server == null) return;
            try { server.Dispose(); } catch { }
        }
    }
}