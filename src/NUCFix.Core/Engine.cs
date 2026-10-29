using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.ServiceProcess;
using System.Threading;

namespace NUCFix.Core
{
    internal sealed class RefreshOutcome
    {
        public Dictionary<string, object> Snapshot;
        public bool Read;
    }

    internal sealed class Engine
    {
        private readonly Logger _log;
        private readonly StateCache _cache = new StateCache();
        private readonly WorkQueue _queue = new WorkQueue();
        private readonly string _address;
        private readonly string _pipeName;
        private readonly bool _autoStartService;

        private volatile bool _running;
        private Thread _worker;
        private PipeServer _pipe;
        private volatile UniwillClient _client;
        private StartupGuard _guard;

        private int _connectFailures;
        private DateTime _nextConnectAttemptUtc = DateTime.MinValue;
        private DateTime _lastServiceStartUtc = DateTime.MinValue;

        public Engine(string address, string pipeName, bool autoStartService, Logger log)
        {
            _address = address;
            _pipeName = pipeName;
            _autoStartService = autoStartService;
            _log = log;
        }

        public bool Start(out int exitCode)
        {
            exitCode = 0;

            _guard = new StartupGuard();
            string reason;
            if (!_guard.TryLock(_pipeName, out reason))
            {
                _log.Write("refused to start: " + reason);
                _guard.Dispose();
                _guard = null;
                exitCode = 4;
                return false;
            }

            bool accessDenied;
            if (StartupGuard.PipeNameInUse(_pipeName, out accessDenied))
            {
                _log.Write("refused to start: pipe " + _pipeName + " is already served by another process");
                _guard.Dispose();
                _guard = null;
                exitCode = 5;
                return false;
            }

            if (accessDenied)
            {
                _log.Write("pipe name probe was denied; starting anyway (mutex is the instance guard)");
            }

            _running = true;
            PipeServer pipe = new PipeServer(_pipeName, this, _log);
            string listenError;
            if (!pipe.Start(out listenError))
            {
                _running = false;
                _log.Write("refused to start: cannot listen on pipe " + _pipeName + ": " + listenError);
                _guard.Dispose();
                _guard = null;
                exitCode = 5;
                return false;
            }
            _pipe = pipe;

            _worker = new Thread(WorkerLoop);
            _worker.IsBackground = true;
            _worker.Name = "nucfix-core-worker";
            _worker.Start();

            _log.Write("core started pipe=" + _pipeName + " address=" + _address);
            return true;
        }

        public void Stop()
        {
            _running = false;
            if (_pipe != null)
            {
                _pipe.Stop();
                _pipe = null;
            }
            if (_worker != null)
            {
                // The worker polls the stop flag every 500 ms; 5 s covers a WCF call that was
                // already in flight without approaching the SCM stop timeout.
                _worker.Join(5000);
                _worker = null;
            }

            UniwillClient client = _client;
            _client = null;
            if (client != null)
            {
                try { client.Disconnect(); } catch { }
                client.Dispose();
            }

            _queue.Close(new ObjectDisposedException("NUCFix.Core"));
            _cache.SetConnected(false, 0);

            StartupGuard guard = _guard;
            _guard = null;
            if (guard != null) guard.Dispose();

            _log.Write("core stopped");
        }

        public Dictionary<string, object> Status()
        {
            return _cache.Build();
        }

        public Dictionary<string, object> Refresh(int timeoutMs, out bool stale)
        {
            stale = true;
            if (!IsConnected()) return _cache.Build();

            WorkItem item = _queue.Enqueue("refresh", delegate
            {
                UniwillClient client = _client;
                if (client == null || !client.IsOpen || client.Faulted)
                {
                    return new RefreshOutcome { Snapshot = _cache.Build(), Read = false };
                }

                string error;
                bool anySucceeded;
                bool complete = client.Refresh(out error, out anySucceeded);
                _cache.SetError(complete ? "" : "refresh partial: " + error);
                return new RefreshOutcome { Snapshot = _cache.Build(), Read = anySucceeded };
            });

            try
            {
                if (!item.Completion.Task.Wait(timeoutMs))
                    throw new System.TimeoutException("refresh timeout");

                RefreshOutcome outcome = (RefreshOutcome)item.Completion.Task.Result;
                stale = !outcome.Read;
                return outcome.Snapshot;
            }
            catch (AggregateException ex)
            {
                // Keep the actual failure type: PipeServer and the UI map exception type names.
                throw UnwrapAggregate(ex);
            }
        }

        internal static Exception UnwrapAggregate(Exception error)
        {
            AggregateException aggregate = error as AggregateException;
            if (aggregate == null) return error;

            aggregate = aggregate.Flatten();
            return aggregate.InnerExceptions.Count > 0 ? aggregate.InnerExceptions[0] : error;
        }

