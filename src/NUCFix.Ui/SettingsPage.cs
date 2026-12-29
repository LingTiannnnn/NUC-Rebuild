using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace NUCFix.Ui
{
    internal interface IWriteProgress
    {
        void SetApplyingProgress(int index, int total, string itemLabel);
        void ApplyCompleted(int confirmed, int failed, bool stopped, string reason);
    }

    internal sealed class ControlSpec
    {
        public readonly string Item;
        public readonly string Group;
        public readonly string Label;
        public readonly string[] Values;
        public readonly Func<string, string> Labeler;

        public ControlSpec(string item, string group, string label, string[] values, Func<string, string> labeler)
        {
            Item = item;
            Group = group;
            Label = label;
            Values = values;
            Labeler = labeler;
        }

        public static readonly string[] DisplayModeNames = { "Standard", "Gaming", "Video", "Reading", "Custom" };
        public static readonly string[] PowerWallModes = { "Performance", "Balanced", "BatterySaver", "Benchmark" };
        public static readonly string[] FanCurveModes = { "Performance", "Standard", "Quiet" };
        public const int FanCurveRows = 16;

        public static readonly ControlSpec[] All = new ControlSpec[]
        {
            new ControlSpec("benchmarkMode", "performance", "狂暴模式",
                new string[] { "false", "true" }, BoolLabel),
            new ControlSpec("profile", "performance", "性能配置",
                new string[] { "Performance", "Balanced", "BatterySaver" }, UiState.ProfileText),
            new ControlSpec("passiveCooling", "performance", "被动散热",
                new string[] { "false", "true" }, BoolLabel),
            new ControlSpec("whisperMode", "performance", "NVIDIA Whisper Mode",
                new string[] { "Off", "Balanced", "Quiet", "Quieter" }, UiState.WhisperModeText),
            new ControlSpec("whisperFps", "performance", "目标最低帧率",
                new string[] { "60", "45", "30" }, UiState.WhisperFpsText),
            new ControlSpec("cpuPower", "performance", "功耗墙",
                new string[0], UiState.CpuPowerLabel),
            new ControlSpec("batteryMode", "battery", "充电上限",
                new string[] { "BestBattery", "Custom", "AcMode" }, UiState.BatteryModeText),
            new ControlSpec("batteryChargeLimit", "battery", "自定义充电上限",
                new string[] { "70", "80", "90" }, PercentLabel),
            new ControlSpec("keyWinLock", "shortcuts", "Windows 键",
                new string[] { "false", "true" }, BoolLabel),
            new ControlSpec("keyFnLock", "shortcuts", "Fn 锁定",
                new string[] { "false", "true" }, BoolLabel),
            new ControlSpec("keyTouchpadLock", "shortcuts", "触控板切换键",
                new string[] { "false", "true" }, BoolLabel),
            new ControlSpec("keyOsd", "shortcuts", "屏显提示（OSD）",
                new string[] { "false", "true" }, BoolLabel),
            new ControlSpec("keyboardLedsEnabled", "lighting", "键盘背光",
                new string[] { "false", "true" }, BoolLabel),
            new ControlSpec("keyboardColor", "lighting", "单区颜色",
                new string[0], ColorLabel),
            new ControlSpec("keyboardBrightnessAc", "lighting", "外接电源亮度",
                new string[0], PercentLabel),
            new ControlSpec("keyboardBrightnessDc", "lighting", "电池亮度",
                new string[0], PercentLabel),
            new ControlSpec("keyboardIdleTimerAc", "lighting", "外接电源空闲熄灭",
                new string[] { "0", "5", "30", "60", "300", "1800" }, UiState.IdleTimerText),
            new ControlSpec("keyboardIdleTimerDc", "lighting", "电池空闲熄灭",
                new string[] { "0", "5", "30", "60", "300", "1800" }, UiState.IdleTimerText),
            new ControlSpec("lightbarColorAc", "lighting", "灯条外接电源颜色",
                new string[0], LevelsLabel),
            new ControlSpec("lightbarColorDc", "lighting", "灯条电池颜色",
                new string[0], LevelsLabel),
            new ControlSpec("lightbarEffectAc", "lighting", "灯条外接电源效果",
                new string[] { "Monocolor", "Rainbow" }, EffectLabel),
            new ControlSpec("lightbarEffectDc", "lighting", "灯条电池效果",
                new string[] { "Monocolor", "Rainbow" }, EffectLabel),
            new ControlSpec("lightbarResetAc", "lighting", "灯条外接电源恢复默认",
                new string[] { "true" }, BoolLabel),
            new ControlSpec("lightbarResetDc", "lighting", "灯条电池恢复默认",
                new string[] { "true" }, BoolLabel),
            new ControlSpec("lightbarBreathing", "lighting", "睡眠时应用呼吸效果",
                new string[] { "false", "true" }, BoolLabel),
            new ControlSpec("lightbarIdleTimerAc", "lighting", "灯条外接电源空闲熄灭",
                new string[] { "0", "5", "30", "60", "300", "1800" }, UiState.IdleTimerText),
            new ControlSpec("lightbarIdleTimerDc", "lighting", "灯条电池空闲熄灭",
                new string[] { "0", "5", "30", "60", "300", "1800" }, UiState.IdleTimerText)
        };

        public static readonly ControlSpec NumLockPreference =
            new ControlSpec("numLock", "shortcuts", "数字键盘",
                new string[] { "false", "true" }, BoolLabel);

        public static readonly ControlSpec FullscreenPreference =
            new ControlSpec("osdFullscreen", "shortcuts", "全屏时显示OSD",
                new string[] { "false", "true" }, BoolLabel);

        public static readonly ControlSpec HotkeyEnabledPreference =
            new ControlSpec("hotkeyEnabled", "shortcuts", "全局快捷键",
                new string[] { "false", "true" }, BoolLabel);

        public static readonly ControlSpec HotkeyProfileNextSpec =
            new ControlSpec("hotkeyProfileNext", "shortcuts", "切换档位快捷键",
                new string[] { }, HotkeyLabel);

        public static readonly ControlSpec HotkeyBenchmarkSpec =
            new ControlSpec("hotkeyBenchmark", "shortcuts", "狂暴模式快捷键",
                new string[] { }, HotkeyLabel);

        public static readonly ControlSpec ResidentPreference =
            new ControlSpec("uiResident", "shortcuts", "控制台启动增强",
                new string[] { "false", "true" }, BoolLabel);

        private static string HotkeyLabel(string value)
        {
            return value == HotkeySpec.Off ? "未设置" : value;
        }

        public static ControlSpec Find(string item)
        {
            for (int i = 0; i < All.Length; i++)
            {
                if (All[i].Item == item) return All[i];
            }
            if (item == NumLockPreference.Item) return NumLockPreference;
            if (item == FullscreenPreference.Item) return FullscreenPreference;
            if (item == ResidentPreference.Item) return ResidentPreference;
            if (item == HotkeyEnabledPreference.Item) return HotkeyEnabledPreference;
            if (item == HotkeyProfileNextSpec.Item) return HotkeyProfileNextSpec;
            if (item == HotkeyBenchmarkSpec.Item) return HotkeyBenchmarkSpec;
            return null;
        }

        public static bool IsDisplayModeName(string value)
        {
            if (value == null) return false;
            for (int i = 0; i < DisplayModeNames.Length; i++)
            {
                if (DisplayModeNames[i] == value) return true;
            }
            return false;
        }

        public static string CanonicalValue(string item, string value)
        {
            if (item == null || value == null) return null;
            if (item == "profileConfig") return IsValidProfileConfig(value) ? value : null;
            if (item == "cpuPower") return CanonicalCpuPower(value);
            if (item == "gpuPower") return CanonicalGpuPower(value);
            if (item == "fanCurve") return CanonicalFanCurve(value);
            if (item == "displayModeConfig") return CanonicalDisplayConfig(value);
            if (item == "hotkeyEnabled")
            {
                if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return "true";
                if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return "false";
                return null;
            }
            if (item == "hotkeyProfileNext" || item == "hotkeyBenchmark")
                return value == HotkeySpec.Off ? HotkeySpec.Off : HotkeySpec.Normalize(value);
            if (item == "profileNext" || item == "benchmarkToggle")
                return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ? "true" : null;

            // Display rows live on DisplayPage, but the write surface still canonicalizes them.
            if (item == "displayMode" || item == "displayModeRecover")
            {
                for (int i = 0; i < DisplayModeNames.Length; i++)
                {
                    if (DisplayModeNames[i] == value) return value;
                }
                return null;
            }
            if (item == "displayModeManagement" || item == "vendorConsole")
            {
                if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return "true";
                if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return "false";
                return null;
            }

            ControlSpec spec = Find(item);
            if (spec == null) return null;

            if (item == "benchmarkMode" || item == "passiveCooling"
                || item == "keyWinLock" || item == "keyFnLock" || item == "keyTouchpadLock" || item == "keyOsd"
                || item == "numLock"
                || item == "osdFullscreen"
                || item == "uiResident"
                || item == "hotkeyEnabled"
                || item == "hotkeyProfileNext"
                || item == "hotkeyBenchmark"
                || item == "keyboardLedsEnabled"
                || item == "lightbarBreathing")
            {
                if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return "true";
                if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return "false";
                return null;
            }

            if (item == "lightbarResetAc" || item == "lightbarResetDc")
                return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ? "true" : null;

            if (item == "lightbarEffectAc" || item == "lightbarEffectDc")
            {
                if (string.Equals(value, "Monocolor", StringComparison.OrdinalIgnoreCase)) return "Monocolor";
                if (string.Equals(value, "Rainbow", StringComparison.OrdinalIgnoreCase)) return "Rainbow";
                return null;
            }

            if (item == "keyboardColor")
            {
                return CanonicalColor(value);
            }

            if (item == "keyboardBrightnessAc" || item == "keyboardBrightnessDc")
            {
                int level;
                if (!int.TryParse(value, out level) || level < 0 || level > 100) return null;
                return level.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (item == "keyboardIdleTimerAc" || item == "keyboardIdleTimerDc")
            {
                int seconds;
                if (!int.TryParse(value, out seconds) || seconds < 0 || seconds > 86400) return null;
                return seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (item == "lightbarColorAc" || item == "lightbarColorDc")
            {
                return CanonicalLevels(value);
            }

            if (item == "lightbarIdleTimerAc" || item == "lightbarIdleTimerDc")
            {
                int seconds;
                if (!int.TryParse(value, out seconds) || seconds < 0 || seconds > 18000) return null;
                return seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            for (int i = 0; i < spec.Values.Length; i++)
            {
                if (spec.Values[i] == value) return value;
            }
            return null;
        }

        public static string BoolLabel(string value)
        {
            if (value == "true") return "开";
            if (value == "false") return "关";
            return "—";
        }

        public static string EffectLabel(string value)
        {
            if (value == "Rainbow") return "彩虹";
            if (value == "Monocolor") return "单色";
            return "—";
        }

        public static string ConsoleLabel(string value)
        {
            if (value == "true") return "启用";
            if (value == "false") return "屏蔽";
            return "—";
        }

        // The lightbar takes 0-100 EC levels per channel, not a hex color: the vendor's own
        // hex round trip is lossy, so the console keeps the exact level triple.
        public static string CanonicalLevels(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string[] parts = value.Split('|');
            if (parts.Length != 3) return null;
            int[] levels = new int[3];
            for (int i = 0; i < 3; i++)
            {
                int level;
                if (!int.TryParse(parts[i], out level) || level < 0 || level > 100) return null;
                levels[i] = level;
            }
            return levels[0].ToString(System.Globalization.CultureInfo.InvariantCulture) + "|"
                + levels[1].ToString(System.Globalization.CultureInfo.InvariantCulture) + "|"
                + levels[2].ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string LevelsLabel(string value)
        {
            string canonical = CanonicalLevels(value);
            if (canonical == null) return "—";
            string[] parts = canonical.Split('|');
            return "R" + parts[0] + " G" + parts[1] + " B" + parts[2];
        }

        public static string PercentLabel(string value)
        {
            return value + "%";
        }

        public static string ColorLabel(string value)
        {
            return string.IsNullOrEmpty(value) ? "—" : "#" + value;
        }

        public static string CanonicalColor(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string text = value.Trim();
            if (text.Length > 0 && text[0] == '#') text = text.Substring(1);
            if (text.Length != 6) return null;
            int number;
            if (!int.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out number))
                return null;
            return text.ToUpperInvariant();
        }

        public static bool IsValidProfileConfig(string value)
        {
            string[] parts = value.Split('|');
            if (parts.Length != 5) return false;
            if (parts[0] != "Performance" && parts[0] != "Balanced" && parts[0] != "BatterySaver") return false;
            int acCpu, acFan, dcCpu, dcFan;
            if (!int.TryParse(parts[1], out acCpu) || !int.TryParse(parts[2], out acFan)
                || !int.TryParse(parts[3], out dcCpu) || !int.TryParse(parts[4], out dcFan))
                return false;
            if (acCpu < 1 || acCpu > 3 || acFan < 1 || acFan > 3) return false;
            if (dcCpu < 1 || dcCpu > 3 || dcFan < 1 || dcFan > 3) return false;
            if (acCpu == 1 && acFan == 3) return false;
            if (dcCpu == 1 && dcFan == 3) return false;
            return true;
        }

        // Mirrors Core's PowerWallState.TryParse. Core stays the authority; this only rejects
        // early, so the two rule sets must change together.
        public static string CanonicalCpuPower(string value)
        {
            string[] parts = value.Split('|');
            if (parts.Length != 3) return null;
            if (Array.IndexOf(PowerWallModes, parts[0]) < 0) return null;
            int pl1, pl2;
            if (!int.TryParse(parts[1], out pl1) || !int.TryParse(parts[2], out pl2)) return null;
            if (pl1 < 15 || pl1 > 100 || pl2 < 15 || pl2 > 110 || pl2 < pl1) return null;
            return parts[0] + "|" + pl1.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "|" + pl2.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        // Mirrors Core's GpuPowerWallState.TryParse. 0 is legal and means the knob is disabled.
        public static string CanonicalGpuPower(string value)
        {
            string[] parts = value.Split('|');
            if (parts.Length != 3) return null;
            if (Array.IndexOf(PowerWallModes, parts[0]) < 0) return null;
            int tgp, db;
            if (!int.TryParse(parts[1], out tgp) || !int.TryParse(parts[2], out db)) return null;
            if (tgp < 0 || tgp > 45 || db < 0 || db > 20) return null;
            return parts[0] + "|" + tgp.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "|" + db.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        // Mirrors Core's FanCurveState.TryParse, structure only. Baseline floors and sentinel
        // rules stay in Core; this just rejects malformed text early.
        public static string CanonicalFanCurve(string value)
        {
            string[] parts = value.Split('|');
            if (parts.Length != 3) return null;
            if (Array.IndexOf(FanCurveModes, parts[0]) < 0) return null;
            if (parts[1] != "Cpu" && parts[1] != "Gpu") return null;

            string[] rows = parts[2].Split(';');
            if (rows.Length != FanCurveRows) return null;

            StringBuilder text = new StringBuilder(parts[0]);
            text.Append('|').Append(parts[1]).Append('|');
            for (int i = 0; i < FanCurveRows; i++)
            {
                string[] cells = rows[i].Split('/');
                if (cells.Length != 3) return null;
                int up, down, duty;
                if (!int.TryParse(cells[0], out up) || !int.TryParse(cells[1], out down)
                    || !int.TryParse(cells[2], out duty)) return null;
                if (up < 0 || up > 255 || down < 0 || down > 255) return null;
                if (duty < 0 || duty > 200) return null;
                if (i > 0) text.Append(';');
                text.Append(up.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('/')
                    .Append(down.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('/')
                    .Append(duty.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }

        // Mirrors Core's TryParseDisplayModeConfig. Core stays the authority; this only rejects
        // early, so the two rule sets must change together.
        public static string CanonicalDisplayConfig(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string[] parts = value.Split('|');
            if (parts.Length != 8 || !IsDisplayModeName(parts[0])) return null;

            int[] fields = new int[7];
            for (int i = 0; i < 7; i++)
            {
                if (!int.TryParse(parts[i + 1], out fields[i])) return null;
            }
            if (fields[0] < 0 || fields[0] > 100
                || fields[1] < 0 || fields[1] > 100
                || fields[2] < 0 || fields[2] > 100
                || fields[3] < 4000 || fields[3] > 10000 || (fields[3] - 4000) % 100 != 0
                || fields[4] < 0 || fields[4] > 255
                || fields[5] < 0 || fields[5] > 255
                || fields[6] < 0 || fields[6] > 255)
                return null;

            string text = parts[0];
            for (int i = 0; i < 7; i++)
            {
                text += "|" + fields[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return text;
        }

        public static ControlSpec FindForDefaults(string item)
        {
            ControlSpec spec = Find(item);
            if (spec != null) return spec;
            if (item == "profileConfig")
                return new ControlSpec("profileConfig", "performance", "性能配置", new string[0], UiState.ProfileConfigLabel);
            return null;
        }
    }

    internal sealed class SettingsPage : IWriteProgress
    {
        private sealed class RowView
        {
            public ControlSpec Spec;
            public TextBlock Current;
            public TextBlock Note;
            public WrapPanel Options;
            public string Live = "";
            public string Staged = "";
            public bool Supported;
            public bool Known;
            public bool Enabled = true;
            public string LockNote = "";
            public string RenderKey = "";
            public HotkeyBox Hotkey;
        }

        private TextBlock _title;
        private TextBlock _summary;
        private StackPanel _rowsPanel;
        private TextBlock _status;
        private Button _applyButton;
        private Button _exitButton;
        private readonly List<RowView> _rows = new List<RowView>();
        private readonly Dictionary<string, string> _staged = new Dictionary<string, string>(StringComparer.Ordinal);
        private List<CatalogItem> _catalogItems = new List<CatalogItem>();
        private Dictionary<string, object> _snapshot;
        private HashSet<string> _features = new HashSet<string>(StringComparer.Ordinal);
        private bool _connected;
        private bool _applying;
        private string _progressText = "";
        private string _lastWhisperFps = "60";
        private string _lastCustomLimit = "";
        private string _pendingNumLock = "";
        private string _pendingFullscreen = "";
        private string _pendingResident = "";
        private string _pendingHotkeyEnabled = "";
        private string _pendingHotkeyProfileNext = "";
        private string _pendingHotkeyBenchmark = "";

        public event Action<List<KeyValuePair<string, string>>> ApplyRequested;
        public event Action BackRequested;
        public event Action ProfileConfigRequested;
        public event Action PowerWallRequested;
        public event Action ExitRequested;

        public FrameworkElement Root { get; private set; }
        public string CurrentGroup { get; private set; }
        public int RowCount { get { return _rows.Count; } }
        public Button ApplyButton { get { return _applyButton; } }
        public Button ExitButton { get { return _exitButton; } }

        public SettingsPage()
        {
            CurrentGroup = "";
            BuildLayout();
        }

        public void Show(string groupKey, string title, string summary, List<CatalogItem> catalogItems,
            Dictionary<string, object> snapshot, HashSet<string> features, bool connected)
        {
            CurrentGroup = groupKey;
            _catalogItems = catalogItems ?? new List<CatalogItem>();
            _snapshot = snapshot;
            _features = features ?? new HashSet<string>(StringComparer.Ordinal);
            _connected = connected;
            _applying = false;
            _progressText = "";
            _staged.Clear();
            _lastWhisperFps = "60";
            _lastCustomLimit = "";
            int storedLimit = UiState.GetInt(snapshot, "batteryCharge");
            if (storedLimit == 70 || storedLimit == 80 || storedLimit == 90)
                _lastCustomLimit = storedLimit.ToString();

            _title.Text = title;
            _summary.Text = "";
            _summary.Visibility = Visibility.Collapsed;

            BuildRows();
            UpdateRows();
            _applyButton.IsEnabled = false;
            _status.Text = "选择后点击应用更改";
        }

        public void Update(Dictionary<string, object> snapshot, List<CatalogItem> catalogItems,
            HashSet<string> features, bool connected)
        {
            if (CurrentGroup.Length == 0) return;
            _snapshot = snapshot;
            _catalogItems = catalogItems ?? new List<CatalogItem>();
            _features = features ?? new HashSet<string>(StringComparer.Ordinal);
            _connected = connected;
            UpdateRows();
        }

        public string RowLabel(int index)
        {
            return _rows[index].Spec.Label;
        }

        public string RowState(int index)
        {
            RowView row = _rows[index];
            if (!row.Supported) return "unsupported";
            if (!row.Known) return "unknown";
            if (!row.Enabled) return "locked";
            if (row.Staged.Length > 0) return "staged";
            return "ready";
        }

        public string RowCurrent(int index)
        {
            return _rows[index].Current.Text;
        }

        public string RowSelected(int index)
        {
            if (index < 0 || index >= _rows.Count) return "";
            RowView row = _rows[index];
            return row.Staged.Length > 0 ? row.Staged : row.Live;
        }

        public bool RowEnabled(int index)
        {
            return _rows[index].Enabled;
        }

        public string RowLockNote(int index)
        {
            return _rows[index].LockNote;
        }

        public bool SelectValue(string item, string value)
        {
            if (_applying) return false;
            RowView row = FindRow(item);
            if (row == null || !row.Supported || !row.Known || !row.Enabled) return false;
            if (ControlSpec.CanonicalValue(item, value) == null) return false;

            if (item == "whisperMode")
            {
                if (value == "Off")
                {
                    string previousFps = SelectedValue("whisperFps");
                    if (IsValidFps(previousFps)) _lastWhisperFps = previousFps;
                    RemoveStaged("whisperFps");
                }
                else if (!IsValidFps(SelectedValue("whisperFps")))
                {
                    StageValue("whisperFps", _lastWhisperFps);
                }
            }

            if (item == "batteryMode")
            {
                if (value == "Custom")
                {
                    string level = _lastCustomLimit;
                    if (!IsValidLimit(level)) level = SelectedValue("batteryChargeLimit");
                    if (IsValidLimit(level)) StageValue("batteryChargeLimit", level);
                }
                else
                {
                    string previousLimit = SelectedValue("batteryChargeLimit");
                    if (IsValidLimit(previousLimit)) _lastCustomLimit = previousLimit;
                    RemoveStaged("batteryChargeLimit");
                }
            }

            if (value == row.Live)
            {
                _staged.Remove(item);
                row.Staged = "";
            }
            else
            {
                _staged[item] = value;
                row.Staged = value;
            }
            UpdateRows();
            return true;
        }

        public List<KeyValuePair<string, string>> PendingChanges()
        {
            List<KeyValuePair<string, string>> changes = new List<KeyValuePair<string, string>>();

            if (CurrentGroup == "performance")
            {
                string benchmark = StagedValue("benchmarkMode");
                if (benchmark == "false") changes.Add(Change("benchmarkMode", "false"));

                AddStaged(changes, "profile");
                AddStaged(changes, "passiveCooling");

                string whisperMode = StagedValue("whisperMode");
                if (whisperMode.Length > 0)
                {
                    changes.Add(Change("whisperMode", whisperMode));
                    if (whisperMode != "Off")
                    {
                        string fps = StagedValue("whisperFps");
                        if (!IsValidFps(fps)) fps = LiveValue("whisperFps");
                        if (!IsValidFps(fps)) fps = _lastWhisperFps;
                        if (IsValidFps(fps)) changes.Add(Change("whisperFps", fps));
                    }
                }
                else
                {
                    string fps = StagedValue("whisperFps");
                    if (IsValidFps(fps) && SelectedValue("whisperMode") != "Off")
                        changes.Add(Change("whisperFps", fps));
                }

                if (benchmark == "true") changes.Add(Change("benchmarkMode", "true"));
            }
            else if (CurrentGroup == "battery")
            {
                string mode = StagedValue("batteryMode");
                if (mode.Length > 0) changes.Add(Change("batteryMode", mode));

                bool custom = mode == "Custom" || (mode.Length == 0 && SelectedValue("batteryMode") == "Custom");
                if (custom)
                {
                    string limit = StagedValue("batteryChargeLimit");
                    if (IsValidLimit(limit)) changes.Add(Change("batteryChargeLimit", limit));
                }
            }
            else if (CurrentGroup == "shortcuts")
            {
                string win = StagedValue("keyWinLock");
                if (win.Length > 0) changes.Add(Change("keyWinLock", win == "true" ? "false" : "true"));
                string touchpad = StagedValue("keyTouchpadLock");
                if (touchpad.Length > 0) changes.Add(Change("keyTouchpadLock", touchpad == "true" ? "false" : "true"));
                AddStaged(changes, "keyFnLock");
                AddStaged(changes, "keyOsd");
            }

            return changes;
        }

        public string StagedNumLockPreference()
        {
            return StagedValue("numLock");
        }

        public string StagedFullscreenPreference()
        {
            return StagedValue("osdFullscreen");
        }

        public string StagedResidentPreference()
        {
            return StagedValue("uiResident");
        }

        public bool HasPendingHotkeys()
        {
            return _pendingHotkeyEnabled.Length > 0 || _pendingHotkeyProfileNext.Length > 0
                || _pendingHotkeyBenchmark.Length > 0;
        }

        public bool HasStagedHotkeys()
        {
            return StagedValue("hotkeyEnabled").Length > 0
                || StagedValue("hotkeyProfileNext").Length > 0
                || StagedValue("hotkeyBenchmark").Length > 0;
        }

        public void ApplyNumLockPreference()
        {
            string value = _pendingNumLock;
            _pendingNumLock = "";
            if (value.Length == 0) return;
            SystemNumLock.Set(value == "true");
            // The row keeps showing the requested value until a later frame reads the toggle
            // as equal; clearing staged here would paint the pre-press read immediately.
            UpdateRows();
        }

        public void ApplyFullscreenPreference()
        {
            string value = _pendingFullscreen;
            _pendingFullscreen = "";
            if (value.Length == 0) return;
            WriteFullscreenFlag(value == "true");
            RemoveStaged("osdFullscreen");
            UpdateRows();
        }

        public void ApplyResidentPreference()
        {
            string value = _pendingResident;
            _pendingResident = "";
            if (value.Length == 0) return;
            UiResidency.Write(value == "true");
            RemoveStaged("uiResident");
            UpdateRows();
        }

        internal static bool ReadFullscreenFlag()
        {
            using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
            {
                if (key == null) return false;
                object raw = key.GetValue("OsdShowInFullscreen");
                return raw is int && (int)raw == 1;
            }
        }

        internal static void WriteFullscreenFlag(bool show)
        {
            using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
            {
                key.SetValue("OsdShowInFullscreen", show ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
            }
        }

        internal static void WriteHotkeyEnabledFlag(bool enabled)
        {
            using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
            {
                key.SetValue("HotkeyEnabled", enabled ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
            }
        }

        internal static string ReadHotkeyBinding(string item)
        {
            bool profileNext = item == "hotkeyProfileNext";
            string name = profileNext ? "HotkeyProfileNext" : "HotkeyBenchmark";
            string fallback = profileNext ? HotkeySpec.DefaultProfileNext : HotkeySpec.DefaultBenchmark;
            using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
            {
                object raw = key == null ? null : key.GetValue(name);
                string text = raw as string;
                if (text == null) return fallback;
                // Present but empty is an explicit "do not listen"; a missing value still means
                // the shipped default, matching the renderer's read.
                if (text.Length == 0) return HotkeySpec.Off;
                return HotkeySpec.Normalize(text) ?? fallback;
            }
        }

        public void ApplyHotkeyPreferences()
        {
            if (_pendingHotkeyEnabled.Length > 0)
            {
                WriteHotkeyEnabledFlag(_pendingHotkeyEnabled == "true");
                RemoveStaged("hotkeyEnabled");
            }
            _pendingHotkeyEnabled = "";
            string[][] bindings = new string[][]
            {
                new string[] { "hotkeyProfileNext", "HotkeyProfileNext", _pendingHotkeyProfileNext },
                new string[] { "hotkeyBenchmark", "HotkeyBenchmark", _pendingHotkeyBenchmark }
            };
            _pendingHotkeyProfileNext = "";
            _pendingHotkeyBenchmark = "";
            foreach (string[] binding in bindings)
            {
                if (binding[2].Length == 0) continue;
                // The sentinel stays inside the UI; the renderer reads present-but-empty as "off".
                string stored = binding[2] == HotkeySpec.Off ? "" : binding[2];
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
                {
                    key.SetValue(binding[1], stored, Microsoft.Win32.RegistryValueKind.String);
                }
                RemoveStaged(binding[0]);
            }
            UpdateRows();
        }

        private void OnHotkeyCaptured(string item, string text)
        {
            RowView row = FindRow(item);
            if (text.Length == 0)
            {
                // Clearing is a real preference: stage "off" so Apply can persist it.
                SelectValue(item, HotkeySpec.Off);
                return;
            }
            string normalized = HotkeySpec.Normalize(text);
            if (normalized == null) return;

            string other = item == "hotkeyProfileNext" ? "hotkeyBenchmark" : "hotkeyProfileNext";
            string otherValue = StagedValue(other).Length > 0 ? StagedValue(other) : LiveValue(other);
            string note = "";
            if (HotkeySpec.ConflictsInternal(normalized, otherValue))
            {
                note = "与另一个快捷键冲突";
            }
            else
            {
                uint modifiers, key;
                HotkeySpec.TryParse(normalized, out modifiers, out key);
                if (HotkeySpec.IsReserved(modifiers, key)) note = "该组合被系统保留";
                else
                {
                    bool registered = HotkeySpec.TryProbeRegister(modifiers, key);
                    string kind = HotkeySpec.ClassifyConflict(registered, normalized,
                        LiveValue("hotkeyProfileNext"), LiveValue("hotkeyBenchmark"), true);
                    if (kind == "external") note = "该组合已被其他程序占用";
                }
            }
            if (note.Length > 0)
            {
                if (row != null) row.Note.Text = note;
                return;
            }
            SelectValue(item, normalized);
        }

        public void SetApplyingProgress(int index, int total, string itemLabel)
        {
            if (!_applying) return;
            _progressText = "正在应用 " + (index + 1).ToString() + "/" + total.ToString() + "：" + itemLabel + "…";
            _status.Text = _progressText;
        }

        public void ApplyCompleted(int confirmed, int failed, bool stopped, string reason)
        {
            _applying = false;
            _progressText = "";
            _staged.Clear();
            for (int i = 0; i < _rows.Count; i++)
            {
                // Every other row's live value arrives with the confirmation snapshot, so
                // clearing its staging lands on the new value. The numpad row reads a system
                // toggle that reacts to the injected key off-frame; clearing it here would
                // snap the row back to the pre-press read and flicker.
                if (_rows[i].Spec.Item != "numLock") _rows[i].Staged = "";
                _rows[i].RenderKey = "";
            }
            UpdateRows();

            string text = "已应用 " + confirmed.ToString() + " 项";
            if (failed > 0) text += "，失败 " + failed.ToString() + " 项";
            if (stopped && !string.IsNullOrEmpty(reason)) text += "；" + reason;
            _status.Text = text;
        }

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Border card = new Border();
            card.Background = Theme.White;
            card.BorderBrush = Theme.Line;
            card.BorderThickness = new Thickness(1);
            card.Margin = new Thickness(18, 14, 18, 0);
            card.Padding = new Thickness(20);

            Grid cardGrid = new Grid();
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            DockPanel header = new DockPanel();
            header.LastChildFill = false;
            _title = new TextBlock();
            _title.FontSize = 20;
            _title.FontWeight = FontWeights.Bold;
            _title.Foreground = Theme.Ink;
            _title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_title, Dock.Left);
            header.Children.Add(_title);

            Grid.SetRow(header, 0);
            cardGrid.Children.Add(header);

            _summary = new TextBlock();
            _summary.FontSize = 11;
            _summary.Foreground = Theme.Muted;
            _summary.TextWrapping = TextWrapping.Wrap;
            _summary.Margin = new Thickness(0, 6, 0, 4);
            _summary.Visibility = Visibility.Collapsed;
            Grid.SetRow(_summary, 1);
            cardGrid.Children.Add(_summary);

            _rowsPanel = new StackPanel();
            _rowsPanel.Margin = new Thickness(0, 0, 0, 0);
            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            // A permanent gap above the viewport keeps the clip line below the title, so scrolled
            // rows can never touch it (FanPage gets the same gap from its info row).
            scroll.Margin = new Thickness(0, 12, 0, 0);
            Theme.Chrome(scroll);
            scroll.Content = _rowsPanel;
            Grid.SetRow(scroll, 2);
            cardGrid.Children.Add(scroll);

            card.Child = cardGrid;
            Grid.SetRow(card, 0);
            root.Children.Add(card);

            Grid footer = new Grid();
            footer.Margin = new Thickness(18, 10, 18, 14);
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Button back = Theme.OutlinedButton("返回控制台", delegate { RequestBack(); });
            AutomationProperties.SetAutomationId(back, "SettingsBack");
            Grid.SetColumn(back, 0);
            footer.Children.Add(back);

            _status = new TextBlock();
            _status.FontSize = 11;
            _status.Foreground = Theme.Muted;
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.Margin = new Thickness(12, 0, 12, 0);
            AutomationProperties.SetAutomationId(_status, "SettingsStatus");
            Grid.SetColumn(_status, 1);
            footer.Children.Add(_status);

            _applyButton = Theme.PrimaryButton("应用更改", delegate { Apply(); });
            _applyButton.MinWidth = 100;
            _applyButton.IsEnabled = false;
            AutomationProperties.SetAutomationId(_applyButton, "SettingsApply");
            Grid.SetColumn(_applyButton, 2);
            footer.Children.Add(_applyButton);

            Grid.SetRow(footer, 1);
            root.Children.Add(footer);

            Root = root;
        }

        private void BuildRows()
        {
            _rowsPanel.Children.Clear();
            _rows.Clear();

            if (CurrentGroup == "shortcuts")
            {
                // Two halves: the switches on the left, the hotkey and residency controls right.
                Grid halves = new Grid();
                halves.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                halves.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                StackPanel left = new StackPanel();
                StackPanel right = new StackPanel();
                right.Margin = new Thickness(14, 0, 0, 0);
                Grid.SetColumn(left, 0);
                Grid.SetColumn(right, 1);
                halves.Children.Add(left);
                halves.Children.Add(right);
                _rowsPanel.Children.Add(halves);

                AddShortcutRows(new string[] { "keyWinLock", "keyFnLock", "numLock", "keyTouchpadLock", "keyOsd", "osdFullscreen" }, left);
                AddShortcutRows(new string[] { "hotkeyEnabled", "hotkeyProfileNext", "hotkeyBenchmark", "uiResident" }, right);

                Button exit = Theme.OutlinedButton("退出控制台", delegate { RequestExit(); });
                exit.Width = 120;
                exit.HorizontalAlignment = HorizontalAlignment.Left;
                AutomationProperties.SetAutomationId(exit, "ExitConsoleButton");
                right.Children.Add(exit);
                _exitButton = exit;
            }
            else
            {
                for (int i = 0; i < ControlSpec.All.Length; i++)
                {
                    ControlSpec spec = ControlSpec.All[i];
                    if (spec.Group != CurrentGroup) continue;
                    if (FindCatalogItem(spec.Item) == null) continue;
                    AddRow(spec, _rowsPanel);
                }
            }

            int planned = 0;
            for (int i = 0; i < _catalogItems.Count; i++)
            {
                if (_catalogItems[i].Group == CurrentGroup && !_catalogItems[i].TakenOver) planned++;
            }
            if (planned > 0)
            {
                TextBlock note = new TextBlock();
                note.Text = "本组其余 " + planned.ToString() + " 项尚未接管。";
                note.FontSize = 11;
                note.Foreground = Theme.Muted;
                note.Margin = new Thickness(0, 2, 0, 8);
                _rowsPanel.Children.Add(note);
            }
        }

        private void AddShortcutRows(string[] order, Panel target)
        {
            for (int i = 0; i < order.Length; i++)
            {
                ControlSpec spec = ControlSpec.Find(order[i]);
                if (spec == null) continue;
                bool local = spec == ControlSpec.NumLockPreference || spec == ControlSpec.FullscreenPreference
                    || spec == ControlSpec.ResidentPreference
                    || spec == ControlSpec.HotkeyEnabledPreference
                    || spec == ControlSpec.HotkeyProfileNextSpec || spec == ControlSpec.HotkeyBenchmarkSpec;
                if (!local && FindCatalogItem(spec.Item) == null) continue;
                AddRow(spec, target);
            }
        }

        private RowView AddRow(ControlSpec spec, Panel target)
        {
            RowView row = new RowView();
            row.Spec = spec;

            Grid rowGrid = new Grid();
            rowGrid.Margin = new Thickness(0, 0, 0, 14);
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Current = new TextBlock();
            row.Current.FontSize = 11;
            row.Current.Foreground = Theme.Muted;
            row.Current.TextWrapping = TextWrapping.Wrap;
            row.Current.Margin = new Thickness(0, 4, 0, 0);

            row.Note = new TextBlock();
            row.Note.FontSize = 10;
            row.Note.Foreground = Theme.Muted;
            row.Note.TextWrapping = TextWrapping.Wrap;
            row.Note.Margin = new Thickness(0, 3, 0, 0);

            row.Options = new WrapPanel();

            if (spec.Item == "cpuPower")
            {
                // The wall row carries a four-line summary. Give the label and the button their own
                // band so the button sits level with the label instead of drifting into the lines
                // below, and let the summary run the full row width. The row is the group's last
                // one, so it drops the trailing spacing to keep the card bottom tight.
                rowGrid.Margin = new Thickness(0, 0, 0, 0);
                rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                TextBlock wallLabel = new TextBlock();
                wallLabel.Text = spec.Label;
                wallLabel.FontSize = 13;
                wallLabel.FontWeight = FontWeights.Bold;
                wallLabel.Foreground = Theme.Ink;
                wallLabel.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(wallLabel, 0);
                Grid.SetColumn(wallLabel, 0);
                rowGrid.Children.Add(wallLabel);

                row.Options.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(row.Options, 0);
                Grid.SetColumn(row.Options, 1);
                rowGrid.Children.Add(row.Options);

                Grid.SetRow(row.Current, 1);
                Grid.SetColumnSpan(row.Current, 2);
                row.Current.Margin = new Thickness(0, 0, 0, 0);
                rowGrid.Children.Add(row.Current);

                Grid.SetRow(row.Note, 2);
                Grid.SetColumnSpan(row.Note, 2);
                row.Note.Margin = new Thickness(0);
                rowGrid.Children.Add(row.Note);
            }
            else
            {
                StackPanel left = new StackPanel();
                TextBlock label = new TextBlock();
                label.Text = spec.Label;
                label.FontSize = 13;
                label.FontWeight = FontWeights.Bold;
                label.Foreground = Theme.Ink;
                left.Children.Add(label);
                if (spec.Item == "uiResident")
                {
                    // Static caption; row.Note stays a dynamic status slot.
                    TextBlock hint = new TextBlock();
                    hint.Text = "驻留后台以加速启动";
                    hint.FontSize = 10;
                    hint.Foreground = Theme.Muted;
                    hint.TextWrapping = TextWrapping.Wrap;
                    hint.Margin = new Thickness(0, 3, 0, 0);
                    left.Children.Add(hint);
                }
                left.Children.Add(row.Current);
                left.Children.Add(row.Note);
                Grid.SetColumn(left, 0);
                rowGrid.Children.Add(left);

                row.Options.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(row.Options, 1);
                rowGrid.Children.Add(row.Options);
            }

            target.Children.Add(rowGrid);
            _rows.Add(row);
            return row;
        }

        private void UpdateRows()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                RowView row = _rows[i];
                CatalogItem catalogItem = FindCatalogItem(row.Spec.Item);
                row.Supported = catalogItem != null && catalogItem.TakenOver &&
                    (string.IsNullOrEmpty(catalogItem.Feature) ? _connected : _features.Contains(catalogItem.Feature));
                if (row.Spec.Item == "numLock" || row.Spec.Item == "osdFullscreen" || row.Spec.Item == "uiResident"
                    || row.Spec.Item == "hotkeyEnabled"
                    || row.Spec.Item == "hotkeyProfileNext" || row.Spec.Item == "hotkeyBenchmark"
                    // The vendor declares no feature for EnableKey(DisableTouchPadToggle);
                    // support is probe-verified, so the row must not gate on features/connect.
                    || row.Spec.Item == "keyTouchpadLock")
                    row.Supported = true;

                string live;
                row.Known = TryCurrent(row.Spec, _snapshot, out live);
                row.Live = live;
                if (row.Staged.Length > 0 && row.Staged == row.Live)
                {
                    _staged.Remove(row.Spec.Item);
                    row.Staged = "";
                }
                if (row.Spec.Item == "whisperFps" && IsValidFps(row.Live)) _lastWhisperFps = row.Live;
            }

            if (SelectedValue("batteryMode") == "Custom" && IsValidLimit(LiveValue("batteryChargeLimit")))
                _lastCustomLimit = LiveValue("batteryChargeLimit");

            bool benchmarkLive = LiveValue("benchmarkMode") == "true";
            bool whisperOn = SelectedValue("whisperMode") != "Off" && SelectedValue("whisperMode").Length > 0;
            bool passiveOn = SelectedValue("passiveCooling") == "true";
            bool customBattery = SelectedValue("batteryMode") == "Custom";

            for (int i = 0; i < _rows.Count; i++)
            {
                RowView row = _rows[i];
                row.Enabled = row.Supported && row.Known && _connected && !_applying;
                row.LockNote = "";

                if (row.Spec.Item == "benchmarkMode")
                {
                    if (!benchmarkLive && (whisperOn || passiveOn))
                    {
                        row.Enabled = false;
                        row.LockNote = whisperOn ? "请先关闭 NVIDIA Whisper Mode" : "请先关闭被动散热";
                    }
                }
                else if (row.Spec.Item == "profile" || row.Spec.Item == "passiveCooling"
                    || row.Spec.Item == "whisperMode")
                {
                    if (benchmarkLive)
                    {
                        row.Enabled = false;
                        row.LockNote = "狂暴模式已开启";
                    }
                }
                else if (row.Spec.Item == "whisperFps")
                {
                    if (benchmarkLive)
                    {
                        row.Enabled = false;
                        row.LockNote = "狂暴模式已开启";
                    }
                    else if (!whisperOn)
                    {
                        row.Enabled = false;
                        row.LockNote = "启用 Whisper 后可调";
                    }
                }
                else if (row.Spec.Item == "batteryChargeLimit" && !customBattery)
                {
                    row.Enabled = false;
                }

                string currentPrefix = row.Spec.Item == "batteryChargeLimit" ? "存档：" : "当前：";
                if (row.Spec.Item == "cpuPower")
                {
                    // Four aligned mode lines, so the prefix gets its own line instead of
                    // shoving only the first one to the right.
                    row.Current.Text = row.Known ? "当前：\n" + row.Spec.Labeler(row.Live) : "当前：—";
                }
                else
                {
                    row.Current.Text = currentPrefix + (row.Known ? row.Spec.Labeler(row.Live) : "—");
                }
                if (!_connected)
                {
                    row.Note.Text = "控制服务未连接";
                }
                else if (!row.Supported)
                {
                    row.Note.Text = "本机不支持";
                }
                else if (!row.Known)
                {
                    row.Note.Text = "状态未知，暂不可改";
                }
                else if (!row.Enabled)
                {
                    row.Note.Text = row.LockNote;
                }
                else if (row.Staged.Length > 0)
                {
                    row.Note.Text = "待应用：" + row.Spec.Labeler(row.Staged);
                }
                else
                {
                    row.Note.Text = "";
                }

                string selected = row.Staged.Length > 0 ? row.Staged : row.Live;
                string renderKey = (row.Supported ? "1" : "0") + (row.Known ? "1" : "0") +
                    (row.Enabled ? "1" : "0") + (_applying ? "1" : "0") + "|" + selected;
                if (renderKey != row.RenderKey)
                {
                    row.RenderKey = renderKey;
                    RenderOptions(row);
                }
            }

            UpdateStatus();
        }

        private void RenderOptions(RowView row)
        {
            row.Options.Children.Clear();
            string selected = row.Staged.Length > 0 ? row.Staged : row.Live;
            string[] values = row.Spec.Values;
            for (int i = 0; i < values.Length; i++)
            {
                string value = values[i];
                string item = row.Spec.Item;
                bool isSelected = value == selected;
                Button option = isSelected
                    ? Theme.PrimaryButton(row.Spec.Labeler(value), delegate { SelectValue(item, value); })
                    : Theme.OutlinedButton(row.Spec.Labeler(value), delegate { SelectValue(item, value); });
                option.MinWidth = 80;
                option.MinHeight = 32;
                option.Padding = new Thickness(12, 5, 12, 5);
                option.Margin = new Thickness(0, 0, 8, 6);
                option.IsEnabled = row.Enabled;
                AutomationProperties.SetAutomationId(option, "Setting." + item + "." + value);
                row.Options.Children.Add(option);
            }

            if (row.Spec.Item == "hotkeyProfileNext" || row.Spec.Item == "hotkeyBenchmark")
            {
                // Reuse the box: recreating it on every render would drop focus mid-capture.
                if (row.Hotkey == null)
                {
                    row.Hotkey = new HotkeyBox();
                    string captured = row.Spec.Item;
                    row.Hotkey.Captured += delegate(string text) { OnHotkeyCaptured(captured, text); };
                    AutomationProperties.SetAutomationId(row.Hotkey, "Setting." + captured);
                }
                row.Hotkey.Binding = row.Spec.Labeler(selected);
                row.Hotkey.IsEnabled = row.Enabled;
                row.Options.Children.Add(row.Hotkey);

                TextBlock hint = new TextBlock();
                hint.FontSize = 10;
                hint.Foreground = Theme.Muted;
                hint.VerticalAlignment = VerticalAlignment.Center;
                hint.Text = "点击后按下组合键，Esc 取消，Backspace 清空";
                row.Options.Children.Add(hint);
                return;
            }

            if (row.Spec.Item == "profile")
            {
                Button config = Theme.OutlinedButton("配置 ›", delegate { RequestProfileConfig(); });
                config.MinWidth = 80;
                config.MinHeight = 32;
                config.Padding = new Thickness(12, 5, 12, 5);
                config.Margin = new Thickness(0, 0, 8, 6);
                config.IsEnabled = row.Enabled;
                AutomationProperties.SetAutomationId(config, "Setting.profile.Config");
                row.Options.Children.Add(config);
            }

            if (row.Spec.Item == "cpuPower" || row.Spec.Item == "gpuPower")
            {
                Button wall = Theme.OutlinedButton("配置 ›", delegate { RequestPowerWall(); });
                wall.MinWidth = 80;
                wall.MinHeight = 32;
                wall.Padding = new Thickness(12, 5, 12, 5);
                wall.Margin = new Thickness(0, 0, 8, 6);
                wall.IsEnabled = row.Enabled;
                AutomationProperties.SetAutomationId(wall, "Setting." + row.Spec.Item + ".Config");
                row.Options.Children.Add(wall);
            }
        }

        private void UpdateStatus()
        {
            if (_applying)
            {
                if (!string.IsNullOrEmpty(_progressText)) _status.Text = _progressText;
                _applyButton.IsEnabled = false;
                return;
            }

            int pending = PendingChanges().Count + (StagedValue("numLock").Length > 0 ? 1 : 0)
                + (StagedValue("osdFullscreen").Length > 0 ? 1 : 0)
                + (StagedValue("uiResident").Length > 0 ? 1 : 0)
                + (StagedValue("hotkeyEnabled").Length > 0 ? 1 : 0)
                + (StagedValue("hotkeyProfileNext").Length > 0 ? 1 : 0)
                + (StagedValue("hotkeyBenchmark").Length > 0 ? 1 : 0);
            _applyButton.IsEnabled = pending > 0 && _connected;
            if (pending > 0)
            {
                _status.Text = "有 " + pending.ToString() + " 项未应用";
            }
            else if (string.IsNullOrEmpty(_status.Text) ||
                _status.Text == "选择后点击应用更改" ||
                _status.Text.StartsWith("有 ", StringComparison.Ordinal))
            {
                _status.Text = "选择后点击应用更改";
            }
        }

        private void Apply()
        {
            if (_applying) return;
            // A rejected send clears _staged below, so a disconnected apply would drop the batch.
            if (!_connected) return;
            List<KeyValuePair<string, string>> changes = PendingChanges();
            _pendingNumLock = StagedValue("numLock");
            _pendingFullscreen = StagedValue("osdFullscreen");
            _pendingResident = StagedValue("uiResident");
            _pendingHotkeyEnabled = StagedValue("hotkeyEnabled");
            _pendingHotkeyProfileNext = StagedValue("hotkeyProfileNext");
            _pendingHotkeyBenchmark = StagedValue("hotkeyBenchmark");
            // Local preferences are captured before the clear below, like the fullscreen flag.
            if (changes.Count == 0 && _pendingNumLock.Length == 0 && _pendingFullscreen.Length == 0
                && _pendingResident.Length == 0
                && _pendingHotkeyEnabled.Length == 0 && _pendingHotkeyProfileNext.Length == 0
                && _pendingHotkeyBenchmark.Length == 0) return;

            _applying = true;
            _progressText = "正在应用…";
            _staged.Clear();
            for (int i = 0; i < _rows.Count; i++) _rows[i].RenderKey = "";
            UpdateRows();
            _applyButton.IsEnabled = false;
            _status.Text = _progressText;

            Action<List<KeyValuePair<string, string>>> handler = ApplyRequested;
            if (handler != null) handler(changes);
        }

        private void RequestExit()
        {
            Action handler = ExitRequested;
            if (handler != null) handler();
        }

        private RowView FindRow(string item)
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Spec.Item == item) return _rows[i];
            }
            return null;
        }

        private CatalogItem FindCatalogItem(string item)
        {
            for (int i = 0; i < _catalogItems.Count; i++)
            {
                if (_catalogItems[i].Id == item && _catalogItems[i].TakenOver) return _catalogItems[i];
            }
            return null;
        }

        private string StagedValue(string item)
        {
            string value;
            return _staged.TryGetValue(item, out value) ? value : "";
        }

        private string LiveValue(string item)
        {
            RowView row = FindRow(item);
            return row == null ? "" : row.Live;
        }

        private string SelectedValue(string item)
        {
            string staged = StagedValue(item);
            if (staged.Length > 0) return staged;
            RowView row = FindRow(item);
            return row == null || !row.Known ? "" : row.Live;
        }

        private void StageValue(string item, string value)
        {
            RowView row = FindRow(item);
            if (row == null || ControlSpec.CanonicalValue(item, value) == null) return;
            _staged[item] = value;
            row.Staged = value;
        }

        private void RemoveStaged(string item)
        {
            _staged.Remove(item);
            RowView row = FindRow(item);
            if (row != null) row.Staged = "";
        }

        private void AddStaged(List<KeyValuePair<string, string>> changes, string item)
        {
            string value = StagedValue(item);
            if (value.Length > 0) changes.Add(Change(item, value));
        }

        private static KeyValuePair<string, string> Change(string item, string value)
        {
            return new KeyValuePair<string, string>(item, value);
        }

        private static bool IsValidFps(string value)
        {
            return value == "60" || value == "45" || value == "30";
        }

        private static bool IsValidLimit(string value)
        {
            return value == "70" || value == "80" || value == "90";
        }

        private static bool TryCurrent(ControlSpec spec, Dictionary<string, object> snapshot, out string value)
        {
            value = "";
            if (snapshot == null) return false;

            if (spec.Item == "benchmarkMode")
            {
                if (!UiState.GetBool(snapshot, "benchmarkModeKnown")) return false;
                value = UiState.GetBool(snapshot, "benchmarkMode") ? "true" : "false";
                return true;
            }
            if (spec.Item == "passiveCooling")
            {
                if (!UiState.GetBool(snapshot, "passiveCoolingKnown")) return false;
                value = UiState.GetBool(snapshot, "passiveCooling") ? "true" : "false";
                return true;
            }
            if (spec.Item == "keyWinLock")
            {
                if (!UiState.GetBool(snapshot, "keyWinLockKnown")) return false;
                value = UiState.GetBool(snapshot, "keyWinLock") ? "false" : "true";
                return true;
            }
            if (spec.Item == "keyTouchpadLock")
            {
                if (!UiState.GetBool(snapshot, "keyTouchpadLockKnown")) return false;
                value = UiState.GetBool(snapshot, "keyTouchpadLock") ? "false" : "true";
                return true;
            }
            if (spec.Item == "osdFullscreen")
            {
                value = ReadFullscreenFlag() ? "true" : "false";
                return true;
            }
            if (spec.Item == "uiResident")
            {
                value = UiResidency.Enabled ? "true" : "false";
                return true;
            }
            if (spec.Item == "hotkeyEnabled")
            {
                value = MainWindow.ReadHotkeyFlag() ? "true" : "false";
                return true;
            }
            if (spec.Item == "hotkeyProfileNext" || spec.Item == "hotkeyBenchmark")
            {
                value = ReadHotkeyBinding(spec.Item);
                return value.Length > 0;
            }
            if (spec.Item == "keyFnLock")
            {
                if (!UiState.GetBool(snapshot, "keyFnLockKnown")) return false;
                value = UiState.GetBool(snapshot, "keyFnLock") ? "true" : "false";
                return true;
            }
            if (spec.Item == "numLock")
            {
                value = SystemNumLock.IsOn() ? "true" : "false";
                return true;
            }
            if (spec.Item == "keyOsd")
            {
                if (!UiState.GetBool(snapshot, "keyOsdKnown")) return false;
                value = UiState.GetBool(snapshot, "keyOsd") ? "true" : "false";
                return true;
            }
            if (spec.Item == "whisperFps")
            {
                int fps = UiState.GetInt(snapshot, "whisperFps");
                if (fps < 0) return false;
                value = fps.ToString();
                return true;
            }
            if (spec.Item == "batteryChargeLimit")
            {
                int level = UiState.GetInt(snapshot, "batteryCharge");
                if (level < 0) return false;
                value = level.ToString();
                return true;
            }
            if (spec.Item == "cpuPower")
            {
                value = UiState.PowerWallSummary(snapshot);
                return !string.IsNullOrEmpty(value);
            }
            if (spec.Item == "profile") value = UiState.GetString(snapshot, "profile");
            else if (spec.Item == "whisperMode") value = UiState.GetString(snapshot, "whisperMode");
            else if (spec.Item == "batteryMode") value = UiState.GetString(snapshot, "batteryMode");
            else return false;

            return !string.IsNullOrEmpty(value) && spec.Labeler(value) != "—";
        }

        private void RequestBack()
        {
            Action handler = BackRequested;
            if (handler != null) handler();
        }

        private void RequestProfileConfig()
        {
            Action handler = ProfileConfigRequested;
            if (handler != null) handler();
        }

        private void RequestPowerWall()
        {
            Action handler = PowerWallRequested;
            if (handler != null) handler();
        }
    }
}
