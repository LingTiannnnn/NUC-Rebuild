using System;
using System.Collections.Generic;
using System.ServiceModel;
using System.Threading;
using IntelSDK;
using WCFService;

namespace NUCFix.Core
{
    internal sealed class UniwillClient : IUniwillServiceCallback, IDisposable
    {
        private readonly StateCache _cache;
        private readonly Logger _log;
        private readonly string _address;

        private DuplexChannelFactory<IUniwillService> _factory;
        private IUniwillService _proxy;
        private IClientChannel _channel;
        private volatile bool _faulted;
        private volatile bool _closing;

        // GetCurrentDisplayMode is one-way: the answer arrives through DisplayModeCallback.
        // A reader records the generation, asks the service, then waits for the next callback.
        private const int DisplayReadbackTimeoutMs = 2000;
        private readonly object _displayGate = new object();
        private int _displayGeneration;
        private string _displayType = "";
        private int _displayIndex = -1;

        // One attempt per client instance: the vendor's default tables are EC-derived constants.
        // A reconnect builds a new client and retries; a budget-aborted attempt is not counted.
        private volatile bool _fanCurveDefaultsAttempted;
        private volatile List<FanCurveSetting> _fanCurveDefaultCurves;

        public UniwillClient(string address, StateCache cache, Logger log)
        {
            _address = address;
            _cache = cache;
            _log = log;
        }

        public bool Faulted { get { return _faulted; } }

        public bool IsOpen
        {
            get
            {
                IClientChannel c = _channel;
                return c != null && c.State == CommunicationState.Opened;
            }
        }

        public bool Connect(out string error, bool logDetail)
        {
            error = null;
            try
            {
                NetHttpBinding binding = new NetHttpBinding();
                binding.Security.Mode = BasicHttpSecurityMode.None;
                binding.MaxBufferPoolSize = int.MaxValue;
                binding.MaxBufferSize = int.MaxValue;
                binding.MaxReceivedMessageSize = int.MaxValue;
                binding.OpenTimeout = TimeSpan.FromSeconds(5);
                binding.SendTimeout = TimeSpan.FromSeconds(10);
                // ReceiveTimeout is session inactivity and is reset by every subscription
                // notification, so it never bounds a wedged call. SendTimeout is the per-request
                // cap; a full refresh is about 13 calls, so a hung backend costs that many
                // timeouts. Engine.Stop bounds its wait with Join instead of cancelling a call.
                binding.ReceiveTimeout = TimeSpan.FromSeconds(8);

                _factory = new DuplexChannelFactory<IUniwillService>(
                    new InstanceContext(this), binding, new EndpointAddress(_address));
                _channel = (IClientChannel)_factory.CreateChannel();
                _proxy = (IUniwillService)(object)_channel;
                _channel.Faulted += OnChannelFaulted;
                _channel.Closed += OnChannelClosed;
                _channel.Open(TimeSpan.FromSeconds(5));
                return true;
            }
            catch (Exception ex)
            {
                if (logDetail) _log.Error("connect", ex);
                // localized WCF messages do not survive every console code page intact;
                // keep the pipe payload ASCII and the detail in the log
                error = ex.GetType().Name;
                CloseQuietly();
                return false;
            }
        }

        public bool Subscribe(out string error, bool logDetail)
        {
            error = null;
            try
            {
                List<SysMonType> all = new List<SysMonType>((SysMonType[])Enum.GetValues(typeof(SysMonType)));
                bool ok = _proxy.SysMonitorSubscribe(all);
                if (!ok) error = "SysMonitorSubscribe returned false";
                return ok;
            }
            catch (Exception ex)
            {
                if (logDetail) _log.Error("subscribe", ex);
                error = ex.GetType().Name;
                return false;
            }
        }

