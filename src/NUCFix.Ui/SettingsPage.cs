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
            public Grid HotkeyHost;
            public string Live = "";
            public string Staged = "";
            public bool Supported;
            public bool Known;
            public bool Enabled = true;
            public string LockNote = "";
            public string RenderKey = "";
            public string HotkeyError = "";
            public HotkeyBox Hotkey;
        }

        private TextBlock _title;
        private TextBlock _summary;
        private StackPanel _rowsPanel;
        private TextBlock _status;
        private Button _applyButton;
        private Border _powerWallStripHost;
        private TextBlock[] _powerWallModeLabels;
        private TextBlock[] _powerWallModeValues;
        private TextBlock _batPowerValue;
        private TextBlock _batPercentValue;
        private TextBlock _batCyclesValue;
        private TextBlock _batStateValue;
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
        private string _pendingHotkeyEnabled = "";
        private string _pendingHotkeyProfileNext = "";
        private string _pendingHotkeyBenchmark = "";

        public event Action<List<KeyValuePair<string, string>>> ApplyRequested;
        public event Action BackRequested;
        public event Action ProfileConfigRequested;
        public event Action PowerWallRequested;

        public FrameworkElement Root { get; private set; }
        public string CurrentGroup { get; private set; }
        public int RowCount { get { return _rows.Count; } }
        public Button ApplyButton { get { return _applyButton; } }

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

        public string RowNote(int index)
        {
            return _rows[index].Note.Text;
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
            row.HotkeyError = "";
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

        public bool HasPendingNumLock()
        {
            return _pendingNumLock.Length > 0;
        }

        public bool HasPendingFullscreen()
        {
            return _pendingFullscreen.Length > 0;
        }

        public bool HasPendingHotkeys()
        {
            return _pendingHotkeyEnabled.Length > 0 || _pendingHotkeyProfileNext.Length > 0
                || _pendingHotkeyBenchmark.Length > 0;
        }

        public void DiscardPendingLocalPreferences()
        {
            if (_pendingNumLock.Length > 0) RemoveStaged("numLock");
            _pendingNumLock = "";
            _pendingFullscreen = "";
            _pendingHotkeyEnabled = "";
            _pendingHotkeyProfileNext = "";
            _pendingHotkeyBenchmark = "";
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
                if (SelectValue(item, HotkeySpec.Off) && row != null && row.Hotkey != null)
                    row.Hotkey.Binding = row.Spec.Labeler(HotkeySpec.Off);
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
                if (row != null)
                {
                    string restored = StagedValue(item).Length > 0 ? StagedValue(item) : LiveValue(item);
                    if (row.Hotkey != null) row.Hotkey.Binding = row.Spec.Labeler(restored);
                    row.HotkeyError = note;
                    UpdateRows();
                }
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
            card.Padding = new Thickness(20, 16, 20, 16);
            card.SnapsToDevicePixels = true;

            Grid cardGrid = new Grid();
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            DockPanel header = new DockPanel();
            header.LastChildFill = false;
            _title = new TextBlock();
            _title.FontSize = 18;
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
            _powerWallStripHost = null;
            _powerWallModeLabels = null;
            _powerWallModeValues = null;
            _batPowerValue = null;
            _batPercentValue = null;
            _batCyclesValue = null;
            _batStateValue = null;

            if (CurrentGroup == "shortcuts")
            {
                // Two halves: key switches on the left; OSD + global hotkeys stacked on the right.
                // Rows are added in exact 0..8 order so index-based callers stay stable.
                Grid halves = new Grid();
                halves.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                halves.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                StackPanel keysBody = new StackPanel();
                keysBody.Children.Add(CreateSectionHeader("按键与开关"));
                AddShortcutRows(new string[] { "keyWinLock", "keyFnLock", "numLock", "keyTouchpadLock" }, keysBody, 120);
                Border keysCard = Theme.SubtleCard(keysBody);
                keysCard.Margin = new Thickness(0, 0, 6, 0);
                keysCard.VerticalAlignment = VerticalAlignment.Top;
                Grid.SetColumn(keysCard, 0);
                halves.Children.Add(keysCard);

                StackPanel right = new StackPanel();
                right.Margin = new Thickness(6, 0, 0, 0);

                StackPanel osdBody = new StackPanel();
                osdBody.Children.Add(CreateSectionHeader("屏显提示（OSD）"));
                AddShortcutRows(new string[] { "keyOsd", "osdFullscreen" }, osdBody, 120);
                Border osdCard = Theme.SubtleCard(osdBody);
                osdCard.Margin = new Thickness(0, 0, 0, 10);
                right.Children.Add(osdCard);

                StackPanel hotkeyBody = new StackPanel();
                hotkeyBody.Children.Add(CreateSectionHeader("全局快捷键"));
                AddShortcutRows(new string[] { "hotkeyEnabled", "hotkeyProfileNext", "hotkeyBenchmark" }, hotkeyBody, 120);
                TextBlock hotkeyHint = new TextBlock();
                hotkeyHint.Text = "点击输入框按下组合键录入 · Esc 取消 · Backspace 清空";
                hotkeyHint.FontSize = 11;
                hotkeyHint.Foreground = Theme.Muted;
                hotkeyHint.TextWrapping = TextWrapping.Wrap;
                hotkeyHint.Margin = new Thickness(0, 8, 0, 0);
                hotkeyBody.Children.Add(hotkeyHint);
                Border hotkeyCard = Theme.SubtleCard(hotkeyBody);
                right.Children.Add(hotkeyCard);

                Grid.SetColumn(right, 1);
                halves.Children.Add(right);
                _rowsPanel.Children.Add(halves);
            }
            else if (CurrentGroup == "performance")
            {
                StackPanel perfBody = new StackPanel();
                perfBody.Children.Add(CreateSectionHeader("性能与功耗"));
                StackPanel whisperBody = new StackPanel();
                whisperBody.Children.Add(CreateSectionHeader("NVIDIA Whisper"));
                int perfCount = 0;
                int whisperCount = 0;

                for (int i = 0; i < ControlSpec.All.Length; i++)
                {
                    ControlSpec spec = ControlSpec.All[i];
                    if (spec.Group != CurrentGroup) continue;
                    if (FindCatalogItem(spec.Item) == null) continue;
                    bool isWhisper = spec.Item == "whisperMode" || spec.Item == "whisperFps";
                    if (isWhisper)
                    {
                        if (whisperCount > 0) whisperBody.Children.Add(CreateRowDivider(6));
                        AddRow(spec, whisperBody, 180);
                        whisperCount++;
                    }
                    else
                    {
                        if (perfCount > 0) perfBody.Children.Add(CreateRowDivider(6));
                        AddRow(spec, perfBody, 180);
                        perfCount++;
                    }
                }

                if (perfCount > 0)
                {
                    Border perfCard = Theme.SubtleCard(perfBody);
                    perfCard.Margin = new Thickness(0, 0, 0, whisperCount > 0 ? 10 : 0);
                    _rowsPanel.Children.Add(perfCard);
                }
                if (whisperCount > 0)
                {
                    Border whisperCard = Theme.SubtleCard(whisperBody);
                    _rowsPanel.Children.Add(whisperCard);
                }
            }
            else if (CurrentGroup == "battery")
            {
                _rowsPanel.Children.Add(BuildBatteryOverviewCard());

                StackPanel policyBody = new StackPanel();
                policyBody.Children.Add(CreateSectionHeader("充电上限策略"));
                int count = 0;
                for (int i = 0; i < ControlSpec.All.Length; i++)
                {
                    ControlSpec spec = ControlSpec.All[i];
                    if (spec.Group != CurrentGroup) continue;
                    if (FindCatalogItem(spec.Item) == null) continue;
                    if (count > 0) policyBody.Children.Add(CreateRowDivider(8));
                    AddRow(spec, policyBody, 180);
                    count++;
                }
                if (count > 0)
                {
                    Border policyCard = Theme.SubtleCard(policyBody);
                    policyCard.Margin = new Thickness(0, 0, 0, 10);
                    _rowsPanel.Children.Add(policyCard);
                }

                _rowsPanel.Children.Add(BuildBatteryGuideCard());
            }
            else
            {
                int count = 0;
                for (int i = 0; i < ControlSpec.All.Length; i++)
                {
                    ControlSpec spec = ControlSpec.All[i];
                    if (spec.Group != CurrentGroup) continue;
                    if (FindCatalogItem(spec.Item) == null) continue;
                    if (count > 0) _rowsPanel.Children.Add(CreateRowDivider(8));
                    AddRow(spec, _rowsPanel, 180);
                    count++;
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
                note.Margin = new Thickness(0, 8, 0, 0);
                _rowsPanel.Children.Add(note);
            }
        }

        private static TextBlock CreateSectionHeader(string text)
        {
            TextBlock header = new TextBlock();
            header.Text = text;
            header.FontSize = 13;
            header.FontWeight = FontWeights.Bold;
            header.Foreground = Theme.Ink;
            header.Margin = new Thickness(0, 0, 0, 8);
            return header;
        }

        private static Border CreateRowDivider(double verticalMargin)
        {
            Border divider = new Border();
            divider.Height = 1;
            divider.Background = Theme.LineSubtle;
            divider.Margin = new Thickness(0, verticalMargin, 0, verticalMargin);
            return divider;
        }

        private Border BuildBatteryOverviewCard()
        {
            StackPanel body = new StackPanel();
            body.Children.Add(CreateSectionHeader("实时状态"));

            Grid grid = new Grid();
            for (int i = 0; i < 4; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            AddOverviewMetric(grid, 0, "当前电源", false, out _batPowerValue);
            AddOverviewMetric(grid, 1, "当前电量", true, out _batPercentValue);
            AddOverviewMetric(grid, 2, "循环次数", true, out _batCyclesValue);
            AddOverviewMetric(grid, 3, "电池状态", false, out _batStateValue);

            body.Children.Add(grid);
            Border card = Theme.SubtleCard(body);
            card.Margin = new Thickness(0, 0, 0, 10);
            return card;
        }

        private static void AddOverviewMetric(Grid grid, int column, string caption, bool mono, out TextBlock value)
        {
            Border cell = new Border();
            if (column > 0)
            {
                cell.BorderBrush = Theme.LineSubtle;
                cell.BorderThickness = new Thickness(1, 0, 0, 0);
                cell.Padding = new Thickness(14, 0, 0, 0);
            }

            StackPanel stack = new StackPanel();
            TextBlock label = new TextBlock();
            label.Text = caption;
            label.FontSize = 11;
            label.Foreground = Theme.Muted;
            stack.Children.Add(label);

            value = new TextBlock();
            value.Text = "—";
            value.FontSize = 14;
            value.FontWeight = FontWeights.Bold;
            value.Foreground = Theme.Ink;
            if (mono) value.FontFamily = Theme.MonoFont;
            value.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(value);

            cell.Child = stack;
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }

        private static Border BuildBatteryGuideCard()
        {
            Grid grid = new Grid();
            for (int i = 0; i < 3; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            AddGuideColumn(grid, 0, "65% · 长期插电", "最大限度减缓锂电池高电量老化，适合固定桌面外接电源使用。");
            AddGuideColumn(grid, 1, "自定义（70% / 80% / 90%）", "按需设定充电上限，在日常续航与电池寿命之间灵活平衡。");
            AddGuideColumn(grid, 2, "100% · 满电模式", "充满至 100%，适合外出携带与无电源环境获取完整续航。");

            Border card = Theme.SubtleCard(grid);
            card.Margin = new Thickness(0);
            return card;
        }

        private static void AddGuideColumn(Grid grid, int column, string title, string body)
        {
            Border cell = new Border();
            if (column > 0)
            {
                cell.BorderBrush = Theme.LineSubtle;
                cell.BorderThickness = new Thickness(1, 0, 0, 0);
                cell.Padding = new Thickness(14, 0, 0, 0);
            }
            else
            {
                cell.Padding = new Thickness(0, 0, 12, 0);
            }
            if (column == 1) cell.Padding = new Thickness(14, 0, 12, 0);

            StackPanel stack = new StackPanel();
            TextBlock heading = new TextBlock();
            heading.Text = title;
            heading.FontSize = 12;
            heading.FontWeight = FontWeights.Bold;
            heading.Foreground = Theme.Ink;
            stack.Children.Add(heading);

            TextBlock desc = new TextBlock();
            desc.Text = body;
            desc.FontSize = 11;
            desc.Foreground = Theme.Muted;
            desc.TextWrapping = TextWrapping.Wrap;
            desc.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(desc);

            cell.Child = stack;
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }

        private void AddShortcutRows(string[] order, Panel target, double labelWidth)
        {
            int added = 0;
            for (int i = 0; i < order.Length; i++)
            {
                ControlSpec spec = ControlSpec.Find(order[i]);
                if (spec == null) continue;
                bool local = spec == ControlSpec.NumLockPreference || spec == ControlSpec.FullscreenPreference
                    || spec == ControlSpec.HotkeyEnabledPreference
                    || spec == ControlSpec.HotkeyProfileNextSpec || spec == ControlSpec.HotkeyBenchmarkSpec;
                if (!local && FindCatalogItem(spec.Item) == null) continue;
                if (added > 0) target.Children.Add(CreateRowDivider(7));
                AddRow(spec, target, labelWidth);
                added++;
            }
        }

        private RowView AddRow(ControlSpec spec, Panel target, double labelWidth)
        {
            RowView row = new RowView();
            row.Spec = spec;

            Grid rowGrid = new Grid();
            rowGrid.Margin = new Thickness(0);
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Current = new TextBlock();
            row.Current.FontSize = 11;
            row.Current.Foreground = Theme.Muted;
            row.Current.TextWrapping = TextWrapping.Wrap;
            row.Current.Margin = new Thickness(0, 2, 0, 0);
            row.Current.Visibility = Visibility.Collapsed;

            row.Note = new TextBlock();
            row.Note.FontSize = 11;
            row.Note.Foreground = Theme.Muted;
            row.Note.TextWrapping = TextWrapping.Wrap;
            row.Note.Margin = new Thickness(0, 2, 0, 0);
            row.Note.Visibility = Visibility.Collapsed;

            row.Options = new WrapPanel();

            if (spec.Item == "cpuPower")
            {
                rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                TextBlock wallLabel = new TextBlock();
                wallLabel.Text = spec.Label;
                wallLabel.FontSize = 13;
                wallLabel.Foreground = Theme.Ink;
                wallLabel.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(wallLabel, 0);
                Grid.SetColumn(wallLabel, 0);
                rowGrid.Children.Add(wallLabel);

                row.Options.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(row.Options, 0);
                Grid.SetColumn(row.Options, 1);
                rowGrid.Children.Add(row.Options);

                StackPanel wallSummaryHost = new StackPanel();
                wallSummaryHost.Margin = new Thickness(0, 8, 0, 0);
                _powerWallStripHost = BuildPowerWallStrip();
                wallSummaryHost.Children.Add(_powerWallStripHost);
                row.Current.Margin = new Thickness(0);
                wallSummaryHost.Children.Add(row.Current);
                Grid.SetRow(wallSummaryHost, 1);
                Grid.SetColumnSpan(wallSummaryHost, 2);
                rowGrid.Children.Add(wallSummaryHost);

                Grid.SetRow(row.Note, 2);
                Grid.SetColumnSpan(row.Note, 2);
                row.Note.Margin = new Thickness(0, 4, 0, 0);
                rowGrid.Children.Add(row.Note);
            }
            else
            {
                StackPanel left = new StackPanel();
                left.VerticalAlignment = VerticalAlignment.Center;
                left.Margin = new Thickness(0, 0, 10, 0);
                TextBlock label = new TextBlock();
                label.Text = spec.Label;
                label.FontSize = 13;
                label.Foreground = Theme.Ink;
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                left.Children.Add(label);
                left.Children.Add(row.Current);
                left.Children.Add(row.Note);
                Grid.SetColumn(left, 0);
                rowGrid.Children.Add(left);

                if (spec.Item == "hotkeyProfileNext" || spec.Item == "hotkeyBenchmark")
                {
                    row.HotkeyHost = new Grid();
                    row.HotkeyHost.VerticalAlignment = VerticalAlignment.Center;
                    row.HotkeyHost.ColumnDefinitions.Add(new ColumnDefinition
                    {
                        Width = new GridLength(1, GridUnitType.Star),
                        MaxWidth = 220
                    });
                    Grid.SetColumn(row.HotkeyHost, 1);
                    rowGrid.Children.Add(row.HotkeyHost);
                }
                else
                {
                    row.Options.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(row.Options, 1);
                    rowGrid.Children.Add(row.Options);
                }
            }

            target.Children.Add(rowGrid);
            _rows.Add(row);
            return row;
        }

        private Border BuildPowerWallStrip()
        {
            Grid strip = new Grid();
            _powerWallModeLabels = new TextBlock[4];
            _powerWallModeValues = new TextBlock[4];
            string[] titles = new string[] { "狂暴", "性能", "平衡", "省电" };

            for (int i = 0; i < 4; i++)
            {
                strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Border cell = new Border();
                if (i > 0)
                {
                    cell.BorderBrush = Theme.LineSubtle;
                    cell.BorderThickness = new Thickness(1, 0, 0, 0);
                    cell.Padding = new Thickness(10, 0, 0, 0);
                }

                StackPanel line = new StackPanel();
                line.Orientation = Orientation.Horizontal;
                line.VerticalAlignment = VerticalAlignment.Center;

                TextBlock modeLabel = new TextBlock();
                modeLabel.Text = titles[i];
                modeLabel.FontSize = 11;
                modeLabel.FontWeight = FontWeights.Bold;
                modeLabel.Foreground = Theme.Ink;
                modeLabel.VerticalAlignment = VerticalAlignment.Center;
                line.Children.Add(modeLabel);
                _powerWallModeLabels[i] = modeLabel;

                TextBlock values = new TextBlock();
                values.Text = "—";
                values.FontFamily = Theme.MonoFont;
                values.FontSize = 11;
                values.Foreground = Theme.Muted;
                values.Margin = new Thickness(6, 0, 0, 0);
                values.VerticalAlignment = VerticalAlignment.Center;
                values.TextTrimming = TextTrimming.CharacterEllipsis;
                line.Children.Add(values);
                _powerWallModeValues[i] = values;

                cell.Child = line;
                Grid.SetColumn(cell, i);
                strip.Children.Add(cell);
            }

            Border host = new Border();
            host.Background = Theme.White;
            host.BorderBrush = Theme.LineSubtle;
            host.BorderThickness = new Thickness(1);
            host.Padding = new Thickness(10, 6, 10, 6);
            host.SnapsToDevicePixels = true;
            host.Child = strip;
            return host;
        }

        private void UpdatePowerWallStrip(bool known)
        {
            if (_powerWallStripHost == null || _powerWallModeLabels == null || _powerWallModeValues == null) return;
            if (!known || _snapshot == null)
            {
                _powerWallStripHost.Visibility = Visibility.Collapsed;
                return;
            }

            string[] order = new string[] { "Benchmark", "Performance", "Balanced", "BatterySaver" };
            bool benchmarkOn = UiState.GetBool(_snapshot, "benchmarkModeKnown") && UiState.GetBool(_snapshot, "benchmarkMode");
            string activeProfile = UiState.GetString(_snapshot, "profile");
            Dictionary<string, int> cpuPl1 = ReadPowerWallField("cpuPower", "pl1");
            Dictionary<string, int> gpuTgp = ReadPowerWallField("gpuPower", "tgp");

            for (int i = 0; i < order.Length; i++)
            {
                string mode = order[i];
                bool isActive = (benchmarkOn && mode == "Benchmark") || (!benchmarkOn && activeProfile == mode);
                _powerWallModeLabels[i].Foreground = isActive ? Theme.Green : Theme.Ink;
                int pl1;
                int tgp;
                if (cpuPl1.TryGetValue(mode, out pl1) && gpuTgp.TryGetValue(mode, out tgp))
                {
                    _powerWallModeValues[i].Text = "C:" + pl1.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + " G:" + UiState.TgpNumber(tgp) + "W";
                }
                else
                {
                    _powerWallModeValues[i].Text = "—";
                }
            }
            _powerWallStripHost.Visibility = Visibility.Visible;
        }

        private Dictionary<string, int> ReadPowerWallField(string listKey, string valueKey)
        {
            Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.Ordinal);
            if (_snapshot == null) return map;
            object raw;
            if (!_snapshot.TryGetValue(listKey, out raw)) return map;
            System.Collections.IList list = raw as System.Collections.IList;
            if (list == null) return map;
            for (int i = 0; i < list.Count; i++)
            {
                Dictionary<string, object> entry = list[i] as Dictionary<string, object>;
                if (entry == null) continue;
                string mode = UiState.GetString(entry, "mode");
                if (mode.Length == 0) continue;
                map[mode] = UiState.GetInt(entry, valueKey);
            }
            return map;
        }

        private void UpdateBatteryOverview()
        {
            if (_batPowerValue == null) return;
            _batPowerValue.Text = UiState.PowerText(_snapshot);
            Dictionary<string, string> bat = UiState.MetricFields(_snapshot, "Battery");
            _batPercentValue.Text = UiState.FieldText(bat, "Percent", "%");
            _batCyclesValue.Text = UiState.FieldText(bat, "CycleCount", "次");
            string state = UiState.BatteryStateText(bat);
            _batStateValue.Text = state;
            _batStateValue.Foreground = state == "正常" ? Theme.Green : (state == "异常" ? Theme.Red : Theme.Ink);
        }

        private void UpdateRows()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                RowView row = _rows[i];
                CatalogItem catalogItem = FindCatalogItem(row.Spec.Item);
                row.Supported = catalogItem != null && catalogItem.TakenOver &&
                    (string.IsNullOrEmpty(catalogItem.Feature) ? _connected : _features.Contains(catalogItem.Feature));
                if (row.Spec.Item == "numLock" || row.Spec.Item == "osdFullscreen"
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
            bool benchmarkSelected = SelectedValue("benchmarkMode") == "true";
            bool benchmarkBlocksConflict = benchmarkLive || benchmarkSelected;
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
                    if (!benchmarkLive && !benchmarkSelected && (whisperOn || passiveOn))
                    {
                        row.Enabled = false;
                        row.LockNote = whisperOn ? "请先关闭 NVIDIA Whisper Mode" : "请先关闭被动散热";
                    }
                }
                else if (row.Spec.Item == "profile")
                {
                    if (benchmarkLive)
                    {
                        row.Enabled = false;
                        row.LockNote = "狂暴模式已开启";
                    }
                }
                else if (row.Spec.Item == "passiveCooling" || row.Spec.Item == "whisperMode")
                {
                    if (benchmarkBlocksConflict)
                    {
                        row.Enabled = false;
                        row.LockNote = benchmarkLive ? "狂暴模式已开启" : "已暂存开启狂暴模式";
                    }
                }
                else if (row.Spec.Item == "whisperFps")
                {
                    if (benchmarkBlocksConflict)
                    {
                        row.Enabled = false;
                        row.LockNote = benchmarkLive ? "狂暴模式已开启" : "已暂存开启狂暴模式";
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
                    row.LockNote = "选择「自定义」后可调";
                }

                string currentPrefix = row.Spec.Item == "batteryChargeLimit" ? "存档：" : "当前：";
                if (row.Spec.Item == "cpuPower")
                {
                    // Four aligned mode lines kept on RowCurrent for self-tests; visually rendered
                    // as a compact single-row 4-column strip when known.
                    row.Current.Text = row.Known ? "当前：\n" + row.Spec.Labeler(row.Live) : "当前：—";
                    UpdatePowerWallStrip(row.Known);
                    row.Current.Visibility = row.Known ? Visibility.Collapsed : Visibility.Visible;
                }
                else
                {
                    row.Current.Text = currentPrefix + (row.Known ? row.Spec.Labeler(row.Live) : "—");
                    bool isHotkey = row.Spec.Item == "hotkeyProfileNext" || row.Spec.Item == "hotkeyBenchmark";
                    bool liveMatchesControl = isHotkey
                        ? row.Known
                        : (row.Spec.Values.Length > 0 && Array.IndexOf(row.Spec.Values, row.Live) >= 0);
                    bool hideDuplicateCurrent = row.Known && row.Staged.Length == 0 && liveMatchesControl;
                    row.Current.Visibility = hideDuplicateCurrent ? Visibility.Collapsed : Visibility.Visible;
                }

                row.Note.Foreground = Theme.Muted;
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
                else if (!string.IsNullOrEmpty(row.HotkeyError))
                {
                    row.Note.Text = row.HotkeyError;
                    row.Note.Foreground = Theme.Red;
                }
                else if (row.Spec.Item == "benchmarkMode" && benchmarkSelected && !benchmarkLive
                    && (whisperOn || passiveOn))
                {
                    row.Note.Text = whisperOn
                        ? "待应用：开（NVIDIA Whisper Mode 已开启，请点「关」取消暂存）"
                        : "待应用：开（被动散热已开启，请点「关」取消暂存）";
                    row.Note.Foreground = Theme.Red;
                }
                else if (row.Staged.Length > 0)
                {
                    row.Note.Text = "待应用：" + row.Spec.Labeler(row.Staged);
                    row.Note.Foreground = Theme.Amber;
                }
                else
                {
                    row.Note.Text = "";
                }
                row.Note.Visibility = string.IsNullOrEmpty(row.Note.Text) ? Visibility.Collapsed : Visibility.Visible;

                string selected = row.Staged.Length > 0 ? row.Staged : row.Live;
                string renderKey = (row.Supported ? "1" : "0") + (row.Known ? "1" : "0") +
                    (row.Enabled ? "1" : "0") + (_applying ? "1" : "0") + "|" + selected;
                if (renderKey != row.RenderKey)
                {
                    row.RenderKey = renderKey;
                    RenderOptions(row);
                }
            }

            if (CurrentGroup == "battery") UpdateBatteryOverview();
            UpdateStatus();
        }

        private void RenderOptions(RowView row)
        {
            string selected = row.Staged.Length > 0 ? row.Staged : row.Live;
            if (row.Spec.Item == "hotkeyProfileNext" || row.Spec.Item == "hotkeyBenchmark")
            {
                // Reuse the box: recreating it on every render would drop focus mid-capture.
                if (row.Hotkey == null)
                {
                    row.Hotkey = new HotkeyBox();
                    row.Hotkey.Width = double.NaN;
                    row.Hotkey.MinWidth = 150;
                    row.Hotkey.MaxWidth = 220;
                    row.Hotkey.MinHeight = 30;
                    row.Hotkey.Padding = new Thickness(8, 5, 8, 5);
                    row.Hotkey.HorizontalAlignment = HorizontalAlignment.Stretch;
                    row.Hotkey.VerticalContentAlignment = VerticalAlignment.Center;
                    string captured = row.Spec.Item;
                    row.Hotkey.Captured += delegate(string text) { OnHotkeyCaptured(captured, text); };
                    AutomationProperties.SetAutomationId(row.Hotkey, "Setting." + captured);
                }
                row.Hotkey.Binding = row.Spec.Labeler(selected);
                row.Hotkey.IsEnabled = row.Enabled;
                if (row.HotkeyHost != null && !row.HotkeyHost.Children.Contains(row.Hotkey))
                {
                    row.HotkeyHost.Children.Clear();
                    Grid.SetColumn(row.Hotkey, 0);
                    row.HotkeyHost.Children.Add(row.Hotkey);
                }
                return;
            }

            row.Options.Children.Clear();
            string[] values = row.Spec.Values;
            bool compact = CurrentGroup == "shortcuts";
            bool hasTrailingAction = row.Spec.Item == "profile";
            for (int i = 0; i < values.Length; i++)
            {
                string value = values[i];
                string item = row.Spec.Item;
                bool isSelected = value == selected;
                Button option = Theme.OptionButton(row.Spec.Labeler(value), delegate { SelectValue(item, value); });
                Theme.SetOptionSelected(option, isSelected);
                option.MinWidth = compact ? 68 : 76;
                option.Margin = (i == values.Length - 1 && !hasTrailingAction)
                    ? new Thickness(0)
                    : new Thickness(0, 0, 8, 0);
                option.IsEnabled = row.Enabled;
                AutomationProperties.SetAutomationId(option, "Setting." + item + "." + value);
                row.Options.Children.Add(option);
            }

            if (row.Spec.Item == "profile")
            {
                Button config = Theme.BarButton("配置 ›", delegate { RequestProfileConfig(); });
                config.MinWidth = 76;
                config.MinHeight = 30;
                config.Padding = new Thickness(12, 0, 12, 0);
                config.Margin = new Thickness(4, 0, 0, 0);
                config.IsEnabled = row.Enabled;
                AutomationProperties.SetAutomationId(config, "Setting.profile.Config");
                row.Options.Children.Add(config);
            }

            if (row.Spec.Item == "cpuPower" || row.Spec.Item == "gpuPower")
            {
                Button wall = Theme.BarButton("配置 ›", delegate { RequestPowerWall(); });
                wall.MinWidth = 76;
                wall.MinHeight = 30;
                wall.Padding = new Thickness(12, 0, 12, 0);
                wall.Margin = new Thickness(0);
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
            _pendingHotkeyEnabled = StagedValue("hotkeyEnabled");
            _pendingHotkeyProfileNext = StagedValue("hotkeyProfileNext");
            _pendingHotkeyBenchmark = StagedValue("hotkeyBenchmark");
            // Local preferences are captured before the clear below, like the fullscreen flag.
            if (changes.Count == 0 && _pendingNumLock.Length == 0 && _pendingFullscreen.Length == 0
                && _pendingHotkeyEnabled.Length == 0 && _pendingHotkeyProfileNext.Length == 0
                && _pendingHotkeyBenchmark.Length == 0) return;

            _applying = true;
            _progressText = "正在应用…";
            _staged.Clear();
            for (int i = 0; i < _rows.Count; i++)
            {
                _rows[i].HotkeyError = "";
                _rows[i].RenderKey = "";
            }
            UpdateRows();
            _applyButton.IsEnabled = false;
            _status.Text = _progressText;

            Action<List<KeyValuePair<string, string>>> handler = ApplyRequested;
            if (handler != null) handler(changes);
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
