using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Win32;

namespace NUCFix.Tray
{
    // The vendor's idle actor (UniwillConsole.exe) is intentionally blocked and Core runs in
    // session 0 where it cannot see user input, so the resident user-session tray owns the idle
    // clock. It watches keyboard raw input on a message-only window and sends transient intents
    // to Core; the keyboard power switch itself is never touched.
    //
    // Fully event-driven, no polling:
    //  - activity: keyboard raw input, built-in keyboard only (deliberate deviation from the
    //    vendor, which wakes on any keyboard or mouse);
    //  - power side: SystemEvents.PowerModeChanged (framework-managed, no window in our code),
    //    mirroring the OSD process's AC/DC detection;
    //  - config (switches + idle timers) and the takeover decision: pushed by Core over the
    //    status pipe's `watch`.
    //
    // One clock, two independent channels. Keyboard and lightbar share the activity clock, power
    // side, raw-input window, pipe session and send drainer, but each channel has its own config,
    // ownership and deadline timer; a failure or restore on one never touches the other.
    //
    // A one-shot deadline timer dims at the threshold; a built-in keypress restores an owned
    // cut immediately. All pipe I/O runs on background threads, never on the UI thread.
    internal enum IdleTarget
    {
        Keyboard,
        Lightbar
    }

    internal sealed class IdleChannel
    {
        public readonly IdleTarget Target;
        public readonly string Name;

        public bool StatusKnown;
        public bool ConfigKnown;
        public bool On;
        public int IdleAc = -1;
        public int IdleDc = -1;
        // Incremented by Core after every write to this target that reaches the vendor; -1 means
        // the frame predates the field or the value is unusable.
        public int LightSeq = -1;

        public bool Cut;
        public long DeadlineTicks = long.MaxValue;
        public Timer Deadline;

        public IdleChannel(IdleTarget target, string name)
        {
            Target = target;
            Name = name;
        }
    }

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
        private readonly IdleChannel _keyboard = new IdleChannel(IdleTarget.Keyboard, "keyboard");
        private readonly IdleChannel _lightbar = new IdleChannel(IdleTarget.Lightbar, "lightbar");

        // State guarded by _gate.
        private bool _disposed;
        private bool _powerKnown;
        private bool _pluggedIn;
        private bool _takeoverKnown;
        private bool _takeover;
        private bool _startupRestore = true;
        private long _lastActivityTicks;
        private readonly Queue<IdleSend> _sends = new Queue<IdleSend>();
        private bool _draining;

        private struct IdleSend
        {
            public IdleChannel Channel;
            public bool Off;
        }

        // Created/torn down on the UI thread.
        private volatile bool _activityAvailable = true;
        private KeyboardActivityWindow _window;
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
                RefreshStatus();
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