        public bool Refresh(out string error, out bool anySucceeded, DateTime deadlineUtc)
        {
            error = null;
            anySucceeded = false;

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                _cache.SetFeatures(_proxy.GetSupportedFeatures());
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = "features " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                _cache.SetState(_proxy.GetCurrentState());
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "state " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                _cache.SetProfiles(_proxy.GetCurrentProfiles());
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "profiles " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                int charge = _proxy.GetBatteryChargingLevel();
                BatteryMode mode = _proxy.GetBatteryMode();
                _cache.SetBattery(charge, mode);
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "battery " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                WhisperModeType type = _proxy.GetWhisperModeType();
                int fps = _proxy.GetWhisperModeFps();
                _cache.SetWhisper(type, fps);
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "whisper " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                _cache.SetKeyStates(_proxy.GetCurrentKeyStates());
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "keys " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                _cache.SetDisplayModes(_proxy.GetSavedDisplayModes());
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "display modes " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                // The callback updates the cache; re-apply the returned type as a fallback so
                // the snapshot that follows this refresh always carries the current mode.
                string mode = ReadDisplayMode();
                DisplayModeType modeType;
                if (PerformanceControls.TryParseDisplayMode(mode, out modeType))
                    _cache.SetDisplayMode(modeType);
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "display " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                _cache.SetKeyboardProfile(_proxy.GetCurrentKeyboardLedProfile());
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "keyboard leds " + ex.GetType().Name;
            }

            // The power switch lives in the vendor's registry, not in the WCF contract. A
            // missing value means unknown; it must not fail an otherwise healthy refresh.
            bool keyboardEnabled;
            if (KeyboardLighting.TryReadEnabled(out keyboardEnabled))
                _cache.SetKeyboardLedsEnabled(keyboardEnabled);

            // Same situation for the OSD flag: EnableOnScreenDisplay has no getter.
            bool osdEnabled;
            if (OsdState.TryReadEnabled(out osdEnabled))
                _cache.SetOsdEnabled(osdEnabled);

            // 组件开关的持久态就是文件名；进程态单独下发，启用后本次会话不会有进程。
            bool consoleEnabled;
            TryReadVendorConsole(out consoleEnabled);

            // EnableDisplayModeManagement has no getter either; ModeEnable is the readback.
            bool managementEnabled;
            TryReadDisplayManagement(out managementEnabled);

            // No WCF operation reports PL1/PL2. The blob the patched service reads is both the
            // value channel and the only readback; without it the service writes factory pairs.
            ReadPowerWalls();
            ReadGpuPowerWalls();

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                Tuple<int, int> timers = _proxy.GetIdleTimerValue();
                if (timers != null) _cache.SetKeyboardIdleTimers(timers.Item1, timers.Item2);
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "keyboard idle " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                _cache.SetLightbarProfile(_proxy.GetCurrentLightbarProfile());
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "lightbar " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                Tuple<int, int> lightbarTimers = _proxy.GetLightBarIdleTimerValue();
                if (lightbarTimers != null) _cache.SetLightbarIdleTimers(lightbarTimers.Item1, lightbarTimers.Item2);
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "lightbar idle " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            try
            {
                _cache.SetAurora(_proxy.GetProjectAuroraState());
                anySucceeded = true;
            }
            catch (Exception ex)
            {
                error = (error == null ? "" : error + "; ") + "aurora " + ex.GetType().Name;
            }

            if (RefreshAbandoned(ref error, deadlineUtc)) return false;
            ReadFanCurveDefaults(deadlineUtc);
            ReadFanCurves();

            return error == null;
        }

        // A wedged backend can burn SendTimeout (10s) on every call; a total budget keeps the
        // single worker from being parked for minutes and lets the watchdog and reconnect run.
        internal static bool RefreshBudgetExceeded(DateTime deadlineUtc, DateTime nowUtc, bool channelUsable)
        {
            return !channelUsable || nowUtc >= deadlineUtc;
        }

        private bool RefreshAbandoned(ref string error, DateTime deadlineUtc)
        {
            bool usable = IsOpen && !_faulted;
            if (!RefreshBudgetExceeded(deadlineUtc, DateTime.UtcNow, usable)) return false;
            error = (error == null ? "" : error + "; ") + (usable ? "refresh budget" : "refresh channel");
            return true;
        }

