using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.ServiceProcess;
using System.Threading;
using IntelSDK;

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
        private readonly string _osdPipeName;
        private readonly string _statusPipeName;
        private readonly string _trayPipeName;
        private readonly bool _autoStartService;
        private readonly bool _launchTray;

        // Idle-cut ownership. The tray applies a cut through HID brightness and normally releases
        // it itself; Core only takes over when the owner disappears (service stop, or the tray
        // session gone past a short grace) so a dark keyboard cannot outlive its owner.
        private volatile bool _idleCutApplied;
        private DateTime _trayAbsentSinceUtc = DateTime.MinValue;
        private bool _idleRestorePending;
        private DateTime _idleRestorePendingUtc = DateTime.MinValue;

        // A cut/restore pair would otherwise log twice per idle cycle. The first success per
        // direction is the evidence the takeover works; after that only failures stay visible.
        private bool _keyboardCutLogged;
        private bool _keyboardRestoreLogged;
        // Retry loops and settled skips repeat the same reason every tick; log each reason once.
        private string _lastKeyboardIdleSkip = "";

        private volatile bool _running;
        private Thread _worker;
        private PipeServer _pipe;
        private OsdPipeServer _osdPipe;
        private StatusPipeServer _statusPipe;
        private StatusPipeServer _trayPipe;
        private volatile UniwillClient _client;
        private DateTime _nextConsoleReadUtc = DateTime.MinValue;
        private long _lastProfileOsdSeq;
        private long _lastKeyboardPowerOsdSeq;
        private StartupGuard _guard;

        private readonly DesiredStateStore _store;
        private ReplayController _replay;
        private readonly PowerResumeController _powerResume = new PowerResumeController();
        private DateTime _stableSinceUtc = DateTime.MinValue;

        private int _connectFailures;
        private DateTime _nextConnectAttemptUtc = DateTime.MinValue;
        private DateTime _lastServiceStartUtc = DateTime.MinValue;

        private long _sysMonCount = -1;
        private DateTime _sysMonChangedUtc = DateTime.MinValue;
        private DateTime _sysMonResubscribedUtc = DateTime.MinValue;
        private TrayLauncher _tray;
        private LightbarIdle _lightbarIdle;

        // One line whenever the idle-clock situation changes: who owns it (tray attached or not),
        // whether the self-developed clock takes over, and the thresholds it is arming against.
        private string _idleStateLogged = "";

        internal const int SetWaitMs = 5000;
        private const int SetBodyBudgetMs = 4500;
        private const int ConfirmWindowMs = 2000;
        private const int ConfirmPollMs = 100;
        private const int RefreshBodyBudgetMs = 15000;
        // The vendor pushes each channel about every two seconds. StopMonitoring is a
        // vendor-wide switch, so any other client can stop the push for this one too.
        private const int SysMonSilenceMs = 15000;
        private const int SysMonRecoverMs = 15000;
        // The tray client backs off 1s before its first reconnect, so a 2s grace absorbs a
        // transient drop without re-lighting a keyboard the tray still owns.
        private const int IdleOwnerGraceMs = 2000;
        private const int IdleRestoreRetryMs = 1000;

        public Engine(string address, string pipeName, bool autoStartService, Logger log)
            : this(address, pipeName, autoStartService, log, null)
        {
        }

        public Engine(string address, string pipeName, bool autoStartService, Logger log, string statePath)
            : this(address, pipeName, autoStartService, log, statePath, null)
        {
        }

        public Engine(string address, string pipeName, bool autoStartService, Logger log,
            string statePath, string osdPipeName,
            string statusPipeName = null, string trayPipeName = null, bool launchTray = true)
        {
            _address = address;
            _pipeName = pipeName;
            _osdPipeName = string.IsNullOrEmpty(osdPipeName) ? CoreConfig.OsdPipeName : osdPipeName;
            _statusPipeName = string.IsNullOrEmpty(statusPipeName)
                ? CoreConfig.StatusPipeName : statusPipeName;
            _trayPipeName = string.IsNullOrEmpty(trayPipeName)
                ? CoreConfig.TrayPipeName : trayPipeName;
            _autoStartService = autoStartService;
            _launchTray = launchTray;
            _log = log;
            _store = new DesiredStateStore(
                string.IsNullOrEmpty(statePath) ? CoreConfig.StatePath : statePath, log);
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

            string stateError;
            DesiredState saved = _store.Load(out stateError);
            if (stateError.Length != 0) _log.Write("desired state: " + stateError);
            _cache.SetLightbarMemory(saved.Memory);

            // One executor for both targets; the lightbar one reads the client lazily.
            _lightbarIdle = new LightbarIdle(_cache, delegate { return _client; }, _log);
            bool cutAc;
            LightbarSetting cutSetting;
            if (_cache.TryGetLightbarIdleCut(out cutAc, out cutSetting))
            {
                // A previous process died between cutting and restoring; the vendor profile is
                // still black, so the captured side must be written back.
                _log.Write("lightbar idle cut left by a previous run; restoring side="
                    + (cutAc ? "ac" : "dc"));
                EnqueueLightbarIdle(false);
            }
            _replay = new ReplayController(saved, stateError, null, _log);
            _cache.SetRestore(_replay.Status());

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

            OsdPipeServer osdPipe = new OsdPipeServer(_osdPipeName, _cache, _log);
            osdPipe.Intent = delegate(string item) { Set(item, true, 5000); };
            string osdError;
            if (osdPipe.Start(out osdError))
            {
                _osdPipe = osdPipe;
            }
            else
            {
                // The renderer is an optional consumer: losing the side channel must not stop
                // the console pipe, which is what the UI and the gates actually depend on.
                _log.Write("osd pipe unavailable (" + _osdPipeName + "): " + osdError);
            }

            _worker = new Thread(WorkerLoop);
            _worker.IsBackground = true;
            _worker.Name = "nucfix-core-worker";
            _worker.Start();

            // Two roles, two pipes: the diagnostic pipe is a read-only short-session channel for tools,
            // while the tray keeps one long-lived watch session. Sharing a name would let the
            // resident tray occupy the diagnostic channel's only client slot forever.
            if (StatusPipeServer.NameUsable(_statusPipeName, _pipeName, _osdPipeName, _trayPipeName))
            {
                StatusPipeServer statusPipe = new StatusPipeServer(_statusPipeName, Status, _log);
                string statusError;
                if (statusPipe.Start(out statusError))
                {
                    _statusPipe = statusPipe;
                }
                else
                {
                    _log.Write("status pipe unavailable (" + _statusPipeName + "): " + statusError);
                }
            }
            else
            {
                _log.Write("status pipe unavailable (" + _statusPipeName
                    + "): name collides with the main, osd or tray pipe");
            }

            if (StatusPipeServer.NameUsable(_trayPipeName, _pipeName, _osdPipeName, _statusPipeName))
            {
                StatusPipeServer trayPipe = new StatusPipeServer(_trayPipeName, Status, _cache, _log);
                trayPipe.IdleIntent = delegate(string target, bool off)
            {
                if (target == "lightbar") EnqueueLightbarIdle(off);
                else EnqueueKeyboardIdle(off);
            };
                string trayError;
                if (trayPipe.Start(out trayError))
                {
                    _trayPipe = trayPipe;
                }
                else
                {
                    // Losing the tray channel only degrades idle dimming and the panel's device
                    // rows; the diagnostic pipe and the console pipe stay up.
                    _log.Write("tray pipe unavailable (" + _trayPipeName + "): " + trayError);
                }
            }
            else
            {
                _log.Write("tray pipe unavailable (" + _trayPipeName
                    + "): name collides with the main, osd or status pipe");
            }

            if (_launchTray)
            {
                _tray = new TrayLauncher(_log, _trayPipe != null ? _trayPipeName : "");
                _tray.StartFromCurrentContext();
            }

            _log.Write("core started pipe=" + _pipeName + " osdPipe="
                + (_osdPipe != null ? _osdPipeName : "unavailable") + " statusPipe="
                + (_statusPipe != null ? _statusPipeName : "unavailable") + " trayPipe="
                + (_trayPipe != null ? _trayPipeName : "unavailable")
                + " address=" + _address);
            return true;
        }

        public void Stop()
        {
            _running = false;
            TrayLauncher tray = _tray;
            _tray = null;
            if (tray != null) tray.Dispose();

            if (_statusPipe != null)
            {
                _statusPipe.Stop();
                _statusPipe = null;
            }
            if (_trayPipe != null)
            {
                _trayPipe.Stop();
                _trayPipe = null;
            }
            if (_osdPipe != null)
            {
                _osdPipe.Stop();
                _osdPipe = null;
            }
            if (_pipe != null)
            {
                _pipe.Stop();
                _pipe = null;
            }
            if (_worker != null)
            {
                // Join is a bound, not a drain: an in-flight call can outlast it (SendTimeout is
                // 10 s). The worker is a background thread, so Stop proceeds anyway; _running is
                // already false and Stopped() keeps a late Refresh from publishing a client.
                _worker.Join(5000);
                _worker = null;
            }

            UniwillClient client = _client;
            // The lightbar cut is a persistent profile write, so it needs the backend that is
            // about to be dropped; the keyboard's HID write does not and stays below.
            if (_lightbarIdle != null && _cache.HasLightbarIdleCut)
            {
                _log.Write("idle owner lost at stop; restoring lightbar");
                try { _lightbarIdle.Run(false); } catch (Exception ex) { _log.Error("lightbar stop restore", ex); }
            }
            _client = null;
            if (client != null)
            {
                try { client.Disconnect(); } catch { }
                client.Dispose();
            }

            _queue.Close(new ObjectDisposedException("NUCFix.Core"));
            _cache.SetConnected(false, 0);

            // The tray is already gone (its Job died with the tray handle above) and cannot
            // release a cut it owns; HID brightness is stateless so this runs off the worker.
            if (_idleCutApplied)
            {
                _idleCutApplied = false;
                _log.Write("idle owner lost at stop; restoring keyboard brightness");
                RunKeyboardIdle(false);
            }

            StartupGuard guard = _guard;
            _guard = null;
            if (guard != null) guard.Dispose();

            _log.Write("core stopped");
        }

        public void EnsureTray(int sessionId)
        {
            TrayLauncher tray = _tray;
            if (tray != null) tray.Ensure(sessionId, true);
        }

        public void NotifyPowerResume(string reason)
        {
            bool coalesced = _powerResume.NotifyResume(DateTime.UtcNow);
            _log.Write("power resume received reason=" + (reason ?? "")
                + (coalesced ? " coalesced=true" : ""));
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
                DateTime deadlineUtc = DateTime.UtcNow.AddMilliseconds(RefreshBodyBudgetMs);
                bool complete = client.Refresh(out error, out anySucceeded, deadlineUtc);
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

        public WriteResult Set(string item, object rawValue, int timeoutMs)
        {
            string canonical;
            string validationError;
            if (!PerformanceControls.TryCanonicalize(item, rawValue, out canonical, out validationError))
            {
                _log.Write("set rejected item=" + PerformanceControls.ShortValue(item) + " error=" + validationError);
                WriteResult rejected = new WriteResult();
                rejected.Item = item ?? "";
                rejected.Requested = PerformanceControls.ShortValue(rawValue);
                rejected.Observed = "";
                rejected.Error = validationError;
                rejected.Snapshot = _cache.Build();
                return rejected;
            }

            WriteResult result = new WriteResult();
            result.Item = item;
            result.Requested = canonical;
            result.Observed = "";

            if (!IsConnected())
            {
                result.Error = "not connected";
                _cache.RecordWrite(result.Item, result.Requested, result.Observed, false, result.Error);
                result.Snapshot = _cache.Build();
                _log.Write("set item=" + item + " requested=" + canonical + " error=not connected");
                return result;
            }

            DateTime bodyDeadlineUtc = DateTime.UtcNow.AddMilliseconds(SetBodyBudgetMs);
            WorkItem work = _queue.Enqueue(null, delegate
            {
                WriteResult write;
                UniwillClient boundClient = null;
                try
                {
                    UniwillClient client = _client;
                    boundClient = client;
                    if (client == null || !client.IsOpen || client.Faulted)
                    {
                        write = new WriteResult();
                        write.Item = item;
                        write.Requested = canonical;
                        write.Observed = "";
                        write.Error = "not connected";
                    }
                    else if (DateTime.UtcNow >= bodyDeadlineUtc.AddMilliseconds(-500))
                    {
                        // The caller is about to be told the command timed out; do not touch
                        // hardware after that point.
                        write = new WriteResult();
                        write.Item = item;
                        write.Requested = canonical;
                        write.Observed = "";
                        write.Error = "write abandoned";
                    }
                    else
                    {
                        UniwillClient bound = client;
                        string guardError = PerformanceControls.Guard(bound, item, canonical);
                        if (guardError.Length != 0)
                        {
                            write = new WriteResult();
                            write.Item = item;
                            write.Requested = canonical;
                            write.Observed = "";
                            write.Error = guardError;
                        }
                        else
                        {
                            write = null;
                            if (item == "keyboardColor")
                            {
                                // A warm color already stored as the request or as the vendor's
                                // projection must not be applied again: the vendor would scale
                                // it a second time and darken the profile.
                                try
                                {
                                    string live = PerformanceControls.Read(bound, item, canonical);
                                    if (PerformanceControls.ShouldSkipApply(item, canonical, live))
                                    {
                                        write = new WriteResult();
                                        write.Item = item;
                                        write.Requested = canonical;
                                        write.Observed = live;
                                        write.Confirmed = true;
                                    }
                                }
                                catch
                                {
                                    // Unknown live state falls through to the normal write,
                                    // which reports the getter/setter outcome.
                                }
                            }

                            if (write == null)
                            {
                                write = WriteRunner.Run(item, canonical,
                                    delegate { PerformanceControls.Apply(bound, item, canonical); },
                                    delegate { return PerformanceControls.Read(bound, item, canonical); },
                                    ConfirmPollMs, ConfirmWindowMs, bodyDeadlineUtc,
                                    PerformanceControls.ApplyGapMs(item), item,
                                    delegate(string requestedValue, string observedValue)
                                    {
                                        return PerformanceControls.MatchesReadback(item, requestedValue, observedValue);
                                    });
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    write = new WriteResult();
                    write.Item = item;
                    write.Requested = canonical;
                    write.Observed = "";
                    write.Error = ex.GetType().Name;
                }

                long seqBeforeWrite = Convert.ToInt64(_cache.OsdFrame()["seq"]);
                ApplyWriteOutcome(_cache, write);
                if (write.Confirmed && (item == "benchmarkMode" || item == "benchmarkToggle"))
                {
                    // SetBenchmark only fires on a change, so a cache that already held the value
                    // would drop the toast. Nothing was pushed during this write in that case.
                    if (Convert.ToInt64(_cache.OsdFrame()["seq"]) == seqBeforeWrite)
                        _cache.ForceBenchmarkToast(write.Observed == "true");
                }
                if (write.Confirmed)
                {
                    bool impliedSaved = false;
                    if (item.StartsWith("lightbar", StringComparison.Ordinal))
                    {
                        try
                        {
                            List<KeyValuePair<string, string>> implied =
                                PerformanceControls.ImpliedDesired(boundClient, item, canonical);
                            if (implied.Count > 0)
                            {
                                PersistConfirmedMany(implied);
                                impliedSaved = true;
                            }
                        }
                        catch (Exception ex)
                        {
                            _log.Write("implied desired failed item=" + item + " error=" + ex.GetType().Name);
                        }
                    }
                    if (!impliedSaved) PersistConfirmed(item, canonical);
                }
                _log.Write("set item=" + item + " requested=" + canonical
                    + " observed=" + write.Observed + " confirmed=" + write.Confirmed
                    + " elapsed=" + write.ElapsedMs + "ms error=" + (write.Error ?? "")
                    + (item == "profileNext" ? " note=" + PerformanceControls.LastCommandNote : "")
                    + (item == "benchmarkMode" || item == "benchmarkToggle"
                        ? " osdSeq=" + Convert.ToInt64(_cache.OsdFrame()["seq"]) : ""));
                write.Snapshot = _cache.Build();
                return write;
            });

            try
            {
                if (!work.Completion.Task.Wait(timeoutMs))
                {
                    result.Error = "write timeout";
                    result.ElapsedMs = timeoutMs;
                    result.Snapshot = _cache.Build();
                    _log.Write("set item=" + item + " requested=" + canonical + " caller timeout");
                    return result;
                }

                return (WriteResult)work.Completion.Task.Result;
            }
            catch (AggregateException ex)
            {
                Exception inner = UnwrapAggregate(ex);
                result.Error = inner.GetType().Name;
                result.Snapshot = _cache.Build();
                _cache.RecordWrite(item, canonical, "", false, result.Error);
                result.Snapshot = _cache.Build();
                _log.Write("set item=" + item + " requested=" + canonical + " error=" + result.Error);
                return result;
            }
        }

        internal static void ApplyWriteOutcome(StateCache cache, WriteResult result)
        {
            cache.RecordWrite(result.Item, result.Requested, result.Observed, result.Confirmed, result.Error);
            // The vendor does not report a benchmark change or a hotkey-driven profile change
            // through OsdNotification, so a confirmed write synthesizes the toast. SetBenchmark
            // and the profile note only fire on a change, so a callback that does arrive cannot
            // produce a second toast.
            if (result.Confirmed)
            {
                if (result.Item == "benchmarkMode" || result.Item == "benchmarkToggle")
                    cache.SetBenchmark(result.Observed == "true");
                else if (result.Item == "profileNext")
                    cache.NoteProfile((result.Observed));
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
                try
                {
                    WorkerTick();
                }
                catch (Exception ex)
                {
                    // An escape on a background thread terminates the whole process, and the
                    // connect path enumerates processes that can vanish mid-read. Keep serving.
                    _log.Error("worker", ex);
                    Thread.Sleep(250);
                }
            }
        }

        private void WorkerTick()
        {
            if (!IsConnected() && _client != null)
            {
                _log.Write("backend connection lost");
                _cache.SetConnected(false, 0);
                _cache.SetError("backend connection lost");
                try { _client.Dispose(); } catch { }
                _client = null;
                _nextConnectAttemptUtc = DateTime.UtcNow;
                _stableSinceUtc = DateTime.MinValue;
            }

            if (!IsConnected()) TryConnect();

            bool connected = IsConnected();
            if (!connected) _stableSinceUtc = DateTime.MinValue;
            if (_running) TickReplay(connected);
            if (_running) TickPowerResume(connected);
            TickVendorConsole();
            if (connected) TickPerformanceProfile();
            if (connected) TickKeyboardPower();
            if (connected) TickSysMonWatchdog();
            TickIdleOwner();
            TrayLauncher tray = _tray;
            if (tray != null) tray.Tick();
            TickIdleRestore();
            _lightbarIdle.Tick(connected);

            WorkItem item = _queue.Take(250);
            if (item == null) return;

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

        private void TickReplay(bool connected)
        {
            ReplayController replay = _replay;
            if (replay == null || replay.Done) return;

            DateTime now = DateTime.UtcNow;
            bool stable = connected && _stableSinceUtc != DateTime.MinValue
                && (now - _stableSinceUtc).TotalMilliseconds >= ReplayController.StableWindowMs;
            bool oldConsole = connected && stable && OldConsoleRunning();

            ReplayItem item = replay.Tick(now, connected, stable, oldConsole);
            _cache.SetRestore(replay.Status());
            if (item == null) return;

            _queue.Enqueue(null, delegate
            {
                RunReplayItem(item);
                return null;
            });
        }

        private void TickPowerResume(bool connected)
        {
            if (!_powerResume.Pending) return;

            bool replayDone = _replay == null || _replay.Done;
            bool oldConsole = connected && replayDone && OldConsoleRunning();
            int generation;
            if (!_powerResume.TryStart(DateTime.UtcNow, connected, replayDone, oldConsole, out generation))
                return;

            _queue.Enqueue(null, delegate
            {
                RunPowerResume(generation);
                return null;
            });
        }

        // The component's file names and its process change outside our writes (the vendor
        // service relaunches it at session change, an external rename moves it), so a
        // connect-time read would leave the console switch at a stale position until someone
        // presses refresh. Re-read on the worker thread, which already owns all writes.
        private void TickVendorConsole()
        {
            DateTime now = DateTime.UtcNow;
            if (now < _nextConsoleReadUtc) return;
            _nextConsoleReadUtc = now.AddMilliseconds(5000);
            try
            {
                // The controlled pair is a rename-pair file check and needs no backend; keeping
                // this off the connected gate lets the takeover decision stay current while the
                // vendor endpoint is down. The running flag comes from the process table.
                bool enabled;
                bool known = ConsoleComponent.TryReadEnabled(out enabled);
                _cache.SetVendorConsole(enabled, known, VendorConsole.Running);

                // A console that is back in place owns the idle clock; a cut we still hold would
                // leave a dark light the vendor never asked for.
                if (known && enabled && _idleCutApplied)
                {
                    _idleCutApplied = false;
                    EnqueueKeyboardIdle(false);
                }
            }
            catch (Exception ex)
            {
                _log.Error("vendor console tick", ex);
            }
        }

        // The WCF channel stays healthy when the vendor's monitoring timer dies, so connected
        // and lastReadUtc both keep looking fine while every metric ages. Count the pushes.
        private void TickSysMonWatchdog()
        {
            UniwillClient client = _client;
            if (client == null) return;

            DateTime now = DateTime.UtcNow;
            long count = _cache.Notifications;
            if (count != _sysMonCount)
            {
                _sysMonCount = count;
                _sysMonChangedUtc = now;
                _sysMonResubscribedUtc = DateTime.MinValue;
                return;
            }
            if (_sysMonChangedUtc == DateTime.MinValue)
            {
                _sysMonChangedUtc = now;
                return;
            }
            if ((now - _sysMonChangedUtc).TotalMilliseconds < SysMonSilenceMs) return;

            if (_sysMonResubscribedUtc == DateTime.MinValue)
            {
                string error;
                bool ok = client.Subscribe(out error, true);
                _sysMonResubscribedUtc = now;
                _log.Write("sysmon silent " + ((long)(now - _sysMonChangedUtc).TotalMilliseconds)
                    + "ms; resubscribed ok=" + ok + (string.IsNullOrEmpty(error) ? "" : " error=" + error));
                return;
            }
            if ((now - _sysMonResubscribedUtc).TotalMilliseconds < SysMonRecoverMs) return;

            _log.Write("sysmon still silent after resubscribe; dropping the backend session");
            _sysMonResubscribedUtc = DateTime.MinValue;
            _sysMonCount = -1;
            _sysMonChangedUtc = DateTime.MinValue;
            try { client.Dispose(); } catch { }
            _client = null;
            _cache.SetConnected(false, 0);
            _cache.SetError("sysmon push did not recover");
            _nextConnectAttemptUtc = DateTime.UtcNow;
            _stableSinceUtc = DateTime.MinValue;
        }

        // The performance hotkey changes the vendor profile without a Core write, so the
        // console would show a stale mode until refresh. The OSD event is the trigger; the
        // read itself stays on the worker thread that owns all backend calls.
        internal static bool ShouldRefreshProfiles(string osdType, long osdSeq, long lastSeq)
        {
            return osdType == "PerformanceMode" && osdSeq != lastSeq;
        }

        // A core-origin PerformanceMode frame is Core's own confirmed write, so the profiles
        // cache is already current; re-reading it would only hold the worker and delay the next
        // hotkey press.
        internal static bool ShouldSkipProfilesRead(string origin)
        {
            return origin == "core";
        }

        // The vendor hotkey changes the saved profile under benchmark but benchmark keeps
        // overriding it; unlike Whisper the vendor does not exit benchmark itself, so the
        // first performance-key event exits it on our side before the profile is re-read.
        internal static bool ShouldExitBenchmark(string osdType, bool benchmarkOn)
        {
            return osdType == "PerformanceMode" && benchmarkOn;
        }

        // The Fn brightness key cycles the vendor's brightness even while the whole-keyboard
        // power switch is off, so the keypress otherwise looks dead. Only a new brightness event
        // with a known, off switch is a restore signal; a repeated frame or an unknown read is not.
        internal static bool ShouldRestoreKeyboardPower(string osdType, long osdSeq, long lastSeq,
            bool powerKnown, bool powerOn)
        {
            return osdType == "RGBKeyboardBrightness" && osdSeq != lastSeq && powerKnown && !powerOn;
        }

        // The tray owns user-session idle detection because Core runs in session 0. Its intent is
        // transient: it dims through HID brightness and must never enter desired/replay or touch
        // the keyboard power switch, otherwise an idle cut would look like a user setting.
        private void EnqueueKeyboardIdle(bool off)
        {
            _queue.Enqueue(null, delegate
            {
                RunKeyboardIdle(off);
                return null;
            });
        }

        private void EnqueueLightbarIdle(bool off)
        {
            _queue.Enqueue(null, delegate
            {
                if (!_lightbarIdle.Run(off)) return null;
                ReplayController replay = _replay;
                if (replay != null) SaveDesiredState(replay, replay.ValuesState());
                return null;
            });
        }

        private void RunKeyboardIdle(bool off)
        {
            // A cut supersedes any restore that is still waiting for a prerequisite.
            if (off) _idleRestorePending = false;

            // A manual off must stay off: only dim/restore a switch that is known to be on.
            bool enabled;
            if (!KeyboardLighting.TryReadEnabled(out enabled))
            {
                SkipIdleRestore(off, "switch unknown", true);
                return;
            }
            if (!enabled)
            {
                SkipIdleRestore(off, "switch off", false);
                return;
            }

            int ac;
            int dc;
            if (!_cache.TryGetKeyboardBrightness(out ac, out dc))
            {
                SkipIdleRestore(off, "brightness unknown", true);
                return;
            }

            bool pluggedIn;
            if (!PowerState.TryIsPluggedIn(out pluggedIn))
            {
                SkipIdleRestore(off, "power unknown", true);
                return;
            }

            int level = KeyboardHidBrightness.ActiveLevel(ac, dc, pluggedIn);
            if (level <= 0)
            {
                SkipIdleRestore(off, "level=" + level, false);
                return;
            }

            byte target = off ? (byte)0 : (byte)level;
            string error;
            bool ok = KeyboardHidBrightness.TrySet(target, out error);
            _idleRestorePending = false;
            if (ok) _idleCutApplied = off;

            if (!ok || (off ? !_keyboardCutLogged : !_keyboardRestoreLogged))
            {
                _log.Write("idle keyboard brightness off=" + off + " level=" + level
                    + " target=" + target + " confirmed=" + ok + " error=" + (error ?? ""));
                if (ok)
                {
                    if (off) _keyboardCutLogged = true;
                    else _keyboardRestoreLogged = true;
                }
            }
        }

        // A restore skipped only because a prerequisite is not known yet is retried once the
        // worker sees the cache filled in. A switch that is deliberately off, or a profile
        // brightness of zero, is a settled skip and must not resurrect a light.
        private void SkipIdleRestore(bool off, string reason, bool unknown)
        {
            _idleRestorePending = !off && unknown;
            if (_idleRestorePending) _idleRestorePendingUtc = DateTime.UtcNow;
            // A retry loop or a settled skip would repeat the same line every tick.
            if (reason == _lastKeyboardIdleSkip) return;
            _lastKeyboardIdleSkip = reason;
            _log.Write("idle keyboard brightness skipped: " + reason);
        }

        // The tray owns the idle cut; Core only restores it once that owner is gone. A short
        // grace absorbs the client's reconnect backoff so a transient drop is not seen as a loss.
        internal static bool ShouldRestoreForLostOwner(bool cutApplied, bool trayPresent,
            long absentMs, int graceMs)
        {
            return cutApplied && !trayPresent && absentMs >= graceMs;
        }

        // The self-developed clock only runs while the vendor's idle actor is blocked: two actors
        // would fight (the vendor wakes on any input and is gone the moment its binary is back).
        internal static bool ShouldTakeOverIdle(bool consoleKnown, bool consoleEnabled)
        {
            return consoleKnown && !consoleEnabled;
        }

        private void LogIdleState(bool trayPresent)
        {
            bool consoleEnabled;
            bool consoleKnown;
            _cache.TryGetVendorConsole(out consoleEnabled, out consoleKnown);
            bool takeover = ShouldTakeOverIdle(consoleKnown, consoleEnabled);

            int keyboardAc;
            int keyboardDc;
            int lightbarAc;
            int lightbarDc;
            bool keyboardKnown = _cache.TryGetKeyboardIdleTimers(out keyboardAc, out keyboardDc);
            bool lightbarKnown = _cache.TryGetLightbarIdleTimers(out lightbarAc, out lightbarDc);

            string console = consoleKnown ? (consoleEnabled ? "enabled" : "blocked") : "unknown";
            string line = "idle clock tray=" + (trayPresent ? "attached" : "detached")
                + " takeover=" + (takeover ? "self" : "vendor")
                + " vendorConsole=" + console
                + " keyboardIdle=" + IdleTimerText(keyboardKnown, keyboardAc, keyboardDc)
                + " lightbarIdle=" + IdleTimerText(lightbarKnown, lightbarAc, lightbarDc);
            if (line == _idleStateLogged) return;
            _idleStateLogged = line;
            _log.Write(line);
        }

        private static string IdleTimerText(bool known, int ac, int dc)
        {
            return known ? ("ac=" + ac + ",dc=" + dc) : "unknown";
        }

        internal static bool ShouldRetryIdleRestore(bool pending, bool connected,
            long sinceMs, int retryMs)
        {
            return pending && connected && sinceMs >= retryMs;
        }

        private void TickIdleOwner()
        {
            StatusPipeServer trayPipe = _trayPipe;
            bool present = trayPipe != null && trayPipe.HasClient;
            LogIdleState(present);

            bool keyboardCut = _idleCutApplied;
            bool lightbarCut = _cache.HasLightbarIdleCut;
            if (!keyboardCut && !lightbarCut)
            {
                _trayAbsentSinceUtc = DateTime.MinValue;
                return;
            }

            if (present)
            {
                _trayAbsentSinceUtc = DateTime.MinValue;
                return;
            }

            DateTime now = DateTime.UtcNow;
            if (_trayAbsentSinceUtc == DateTime.MinValue)
            {
                _trayAbsentSinceUtc = now;
                return;
            }

            long absentMs = (long)(now - _trayAbsentSinceUtc).TotalMilliseconds;
            if (!ShouldRestoreForLostOwner(true, present, absentMs, IdleOwnerGraceMs)) return;

            _trayAbsentSinceUtc = DateTime.MinValue;
            if (keyboardCut)
            {
                _idleCutApplied = false;
                _log.Write("idle owner lost; restoring keyboard brightness");
                RunKeyboardIdle(false);
            }
            if (lightbarCut)
            {
                _log.Write("idle owner lost; restoring lightbar");
                EnqueueLightbarIdle(false);
            }
        }

        private void TickIdleRestore()
        {
            long sinceMs = (long)(DateTime.UtcNow - _idleRestorePendingUtc).TotalMilliseconds;
            // Not connected means the brightness can never become known, so do not spin logging
            // a skip once a second.
            if (!ShouldRetryIdleRestore(_idleRestorePending, IsConnected(), sinceMs, IdleRestoreRetryMs)) return;
            RunKeyboardIdle(false);
        }

        // Runs on the worker thread, which owns every WCF call. Engine.Set would enqueue and
        // wait for this same thread, so the write goes through WriteRunner directly.
        private void TickKeyboardPower()
        {
            string type;
            long seq;
            _cache.OsdCursor(out type, out seq);

            // Reading the registry every worker tick would be wasteful; the sequence check is
            // the cheap gate, and the registry read only happens for a new brightness event.
            if (type != "RGBKeyboardBrightness" || seq == _lastKeyboardPowerOsdSeq) return;

            // Consume the event even when no restore is needed: keeping it pending would turn a
            // later manual off into an unexpected restore on the next worker tick.
            long previousSeq = _lastKeyboardPowerOsdSeq;
            _lastKeyboardPowerOsdSeq = seq;

            bool enabled;
            bool known = KeyboardLighting.TryReadEnabled(out enabled);
            if (!ShouldRestoreKeyboardPower(type, seq, previousSeq, known, enabled)) return;

            UniwillClient client = _client;
            if (client == null) return;

            WriteResult write = WriteRunner.Run("keyboardLedsEnabled", "true",
                delegate { PerformanceControls.Apply(client, "keyboardLedsEnabled", "true"); },
                delegate { return PerformanceControls.Read(client, "keyboardLedsEnabled", "true"); },
                ConfirmPollMs, ConfirmWindowMs, DateTime.UtcNow.AddMilliseconds(SetBodyBudgetMs),
                PerformanceControls.ApplyGapMs("keyboardLedsEnabled"), "keyboardLedsEnabled",
                delegate(string requested, string observed)
                {
                    return PerformanceControls.MatchesReadback("keyboardLedsEnabled", requested, observed);
                });
            ApplyWriteOutcome(_cache, write);
            if (write.Confirmed) PersistConfirmed("keyboardLedsEnabled", "true");
            _log.Write("brightness hotkey restored keyboard power confirmed=" + write.Confirmed
                + " error=" + (write.Error ?? ""));
        }

        private void TickPerformanceProfile()
        {
            string type;
            long seq;
            string origin;
            _cache.OsdCursor(out type, out seq, out origin);
            if (!ShouldRefreshProfiles(type, seq, _lastProfileOsdSeq)) return;
            _lastProfileOsdSeq = seq;
            UniwillClient client = _client;
            if (client == null) return;
            if (ShouldExitBenchmark(type, _cache.BenchmarkEnabled))
            {
                _cache.SuppressNextBenchmarkOffToast();
                WriteResult write = WriteRunner.Run("benchmarkMode", "false",
                    delegate { PerformanceControls.Apply(client, "benchmarkMode", "false"); },
                    delegate { return PerformanceControls.Read(client, "benchmarkMode", "false"); },
                    ConfirmPollMs, ConfirmWindowMs, DateTime.UtcNow.AddMilliseconds(SetBodyBudgetMs),
                    PerformanceControls.ApplyGapMs("benchmarkMode"), "benchmarkMode",
                    delegate(string requested, string observed)
                    {
                        return PerformanceControls.MatchesReadback("benchmarkMode", requested, observed);
                    });
                ApplyWriteOutcome(_cache, write);
                _log.Write("performance hotkey exited benchmark confirmed=" + write.Confirmed);
            }
            if (!ShouldSkipProfilesRead(origin))
            {
                try { client.ReadProfiles(); } catch { }
            }
        }

        private void RunReplayItem(ReplayItem item)
        {
            ReplayController replay = _replay;
            if (replay == null || !replay.ShouldRun(item)) return;

            UniwillClient client = _client;
            if (client == null || !client.IsOpen || client.Faulted)
            {
                replay.Interrupted(item);
                _cache.SetRestore(replay.Status());
                return;
            }

            string baseItem = ReplayItems.BaseItem(item.Key);
            try
            {
                string live = PerformanceControls.Read(client, baseItem, item.Value);
                if (PerformanceControls.MatchesReadback(baseItem, item.Value, live))
                {
                    replay.Complete(item, true, "");
                    RemoveReplayFactoryCurve(item, baseItem);
                    FinishReplayItem();
                    return;
                }

                string guardError = PerformanceControls.Guard(client, baseItem, item.Value);
                if (guardError.Length != 0)
                {
                    replay.Complete(item, false, guardError);
                    _log.Write("startup replay item=" + item.Key + " rejected=" + guardError);
                    FinishReplayItem();
                    return;
                }

                WriteResult write = WriteRunner.Run(item.Key, item.Value,
                    delegate { PerformanceControls.Apply(client, baseItem, item.Value); },
                    delegate { return PerformanceControls.Read(client, baseItem, item.Value); },
                    ConfirmPollMs, ConfirmWindowMs, DateTime.UtcNow.AddMilliseconds(SetBodyBudgetMs),
                    PerformanceControls.ApplyGapMs(item.Key), item.Key,
                    delegate(string requestedValue, string observedValue)
                    {
                        return PerformanceControls.MatchesReadback(baseItem, requestedValue, observedValue);
                    });

                if (!write.Confirmed && !IsConnected())
                {
                    replay.Interrupted(item);
                }
                else
                {
                    replay.Complete(item, write.Confirmed, write.Error);
                    if (write.Confirmed) RemoveReplayFactoryCurve(item, baseItem);
                    _log.Write("startup replay item=" + item.Key + " value=" + item.Value
                        + " confirmed=" + write.Confirmed + " observed=" + write.Observed
                        + " error=" + (write.Error ?? ""));
                }
            }
            catch (Exception ex)
            {
                if (!IsConnected()) replay.Interrupted(item);
                else replay.Complete(item, false, ex.GetType().Name);
                _log.Write("startup replay item=" + item.Key + " error=" + ex.GetType().Name);
            }

            FinishReplayItem();
        }

        private void FinishReplayItem()
        {
            _cache.SetRestore(_replay.Status());
        }

        private void RunPowerResume(int generation)
        {
            if (!_powerResume.ShouldRun(generation))
            {
                _powerResume.Interrupted(generation);
                return;
            }

            UniwillClient client = _client;
            if (client == null || !client.IsOpen || client.Faulted)
            {
                _powerResume.Interrupted(generation);
                return;
            }

            ReplayController replay = _replay;
            string desired;
            if (replay == null || !replay.TryGetDesiredValue("passiveCooling", out desired)
                || string.IsNullOrEmpty(desired))
            {
                _powerResume.Complete(generation, true, DateTime.UtcNow);
                _log.Write("power resume passiveCooling skipped=no-desired");
                return;
            }

            try
            {
                string live = PerformanceControls.Read(client, "passiveCooling", desired);
                if (PerformanceControls.MatchesReadback("passiveCooling", desired, live))
                {
                    _powerResume.Complete(generation, true, DateTime.UtcNow);
                    _log.Write("power resume passiveCooling skipped=already-match value=" + desired);
                    return;
                }

                string guardError = PerformanceControls.Guard(client, "passiveCooling", desired);
                if (guardError.Length != 0)
                {
                    _powerResume.Complete(generation, true, DateTime.UtcNow);
                    _log.Write("power resume passiveCooling rejected=" + guardError);
                    return;
                }

                WriteResult write = WriteRunner.Run("passiveCooling", desired,
                    delegate { PerformanceControls.Apply(client, "passiveCooling", desired); },
                    delegate { return PerformanceControls.Read(client, "passiveCooling", desired); },
                    ConfirmPollMs, ConfirmWindowMs, DateTime.UtcNow.AddMilliseconds(SetBodyBudgetMs),
                    PerformanceControls.ApplyGapMs("passiveCooling"), "passiveCooling",
                    delegate(string requestedValue, string observedValue)
                    {
                        return PerformanceControls.MatchesReadback("passiveCooling", requestedValue, observedValue);
                    });

                if (!write.Confirmed && !IsConnected())
                {
                    _powerResume.Interrupted(generation);
                    _log.Write("power resume passiveCooling interrupted=disconnected");
                }
                else
                {
                    _powerResume.Complete(generation, write.Confirmed, DateTime.UtcNow);
                    _log.Write("power resume passiveCooling value=" + desired
                        + " confirmed=" + write.Confirmed + " observed=" + (write.Observed ?? "")
                        + " error=" + (write.Error ?? ""));
                }
            }
            catch (Exception ex)
            {
                if (!IsConnected())
                {
                    _powerResume.Interrupted(generation);
                    _log.Write("power resume passiveCooling interrupted=" + ex.GetType().Name);
                }
                else
                {
                    _powerResume.Complete(generation, false, DateTime.UtcNow);
                    _log.Write("power resume passiveCooling error=" + ex.GetType().Name);
                }
            }
        }

        private void RemoveReplayFactoryCurve(ReplayItem item, string baseItem)
        {
            ReplayController replay = _replay;
            if (replay == null) return;
            if (baseItem != "fanCurve" || !FanCurveState.IsFactoryText(item.Value)) return;
            if (!replay.NoteManualRemoved(baseItem, item.Value)) return;
            DesiredState state = replay.ValuesState();
            SaveDesiredState(replay, state);
        }

        private void PersistConfirmed(string item, string canonical)
        {
            if (item == "passiveCooling") _powerResume.Cancel();

            ReplayController replay = _replay;
            if (replay == null) return;

            bool removed = item == "fanCurve" && FanCurveState.IsFactoryText(canonical);
            bool noted = removed
                ? replay.NoteManualRemoved(item, canonical)
                : replay.NoteManualConfirmed(item, canonical);
            // A confirmed mode recover restores the vendor archive, but a persisted custom color
            // key would replay the pre-recover edit on the next process. Drop it so the factory
            // restore sticks; the recover command itself stays transient.
            if (item == "displayModeRecover"
                && replay.NoteManualRemovedKey(ReplayItems.DisplayModeConfigPrefix + canonical))
                noted = true;
            if (noted)
            {
                DesiredState state = replay.ValuesState();
                SaveDesiredState(replay, state);
            }
            _cache.SetRestore(replay.Status());
        }

        private void PersistConfirmedMany(List<KeyValuePair<string, string>> pairs)
        {
            ReplayController replay = _replay;
            if (replay == null || pairs == null || pairs.Count == 0) return;

            bool noted = false;
            for (int i = 0; i < pairs.Count; i++)
            {
                if (string.IsNullOrEmpty(pairs[i].Value)) continue;
                if (replay.NoteManualConfirmed(pairs[i].Key, pairs[i].Value)) noted = true;
            }
            if (noted)
            {
                DesiredState state = replay.ValuesState();
                SaveDesiredState(replay, state);
            }
            _cache.SetRestore(replay.Status());
        }

        private void SaveDesiredState(ReplayController replay, DesiredState state)
        {
            if (replay == null || state == null) return;
            state.Memory.Clear();
            foreach (KeyValuePair<string, string> entry in _cache.LightbarMemory())
                state.Memory[entry.Key] = entry.Value;
            string error;
            if (_store.Save(state, out error)) replay.MarkSaved(state.SavedUtc);
            else if (!string.IsNullOrEmpty(error)) _log.Write("desired save failed: " + error);
        }

        private bool OldConsoleRunning()
        {
            try
            {
                Process[] processes = Process.GetProcessesByName("NucSoftwareStudio");
                bool running = processes.Length > 0;
                foreach (Process process in processes) process.Dispose();
                return running;
            }
            catch
            {
                return false;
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

            if (!client.Connect(out error, _connectFailures == 0))
            {
                FailConnect(client, error);
                return;
            }

            if (Stopped(client)) return;

            if (!client.Subscribe(out error, _connectFailures == 0))
            {
                FailConnect(client, error);
                return;
            }

            if (Stopped(client)) return;

            DateTime deadlineUtc = DateTime.UtcNow.AddMilliseconds(RefreshBodyBudgetMs);
            if (!client.Refresh(out error, out anySucceeded, deadlineUtc))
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

            if (Stopped(client)) return;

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
            _stableSinceUtc = DateTime.UtcNow;
            _sysMonCount = -1;
            _sysMonChangedUtc = DateTime.MinValue;
            _sysMonResubscribedUtc = DateTime.MinValue;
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
            _stableSinceUtc = DateTime.MinValue;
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
            try
            {
                Process[] p = Process.GetProcessesByName("UniwillService");
                int pid = p.Length == 0 ? 0 : p[0].Id;
                foreach (Process process in p) process.Dispose();
                return pid;
            }
            catch
            {
                // Publishing a connection must not throw: a failed enumeration is an unknown pid.
                return 0;
            }
        }
    }
}