            IdleChannel[] channels = { _keyboard, _lightbar };
            foreach (IdleChannel channel in channels)
                channel.Deadline = new Timer(OnDeadline, channel, Timeout.Infinite, Timeout.Infinite);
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
                _keyboard.DeadlineTicks = long.MaxValue;
                _lightbar.DeadlineTicks = long.MaxValue;
                client = _client;
                _client = null;
            }

            if (client != null) client.Dispose();

            IdleChannel[] channels = { _keyboard, _lightbar };
            foreach (IdleChannel channel in channels)
            {
                Timer deadline = channel.Deadline;
                channel.Deadline = null;
                if (deadline != null) deadline.Dispose();
            }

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

        // The self-developed clock must stand down while the vendor console is in place: its
        // actor wakes on any input and the two clocks would fight. An unknown pair never guesses
        // "blocked", exactly like Core's rename check.
        internal static bool ShouldTakeOver(bool consoleKnown, bool consoleEnabled)
        {
            return consoleKnown && !consoleEnabled;
        }

        // A config update can invalidate a cut we own: the setting became "no timeout" (threshold
        // 0) or the threshold was raised past the elapsed idle. Then the light should be lit, so
        // the owned cut is released and restored without waiting for a keypress.
        internal static bool ShouldRestoreOnConfig(bool statusKnown, bool powerOn,
            int thresholdSeconds, long remainingMs)
        {
            return statusKnown && powerOn && (thresholdSeconds <= 0 || remainingMs > 0);
        }

        // A switch or tier change is made from the console, so someone is at the machine although
        // no built-in key was pressed: the stale remainder, often zero, must not dim a light that
        // has just been switched on or given a timeout. A frame that only fills in a value that was
        // unknown is not a change: the first frame after a (re)connect must not restart the clock.
        internal static bool ConfigTouched(bool wasKnown, bool wasOn, int wasAc, int wasDc,
            bool known, bool on, int ac, int dc)
        {
            return wasKnown && known && (on != wasOn || ac != wasAc || dc != wasDc);
        }

        // Compare two light-application counters within one status-pipe session. The first frame
        // of a session (previous < 0) only establishes the baseline, never a change.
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

        // Called under _gate.
        private void RefreshStatus()
        {
            _keyboard.StatusKnown = _keyboard.ConfigKnown && _powerKnown;
            _lightbar.StatusKnown = _lightbar.ConfigKnown && _powerKnown;
        }

        private IdleChannel[] Channels()
        {
            return new[] { _keyboard, _lightbar };
        }

        // UI thread, from WndProc. Restore an owned cut immediately, then re-arm or disarm.
        private void OnActivity()
        {
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (_disposed) return;
                _lastActivityTicks = now;

                foreach (IdleChannel channel in Channels())
                {
                    if (ShouldRestore(channel.Cut))
                    {
                        channel.Cut = false;
                        EnqueueSend(channel, false);
                    }

                    int threshold = ActiveThresholdSeconds(_pluggedIn, channel.IdleAc, channel.IdleDc);
                    if (CanArm(channel, threshold))
                        ArmDeadlineMs(channel, now, (long)threshold * 1000);
                    else
                        DisarmDeadline(channel);
                }
            }
        }

        // Reader thread, on every status-pipe (re)connect before the first frame: the light
        // counters restart with Core, so the session's first frame only establishes the baseline.
        private void OnSessionStarted()
        {
            lock (_gate)
            {
                _keyboard.LightSeq = -1;
                _lightbar.LightSeq = -1;
                if (_startupRestore)
                {
                    _startupRestore = false;
                    // A previous owner may have died leaving a light dimmed while this fresh
                    // process believes it holds no cut. Release ownership once per target; the
                    // lightbar restore is a no-op unless Core recorded a cut.
                    EnqueueSend(_keyboard, false);
                    EnqueueSend(_lightbar, false);
                }
            }
        }

        // Reader thread, from the status-pipe config push. Applies switch/idle timers and the
        // takeover decision, then re-evaluates: a config change can invalidate an owned cut and
        // always re-arms against the (possibly new) threshold and power side.
        private void ApplyConfig(TrayIdleConfig c)
        {
            if (c == null) return;
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (_disposed) return;

                bool hadTakeover = _takeover;
                _takeoverKnown = c.TakeoverKnown;
                _takeover = c.Takeover;

                ApplyTarget(_keyboard, c.Keyboard, now);
                ApplyTarget(_lightbar, c.Lightbar, now);

                // Handing the clock back to the vendor must not leave a light we dimmed.
                if (hadTakeover && !_takeover)
                {
                    foreach (IdleChannel channel in Channels())
                    {
                        if (!channel.Cut) continue;
                        channel.Cut = false;
                        EnqueueSend(channel, false);
                    }
                }
            }
        }

        // Called under _gate.
        private void ApplyTarget(IdleChannel channel, TrayIdleTarget target, long now)
        {
            bool wasKnown = channel.ConfigKnown;
            bool wasOn = channel.On;
            int wasAc = channel.IdleAc;
            int wasDc = channel.IdleDc;

            channel.On = target.On;
            channel.ConfigKnown = target.Known && target.TimersKnown
                && target.IdleAc >= 0 && target.IdleDc >= 0;
            if (target.TimersKnown)
            {
                channel.IdleAc = target.IdleAc;
                channel.IdleDc = target.IdleDc;
            }
            channel.StatusKnown = channel.ConfigKnown && _powerKnown;

            if (ConfigTouched(wasKnown, wasOn, wasAc, wasDc, channel.ConfigKnown, channel.On,
                channel.IdleAc, channel.IdleDc))
                _lastActivityTicks = now;

            // A switch/color/effect/brightness write makes the vendor re-apply the profile,
            // which re-lights whatever this monitor had dimmed. The owned cut no longer holds:
            // release it and restart the clock from the apply.
            bool lightApplied = LightApplied(channel.LightSeq, target.LightSeq);
            if (target.LightSeq >= 0) channel.LightSeq = target.LightSeq;
            if (channel.Cut && lightApplied)
            {
                channel.Cut = false;
                _lastActivityTicks = now;
                EnqueueSend(channel, false);
            }

            int threshold = ActiveThresholdSeconds(_pluggedIn, channel.IdleAc, channel.IdleDc);
            if (channel.Cut && channel.ConfigKnown && channel.On
                && ShouldRestoreOnConfig(channel.StatusKnown, channel.On, threshold,
                    RemainingMs(_lastActivityTicks, now, threshold)))
            {
                channel.Cut = false;
                EnqueueSend(channel, false);
            }

            threshold = ActiveThresholdSeconds(_pluggedIn, channel.IdleAc, channel.IdleDc);
            if (!channel.Cut && CanArm(channel, threshold))
                ArmDeadlineMs(channel, now, RemainingMs(_lastActivityTicks, now, threshold));
            else
                DisarmDeadline(channel);
        }

        // SystemEvents thread. Re-reads the AC line; a real side change means the vendor re-applies
        // the other side's brightness and someone is at the machine, so the clock restarts and an
        // owned cut no longer holds.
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
                RefreshStatus();

                bool sideChanged = PowerSideChanged(hadPower, _powerKnown, oldPlugged, _pluggedIn);
                if (sideChanged) _lastActivityTicks = now;

                foreach (IdleChannel channel in Channels())
                {
                    if (channel.Cut && sideChanged)
                    {
                        channel.Cut = false;
                        EnqueueSend(channel, false);
                    }

                    int threshold = ActiveThresholdSeconds(_pluggedIn, channel.IdleAc, channel.IdleDc);
                    if (!channel.Cut && CanArm(channel, threshold))
                        ArmDeadlineMs(channel, now, RemainingMs(_lastActivityTicks, now, threshold));
                    else
                        DisarmDeadline(channel);
                }
            }
        }

        // Called under _gate.
        private bool CanArm(IdleChannel channel, int threshold)
        {
            return _takeover && _activityAvailable && ShouldArmTimer(channel.StatusKnown, channel.On, threshold);
        }

        // Threadpool, one-shot per channel. A stale callback (after a re-arm/disarm) is
        // neutralised by the channel's deadline timestamp, so no generation counter is needed.
        private void OnDeadline(object state)
        {
            IdleChannel channel = state as IdleChannel;
            if (channel == null) return;
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (_disposed) return;
                if (!DeadlineReached(now, channel.DeadlineTicks)) return;
                int threshold = ActiveThresholdSeconds(_pluggedIn, channel.IdleAc, channel.IdleDc);
                if (!_takeover) return;
                if (!ShouldDim(channel.StatusKnown, channel.On, threshold, channel.Cut)) return;
                channel.Cut = true;
                channel.DeadlineTicks = long.MaxValue;
                EnqueueSend(channel, true);
            }
        }

        // ---- Serialized send drainer: one worker keeps off/on ordering, I/O outside the lock ----

        // Called under _gate.
        private void EnqueueSend(IdleChannel channel, bool off)
        {
            _sends.Enqueue(new IdleSend { Channel = channel, Off = off });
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
                IdleSend send;
                StatusPipeClient client;
                lock (_gate)
                {
                    if (_disposed || _sends.Count == 0)
                    {
                        _draining = false;
                        return;
                    }
                    send = _sends.Dequeue();
                    client = _client;
                }

                bool ok = client != null && client.SendIdle(send.Channel.Name, send.Off, IdleSendMs);

                lock (_gate)
                {
                    if (_disposed) { _draining = false; return; }
                    if (ok) continue;

                    long now = Stopwatch.GetTimestamp();
                    if (send.Off)
                    {
                        // Failed cut: release ownership and retry once after OffRetryMs (no spam).
                        send.Channel.Cut = false;
                        int threshold = ActiveThresholdSeconds(_pluggedIn, send.Channel.IdleAc, send.Channel.IdleDc);
                        if (CanArm(send.Channel, threshold))
                            ArmDeadlineMs(send.Channel, now, OffRetryMs);
                        else
                            DisarmDeadline(send.Channel);
                    }
                    else
                    {
                        // Failed restore: keep ownership so the next built-in key retries.
                        send.Channel.Cut = true;
                    }
                }
            }
        }

        // ---- Deadline arming (called under _gate) ----

        private void ArmDeadlineMs(IdleChannel channel, long nowTicks, long dueMs)
        {
            channel.DeadlineTicks = nowTicks + dueMs * Stopwatch.Frequency / 1000;
            Timer t = channel.Deadline;
            if (t == null) return;
            try { t.Change(dueMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }

        private void DisarmDeadline(IdleChannel channel)
        {
            channel.DeadlineTicks = long.MaxValue;
            Timer t = channel.Deadline;
            if (t == null) return;
            try { t.Change(Timeout.Infinite, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }
}