        // GetFanCurve and SetFanTable dereference AC/DC curve tables the vendor never assigns,
        // so RestoreFanCurve is the only reachable curve entry point on this version.
        public void ReadFanCurveDefaults(DateTime deadlineUtc)
        {
            if (_fanCurveDefaultsAttempted) return;
            _fanCurveDefaultsAttempted = true;
            try
            {
                IUniwillService proxy = RequireProxy();
                List<FanCurveSetting> curves = new List<FanCurveSetting>();
                foreach (int mode in new int[] { 1, 2, 3 })
                {
                    foreach (FanType type in new FanType[] { FanType.Cpu, FanType.Gpu })
                    {
                        foreach (bool ac in new bool[] { true, false })
                        {
                            if (RefreshBudgetExceeded(deadlineUtc, DateTime.UtcNow, IsOpen && !_faulted))
                            {
                                _fanCurveDefaultsAttempted = false;
                                return;
                            }
                            curves.Add(proxy.RestoreFanCurve(mode, type, ac));
                        }
                    }
                }
                _cache.SetFanCurveDefaults(curves);
                _fanCurveDefaultCurves = curves;
            }
            catch (Exception ex)
            {
                // A curve read must never fail an otherwise healthy refresh.
                _log.Error("fan curve defaults", ex);
            }
        }

        // The factory tables are frozen into a registry baseline exactly once per machine: after
        // the first custom write the EC RAM that Init reads may already hold custom rows, so a
        // later RestoreFanCurve would no longer describe the factory table.
        public void ReadFanCurves()
        {
            byte[] baseline;
            if (!FanCurveState.TryReadBaseline(out baseline))
            {
                baseline = FanCurveState.BaselineFromDefaults(_fanCurveDefaultCurves);
                if (baseline != null) FanCurveState.TryWriteBaseline(baseline);
            }
            _cache.SetFanCurveBaseline(baseline);

            byte[] blob;
            _cache.SetFanCurves(FanCurveState.TryReadBlob(out blob) ? blob : null);
        }

        public FanCurveTable GetFanCurveBaseline(int mode, bool cpu)
        {
            return _cache.GetFanCurveBaseline(mode, cpu);
        }

        // Registry first, baseline second: the same precedence the injected helper applies.
        public FanCurveTable ReadFanCurveTable(int mode, bool cpu)
        {
            byte[] blob;
            FanCurveTable table;
            if (FanCurveState.TryReadBlob(out blob) && FanCurveState.TryReadTable(blob, mode, cpu, out table))
                return table;

            byte[] baseline;
            if (FanCurveState.TryReadBaseline(out baseline))
                return FanCurveState.ReadBaselineTable(baseline, mode, cpu);
            return null;
        }

        public void ApplyProfile(ProfileIndex index)
        {
            RequireProxy().ApplyProfile(index);
        }

        public void ApplyBenchmark(bool on)
        {
            RequireProxy().ApplyBenchmarkMode(on);
        }

        public void DisablePassiveCooling(bool disable)
        {
            RequireProxy().DisablePassiveCoolingMode(disable);
        }

        public void SetWhisperMode(WhisperModeType type)
        {
            RequireProxy().SetWhisperModeType(type);
        }

        public void SetWhisperFps(int fps)
        {
            RequireProxy().SetWhisperModeFps(fps);
        }

        public void SetBatteryMode(BatteryMode mode)
        {
            RequireProxy().SetBatteryMode(mode);
        }

        public void SetBatteryCharge(int level)
        {
            RequireProxy().SetBatteryChargingLevel(level);
        }

        public void UpdateProfile(ProfileIndex index, PerformanceMode ac, PerformanceMode dc)
        {
            RequireProxy().UpdateProfile(index, ac, dc);
        }

        public void EnableKey(KeyType type, bool state)
        {
            KeyState key = new KeyState();
            key.Type = type;
            key.State = state;
            RequireProxy().EnableKey(key);
        }

