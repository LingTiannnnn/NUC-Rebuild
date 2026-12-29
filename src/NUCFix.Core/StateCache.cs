using System;
using System.Collections.Generic;
using System.Globalization;
using IntelSDK;

namespace NUCFix.Core
{
    internal sealed class MetricEntry
    {
        public Dictionary<string, string> Fields;
        public DateTime UpdatedUtc;
    }

    internal sealed class StateCache
    {
        private readonly object _gate = new object();

        private bool _connected;
        private bool _everConnected;
        private int _servicePid;
        private int _reconnectCount;
        private string _lastError = "";
        private string _featureTypes = "";
        private int _featureCount = -1;
        private string _profile = "Unknown";
        private bool _benchmark;
        private string _osdOrigin = "vendor";
        private string _benchmarkPrevProfile = "Unknown";
        private string _whisperPreProfile = "Unknown";
        private bool _suppressBenchmarkOffToast;
        private bool _benchmarkModeKnown;
        private bool _passiveCooling;
        private bool _passiveCoolingKnown;
        private bool _keyWinLock;
        private bool _keyWinLockKnown;
        private bool _keyFnLock;
        private bool _keyFnLockKnown;
        private bool _keyTouchpadLock;
        private bool _keyTouchpadLockKnown;
        private bool _keyOsd;
        private bool _keyOsdKnown;
        private long _osdSeq;
        private string _osdType = "";
        private int _osdStatus;
        private string _osdAtUtc = "";
        private string _displayMode = "Unknown";
        private bool _displayModeKnown;
        private bool _vendorConsoleEnabled;
        private bool _vendorConsoleKnown;
        private bool _vendorConsoleRunning;
        private bool _displayModeManagement;
        private bool _displayModeManagementKnown;
        private bool _keyboardLedsEnabled;
        private bool _keyboardLedsEnabledKnown;
        private string _keyboardColor = "";
        private bool _keyboardColorKnown;
        private int _keyboardBrightnessAc = -1;
        private int _keyboardBrightnessDc = -1;
        private bool _keyboardBrightnessKnown;
        private int _keyboardIdleTimerAc = -1;
        private int _keyboardIdleTimerDc = -1;
        private bool _keyboardIdleTimerKnown;
        private string _keyboardEffect = "Unknown";
        private bool _keyboardEffectKnown;
        private int _keyboardLightSeq;
        private string _lightbarColorAc = "";
        private string _lightbarColorDc = "";
        private string _lightbarEffectAc = "Unknown";
        private string _lightbarEffectDc = "Unknown";
        private bool _lightbarBreathing;
        private bool _lightbarProfileKnown;
        private int _lightbarIdleTimerAc = -1;
        private int _lightbarIdleTimerDc = -1;
        private bool _lightbarIdleTimerKnown;
        private string _lightbarLastColorAc = "";
        private string _lightbarLastColorDc = "";
        private string _lightbarLastEffectAc = "";
        private string _lightbarLastEffectDc = "";
        private bool _lightbarMasterKnown;
        private string _lightbarMasterColorAc = "";
        private string _lightbarMasterColorDc = "";
        private string _lightbarMasterEffectAc = "";
        private string _lightbarMasterEffectDc = "";
        private bool _lightbarMasterBreathing;

        // Lightbar idle cut. The vendor profile is really extinguished while a cut is held, so
        // the pre-cut side is remembered here: the projections report it to the UI, every
        // read-modify-write starts from it, and it survives a restart through the memory section.
        private int _lightbarLightSeq;
        private bool _lightbarIdleCutApplied;
        private bool _lightbarIdleCutAc;
        private string _lightbarIdleCutColor = "";
        private string _lightbarIdleCutEffect = "";
        private int _batteryCharge = -1;
        private string _batteryMode = "Unknown";
        private string _whisperMode = "Unknown";
        private int _whisperFps = -1;
        private readonly List<Dictionary<string, object>> _profiles = new List<Dictionary<string, object>>();
        private readonly List<Dictionary<string, object>> _displayModes = new List<Dictionary<string, object>>();
        private readonly List<Dictionary<string, object>> _fanCurveDefaults = new List<Dictionary<string, object>>();
        private bool _fanCurveDefaultsKnown;
        private readonly List<Dictionary<string, object>> _fanCurves = new List<Dictionary<string, object>>();
        private bool _fanCurveKnown;
        private readonly List<Dictionary<string, object>> _fanCurveBaseline = new List<Dictionary<string, object>>();
        private readonly List<FanCurveTable> _fanCurveBaselineTables = new List<FanCurveTable>();
        private bool _fanCurveBaselineKnown;
        private byte[] _fanCurveBlob;
        private readonly List<Dictionary<string, object>> _powerWalls = new List<Dictionary<string, object>>();
        private bool _powerWallsKnown;
        private readonly List<Dictionary<string, object>> _gpuPowerWalls = new List<Dictionary<string, object>>();
        private bool _gpuPowerWallsKnown;
        private bool _auroraEnabled;
        private bool _auroraEnabledKnown;
        private long _notifications;
        private DateTime _connectedSinceUtc;
        private DateTime _lastReadUtc;
        private readonly Dictionary<string, MetricEntry> _metrics = new Dictionary<string, MetricEntry>();
        private readonly Dictionary<string, string> _desired = new Dictionary<string, string>();
        private Dictionary<string, object> _restore = EmptyRestore();
        private string _lastWriteItem = "";
        private string _lastWriteRequested = "";
        private string _lastWriteObserved = "";
        private bool _lastWriteConfirmed;
        private string _lastWriteError = "";
        private DateTime _lastWriteUtc;

        private void MarkRead()
        {
            _lastReadUtc = DateTime.UtcNow;
        }

        // SysMon pushes are the only proof the vendor's monitoring timer is alive; lastReadUtc
        // also advances from the five-second component read, so it cannot stand in for this.
        public long Notifications
        {
            get { lock (_gate) return _notifications; }
        }

        public void SetConnected(bool connected, int pid)
        {
            lock (_gate)
            {
                if (connected)
                {
                    _everConnected = true;
                    if (!_connected && _connectedSinceUtc != default(DateTime)) _reconnectCount++;
                    _connectedSinceUtc = DateTime.UtcNow;
                    _lastError = "";
                }
                _connected = connected;
                _servicePid = pid;
            }
        }

        public void SetError(string message)
        {
            lock (_gate) _lastError = message ?? "";
        }

        public void SetFeatures(List<Feature> features)
        {
            lock (_gate)
            {
                _featureCount = features.Count;
                List<string> names = new List<string>();
                foreach (Feature f in features) names.Add(f.Type.ToString());
                _featureTypes = string.Join(",", names.ToArray());
                MarkRead();
            }
        }

        public void SetState(PerformanceState state)
        {
            lock (_gate)
            {
                _profile = state.SelectedProfileIndex.ToString();
                _benchmark = state.BenchmarkMode;
                _benchmarkModeKnown = true;
                _passiveCooling = state.PassiveCooling;
                _passiveCoolingKnown = true;
                MarkRead();
            }
        }

