using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Win32;

namespace NUCFix.Tray
{
    // The vendor's idle actor (UniwillConsole.exe) is intentionally blocked and Core runs in
    // session 0 where it cannot see user input, so the resident user-session tray owns the idle
    // clock. It watches keyboard raw input on a message-only window and sends a transient
    // brightness intent to Core; the keyboard power switch itself is never touched.
    //
    // Fully event-driven, no polling:
    //  - activity: keyboard raw input, built-in keyboard only (deliberate deviation from the
    //    vendor, which wakes on any keyboard or mouse);
    //  - power side: SystemEvents.PowerModeChanged (framework-managed, no window in our code),
    //    mirroring the OSD process's AC/DC detection;
    //  - config (switch + idle timers): pushed by Core over the status pipe's `watch`.
    //
    // A one-shot deadline timer dims at the threshold; a built-in keypress restores an owned
    // cut immediately. All pipe I/O runs on background threads, never on the UI thread.
    internal sealed class IdleMonitor : IDisposable
    {
        private const int OffRetryMs = 2000;
        private const int IdleSendMs = 2000;

        // Stable hardware-ID substrings of the built-in keyboard, confirmed by staging/RawInputProbe:
        // MSFT0001 is the i8042 PS/2 keyboard. External keyboards (VID_EB33...) and the mouse
        // (VID_249A...) carry different IDs and are ignored. Match the substring, not the full
        // instance path, whose trailing hash changes across boots/firmware.
        internal static readonly string[] BuiltInKeyboardPatterns = { "MSFT0001" };

        private readonly string _pipeName;
        private readonly object _gate = new object();

        // State guarded by _gate.
        private bool _disposed;
        private bool _statusKnown;
        private bool _configKnown;
        private bool _powerKnown;
        private bool _powerOn;
        private bool _pluggedIn;
        private int _idleAc = -1;
        private int _idleDc = -1;
        private int _lightSeq = -1;
        private bool _startupRestore = true;
        private bool _cut;
        private long _lastActivityTicks;
        private long _deadlineTicks = long.MaxValue;
        private readonly Queue<bool> _sends = new Queue<bool>();
        private bool _draining;

        // Created/torn down on the UI thread.
        private volatile bool _activityAvailable = true;
        private KeyboardActivityWindow _window;
        private Timer _deadlineTimer;
        private StatusPipeClient _client;

        public IdleMonitor(string pipeName)
        {
            _pipeName = pipeName;
        }

        public void Start()
        {
            bool pluggedIn;
            bool powerKnown = TrayPower.TryIsPluggedIn(out pluggedIn);
            lock (_gate)
            {
                if (_disposed) return;
                _lastActivityTicks = Stopwatch.GetTimestamp();
                _powerKnown = powerKnown;
                if (powerKnown) _pluggedIn = pluggedIn;
                _statusKnown = _configKnown && _powerKnown;
            }

            // The status client backs the config subscription and the panel query; start it even
            // if raw input is unavailable so the tray panel still works.
            KeyboardActivityWindow window = new KeyboardActivityWindow(OnActivity);
            try
            {
                window.Create();
                _window = window;
                _activityAvailable = true;
            }
            catch
            {
                // No raw input: stay lit (never dim) but keep config/power/panel working.
                _activityAvailable = false;
            }

            _deadlineTimer = new Timer(OnDeadline, null, Timeout.Infinite, Timeout.Infinite);
            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            StatusPipeClient client = new StatusPipeClient(_pipeName, ApplyConfig);
            client.SessionStarted = OnSessionStarted;
            _client = client;
            client.Start();
        }

        // Panel worker thread. A plain status query multiplexed onto the shared watch session;
        // null when the session is down or the reply times out.
        public TrayDeviceState RequestStatus(int timeoutMs)
        {
            StatusPipeClient client;
            lock (_gate) { client = _client; }
            if (client == null) return null;
            try
            {
                return client.RequestStatus(timeoutMs);
            }
            catch
            {
                return null;
            }
        }

        public void Dispose()
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;

            StatusPipeClient client;
            lock (_gate)
            {
                _disposed = true;
                _sends.Clear();
                _deadlineTicks = long.MaxValue;
                client = _client;
                _client = null;
            }

            if (client != null) client.Dispose();

            Timer deadline = _deadlineTimer;
            _deadlineTimer = null;
            if (deadline != null) deadline.Dispose();

            KeyboardActivityWindow window = _window;
            _window = null;
            if (window != null) window.Destroy();
        }

        // ---- Pure helpers: the selftest surface, no pipe or window ----

        internal static int ActiveThresholdSeconds(bool pluggedIn, int idleAc, int idleDc)
        {
            if (idleAc < 0 || idleDc < 0) return -1;
            return pluggedIn ? idleAc : idleDc;
        }