        public PerformanceProfile[] ReadProfiles()
        {
            PerformanceProfile[] profiles = RequireProxy().GetCurrentProfiles().ToArray();
            _cache.SetProfiles(new List<PerformanceProfile>(profiles));
            return profiles;
        }

        public PerformanceState ReadPerformanceState()
        {
            PerformanceState state = RequireProxy().GetCurrentState();
            _cache.SetState(state);
            return state;
        }

        public WhisperModeType ReadWhisperMode()
        {
            WhisperModeType type = RequireProxy().GetWhisperModeType();
            _cache.SetWhisperType(type);
            return type;
        }

        public int ReadWhisperFps()
        {
            int fps = RequireProxy().GetWhisperModeFps();
            _cache.SetWhisperFps(fps);
            return fps;
        }

        public BatteryMode ReadBatteryMode()
        {
            BatteryMode mode = RequireProxy().GetBatteryMode();
            _cache.SetBatteryMode(mode);
            return mode;
        }

        public int ReadBatteryCharge()
        {
            int level = RequireProxy().GetBatteryChargingLevel();
            BatteryMode mode = RequireProxy().GetBatteryMode();
            _cache.SetBattery(level, mode);
            return level;
        }

        public bool ReadKeyState(KeyType type)
        {
            List<KeyState> keys = RequireProxy().GetCurrentKeyStates();
            _cache.SetKeyStates(keys);

            if (keys != null)
            {
                foreach (KeyState key in keys)
                {
                    if (key != null && key.Type == type) return key.State;
                }
            }

            throw new KeyStateNotFoundException();
        }

        // The vendor service answers GetCurrentDisplayMode through the callback channel, so a
        // blocking read records the generation, asks the service, then waits for the next
        // Current callback instead of a return value.
        public string ReadDisplayMode()
        {
            IUniwillService proxy = RequireProxy();

            int generation;
            lock (_displayGate) generation = _displayGeneration;

            proxy.GetCurrentDisplayMode();

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(DisplayReadbackTimeoutMs);
            lock (_displayGate)
            {
                while (_displayGeneration == generation)
                {
                    int remainingMs = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                    if (remainingMs <= 0) throw new TimeoutException("display mode readback timeout");
                    Monitor.Wait(_displayGate, remainingMs);
                }
                return _displayType;
            }
        }

        public List<DisplayMode> ReadDisplayModes()
        {
            List<DisplayMode> modes = RequireProxy().GetSavedDisplayModes();
            _cache.SetDisplayModes(modes);
            return modes;
        }

        public void UpdateDisplayMode(DisplayMode mode)
        {
            RequireProxy().UpdateDisplayMode(mode);
        }

        public void RecoverDisplayMode(int index)
        {
            RequireProxy().RecoverDisplayMode(index);
        }

        public void SetDisplayModeManagement(bool enabled)
        {
            RequireProxy().EnableDisplayModeManagement(enabled);
        }

        public bool TryReadDisplayManagement(out bool enabled)
        {
            if (!DisplayColorState.TryReadManagement(out enabled)) return false;
            _cache.SetDisplayModeManagement(enabled);
            return true;
        }

        // No vendor notification carries the walls, so the write path calls this too: otherwise
        // the reply snapshot and every watch frame keep serving the pre-commit pair.
        public void ReadPowerWalls()
        {
            byte[] walls;
            _cache.SetPowerWalls(PowerWallState.TryReadBlob(out walls) ? walls : null);
        }

        public void ReadGpuPowerWalls()
        {
            byte[] walls;
            _cache.SetGpuPowerWalls(GpuPowerWallState.TryReadBlob(out walls) ? walls : null);
        }

        // Writes are addressed by the index the vendor service assigned to each saved mode, so
        // the type name is resolved against the live list before the one-way set call.
        public void SetDisplayModeType(string type)
        {
            DisplayModeType target;
            if (!PerformanceControls.TryParseDisplayMode(type, out target))
                throw new DisplayModeNotFoundException();

            List<DisplayMode> modes = ReadDisplayModes();
            if (modes != null)
            {
                foreach (DisplayMode mode in modes)
                {
                    if (mode != null && mode.Type == target)
                    {
                        RequireProxy().SetDisplayMode(mode.Index);
                        return;
                    }
                }
            }

            throw new DisplayModeNotFoundException();
        }