        public void SetProfile(ProfileIndex index)
        {
            lock (_gate)
            {
                _profile = index.ToString();
                MarkRead();
            }
        }

        public void SetProfiles(List<PerformanceProfile> profiles)
        {
            lock (_gate)
            {
                _profiles.Clear();
                if (profiles != null)
                {
                    foreach (PerformanceProfile profile in profiles)
                    {
                        if (profile != null) _profiles.Add(ProfileMap(profile));
                    }
                }
                MarkRead();
            }
        }

        public void SetProfile(PerformanceProfile profile)
        {
            if (profile == null) return;
            lock (_gate)
            {
                string key = profile.Index.ToString();
                for (int i = 0; i < _profiles.Count; i++)
                {
                    if (Convert.ToString(_profiles[i]["index"], CultureInfo.InvariantCulture) == key)
                    {
                        _profiles[i] = ProfileMap(profile);
                        MarkRead();
                        return;
                    }
                }
                _profiles.Add(ProfileMap(profile));
                MarkRead();
            }
        }

        private static Dictionary<string, object> ProfileMap(PerformanceProfile profile)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["index"] = profile.Index.ToString();
            map["ac"] = ModeMap(profile.Ac);
            map["dc"] = ModeMap(profile.Dc);
            return map;
        }

        private static Dictionary<string, object> ModeMap(PerformanceMode mode)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["cpuMode"] = mode == null ? 0 : mode.CpuMode;
            map["dGpuMode"] = mode == null ? 0 : mode.DGpuMode;
            map["fanMode"] = mode == null ? 0 : mode.FanMode;
            return map;
        }

        private static List<Dictionary<string, object>> CopyProfiles(List<Dictionary<string, object>> profiles)
        {
            List<Dictionary<string, object>> copy = new List<Dictionary<string, object>>();
            foreach (Dictionary<string, object> profile in profiles)
            {
                Dictionary<string, object> clone = new Dictionary<string, object>();
                clone["index"] = profile["index"];
                clone["ac"] = new Dictionary<string, object>((Dictionary<string, object>)profile["ac"]);
                clone["dc"] = new Dictionary<string, object>((Dictionary<string, object>)profile["dc"]);
                copy.Add(clone);
            }
            return copy;
        }

        public void SetBenchmark(bool on)
        {
            bool changed;
            bool suppressed = false;
            string previous = "Unknown";
            lock (_gate)
            {
                changed = !_benchmarkModeKnown || _benchmark != on;
                if (changed && on) _benchmarkPrevProfile = _profile;
                if (changed && !on)
                {
                    previous = _benchmarkPrevProfile;
                    suppressed = _suppressBenchmarkOffToast;
                    _suppressBenchmarkOffToast = false;
                }
                _benchmark = on;
                _benchmarkModeKnown = true;
                MarkRead();
            }
            if (!changed) return;
            if (on)
            {
                SetOsd("BenchmarkMode", 1, "core");
                return;
            }
            if (suppressed) return;
            int index = ProfileIndexOf(previous);
            if (index > 0) SetOsd("PerformanceMode", index, "core");
            else SetOsd("BenchmarkMode", 0, "core");
        }

        private static int ProfileIndexOf(string profile)
        {
            if (profile == "Performance") return 1;
            if (profile == "Balanced") return 2;
            if (profile == "BatterySaver") return 3;
            return 0;
        }

        // A confirmed benchmark write must always toast, even when the cache already held the same
            // value (a stale cache or an early callback would otherwise swallow it). The caller
            // compares the sequence around the write, so this cannot duplicate a callback toast.
            public void ForceBenchmarkToast(bool on)
            {
                if (on)
                {
                    SetOsd("BenchmarkMode", 1, "core");
                    return;
                }
                int index = ProfileIndexOf(_benchmarkPrevProfile);
                if (index > 0) SetOsd("PerformanceMode", index, "core");
                else SetOsd("BenchmarkMode", 0, "core");
            }

        // A hotkey-driven profile change reaches Core only as a write result, so the toast is
        // synthesized here from the observed profile name.
        public void NoteProfile(string profile)
        {
            int index = ProfileIndexOf(profile);
            if (index > 0) SetOsd("PerformanceMode", index, "core");
        }

        public void SetBattery(int charge, BatteryMode mode)
        {
            lock (_gate)
            {
                if (charge >= 0) _batteryCharge = charge;
                _batteryMode = mode.ToString();
                MarkRead();
            }
        }

        public void SetBatteryMode(BatteryMode mode)
        {
            lock (_gate)
            {
                _batteryMode = mode.ToString();
                MarkRead();
            }
        }

        public void SetWhisper(WhisperModeType type, int fps)
        {
            lock (_gate)
            {
                NoteWhisperTransition(type);
                _whisperMode = type.ToString();
                _whisperFps = fps;
                MarkRead();
            }
        }

        public void SetWhisperType(WhisperModeType type)
        {
            lock (_gate)
            {
                NoteWhisperTransition(type);
                _whisperMode = type.ToString();
                MarkRead();
            }
        }

        // Whisper overrides the profile, and the vendor key releases the override back to the
        // retained index rather than advancing. Remember the index the override took effect on.
        private void NoteWhisperTransition(WhisperModeType type)
        {
            // A fresh Core reads "Unknown" first; if Whisper is already on at that point the
            // profile read alongside it is still the retained index, so capture it too.
            bool wasOff = _whisperMode == "Off" || _whisperMode == "Unknown";
            bool isOff = type == WhisperModeType.Off;
            if (wasOff && !isOff) _whisperPreProfile = _profile;
            else if (!wasOff && isOff) _whisperPreProfile = "Unknown";
        }

        public void SetWhisperFps(int fps)
        {
            lock (_gate)
            {
                _whisperFps = fps;
                MarkRead();
            }
        }

        public void SetAurora(bool enabled)
        {
            lock (_gate)
            {
                _auroraEnabled = enabled;
                _auroraEnabledKnown = true;
                MarkRead();
            }
        }

        // A bulk key read confirms the tracked locks at once; other key types are not tracked here.
        public void SetKeyStates(List<KeyState> keys)
        {
            lock (_gate)
            {
                if (keys != null)
                {
                    foreach (KeyState key in keys)
                    {
                        if (key == null) continue;
                        if (key.Type == KeyType.WinKey)
                        {
                            // Vendor WinKey state is an enable flag; the cache keeps lock semantics.
                            _keyWinLock = !key.State;
                            _keyWinLockKnown = true;
                        }
                        else if (key.Type == KeyType.FnKey)
                        {
                            _keyFnLock = key.State;
                            _keyFnLockKnown = true;
                        }
                        else if (key.Type == KeyType.DisableTouchPadToggle)
                        {
                            _keyTouchpadLock = key.State;
                            _keyTouchpadLockKnown = true;
                        }
                    }
                }
                MarkRead();
            }
        }

        public void SetKeyState(KeyType type, bool state)
        {
            lock (_gate)
            {
                if (type == KeyType.WinKey)
                {
                    _keyWinLock = !state;
                    _keyWinLockKnown = true;
                }
                else if (type == KeyType.FnKey)
                {
                    _keyFnLock = state;
                    _keyFnLockKnown = true;
                }
                else if (type == KeyType.DisableTouchPadToggle)
                {
                    _keyTouchpadLock = state;
                    _keyTouchpadLockKnown = true;
                }
                else
                {
                    return;
                }
                MarkRead();
            }
        }

        public event Action OsdChanged;

        // Fired when the keyboard switch or idle timers change (user set read-back, vendor
        // callback, or refresh) and after every keyboard light write reaches the vendor. The
        // status pipe's watch pushes a cheap config frame on this.
        public event Action KeyboardChanged;

        private void NotifyKeyboardChanged()
        {
            Action handler = KeyboardChanged;
            if (handler != null) handler();
        }

        public void SetOsdEnabled(bool enabled)
        {
            lock (_gate)
            {
                _keyOsd = enabled;
                _keyOsdKnown = true;
                MarkRead();
            }
        }

        // OSD codes are transient: without a sequence number a renderer polling snapshots would
        // miss events that arrive and expire between two frames.
        public void SetOsdEvent(OsdType type, int status)
        {
            // CapsLock and NumPad are rendered by the OSD process from the local system key state:
            // the vendor status is unreliable and its callback lands ~200ms late. Dropping them
            // here keeps the sequence axis for codes Core actually forwards.
            if (type == OsdType.CapsLock || type == OsdType.NumPad) return;
            SetOsd(type.ToString(), status, "vendor");
        }

        // Benchmark and hotkey-driven profile changes have no vendor OsdNotification: benchmark
        // uses a separate EC code. Core synthesizes those frames on the same sequence axis so the
        // renderer keeps one ordering, and tags the origin so a vendor code can suppress a duplicate.
        public void SetOsd(string type, int status, string origin)
        {
            lock (_gate)
            {
                _osdSeq++;
                _osdType = type;
                _osdStatus = status;
                _osdOrigin = origin;
                _osdAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                MarkRead();
            }
            Action handler = OsdChanged;
            if (handler != null) handler();
        }

        // The vendor performance key already toasts the mode it landed on, so the benchmark-off
        // frame that Core's auto-exit produces would be a second toast for the same press.
        public void SuppressNextBenchmarkOffToast()
        {
            lock (_gate)
            {
                _suppressBenchmarkOffToast = true;
            }
        }

        public void OsdCursor(out string type, out long seq)
        {
            string origin;
            OsdCursor(out type, out seq, out origin);
        }

        public void OsdCursor(out string type, out long seq, out string origin)
        {
            lock (_gate)
            {
                type = _osdType;
                seq = _osdSeq;
                origin = _osdOrigin;
            }
        }

        public bool BenchmarkEnabled
        {
            get
            {
                lock (_gate)
                {
                    return _benchmarkModeKnown && _benchmark;
                }
            }
        }

        public Dictionary<string, object> OsdFrame()
        {
            lock (_gate)
            {
                Dictionary<string, object> frame = new Dictionary<string, object>();
                frame["event"] = "osd";
                frame["seq"] = _osdSeq;
                frame["type"] = _osdType;
                frame["status"] = _osdStatus;
                frame["atUtc"] = _osdAtUtc;
                frame["enabled"] = _keyOsdKnown && _keyOsd;
                // A fresh Core has not read the flag yet: without this the renderer would read
                // "unknown" as "off" and exit before the first refresh lands.
                frame["known"] = _keyOsdKnown;
                frame["origin"] = _osdOrigin;
                return frame;
            }
        }

        public void SetVendorConsole(bool enabled, bool known, bool running)
        {
            bool changed;
            lock (_gate)
            {
                changed = _vendorConsoleKnown != known || _vendorConsoleEnabled != enabled;
                _vendorConsoleEnabled = enabled;
                _vendorConsoleKnown = known;
                _vendorConsoleRunning = running;
                // Not a backend read: the rename-pair check runs even while disconnected, so it
                // must not advance lastReadUtc and mask a stale backend in the UI.
            }
            // The running flag changes outside our writes; only the controlled pair moves the
            // idle-takeover decision and warrants a frame.
            if (changed) NotifyKeyboardChanged();
        }

        public bool TryGetVendorConsole(out bool enabled, out bool known)
        {
            lock (_gate)
            {
                enabled = _vendorConsoleEnabled;
                known = _vendorConsoleKnown;
                return known;
            }
        }

        public bool TryGetKeyboardIdleTimers(out int ac, out int dc)
        {
            lock (_gate)
            {
                ac = _keyboardIdleTimerAc;
                dc = _keyboardIdleTimerDc;
                return _keyboardIdleTimerKnown;
            }
        }

        public bool TryGetLightbarIdleTimers(out int ac, out int dc)
        {
            lock (_gate)
            {
                ac = _lightbarIdleTimerAc;
                dc = _lightbarIdleTimerDc;
                return _lightbarIdleTimerKnown;
            }
        }

        public void SetDisplayModeManagement(bool enabled)
        {
            lock (_gate)
            {
                _displayModeManagement = enabled;
                _displayModeManagementKnown = true;
                MarkRead();
            }
        }

        public void SetDisplayMode(DisplayModeType type)
        {
            lock (_gate)
            {
                _displayMode = type.ToString();
                _displayModeKnown = true;
                MarkRead();
            }
        }

        // The saved-mode table is replaced wholesale: it is a catalog, not incremental state.
        public void SetDisplayModes(List<DisplayMode> modes)
        {
            lock (_gate)
            {
                _displayModes.Clear();
                if (modes != null)
                {
                    foreach (DisplayMode mode in modes)
                    {
                        if (mode != null) _displayModes.Add(DisplayModeMap(mode));
                    }
                }
                MarkRead();
            }
        }

        private static Dictionary<string, object> DisplayModeMap(DisplayMode mode)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["index"] = mode.Index;
            map["type"] = mode.Type.ToString();
            map["brightnessAc"] = mode.BrightnessAC;
            map["brightnessDc"] = mode.BrightnessDC;
            map["contrast"] = mode.Contrast;
            map["colorTemp"] = mode.ColorTemp;
            map["red"] = mode.Red;
            map["green"] = mode.Green;
            map["blue"] = mode.Blue;
            return map;
        }

        private static List<Dictionary<string, object>> CopyDisplayModes(List<Dictionary<string, object>> modes)
        {
            List<Dictionary<string, object>> copy = new List<Dictionary<string, object>>();
            foreach (Dictionary<string, object> mode in modes)
                copy.Add(new Dictionary<string, object>(mode));
            return copy;
        }

        // Duty is a raw EC value (observed 0-200), not a percentage; 255 marks "no threshold".
        public void SetFanCurveDefaults(List<FanCurveSetting> curves)
        {
            lock (_gate)
            {
                _fanCurveDefaults.Clear();
                if (curves != null)
                {
                    foreach (FanCurveSetting curve in curves)
                    {
                        if (curve != null) _fanCurveDefaults.Add(FanCurveMap(curve));
                    }
                }
                _fanCurveDefaultsKnown = _fanCurveDefaults.Count > 0;
                MarkRead();
            }
        }

        // The factory baseline is the reference for the safety floors; the effective tables are
        // the masked custom rows when present and the baseline rows otherwise. Neither is device
        // data, so lastReadUtc is deliberately untouched.
        public void SetFanCurveBaseline(byte[] baseline)
        {
            lock (_gate)
            {
                _fanCurveBaseline.Clear();
                _fanCurveBaselineTables.Clear();
                List<FanCurveTable> tables;
                _fanCurveBaselineKnown = FanCurveState.TryParseBaseline(baseline, out tables);
                if (_fanCurveBaselineKnown)
                {
                    foreach (FanCurveTable table in tables)
                    {
                        _fanCurveBaselineTables.Add(table);
                        _fanCurveBaseline.Add(FanCurveRowMap(table, false));
                    }
                }
                RebuildFanCurvesLocked();
            }
        }

        public void SetFanCurves(byte[] blob)
        {
            lock (_gate)
            {
                _fanCurveBlob = blob;
                RebuildFanCurvesLocked();
            }
        }

        private void RebuildFanCurvesLocked()
        {
            _fanCurves.Clear();
            _fanCurveKnown = _fanCurveBaselineKnown;
            if (!_fanCurveBaselineKnown) return;

            for (int mode = 1; mode <= FanCurveState.ModeNames.Length; mode++)
            {
                for (int t = 0; t < 2; t++)
                {
                    bool cpu = t == 0;
                    FanCurveTable table = null;
                    bool custom = _fanCurveBlob != null
                        && FanCurveState.TryReadTable(_fanCurveBlob, mode, cpu, out table);
                    if (!custom)
                    {
                        table = FindBaselineTableLocked(mode, cpu);
                        if (table == null) { _fanCurveKnown = false; return; }
                    }
                    _fanCurves.Add(FanCurveRowMap(table, custom));
                }
            }
        }

        private FanCurveTable FindBaselineTableLocked(int mode, bool cpu)
        {
            foreach (FanCurveTable table in _fanCurveBaselineTables)
            {
                if (table.Mode == mode && table.Cpu == cpu) return table;
            }
            return null;
        }

        public FanCurveTable GetFanCurveBaseline(int mode, bool cpu)
        {
            lock (_gate)
            {
                FanCurveTable table = FindBaselineTableLocked(mode, cpu);
                return table == null ? null : table.Copy();
            }
        }

        private static Dictionary<string, object> FanCurveRowMap(FanCurveTable table, bool custom)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["mode"] = table.Mode;
            map["type"] = FanCurveState.TypeName(table.Cpu);
            map["custom"] = custom;
            map["up"] = table.Up;
            map["down"] = table.Down;
            map["duty"] = table.Duty;
            return map;
        }

        private static List<Dictionary<string, object>> CopyFanCurves(List<Dictionary<string, object>> source)
        {
            List<Dictionary<string, object>> copy = new List<Dictionary<string, object>>();
            foreach (Dictionary<string, object> entry in source)
                copy.Add(new Dictionary<string, object>(entry));
            return copy;
        }

        // The wall blob is registry state, not device data, so it deliberately does not touch
        // lastReadUtc. A missing or short blob stays unknown rather than falling back to factory.
        public void SetPowerWalls(byte[] blob)
        {
            lock (_gate)
            {
                _powerWalls.Clear();
                // No blob means no override, and the patched service then falls through to the
                // vendor's own factory pair. That pair is the effective wall, not an unknown.
                _powerWallsKnown = true;
                for (int i = 0; i < PowerWallState.ModeNames.Length; i++)
                {
                    int pl1 = blob == null ? PowerWallState.DefaultPl1[i] : blob[i * 2];
                    int pl2 = blob == null ? PowerWallState.DefaultPl2[i] : blob[i * 2 + 1];
                    _powerWalls.Add(PowerWallMap(PowerWallState.ModeNames[i], pl1, pl2));
                }
            }
        }

        private static Dictionary<string, object> PowerWallMap(string mode, int pl1, int pl2)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["mode"] = mode;
            map["pl1"] = pl1;
            map["pl2"] = pl2;
            return map;
        }

        private static List<Dictionary<string, object>> CopyPowerWalls(List<Dictionary<string, object>> source)
        {
            List<Dictionary<string, object>> copy = new List<Dictionary<string, object>>();
            foreach (Dictionary<string, object> entry in source)
                copy.Add(new Dictionary<string, object>(entry));
            return copy;
        }

        private static List<Dictionary<string, object>> PowerWallDefaults()
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            for (int i = 0; i < PowerWallState.ModeNames.Length; i++)
                list.Add(PowerWallMap(PowerWallState.ModeNames[i], PowerWallState.DefaultPl1[i], PowerWallState.DefaultPl2[i]));
            return list;
        }

        public void SetGpuPowerWalls(byte[] blob)
        {
            lock (_gate)
            {
                _gpuPowerWalls.Clear();
                _gpuPowerWallsKnown = true;
                for (int i = 0; i < PowerWallState.ModeNames.Length; i++)
                {
                    int tgp = blob == null ? GpuPowerWallState.DefaultTgp[i] : blob[i * 2];
                    int db = blob == null ? GpuPowerWallState.DefaultDb[i] : blob[i * 2 + 1];
                    _gpuPowerWalls.Add(GpuPowerWallMap(PowerWallState.ModeNames[i], tgp, db));
                }
            }
        }

        private static Dictionary<string, object> GpuPowerWallMap(string mode, int tgp, int db)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["mode"] = mode;
            map["tgp"] = tgp;
            map["db"] = db;
            return map;
        }

        private static List<Dictionary<string, object>> GpuPowerWallDefaults()
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            for (int i = 0; i < PowerWallState.ModeNames.Length; i++)
                list.Add(GpuPowerWallMap(PowerWallState.ModeNames[i], GpuPowerWallState.DefaultTgp[i], GpuPowerWallState.DefaultDb[i]));
            return list;
        }

        private static Dictionary<string, object> FanCurveMap(FanCurveSetting curve)
        {
            int count = curve.FanCurve == null ? 0 : curve.FanCurve.Count;
            int[] up = new int[count];
            int[] down = new int[count];
            int[] duty = new int[count];
            for (int i = 0; i < count; i++)
            {
                FanTable row = curve.FanCurve[i];
                up[i] = row == null ? 0 : row.UpT;
                down[i] = row == null ? 0 : row.DownT;
                duty[i] = row == null ? 0 : row.Duty;
            }
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["mode"] = curve.FanMode;
            map["type"] = curve.TableType.ToString();
            map["ac"] = curve.AC;
            map["up"] = up;
            map["down"] = down;
            map["duty"] = duty;
            return map;
        }

        private static List<Dictionary<string, object>> CopyFanCurveDefaults(List<Dictionary<string, object>> curves)
        {
            List<Dictionary<string, object>> copy = new List<Dictionary<string, object>>();
            foreach (Dictionary<string, object> curve in curves)
                copy.Add(new Dictionary<string, object>(curve));
            return copy;
        }

        public void SetKeyboardLedsEnabled(bool enabled)
        {
            lock (_gate)
            {
                _keyboardLedsEnabled = enabled;
                _keyboardLedsEnabledKnown = true;
                MarkRead();
            }
            NotifyKeyboardChanged();
        }

        // A successful profile read is the authoritative source for effect, color and both
        // brightness sides; a profile without colors leaves the color unknown.
        public void SetKeyboardProfile(KeyboardLedProfile profile)
        {
            if (profile == null) return;
            lock (_gate)
            {
                _keyboardEffect = profile.Effect.ToString();
                _keyboardEffectKnown = true;
                if (profile.Color != null && profile.Color.Length > 0)
                {
                    _keyboardColor = KeyboardLighting.FormatColor(profile.Color[0]);
                    _keyboardColorKnown = true;
                }
                else
                {
                    _keyboardColor = "";
                    _keyboardColorKnown = false;
                }
                _keyboardBrightnessAc = profile.Brightness_AC;
                _keyboardBrightnessDc = profile.Brightness_DC;
                _keyboardBrightnessKnown = true;
                MarkRead();
            }
            NotifyKeyboardChanged();
        }

        public void SetKeyboardBrightness(int ac, int dc)
        {
            lock (_gate)
            {
                _keyboardBrightnessAc = ac;
                _keyboardBrightnessDc = dc;
                _keyboardBrightnessKnown = true;
                MarkRead();
            }
            NotifyKeyboardChanged();
        }

        public bool TryGetKeyboardBrightness(out int ac, out int dc)
        {
            lock (_gate)
            {
                ac = _keyboardBrightnessAc;
                dc = _keyboardBrightnessDc;
                return _keyboardBrightnessKnown;
            }
        }

        // Bumped by the write path after a switch/color/effect/brightness write actually reaches
        // the vendor. The vendor re-applies the profile on those writes, which re-lights a
        // keyboard the tray had idle-dimmed; the watch frame carries this counter so the tray
        // can drop a cut it no longer owns. Idle-timer writes and read-backs never bump it.
        public void MarkKeyboardLightApplied()
        {
            lock (_gate)
            {
                _keyboardLightSeq++;
            }
            NotifyKeyboardChanged();
        }

        // Bumped after any lightbar write that actually reaches the vendor; the vendor re-applies
        // the profile on those writes, so the tray drops a cut it no longer owns. The idle cut and
        // restore themselves and the idle-timer writes never bump it.
        public void MarkLightbarApplied()
        {
            lock (_gate)
            {
                _lightbarLightSeq++;
            }
            NotifyKeyboardChanged();
        }

        public void SetLightbarIdleCut(bool ac, LightbarSetting captured)
        {
            lock (_gate)
            {
                _lightbarIdleCutApplied = true;
                _lightbarIdleCutAc = ac;
                _lightbarIdleCutColor = LightbarLighting.FormatLevels(captured);
                _lightbarIdleCutEffect = LightbarLighting.FormatEffect(captured.Effect);
            }
        }

        public void ClearLightbarIdleCut()
        {
            lock (_gate)
            {
                _lightbarIdleCutApplied = false;
                _lightbarIdleCutColor = "";
                _lightbarIdleCutEffect = "";
            }
        }

        public bool HasLightbarIdleCut
        {
            get { lock (_gate) { return _lightbarIdleCutApplied; } }
        }

        public bool TryGetLightbarIdleCut(out bool ac, out LightbarSetting captured)
        {
            lock (_gate)
            {
                ac = _lightbarIdleCutAc;
                captured = null;
                if (!_lightbarIdleCutApplied) return false;
                int r, g, b;
                LightBarEffect effect;
                if (!LightbarLighting.TryParseLevels(_lightbarIdleCutColor, out r, out g, out b)) return false;
                if (!LightbarLighting.TryParseEffect(_lightbarIdleCutEffect, out effect)) return false;
                captured = LightbarLighting.Create(effect, r, g, b);
                return true;
            }
        }

        // A read-modify-write must never carry the cut's black back into the profile: the other
        // side's write would otherwise persist the black and the bar would never come back.
        public LightbarProfile DeCutLightbar(LightbarProfile current)
        {
            if (current == null || current.AcSetting == null || current.DcSetting == null) return current;
            lock (_gate)
            {
                if (!_lightbarIdleCutApplied) return current;
                int r, g, b;
                LightBarEffect effect;
                if (!LightbarLighting.TryParseLevels(_lightbarIdleCutColor, out r, out g, out b)) return current;
                if (!LightbarLighting.TryParseEffect(_lightbarIdleCutEffect, out effect)) return current;
                LightbarSetting restored = LightbarLighting.Create(effect, r, g, b);
                LightbarProfile profile = new LightbarProfile();
                profile.AcSetting = _lightbarIdleCutAc ? restored : LightbarLighting.Copy(current.AcSetting);
                profile.DcSetting = _lightbarIdleCutAc ? LightbarLighting.Copy(current.DcSetting) : restored;
                profile.BreathingEnable = current.BreathingEnable;
                return profile;
            }
        }

        // The projection the UI and the tray may see: a cut side reports what the user set, not
        // the temporary black. Both the snapshot and the watch frame go through this.
        public bool TryGetMaskedLightbar(bool ac, out string color, out string effect)
        {
            lock (_gate)
            {
                color = ac ? _lightbarColorAc : _lightbarColorDc;
                effect = ac ? _lightbarEffectAc : _lightbarEffectDc;
                if (!_lightbarProfileKnown) return false;
                if (_lightbarIdleCutApplied && _lightbarIdleCutAc == ac)
                {
                    color = _lightbarIdleCutColor;
                    effect = _lightbarIdleCutEffect;
                }
                return true;
            }
        }

        public bool LightbarSwitchOn
        {
            get
            {
                string acColor, acEffect, dcColor, dcEffect;
                if (!TryGetMaskedLightbar(true, out acColor, out acEffect)) return false;
                TryGetMaskedLightbar(false, out dcColor, out dcEffect);
                return !Extinguished(acColor, acEffect) || !Extinguished(dcColor, dcEffect);
            }
        }

        private static bool Extinguished(string color, string effect)
        {
            return string.Equals(effect, "Monocolor", StringComparison.Ordinal)
                && LightbarLighting.IsColorZero(color);
        }

        public void SetKeyboardIdleTimers(int ac, int dc)
        {
            lock (_gate)
            {
                _keyboardIdleTimerAc = ac;
                _keyboardIdleTimerDc = dc;
                _keyboardIdleTimerKnown = true;
                MarkRead();
            }
            NotifyKeyboardChanged();
        }

        // The status pipe's watch pushes this cheap frame (keyboard switch, idle timers and the
        // light-application counter, not a full snapshot) whenever a keyboard setter fires.
        public Dictionary<string, object> IdleConfigFrame()
        {
            lock (_gate)
            {
                Dictionary<string, object> frame = new Dictionary<string, object>();
                frame["event"] = "config";
                frame["keyboardLedsEnabled"] = _keyboardLedsEnabled;
                frame["keyboardLedsEnabledKnown"] = _keyboardLedsEnabledKnown;
                frame["keyboardIdleTimerAc"] = _keyboardIdleTimerAc;
                frame["keyboardIdleTimerDc"] = _keyboardIdleTimerDc;
                frame["keyboardIdleTimerKnown"] = _keyboardIdleTimerKnown;
                frame["keyboardLightSeq"] = _keyboardLightSeq;
                frame["lightbarSwitchEnabled"] = LightbarSwitchOn;
                frame["lightbarProfileKnown"] = _lightbarProfileKnown;
                frame["lightbarIdleTimerAc"] = _lightbarIdleTimerAc;
                frame["lightbarIdleTimerDc"] = _lightbarIdleTimerDc;
                frame["lightbarIdleTimerKnown"] = _lightbarIdleTimerKnown;
                frame["lightbarLightSeq"] = _lightbarLightSeq;
                frame["vendorConsoleEnabled"] = _vendorConsoleEnabled;
                frame["vendorConsoleKnown"] = _vendorConsoleKnown;
                return frame;
            }
        }

        // One profile read carries both colors, both effects and breathing. The last non-zero
        // color is the switch row's restore target; an extinguish write must not clear it.
        public void SetLightbarProfile(LightbarProfile profile)
        {
            if (profile == null || profile.AcSetting == null || profile.DcSetting == null) return;
            lock (_gate)
            {
                _lightbarColorAc = LightbarLighting.FormatLevels(profile.AcSetting);
                _lightbarColorDc = LightbarLighting.FormatLevels(profile.DcSetting);
                _lightbarEffectAc = profile.AcSetting.Effect.ToString();
                _lightbarEffectDc = profile.DcSetting.Effect.ToString();
                _lightbarBreathing = profile.BreathingEnable;
                _lightbarProfileKnown = true;
                if (!LightbarLighting.IsColorZero(_lightbarColorAc))
                {
                    _lightbarLastColorAc = _lightbarColorAc;
                    _lightbarLastEffectAc = _lightbarEffectAc;
                }
                if (!LightbarLighting.IsColorZero(_lightbarColorDc))
                {
                    _lightbarLastColorDc = _lightbarColorDc;
                    _lightbarLastEffectDc = _lightbarEffectDc;
                }
                MarkRead();
            }
        }

        public void SetLightbarIdleTimers(int ac, int dc)
        {
            lock (_gate)
            {
                _lightbarIdleTimerAc = ac;
                _lightbarIdleTimerDc = dc;
                _lightbarIdleTimerKnown = true;
                MarkRead();
            }
            NotifyKeyboardChanged();
        }

        public void CaptureLightbarMaster(LightbarProfile profile)
        {
            if (profile == null || profile.AcSetting == null || profile.DcSetting == null) return;
            lock (_gate)
            {
                _lightbarMasterColorAc = LightbarLighting.FormatLevels(profile.AcSetting);
                _lightbarMasterColorDc = LightbarLighting.FormatLevels(profile.DcSetting);
                _lightbarMasterEffectAc = LightbarLighting.FormatEffect(profile.AcSetting.Effect);
                _lightbarMasterEffectDc = LightbarLighting.FormatEffect(profile.DcSetting.Effect);
                _lightbarMasterBreathing = profile.BreathingEnable;
                _lightbarMasterKnown = true;
            }
        }

        public bool TryGetLightbarMaster(out LightbarProfile profile)
        {
            profile = null;
            lock (_gate)
            {
                if (!_lightbarMasterKnown) return false;
                int ar, ag, ab, dr, dg, db;
                LightBarEffect acEffect, dcEffect;
                if (!LightbarLighting.TryParseLevels(_lightbarMasterColorAc, out ar, out ag, out ab)) return false;
                if (!LightbarLighting.TryParseLevels(_lightbarMasterColorDc, out dr, out dg, out db)) return false;
                if (!LightbarLighting.TryParseEffect(_lightbarMasterEffectAc, out acEffect)) return false;
                if (!LightbarLighting.TryParseEffect(_lightbarMasterEffectDc, out dcEffect)) return false;
                profile = new LightbarProfile();
                profile.AcSetting = LightbarLighting.Create(acEffect, ar, ag, ab);
                profile.DcSetting = LightbarLighting.Create(dcEffect, dr, dg, db);
                profile.BreathingEnable = _lightbarMasterBreathing;
                return true;
            }
        }

        public Dictionary<string, string> LightbarMemory()
        {
            Dictionary<string, string> memory = new Dictionary<string, string>(StringComparer.Ordinal);
            lock (_gate)
            {
                if (_lightbarLastColorAc.Length > 0)
                {
                    memory["lightbarLastColorAc"] = _lightbarLastColorAc;
                    if (_lightbarLastEffectAc.Length > 0) memory["lightbarLastEffectAc"] = _lightbarLastEffectAc;
                }
                if (_lightbarLastColorDc.Length > 0)
                {
                    memory["lightbarLastColorDc"] = _lightbarLastColorDc;
                    if (_lightbarLastEffectDc.Length > 0) memory["lightbarLastEffectDc"] = _lightbarLastEffectDc;
                }
                if (_lightbarMasterKnown)
                {
                    memory["lightbarMasterColorAc"] = _lightbarMasterColorAc;
                    memory["lightbarMasterColorDc"] = _lightbarMasterColorDc;
                    memory["lightbarMasterEffectAc"] = _lightbarMasterEffectAc;
                    memory["lightbarMasterEffectDc"] = _lightbarMasterEffectDc;
                    memory["lightbarMasterBreathing"] = _lightbarMasterBreathing ? "true" : "false";
                }
                if (_lightbarIdleCutApplied)
                {
                    memory["lightbarIdleCutSide"] = _lightbarIdleCutAc ? "ac" : "dc";
                    memory["lightbarIdleCutColor"] = _lightbarIdleCutColor;
                    memory["lightbarIdleCutEffect"] = _lightbarIdleCutEffect;
                }
            }
            return memory;
        }

        public void SetLightbarMemory(IDictionary<string, string> memory)
        {
            if (memory == null) return;
            lock (_gate)
            {
                string value;
                int r, g, b;
                LightBarEffect effect;

                if (memory.TryGetValue("lightbarLastColorAc", out value)
                    && LightbarLighting.TryParseLevels(value, out r, out g, out b))
                {
                    _lightbarLastColorAc = value;
                    _lightbarLastEffectAc = "Monocolor";
                }
                if (memory.TryGetValue("lightbarLastEffectAc", out value)
                    && LightbarLighting.TryParseEffect(value, out effect))
                    _lightbarLastEffectAc = LightbarLighting.FormatEffect(effect);
                if (memory.TryGetValue("lightbarLastColorDc", out value)
                    && LightbarLighting.TryParseLevels(value, out r, out g, out b))
                {
                    _lightbarLastColorDc = value;
                    _lightbarLastEffectDc = "Monocolor";
                }
                if (memory.TryGetValue("lightbarLastEffectDc", out value)
                    && LightbarLighting.TryParseEffect(value, out effect))
                    _lightbarLastEffectDc = LightbarLighting.FormatEffect(effect);

                string masterColorAc = null, masterColorDc = null, masterEffectAc = null,
                    masterEffectDc = null, masterBreathing = null;
                bool ready = memory.TryGetValue("lightbarMasterColorAc", out masterColorAc)
                    && memory.TryGetValue("lightbarMasterColorDc", out masterColorDc)
                    && memory.TryGetValue("lightbarMasterEffectAc", out masterEffectAc)
                    && memory.TryGetValue("lightbarMasterEffectDc", out masterEffectDc)
                    && memory.TryGetValue("lightbarMasterBreathing", out masterBreathing);
                if (ready)
                {
                    int mr, mg, mb;
                    LightBarEffect mae, mde;
                    ready = LightbarLighting.TryParseLevels(masterColorAc, out mr, out mg, out mb)
                        && LightbarLighting.TryParseLevels(masterColorDc, out mr, out mg, out mb)
                        && LightbarLighting.TryParseEffect(masterEffectAc, out mae)
                        && LightbarLighting.TryParseEffect(masterEffectDc, out mde);
                }
                if (ready)
                {
                    _lightbarMasterColorAc = masterColorAc;
                    _lightbarMasterColorDc = masterColorDc;
                    _lightbarMasterEffectAc = masterEffectAc;
                    _lightbarMasterEffectDc = masterEffectDc;
                    _lightbarMasterBreathing = string.Equals(masterBreathing, "true", StringComparison.OrdinalIgnoreCase);
                    _lightbarMasterKnown = true;
                }
                else
                {
                    _lightbarMasterKnown = false;
                }

                string cutSide = null, cutColor = null, cutEffect = null;
                bool cutReady = memory.TryGetValue("lightbarIdleCutSide", out cutSide)
                    && memory.TryGetValue("lightbarIdleCutColor", out cutColor)
                    && memory.TryGetValue("lightbarIdleCutEffect", out cutEffect);
                int cr = 0, cg = 0, cb = 0;
                LightBarEffect ce = LightBarEffect.Monocolor;
                if (cutReady)
                {
                    cutReady = (string.Equals(cutSide, "ac", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(cutSide, "dc", StringComparison.OrdinalIgnoreCase))
                        && LightbarLighting.TryParseLevels(cutColor, out cr, out cg, out cb)
                        && LightbarLighting.TryParseEffect(cutEffect, out ce);
                }
                if (cutReady)
                {
                    _lightbarIdleCutApplied = true;
                    _lightbarIdleCutAc = string.Equals(cutSide, "ac", StringComparison.OrdinalIgnoreCase);
                    _lightbarIdleCutColor = cutColor;
                    _lightbarIdleCutEffect = LightbarLighting.FormatEffect(ce);
                }
            }
        }

        // Only a confirmed write becomes desired state; every terminal attempt is observable
        // through lastWrite, including mismatches and timeouts.
        public void RecordWrite(string item, string requested, string observed, bool confirmed, string error)
        {
            lock (_gate)
            {
                _lastWriteItem = item ?? "";
                _lastWriteRequested = requested ?? "";
                _lastWriteObserved = observed ?? "";
                _lastWriteConfirmed = confirmed;
                _lastWriteError = error ?? "";
                _lastWriteUtc = DateTime.UtcNow;
                // Desired is the confirmed request. It differs from the observed value only
                // for keyboardColor, where the vendor may scale a warm color in its profile.
                if (confirmed && !string.IsNullOrEmpty(item))
                    _desired[item] = requested ?? "";
            }
        }

        public void SetRestore(Dictionary<string, object> status)
        {
            lock (_gate) _restore = status ?? EmptyRestore();
        }

        private static Dictionary<string, object> EmptyRestore()
        {
            Dictionary<string, object> status = new Dictionary<string, object>();
            status["state"] = "none";
            status["error"] = "";
            status["savedUtc"] = "";
            status["startedUtc"] = "";
            status["finishedUtc"] = "";
            status["total"] = 0;
            status["done"] = 0;
            status["failed"] = 0;
            status["pending"] = 0;
            status["attempts"] = 0;
            status["items"] = new List<Dictionary<string, object>>();
            return status;
        }

        public void ApplySysMon(SystemMonitorData data)
        {
            lock (_gate)
            {
                string name = data.DataType.ToString();
                MetricEntry existing;
                // The vendor alternates an empty frame with the real sample on some channels
                // (Cpu on this build); an empty frame must not erase the last real sample.
                if (data.Data == null || data.Data.Count == 0)
                {
                    if (_metrics.TryGetValue(name, out existing) && existing.Fields.Count > 0)
                    {
                        _notifications++;
                        MarkRead();
                        return;
                    }
                }

                MetricEntry entry = new MetricEntry();
                entry.Fields = data.Data != null
                    ? new Dictionary<string, string>(data.Data)
                    : new Dictionary<string, string>();
                entry.UpdatedUtc = DateTime.UtcNow;
                _metrics[name] = entry;
                _notifications++;
                MarkRead();
            }
        }

        public Dictionary<string, object> Build()
        {
            bool powerPluggedIn;
            bool powerKnown = PowerState.TryIsPluggedIn(out powerPluggedIn);

            lock (_gate)
            {
                Dictionary<string, object> snap = new Dictionary<string, object>();
                snap["schema"] = 1;
                snap["timeUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                snap["lastReadUtc"] = _lastReadUtc == default(DateTime)
                    ? ""
                    : _lastReadUtc.ToString("o", CultureInfo.InvariantCulture);
                snap["connected"] = _connected;
                snap["everConnected"] = _everConnected;
                snap["servicePid"] = _servicePid;
                snap["reconnectCount"] = _reconnectCount;
                snap["lastError"] = _lastError;
                snap["connectedSinceUtc"] = !_connected || _connectedSinceUtc == default(DateTime)
                    ? ""
                    : _connectedSinceUtc.ToString("o", CultureInfo.InvariantCulture);
                snap["featureCount"] = _featureCount;
                snap["features"] = _featureTypes;
                snap["catalog"] = CapabilityCatalog.Build();
                snap["profile"] = _profile;
                snap["benchmarkMode"] = _benchmark;
                snap["benchmarkPrevProfile"] = _benchmarkPrevProfile;
                snap["benchmarkModeKnown"] = _benchmarkModeKnown;
                snap["passiveCooling"] = _passiveCooling;
                snap["passiveCoolingKnown"] = _passiveCoolingKnown;
                snap["keyWinLock"] = _keyWinLock;
                snap["keyWinLockKnown"] = _keyWinLockKnown;
                snap["keyFnLock"] = _keyFnLock;
                snap["keyFnLockKnown"] = _keyFnLockKnown;
                snap["keyTouchpadLock"] = _keyTouchpadLock;
                snap["keyTouchpadLockKnown"] = _keyTouchpadLockKnown;
                snap["keyOsd"] = _keyOsd;
                snap["keyOsdKnown"] = _keyOsdKnown;
                snap["osdSeq"] = _osdSeq;
                snap["osdType"] = _osdType;
                snap["osdStatus"] = _osdStatus;
                snap["osdAtUtc"] = _osdAtUtc;
                snap["displayMode"] = _displayMode;
                snap["displayModeKnown"] = _displayModeKnown;
                snap["displayModes"] = CopyDisplayModes(_displayModes);
                snap["vendorConsoleEnabled"] = _vendorConsoleEnabled;
                snap["vendorConsoleKnown"] = _vendorConsoleKnown;
                snap["vendorConsoleRunning"] = _vendorConsoleRunning;
                snap["displayModeManagement"] = _displayModeManagement;
                snap["displayModeManagementKnown"] = _displayModeManagementKnown;
                snap["keyboardLedsEnabled"] = _keyboardLedsEnabled;
                snap["keyboardLedsEnabledKnown"] = _keyboardLedsEnabledKnown;
                snap["keyboardColor"] = _keyboardColor;
                snap["keyboardColorKnown"] = _keyboardColorKnown;
                snap["keyboardBrightnessAc"] = _keyboardBrightnessAc;
                snap["keyboardBrightnessDc"] = _keyboardBrightnessDc;
                snap["keyboardBrightnessKnown"] = _keyboardBrightnessKnown;
                snap["keyboardIdleTimerAc"] = _keyboardIdleTimerAc;
                snap["keyboardIdleTimerDc"] = _keyboardIdleTimerDc;
                snap["keyboardIdleTimerKnown"] = _keyboardIdleTimerKnown;
                snap["keyboardEffect"] = _keyboardEffect;
                snap["keyboardEffectKnown"] = _keyboardEffectKnown;
                string lightbarColorAc, lightbarColorDc, lightbarEffectAc, lightbarEffectDc;
                TryGetMaskedLightbar(true, out lightbarColorAc, out lightbarEffectAc);
                TryGetMaskedLightbar(false, out lightbarColorDc, out lightbarEffectDc);
                snap["lightbarColorAc"] = lightbarColorAc;
                snap["lightbarColorDc"] = lightbarColorDc;
                snap["lightbarEffectAc"] = lightbarEffectAc;
                snap["lightbarEffectDc"] = lightbarEffectDc;
                snap["lightbarBreathing"] = _lightbarBreathing;
                snap["lightbarProfileKnown"] = _lightbarProfileKnown;
                snap["lightbarIdleTimerAc"] = _lightbarIdleTimerAc;
                snap["lightbarIdleTimerDc"] = _lightbarIdleTimerDc;
                snap["lightbarIdleTimerKnown"] = _lightbarIdleTimerKnown;
                snap["lightbarLastColorAc"] = _lightbarLastColorAc;
                snap["lightbarLastColorDc"] = _lightbarLastColorDc;
                snap["lightbarLastEffectAc"] = _lightbarLastEffectAc;
                snap["lightbarLastEffectDc"] = _lightbarLastEffectDc;
                snap["fanCurveDefaults"] = CopyFanCurveDefaults(_fanCurveDefaults);
                snap["fanCurveDefaultsKnown"] = _fanCurveDefaultsKnown;
                snap["fanCurve"] = CopyFanCurves(_fanCurves);
                snap["fanCurveKnown"] = _fanCurveKnown;
                snap["fanCurveBaseline"] = CopyFanCurves(_fanCurveBaseline);
                snap["fanCurveBaselineKnown"] = _fanCurveBaselineKnown;
                snap["cpuPower"] = CopyPowerWalls(_powerWalls);
                snap["cpuPowerKnown"] = _powerWallsKnown;
                snap["cpuPowerDefaults"] = PowerWallDefaults();
                snap["gpuPower"] = CopyPowerWalls(_gpuPowerWalls);
                snap["gpuPowerKnown"] = _gpuPowerWallsKnown;
                snap["gpuPowerDefaults"] = GpuPowerWallDefaults();
                snap["powerPluggedIn"] = powerPluggedIn;
                snap["powerKnown"] = powerKnown;
                snap["batteryCharge"] = _batteryCharge;
                snap["batteryMode"] = _batteryMode;
                snap["whisperMode"] = _whisperMode;
                snap["whisperPreProfile"] = _whisperPreProfile;
                snap["whisperFps"] = _whisperFps;
                snap["profiles"] = CopyProfiles(_profiles);
                snap["auroraEnabled"] = _auroraEnabled;
                snap["auroraEnabledKnown"] = _auroraEnabledKnown;
                snap["notifications"] = _notifications;
                snap["desired"] = new Dictionary<string, string>(_desired);
                snap["restore"] = _restore;

                Dictionary<string, object> lastWrite = new Dictionary<string, object>();
                lastWrite["item"] = _lastWriteItem;
                lastWrite["requested"] = _lastWriteRequested;
                lastWrite["observed"] = _lastWriteObserved;
                lastWrite["confirmed"] = _lastWriteConfirmed;
                lastWrite["error"] = _lastWriteError;
                lastWrite["atUtc"] = _lastWriteUtc == default(DateTime)
                    ? ""
                    : _lastWriteUtc.ToString("o", CultureInfo.InvariantCulture);
                snap["lastWrite"] = lastWrite;

                Dictionary<string, object> metrics = new Dictionary<string, object>();
                DateTime now = DateTime.UtcNow;
                foreach (KeyValuePair<string, MetricEntry> kv in _metrics)
                {
                    Dictionary<string, object> m = new Dictionary<string, object>();
                    m["updatedUtc"] = kv.Value.UpdatedUtc.ToString("o", CultureInfo.InvariantCulture);
                    m["ageMs"] = (long)(now - kv.Value.UpdatedUtc).TotalMilliseconds;
                    m["fields"] = new Dictionary<string, string>(kv.Value.Fields);
                    metrics[kv.Key] = m;
                }
                snap["metrics"] = metrics;
                return snap;
            }
        }
    }
}