        internal static bool ShouldArmTimer(bool statusKnown, bool powerOn, int thresholdSeconds)
        {
            return statusKnown && powerOn && thresholdSeconds > 0;
        }

        internal static bool ShouldDim(bool statusKnown, bool powerOn, int thresholdSeconds, bool cut)
        {
            return ShouldArmTimer(statusKnown, powerOn, thresholdSeconds) && !cut;
        }

        internal static bool ShouldRestore(bool cut)
        {
            return cut;
        }

        // A config update can invalidate a cut we own: the setting became "no timeout" (threshold
        // 0) or the threshold was raised past the elapsed idle. Then the keyboard should be lit,
        // so the owned cut is released and restored without waiting for a keypress.
        internal static bool ShouldRestoreOnConfig(bool statusKnown, bool powerOn,
            int thresholdSeconds, long remainingMs)
        {
            return statusKnown && powerOn && (thresholdSeconds <= 0 || remainingMs > 0);
        }

        // Compare two light-application counters within one status-pipe session. The first
        // frame of a session (previous < 0) only establishes the baseline, never a change.
        internal static bool LightApplied(int previousSeq, int newSeq)
        {
            return previousSeq >= 0 && newSeq >= 0 && previousSeq != newSeq;
        }

        internal static bool IsBuiltInKeyboard(string deviceName, string[] patterns)
        {
            if (string.IsNullOrEmpty(deviceName) || patterns == null) return false;
            for (int i = 0; i < patterns.Length; i++)
            {
                string p = patterns[i];
                if (!string.IsNullOrEmpty(p)
                    && deviceName.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        internal static long RemainingMs(long lastActivityTicks, long nowTicks, int thresholdSeconds)
        {
            long elapsedMs = (nowTicks - lastActivityTicks) * 1000 / Stopwatch.Frequency;
            long remaining = (long)thresholdSeconds * 1000 - elapsedMs;
            return remaining < 0 ? 0 : remaining;
        }

        internal static bool DeadlineReached(long nowTicks, long deadlineTicks)
        {
            return deadlineTicks != long.MaxValue && nowTicks >= deadlineTicks;
        }

        // The vendor re-applies profile brightness on an AC/DC switch, so a cut we own no longer
        // holds once the power side changes. Detect a real side change between two known states
        // (not the first read) so the monitor can release ownership and restart the clock.
        internal static bool PowerSideChanged(bool hadStatus, bool statusKnown, bool oldPluggedIn, bool newPluggedIn)
        {
            return hadStatus && statusKnown && oldPluggedIn != newPluggedIn;
        }

        // ---- Event flow ----

        // UI thread, from WndProc. Restore an owned cut immediately, then re-arm or disarm.
        private void OnActivity()
        {
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (_disposed) return;
                _lastActivityTicks = now;

                if (ShouldRestore(_cut))
                {
                    _cut = false;
                    EnqueueSend(false);
                }

                int threshold = ActiveThresholdSeconds(_pluggedIn, _idleAc, _idleDc);
                if (_activityAvailable && ShouldArmTimer(_statusKnown, _powerOn, threshold))
                    ArmDeadlineMs(now, (long)threshold * 1000);
                else
                    DisarmDeadline();
            }
        }

        // Reader thread, on every status-pipe (re)connect before the first frame: the light counter
        // restarts with Core, so the session's first frame only establishes the baseline.
        private void OnSessionStarted()
        {
            lock (_gate)
            {
                _lightSeq = -1;
                if (_startupRestore)
                {
                    _startupRestore = false;
                    // A previous owner may have died leaving brightness at 0 while this fresh
                    // process believes it holds no cut. Release ownership once; if Core cannot
                    // apply it yet the failed-restore path keeps ownership so the next built-in
                    // keypress retries.
                    EnqueueSend(false);
                }
            }
        }

        // Reader thread, from the status-pipe config push. Applies switch/idle timers, then
        // re-evaluates: a config change can invalidate an owned cut (issue 1) and always
        // re-arms against the (possibly new) threshold and power side.
        private void ApplyConfig(TrayKeyboardConfig c)
        {
            if (c == null) return;
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (_disposed) return;
                _powerOn = c.KeyboardOn;
                _configKnown = c.KeyboardKnown && c.TimersKnown && c.IdleAc >= 0 && c.IdleDc >= 0;
                if (c.TimersKnown)
                {
                    _idleAc = c.IdleAc;
                    _idleDc = c.IdleDc;
                }
                _statusKnown = _configKnown && _powerKnown;

                // A switch/color/effect/brightness write makes the vendor re-apply the profile,
                // which re-lights a keyboard this monitor had dimmed. The owned cut no longer
                // holds: release it and restart the clock from the apply. The restore is not
                // redundant: a cut queued behind that write would otherwise land last and leave
                // the keyboard dark while this monitor believes it is lit.
                bool lightApplied = LightApplied(_lightSeq, c.LightSeq);
                if (c.LightSeq >= 0) _lightSeq = c.LightSeq;
                if (_cut && lightApplied)
                {
                    _cut = false;
                    _lastActivityTicks = now;
                    EnqueueSend(false);
                }

                int threshold = ActiveThresholdSeconds(_pluggedIn, _idleAc, _idleDc);
                if (_cut && _configKnown && _powerOn
                    && ShouldRestoreOnConfig(_statusKnown, _powerOn, threshold,
                        RemainingMs(_lastActivityTicks, now, threshold)))
                {
                    _cut = false;
                    EnqueueSend(false);
                }

                threshold = ActiveThresholdSeconds(_pluggedIn, _idleAc, _idleDc);
                if (_activityAvailable && !_cut && ShouldArmTimer(_statusKnown, _powerOn, threshold))
                    ArmDeadlineMs(now, RemainingMs(_lastActivityTicks, now, threshold));
                else
                    DisarmDeadline();
            }
        }

        // SystemEvents thread. Re-reads the AC line; a real side change invalidates an owned cut
        // (the vendor re-lit the keyboard), so release ownership and restart the clock.
        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.StatusChange && e.Mode != PowerModes.Resume) return;
            ApplyPower();
        }

        private void ApplyPower()
        {
            bool pluggedIn;
            bool known = TrayPower.TryIsPluggedIn(out pluggedIn);
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (_disposed) return;
                bool hadPower = _powerKnown;
                bool oldPlugged = _pluggedIn;
                _powerKnown = known;
                if (known) _pluggedIn = pluggedIn;
                _statusKnown = _configKnown && _powerKnown;

                if (_cut && PowerSideChanged(hadPower, _powerKnown, oldPlugged, _pluggedIn))
                {
                    _cut = false;
                    _lastActivityTicks = now;
                    EnqueueSend(false);
                }

                int threshold = ActiveThresholdSeconds(_pluggedIn, _idleAc, _idleDc);
                if (_activityAvailable && !_cut && ShouldArmTimer(_statusKnown, _powerOn, threshold))
                    ArmDeadlineMs(now, RemainingMs(_lastActivityTicks, now, threshold));
                else
                    DisarmDeadline();
            }
        }

        // Threadpool, one-shot. A stale callback (after a re-arm/disarm) is neutralised by the
        // _deadlineTicks timestamp, so no generation counter is needed.
        private void OnDeadline(object state)
        {
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (_disposed) return;
                if (!DeadlineReached(now, _deadlineTicks)) return;
                int threshold = ActiveThresholdSeconds(_pluggedIn, _idleAc, _idleDc);
                if (!ShouldDim(_statusKnown, _powerOn, threshold, _cut)) return;
                _cut = true;
                _deadlineTicks = long.MaxValue;
                EnqueueSend(true);
            }
        }

        // ---- Serialized send drainer: one worker keeps off/on ordering, I/O outside the lock ----

        // Called under _gate.
        private void EnqueueSend(bool off)
        {
            _sends.Enqueue(off);
            if (!_draining)
            {
                _draining = true;
                ThreadPool.QueueUserWorkItem(DrainSends);
            }
        }

        private void DrainSends(object state)
        {
            while (true)
            {
                bool off;
                StatusPipeClient client;
                lock (_gate)
                {
                    if (_disposed || _sends.Count == 0)
                    {
                        _draining = false;
                        return;
                    }
                    off = _sends.Dequeue();
                    client = _client;
                }

                bool ok = client != null && client.SendIdle(off, IdleSendMs);

                lock (_gate)
                {
                    if (_disposed) { _draining = false; return; }
                    if (ok) continue;

                    long now = Stopwatch.GetTimestamp();
                    if (off)
                    {
                        // Failed cut: release ownership and retry once after OffRetryMs (no spam).
                        _cut = false;
                        int threshold = ActiveThresholdSeconds(_pluggedIn, _idleAc, _idleDc);
                        if (_activityAvailable && ShouldArmTimer(_statusKnown, _powerOn, threshold))
                            ArmDeadlineMs(now, OffRetryMs);
                        else
                            DisarmDeadline();
                    }
                    else
                    {
                        // Failed restore: keep ownership so the next built-in key retries.
                        _cut = true;
                    }
                }
            }
        }

        // ---- Deadline arming (called under _gate) ----

        private void ArmDeadlineMs(long nowTicks, long dueMs)
        {
            _deadlineTicks = nowTicks + dueMs * Stopwatch.Frequency / 1000;
            Timer t = _deadlineTimer;
            if (t == null) return;
            try { t.Change(dueMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }

        private void DisarmDeadline()
        {
            _deadlineTicks = long.MaxValue;
            Timer t = _deadlineTimer;
            if (t == null) return;
            try { t.Change(Timeout.Infinite, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }
}