        public void EnableKeyboardLeds(bool enabled)
        {
            RequireProxy().EnableKeyboardLeds(enabled);
            _cache.MarkKeyboardLightApplied();
        }

        // Single-zone single-color control: keep the current AC/DC brightness (the vendor
        // service applies one of them on its own) and replace only the effect/color fields.
        public void ApplyKeyboardLightingColor(RGB color)
        {
            IUniwillService proxy = RequireProxy();
            KeyboardLedProfile current = proxy.GetCurrentKeyboardLedProfile();
            if (current == null) throw new KeyboardLightingNotFoundException();

            KeyboardLedProfile profile = new KeyboardLedProfile();
            profile.Effect = RGBKeyboardEffect.Monocolor;
            profile.ColorLength = 1;
            profile.Color = new RGB[] { color };
            profile.KeyColor = new RGB[0];
            profile.Speed = 0;
            profile.Brightness_AC = current.Brightness_AC;
            profile.Brightness_DC = current.Brightness_DC;
            profile.Direction = RGBKeyboardDirection.None;
            proxy.ApplyKeyboardLedProfile(profile);
            _cache.MarkKeyboardLightApplied();
        }

        public void SetKeyboardBrightness(int level, bool ac)
        {
            RequireProxy().SetKeyboardBrightness(level, ac);
            _cache.MarkKeyboardLightApplied();
        }

        public KeyboardLedProfile ReadKeyboardProfile()
        {
            KeyboardLedProfile profile = RequireProxy().GetCurrentKeyboardLedProfile();
            _cache.SetKeyboardProfile(profile);
            return profile;
        }

        public Tuple<int, int> ReadKeyboardBrightness()
        {
            Tuple<int, int> brightness = RequireProxy().GetKeyboardBrightness();
            if (brightness != null) _cache.SetKeyboardBrightness(brightness.Item1, brightness.Item2);
            return brightness;
        }

        public bool TryReadKeyboardLedsEnabled(out bool enabled)
        {
            if (!KeyboardLighting.TryReadEnabled(out enabled)) return false;
            _cache.SetKeyboardLedsEnabled(enabled);
            return true;
        }

        public void SetOsdEnabled(bool enabled)
        {
            RequireProxy().EnableOnScreenDisplay(enabled);
        }

        public bool TryReadOsdEnabled(out bool enabled)
        {
            if (!OsdState.TryReadEnabled(out enabled)) return false;
            _cache.SetOsdEnabled(enabled);
            return true;
        }

        public bool TryReadVendorConsole(out bool enabled)
        {
            bool known = ConsoleComponent.TryReadEnabled(out enabled);
            _cache.SetVendorConsole(enabled, known, VendorConsole.Running);
            return known;
        }

        public void SetKeyboardIdleTimer(int seconds, bool ac)
        {
            RequireProxy().SetIdleTimerValue(seconds, ac);
        }

        public Tuple<int, int> ReadKeyboardIdleTimers()
        {
            Tuple<int, int> timers = RequireProxy().GetIdleTimerValue();
            if (timers != null) _cache.SetKeyboardIdleTimers(timers.Item1, timers.Item2);
            return timers;
        }

        private LightbarProfile ReadWritableLightbar(IUniwillService proxy)
        {
            LightbarProfile current = proxy.GetCurrentLightbarProfile();
            if (current == null || current.AcSetting == null || current.DcSetting == null)
                throw new LightbarProfileNotFoundException();
            // An idle cut leaves the vendor profile black; starting a read-modify-write from that
            // black would persist it into the other side (or into the same side's effect write).
            return _cache.DeCutLightbar(current);
        }