        private void WorkerLoop()
        {
            while (_running)
            {
                WorkItem item = _queue.Take(250);

                if (!IsConnected() && _client != null)
                {
                    _log.Write("backend connection lost");
                    _cache.SetConnected(false, 0);
                    _cache.SetError("backend connection lost");
                    try { _client.Dispose(); } catch { }
                    _client = null;
                    _nextConnectAttemptUtc = DateTime.UtcNow;
                }

                if (!IsConnected()) TryConnect();

                if (item == null) continue;

                try
                {
                    object result = item.Body();
                    _queue.Complete(item, result, null);
                }
                catch (Exception ex)
                {
                    _queue.Complete(item, null, ex);
                }
            }
        }

        private bool IsConnected()
        {
            UniwillClient client = _client;
            return client != null && client.IsOpen && !client.Faulted;
        }

        private void TryConnect()
        {
            DateTime now = DateTime.UtcNow;
            if (now < _nextConnectAttemptUtc) return;

            if (_autoStartService && _connectFailures >= 2 && (now - _lastServiceStartUtc).TotalSeconds >= 30)
            {
                _lastServiceStartUtc = now;
                TryStartService();
            }

            UniwillClient client = new UniwillClient(_address, _cache, _log);
            string error;
            string partial = null;
            bool anySucceeded;

            if (!client.Connect(out error))
            {
                FailConnect(client, error);
                return;
            }

            if (Stopped(client)) return;

            if (!client.Subscribe(out error))
            {
                FailConnect(client, error);
                return;
            }

            if (Stopped(client)) return;

            if (!client.Refresh(out error, out anySucceeded))
            {
                if (!client.IsOpen || !anySucceeded)
                {
                    FailConnect(client, error);
                    return;
                }
                // The session is usable but the cache is incomplete; say so instead of
                // reporting a healthy connection with a clean lastError.
                partial = "refresh partial: " + error;
                _log.Write(partial);
            }

            UniwillClient previous = _client;
            _client = client;
            if (previous != null)
            {
                try { previous.Dispose(); } catch { }
            }

            _connectFailures = 0;
            _nextConnectAttemptUtc = DateTime.MinValue;
            // A healthy connection resets the start throttle: the next outage may start the
            // service immediately instead of waiting out a window from the previous one.
            _lastServiceStartUtc = DateTime.MinValue;
            _cache.SetConnected(true, ServicePid());
            if (partial != null) _cache.SetError(partial);
            _log.Write("backend connected pid=" + ServicePid());
        }

        private bool Stopped(UniwillClient client)
        {
            if (_running) return false;
            try { client.Disconnect(); } catch { }
            client.Dispose();
            return true;
        }

        private void FailConnect(UniwillClient client, string error)
        {
            // StopMonitoring before dropping the channel, otherwise the service keeps a session
            // that no client will ever close.
            try { client.Disconnect(); } catch { }
            client.Dispose();

            _connectFailures++;
            int delayMs = Math.Min(1000 << Math.Min(_connectFailures - 1, 4), 10000);
            _nextConnectAttemptUtc = DateTime.UtcNow.AddMilliseconds(delayMs);
            _cache.SetConnected(false, 0);
            _cache.SetError(error);
            _log.Write("backend connect failed (" + _connectFailures + "): " + error + ", retry in " + delayMs + "ms");
        }

        private void TryStartService()
        {
            try
            {
                using (ServiceController sc = new ServiceController("UniwillService"))
                {
                    if (sc.Status != ServiceControllerStatus.Stopped) return;

                    sc.Start();
                    _log.Write("requested UniwillService start");

                    // Poll instead of WaitForStatus: the worker thread must stay responsive to
                    // shutdown while the service is spinning up.
                    DateTime deadline = DateTime.UtcNow.AddSeconds(15);
                    while (_running && DateTime.UtcNow < deadline)
                    {
                        sc.Refresh();
                        if (sc.Status == ServiceControllerStatus.Running)
                        {
                            _log.Write("UniwillService running");
                            _connectFailures = 0;
                            _nextConnectAttemptUtc = DateTime.MinValue;
                            return;
                        }
                        Thread.Sleep(500);
                    }

                    if (_running) _log.Write("UniwillService did not reach Running within 15s");
                }
            }
            catch (Exception ex)
            {
                _log.Error("start UniwillService", ex);
            }
        }

        private static int ServicePid()
        {
            Process[] p = Process.GetProcessesByName("UniwillService");
            int pid = p.Length == 0 ? 0 : p[0].Id;
            foreach (Process process in p) process.Dispose();
            return pid;
        }
    }
}