        // Every lightbar write replaces the whole profile. Once it reaches the vendor, an idle
        // cut has been absorbed into that write, so the cut and its mask are dropped in the same
        // step and the tray learns (through the sequence) that it no longer owns the light.
        private void LightbarWriteLanded()
        {
            _cache.ClearLightbarIdleCut();
            _cache.MarkLightbarApplied();
        }

        // SetLightbarProfile replaces the whole profile, so a single-item write reads the
        // current one first and keeps the untouched side, including its effect, as it is.
        public void ApplyLightbarColor(bool ac, int r, int g, int b)
        {
            IUniwillService proxy = RequireProxy();
            LightbarProfile current = ReadWritableLightbar(proxy);

            LightbarProfile profile = new LightbarProfile();
            profile.AcSetting = ac
                ? LightbarLighting.WithColor(current.AcSetting, r, g, b)
                : LightbarLighting.Copy(current.AcSetting);
            profile.DcSetting = ac
                ? LightbarLighting.Copy(current.DcSetting)
                : LightbarLighting.WithColor(current.DcSetting, r, g, b);
            profile.BreathingEnable = current.BreathingEnable;
            proxy.SetLightbarProfile(profile);
            LightbarWriteLanded();
        }

        public void ApplyLightbarEffect(bool ac, LightBarEffect effect)
        {
            IUniwillService proxy = RequireProxy();
            LightbarProfile current = ReadWritableLightbar(proxy);

            LightbarProfile profile = new LightbarProfile();
            profile.AcSetting = ac
                ? LightbarLighting.WithEffect(current.AcSetting, effect)
                : LightbarLighting.Copy(current.AcSetting);
            profile.DcSetting = ac
                ? LightbarLighting.Copy(current.DcSetting)
                : LightbarLighting.WithEffect(current.DcSetting, effect);
            profile.BreathingEnable = current.BreathingEnable;
            proxy.SetLightbarProfile(profile);
            LightbarWriteLanded();
        }

        public void ApplyLightbarIdleCut(bool ac)
        {
            IUniwillService proxy = RequireProxy();
            LightbarProfile current = proxy.GetCurrentLightbarProfile();
            if (current == null || current.AcSetting == null || current.DcSetting == null)
                throw new LightbarProfileNotFoundException();

            LightbarProfile profile = new LightbarProfile();
            // Only the active side is extinguished; the other side is copied from itself.
            profile.AcSetting = ac
                ? LightbarLighting.Monocolor(0, 0, 0)
                : LightbarLighting.Copy(current.AcSetting);
            profile.DcSetting = ac
                ? LightbarLighting.Copy(current.DcSetting)
                : LightbarLighting.Monocolor(0, 0, 0);
            profile.BreathingEnable = current.BreathingEnable;
            // Deliberately no LightbarWriteLanded: the cut is ours, it must not bump the sequence
            // (that would make the tray drop the ownership it just took) or clear itself.
            proxy.SetLightbarProfile(profile);
        }

        public void ApplyLightbarIdleRestore()
        {
            IUniwillService proxy = RequireProxy();
            LightbarProfile current = proxy.GetCurrentLightbarProfile();
            if (current == null || current.AcSetting == null || current.DcSetting == null)
                throw new LightbarProfileNotFoundException();
            // The de-cut base is the captured side plus the untouched other side.
            proxy.SetLightbarProfile(_cache.DeCutLightbar(current));
        }

        public void ApplyLightbarEnabled(bool enabled)
        {
            IUniwillService proxy = RequireProxy();
            LightbarProfile current = ReadWritableLightbar(proxy);
            bool anyOn = !LightbarLighting.IsExtinguished(current.AcSetting)
                || !LightbarLighting.IsExtinguished(current.DcSetting);
            // While a cut is held the de-cut base already looks lit; skipping the write would
            // leave the hardware black while the readback says on.
            if (enabled && anyOn && !_cache.HasLightbarIdleCut) return;
            if (!enabled && !anyOn) return;

            LightbarProfile profile = new LightbarProfile();
            if (enabled)
            {
                LightbarProfile memory;
                if (_cache.TryGetLightbarMaster(out memory))
                {
                    profile.AcSetting = LightbarLighting.Copy(memory.AcSetting);
                    profile.DcSetting = LightbarLighting.Copy(memory.DcSetting);
                    profile.BreathingEnable = memory.BreathingEnable;
                }
                else
                {
                    profile.AcSetting = LightbarLighting.DefaultAc();
                    profile.DcSetting = LightbarLighting.DefaultDc();
                    profile.BreathingEnable = LightbarLighting.DefaultBreathing;
                }
            }
            else
            {
                _cache.CaptureLightbarMaster(current);
                profile.AcSetting = LightbarLighting.Monocolor(0, 0, 0);
                profile.DcSetting = LightbarLighting.Monocolor(0, 0, 0);
                profile.BreathingEnable = false;
            }
            proxy.SetLightbarProfile(profile);
            LightbarWriteLanded();
        }

        public void ApplyLightbarReset(bool ac)
        {
            IUniwillService proxy = RequireProxy();
            LightbarProfile current = ReadWritableLightbar(proxy);

            LightbarProfile profile = new LightbarProfile();
            if (ac)
            {
                profile.AcSetting = LightbarLighting.DefaultAc();
                profile.DcSetting = LightbarLighting.Copy(current.DcSetting);
                profile.BreathingEnable = LightbarLighting.DefaultBreathing;
            }
            else
            {
                profile.AcSetting = LightbarLighting.Copy(current.AcSetting);
                profile.DcSetting = LightbarLighting.DefaultDc();
                profile.BreathingEnable = current.BreathingEnable;
            }
            proxy.SetLightbarProfile(profile);
            LightbarWriteLanded();
            if (ac) proxy.SetLightBarIdleTimerValue(LightbarLighting.DefaultIdleAcSeconds, true);
            else proxy.SetLightBarIdleTimerValue(LightbarLighting.DefaultIdleDcSeconds, false);
        }

        public void ApplyLightbarBreathing(bool breathing)
        {
            IUniwillService proxy = RequireProxy();
            LightbarProfile current = ReadWritableLightbar(proxy);

            LightbarProfile profile = new LightbarProfile();
            profile.AcSetting = LightbarLighting.Copy(current.AcSetting);
            profile.DcSetting = LightbarLighting.Copy(current.DcSetting);
            profile.BreathingEnable = breathing;
            proxy.SetLightbarProfile(profile);
            LightbarWriteLanded();
        }

        public void SetLightbarIdleTimer(int seconds, bool ac)
        {
            RequireProxy().SetLightBarIdleTimerValue(seconds, ac);
        }

        public LightbarProfile ReadLightbarProfile()
        {
            LightbarProfile profile = RequireProxy().GetCurrentLightbarProfile();
            _cache.SetLightbarProfile(profile);
            return profile;
        }

        public Tuple<int, int> ReadLightbarIdleTimers()
        {
            Tuple<int, int> timers = RequireProxy().GetLightBarIdleTimerValue();
            if (timers != null) _cache.SetLightbarIdleTimers(timers.Item1, timers.Item2);
            return timers;
        }

        private IUniwillService RequireProxy()
        {
            IUniwillService proxy = _proxy;
            if (proxy == null || !IsOpen) throw new InvalidOperationException("not connected");
            return proxy;
        }

        public void Disconnect()
        {
            try
            {
                if (_proxy != null && IsOpen)
                {
                    try
                    {
                        _proxy.StopMonitoring();
                    }
                    catch (Exception ex)
                    {
                        _log.Error("StopMonitoring", ex);
                    }
                }
            }
            finally
            {
                CloseQuietly();
            }
        }

        private void CloseQuietly()
        {
            _closing = true;

            IClientChannel channel = _channel;
            _channel = null;
            _proxy = null;

            if (channel != null)
            {
                try
                {
                    channel.Faulted -= OnChannelFaulted;
                    channel.Closed -= OnChannelClosed;
                }
                catch
                {
                }

                try
                {
                    if (channel.State == CommunicationState.Opened || channel.State == CommunicationState.Opening)
                        channel.Close(TimeSpan.FromSeconds(2));
                    else if (channel.State != CommunicationState.Closed)
                        channel.Abort();
                }
                catch
                {
                    try { channel.Abort(); } catch { }
                }
            }

            if (_factory != null)
            {
                try { _factory.Abort(); } catch { }
                _factory = null;
            }
        }

        private void OnChannelFaulted(object sender, EventArgs e)
        {
            _faulted = true;
            if (!_closing) _cache.SetError("channel faulted");
        }

        private void OnChannelClosed(object sender, EventArgs e)
        {
            if (!_closing) _cache.SetError("channel closed");
        }

        public void Dispose()
        {
            CloseQuietly();
        }

        // ---- IUniwillServiceCallback: must never throw ----

        public void IdleTimerNotification(int AcSeconds, int DcSeconds) { Safe(delegate { _cache.SetKeyboardIdleTimers(AcSeconds, DcSeconds); }); }
        public void LightBarIdleTimerNotification(int AcSeconds, int DcSeconds) { Safe(delegate { _cache.SetLightbarIdleTimers(AcSeconds, DcSeconds); }); }
        public void EnableKeyboardLedsNotification(bool Enable) { Safe(delegate { _cache.SetKeyboardLedsEnabled(Enable); }); }
        public void ProjectAuroraStateNotification(bool Enable) { Safe(delegate { _cache.SetAurora(Enable); }); }
        public void CurrentKeyboardLedProfileNotification(KeyboardLedProfile CurrentProfile) { Safe(delegate { _cache.SetKeyboardProfile(CurrentProfile); }); }
        public void KeyboardBrightnessNotification(int Ac, int Dc) { Safe(delegate { _cache.SetKeyboardBrightness(Ac, Dc); }); }
        // UWManager.CurrentLightbarProfileNotification has no call site in the vendor assembly,
        // so the profile can only be read back actively.
        public void CurrentLightbarProfileNotification(LightbarProfile CurrentProfile) { }
        public void KeyStateNotification(KeyState State) { Safe(delegate { _cache.SetKeyState(State.Type, State.State); }); }
        public void CurrentProfile(ProfileIndex Index) { Safe(delegate { _cache.SetProfile(Index); }); }
        public void ProfileSetting(PerformanceProfile Profile) { Safe(delegate { _cache.SetProfile(Profile); }); }
        public void BenchmarkMode(bool On) { Safe(delegate { _cache.SetBenchmark(On); }); }
        public void WhisperModeTypeNotification(WhisperModeType Type) { Safe(delegate { _cache.SetWhisperType(Type); }); }
        public void WhisperModeFpsNotification(int Fps) { Safe(delegate { _cache.SetWhisperFps(Fps); }); }
        // Disabled is the inverse of passiveCooling; invert it before any future cache write.
        public void PassiveCoolingMode(bool Disabled) { }
        // The vendor never raises UpdateFanCurveNotification, so curve reads stay active.
        public void UpdateFanCurveSetting(FanCurveSetting Setting) { }
        public void BatteryStateNotification(BatteryState CurrentState) { }
        public void OsdNotification(OsdType Type, int Status) { Safe(delegate { _cache.SetOsdEvent(Type, Status); }); }
        public void DisplayModeCallback(DisplayMode Mode, bool Current)
        {
            // Only the current-mode callback is a readback; edits of saved modes use Current=false.
            if (!Current || Mode == null) return;
            Safe(delegate
            {
                lock (_displayGate)
                {
                    _displayType = Mode.Type.ToString();
                    _displayIndex = Mode.Index;
                    _displayGeneration++;
                    Monitor.PulseAll(_displayGate);
                }
                _cache.SetDisplayMode(Mode.Type);
            });
        }
        public void SysMonitorNotification(SystemMonitorData Data) { Safe(delegate { _cache.ApplySysMon(Data); }); }

        private static void Safe(Action action)
        {
            try
            {
                action();
            }
            catch
            {
            }
        }
    }
}
