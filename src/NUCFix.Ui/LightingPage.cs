using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NUCFix.Ui
{
    // Single-zone keyboard lighting: whole-keyboard switch, one color for the whole keyboard,
    // and separate AC/DC brightness. The vendor service switches the active brightness side
    // itself when the power source changes; this page only labels which side is active.
    internal sealed class LightingPage : IWriteProgress
    {
        private sealed class PaletteColor
        {
            public readonly string Hex;
            public readonly string Label;

            public PaletteColor(string hex, string label)
            {
                Hex = hex;
                Label = label;
            }
        }

        private static readonly PaletteColor[] Palette = new PaletteColor[]
        {
            new PaletteColor("FF0000", "红"),
            new PaletteColor("FFA500", "橙"),
            new PaletteColor("FFB200", "黄（硬件上限）"),
            new PaletteColor("008000", "绿"),
            new PaletteColor("0000FF", "蓝"),
            new PaletteColor("4B0082", "紫"),
            new PaletteColor("EE82EE", "粉")
        };

        private sealed class RowView
        {
            public string Item;
            public string Label;
            public TextBlock Current;
            public TextBlock Note;
            public string Live = "";
            public string Staged = "";
            public bool Known;
            public bool Supported;
            public bool Enabled = true;
            public string LockNote = "";
        }

        private TextBlock _title;
        private TextBlock _powerText;
        private StackPanel _rowsPanel;
        private ScrollViewer _scroll;
        private TextBlock _status;
        private Button _applyButton;
        private readonly List<RowView> _rows = new List<RowView>();
        private readonly Dictionary<string, Button> _enabledButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _paletteButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private TextBox _colorInput;
        private TextBlock _colorInputNote;
        private Border _colorPreview;
        private Slider _acSlider;
        private Slider _dcSlider;
        private TextBlock _acValue;
        private TextBlock _dcValue;

        private Dictionary<string, object> _snapshot;
        private bool _connected;
        private bool _supported;
        private bool _applying;
        private string _progressText = "";
        private bool _syncing;
        private bool _syncingColorInput;

        private bool _enabledKnown;
        private bool _colorKnown;
        private bool _brightnessKnown;
        private bool _idleKnown;
        private bool _powerPluggedIn;
        private bool _powerKnown;
        private string _liveEnabled = "";
        private string _selectedColor = "";
        private int _liveAc = -1;
        private int _liveDc = -1;
        private string _liveIdleAc = "";
        private string _liveIdleDc = "";
        private string _stagedEnabled = "";
        private string _stagedColor = "";
        private int _stagedAc = -1;
        private int _stagedDc = -1;
        private string _stagedIdleAc = "";
        private string _stagedIdleDc = "";
        private readonly Dictionary<string, Button> _idleAcButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _idleDcButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private TextBlock _colorHint;

        private bool _lightbarSupported;
        private bool _lightbarProfileKnown;
        private bool _lightbarIdleKnown;
        private string _liveLightbarAc = "";
        private string _liveLightbarDc = "";
        private string _liveLightbarEffectAc = "";
        private string _liveLightbarEffectDc = "";
        private bool _liveLightbarBreathing;
        private string _liveLightbarIdleAc = "";
        private string _liveLightbarIdleDc = "";
        private string _lastLightbarAc = "";
        private string _lastLightbarDc = "";
        private string _liveLightbarLastEffectAc = "";
        private string _liveLightbarLastEffectDc = "";
        private string _stagedLightbarAc = "";
        private string _stagedLightbarDc = "";
        private string _stagedLightbarEffectAc = "";
        private string _stagedLightbarEffectDc = "";
        private string _stagedLightbarBreathing = "";
        private string _stagedLightbarIdleAc = "";
        private string _stagedLightbarIdleDc = "";
        private readonly Dictionary<string, Button> _lightbarAcButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _lightbarDcButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _lightbarEffectAcButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _lightbarEffectDcButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _lightbarBreathingButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _lightbarIdleAcButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _lightbarIdleDcButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Slider[] _lightbarAcSliders = new Slider[3];
        private readonly Slider[] _lightbarDcSliders = new Slider[3];
        private readonly TextBlock[] _lightbarAcValues = new TextBlock[3];
        private readonly TextBlock[] _lightbarDcValues = new TextBlock[3];
        private readonly Border[] _lightbarSwatches = new Border[2];
        private TextBlock _kbAcActiveBadge;
        private TextBlock _kbDcActiveBadge;
        private TextBlock _lbAcActiveBadge;
        private TextBlock _lbDcActiveBadge;

        public event Action<List<KeyValuePair<string, string>>> ApplyRequested;
        public event Action BackRequested;

        public FrameworkElement Root { get; private set; }
        public Button ApplyButton { get { return _applyButton; } }

        public LightingPage()
        {
            BuildLayout();
        }

        public int RowCount { get { return _rows.Count; } }

        public string RowLabel(int index)
        {
            return _rows[index].Label;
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
            TextBlock current = _rows[index].Current;
            if (current.Inlines.Count == 0) return current.Text;
            StringBuilder combined = new StringBuilder();
            foreach (Inline inline in current.Inlines) combined.Append(((Run)inline).Text);
            return combined.ToString();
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

        public string PowerText { get { return _powerText.Text; } }
        public string StagedEnabled { get { return _stagedEnabled; } }
        public string StagedColor { get { return _stagedColor; } }
        public int StagedBrightnessAc { get { return _stagedAc; } }
        public int StagedBrightnessDc { get { return _stagedDc; } }
        public string SelectedColor { get { return _selectedColor; } }
        public string StagedIdleTimerAc { get { return _stagedIdleAc; } }
        public string StagedIdleTimerDc { get { return _stagedIdleDc; } }
        public string ColorInputText { get { return _colorInput.Text; } }
        public string ColorInputNote { get { return _colorInputNote.Text; } }
        public string StagedLightbarColorAc { get { return _stagedLightbarAc; } }
        public string StagedLightbarColorDc { get { return _stagedLightbarDc; } }
        public string StagedLightbarEffectAc { get { return _stagedLightbarEffectAc; } }
        public string StagedLightbarEffectDc { get { return _stagedLightbarEffectDc; } }
        public string StagedLightbarBreathing { get { return _stagedLightbarBreathing; } }
        public string StagedLightbarIdleTimerAc { get { return _stagedLightbarIdleAc; } }
        public string StagedLightbarIdleTimerDc { get { return _stagedLightbarIdleDc; } }
        public string LightbarSwitchAc { get { return SideSwitchState(_liveLightbarAc, _liveLightbarEffectAc); } }
        public string LightbarSwitchDc { get { return SideSwitchState(_liveLightbarDc, _liveLightbarEffectDc); } }
        public string LightbarSwitchEnabled { get { return LightbarMasterLive(); } }

        public void Show(Dictionary<string, object> snapshot, bool connected, bool supported, bool lightbarSupported)
        {
            _snapshot = snapshot;
            _connected = connected;
            _supported = supported;
            _lightbarSupported = lightbarSupported;
            _applying = false;
            _progressText = "";
            _stagedEnabled = "";
            _stagedColor = "";
            _stagedAc = -1;
            _stagedDc = -1;
            _stagedIdleAc = "";
            _stagedIdleDc = "";
            ClearLightbarStaged();
            _title.Text = "灯效";
            SetColorInputNote("");
            Refresh();
            _status.Text = "选择后点击应用更改";
            if (_scroll != null)
            {
                _scroll.Dispatcher.BeginInvoke(new Action(delegate { _scroll.ScrollToTop(); }),
                    DispatcherPriority.Background);
            }
        }

        public void Update(Dictionary<string, object> snapshot, bool connected, bool supported, bool lightbarSupported)
        {
            _snapshot = snapshot;
            _connected = connected;
            _supported = supported;
            _lightbarSupported = lightbarSupported;
            Refresh();
        }

        public bool SelectEnabled(string value)
        {
            if (!CanEditEnabled()) return false;
            string canonical = ControlSpec.CanonicalValue("keyboardLedsEnabled", value);
            if (canonical == null) return false;
            _stagedEnabled = canonical == _liveEnabled ? "" : canonical;
            Refresh();
            return true;
        }

        public bool SelectColor(string value)
        {
            if (!CanEditColor()) return false;
            string canonical = ControlSpec.CanonicalColor(value);
            if (canonical == null) return false;
            _stagedColor = canonical == _selectedColor ? "" : canonical;
            SetColorInputNote("");
            Refresh();
            return true;
        }

        public bool SelectIdleTimer(bool ac, string value)
        {
            if (!CanEditIdle()) return false;
            string item = ac ? "keyboardIdleTimerAc" : "keyboardIdleTimerDc";
            string canonical = ControlSpec.CanonicalValue(item, value);
            if (canonical == null) return false;
            string live = ac ? _liveIdleAc : _liveIdleDc;
            if (ac) _stagedIdleAc = canonical == live ? "" : canonical;
            else _stagedIdleDc = canonical == live ? "" : canonical;
            Refresh();
            return true;
        }

        public bool SetBrightness(bool ac, int value)
        {
            if (!CanEditBrightness()) return false;
            if (value < 0 || value > 100) return false;
            if (ac)
            {
                _stagedAc = value == _liveAc ? -1 : value;
            }
            else
            {
                _stagedDc = value == _liveDc ? -1 : value;
            }
            Refresh();
            return true;
        }

        // The lightbar has no power operation on the main endpoint: the vendor's own client
        // treats an all-zero Monocolor setting as extinguished. Rainbow overrides a zero color,
        // so every off write must also clear the side effect.
        public bool SelectLightbarEnabled(bool ac, string value)
        {
            if (!CanEditLightbarProfile()) return false;
            if (value != "true" && value != "false") return false;
            if (StagedSideSwitchState(ac) == value) return true;
            string target;
            string effect;
            if (value == "false")
            {
                target = "0|0|0";
                effect = "Monocolor";
            }
            else
            {
                string memory = ac ? _lastLightbarAc : _lastLightbarDc;
                target = memory.Length > 0 && memory != "0|0|0" ? memory : "100|100|100";
                string lastEffect = ac ? _liveLightbarLastEffectAc : _liveLightbarLastEffectDc;
                effect = lastEffect == "Rainbow" ? "Rainbow" : "Monocolor";
            }
            bool staged = StageLightbarColor(ac, target);
            if (!staged) return false;
            SetLightbarEffectStage(ac, effect);
            Refresh();
            return true;
        }

        public bool SelectLightbarEffect(bool ac, string value)
        {
            if (!CanEditLightbarProfile()) return false;
            string item = ac ? "lightbarEffectAc" : "lightbarEffectDc";
            string canonical = ControlSpec.CanonicalValue(item, value);
            if (canonical == null) return false;
            SetLightbarEffectStage(ac, canonical);
            Refresh();
            return true;
        }

        private void SetLightbarEffectStage(bool ac, string canonical)
        {
            string live = ac ? _liveLightbarEffectAc : _liveLightbarEffectDc;
            string staged = canonical == live ? "" : canonical;
            if (ac) _stagedLightbarEffectAc = staged;
            else _stagedLightbarEffectDc = staged;
        }

        private void ClearLightbarDetailStaged()
        {
            _stagedLightbarAc = "";
            _stagedLightbarDc = "";
            _stagedLightbarEffectAc = "";
            _stagedLightbarEffectDc = "";
            _stagedLightbarBreathing = "";
            _stagedLightbarIdleAc = "";
            _stagedLightbarIdleDc = "";
        }

        private string LightbarMasterLive()
        {
            if (!_lightbarProfileKnown) return "";
            bool on = SideSwitchState(_liveLightbarAc, _liveLightbarEffectAc) == "true"
                || SideSwitchState(_liveLightbarDc, _liveLightbarEffectDc) == "true";
            return on ? "true" : "false";
        }

        public bool SetLightbarLevel(bool ac, int channel, int value)
        {
            if (!CanEditLightbarProfile()) return false;
            if (channel < 0 || channel > 2 || value < 0 || value > 100) return false;
            string staged = ac ? _stagedLightbarAc : _stagedLightbarDc;
            string live = ac ? _liveLightbarAc : _liveLightbarDc;
            int[] levels = ParseLevels(staged.Length > 0 ? staged : live);
            levels[channel] = value;
            return StageLightbarColor(ac, levels[0].ToString(CultureInfo.InvariantCulture)
                + "|" + levels[1].ToString(CultureInfo.InvariantCulture)
                + "|" + levels[2].ToString(CultureInfo.InvariantCulture));
        }

        private bool StageLightbarColor(bool ac, string canonical)
        {
            string live = ac ? _liveLightbarAc : _liveLightbarDc;
            string staged = canonical == live ? "" : canonical;
            if (ac) _stagedLightbarAc = staged;
            else _stagedLightbarDc = staged;
            Refresh();
            return true;
        }

        public bool SelectLightbarBreathing(string value)
        {
            if (!CanEditLightbarProfile()) return false;
            string canonical = ControlSpec.CanonicalValue("lightbarBreathing", value);
            if (canonical == null) return false;
            string live = _lightbarProfileKnown ? (_liveLightbarBreathing ? "true" : "false") : "";
            _stagedLightbarBreathing = canonical == live ? "" : canonical;
            Refresh();
            return true;
        }

        public bool SelectLightbarIdleTimer(bool ac, string value)
        {
            if (!CanEditLightbarIdle()) return false;
            string item = ac ? "lightbarIdleTimerAc" : "lightbarIdleTimerDc";
            string canonical = ControlSpec.CanonicalValue(item, value);
            if (canonical == null) return false;
            string live = ac ? _liveLightbarIdleAc : _liveLightbarIdleDc;
            if (ac) _stagedLightbarIdleAc = canonical == live ? "" : canonical;
            else _stagedLightbarIdleDc = canonical == live ? "" : canonical;
            Refresh();
            return true;
        }

        private void ClearLightbarStaged()
        {
            ClearLightbarDetailStaged();
        }

        public List<KeyValuePair<string, string>> PendingChanges()
        {
            List<KeyValuePair<string, string>> changes = new List<KeyValuePair<string, string>>();

            // Turning on first lets the service reapply the profile before color/brightness
            // writes land; turning off goes last so it wins over any lighting change.
            if (_stagedEnabled == "true") changes.Add(Change("keyboardLedsEnabled", "true"));
            if (_stagedColor.Length > 0) changes.Add(Change("keyboardColor", _stagedColor));
            if (_stagedAc >= 0)
                changes.Add(Change("keyboardBrightnessAc", _stagedAc.ToString(CultureInfo.InvariantCulture)));
            if (_stagedDc >= 0)
                changes.Add(Change("keyboardBrightnessDc", _stagedDc.ToString(CultureInfo.InvariantCulture)));
            if (_stagedIdleAc.Length > 0) changes.Add(Change("keyboardIdleTimerAc", _stagedIdleAc));
            if (_stagedIdleDc.Length > 0) changes.Add(Change("keyboardIdleTimerDc", _stagedIdleDc));
            if (_stagedEnabled == "false") changes.Add(Change("keyboardLedsEnabled", "false"));
            if (_stagedLightbarAc.Length > 0) changes.Add(Change("lightbarColorAc", _stagedLightbarAc));
            if (_stagedLightbarDc.Length > 0) changes.Add(Change("lightbarColorDc", _stagedLightbarDc));
            if (_stagedLightbarEffectAc.Length > 0) changes.Add(Change("lightbarEffectAc", _stagedLightbarEffectAc));
            if (_stagedLightbarEffectDc.Length > 0) changes.Add(Change("lightbarEffectDc", _stagedLightbarEffectDc));
            if (_stagedLightbarBreathing.Length > 0) changes.Add(Change("lightbarBreathing", _stagedLightbarBreathing));
            if (_stagedLightbarIdleAc.Length > 0) changes.Add(Change("lightbarIdleTimerAc", _stagedLightbarIdleAc));
            if (_stagedLightbarIdleDc.Length > 0) changes.Add(Change("lightbarIdleTimerDc", _stagedLightbarIdleDc));
            return changes;
        }

        public void SetApplyingProgress(int index, int total, string itemLabel)
        {
            if (!_applying) return;
            _progressText = "正在应用 " + (index + 1).ToString(CultureInfo.InvariantCulture)
                + "/" + total.ToString(CultureInfo.InvariantCulture) + "：" + itemLabel + "…";
            _status.Text = _progressText;
        }

        public void ApplyCompleted(int confirmed, int failed, bool stopped, string reason)
        {
            _applying = false;
            _progressText = "";
            _stagedEnabled = "";
            _stagedColor = "";
            _stagedAc = -1;
            _stagedDc = -1;
            _stagedIdleAc = "";
            _stagedIdleDc = "";
            ClearLightbarStaged();
            Refresh();

            string text = "已应用 " + confirmed.ToString(CultureInfo.InvariantCulture) + " 项";
            if (failed > 0) text += "，失败 " + failed.ToString(CultureInfo.InvariantCulture) + " 项";
            if (stopped && !string.IsNullOrEmpty(reason)) text += "；" + reason;
            _status.Text = text;
        }

        private static KeyValuePair<string, string> Change(string item, string value)
        {
            return new KeyValuePair<string, string>(item, value);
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
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            DockPanel header = new DockPanel();
            header.LastChildFill = false;
            header.Margin = new Thickness(0, 0, 0, 10);
            _title = new TextBlock();
            _title.FontSize = 18;
            _title.FontWeight = FontWeights.Bold;
            _title.Foreground = Theme.Ink;
            _title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_title, Dock.Left);
            header.Children.Add(_title);

            // Power source belongs to the title band, the same way the fan page carries it,
            // instead of scrolling away with the rows.
            _powerText = new TextBlock();
            _powerText.FontSize = 11;
            _powerText.Foreground = Theme.Muted;
            _powerText.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_powerText, Dock.Right);
            header.Children.Add(_powerText);

            Grid.SetRow(header, 0);
            cardGrid.Children.Add(header);

            _rowsPanel = new StackPanel();

            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            Theme.Chrome(scroll);
            scroll.Content = _rowsPanel;
            Grid.SetRow(scroll, 1);
            cardGrid.Children.Add(scroll);
            _scroll = scroll;

            card.Child = cardGrid;
            Grid.SetRow(card, 0);
            root.Children.Add(card);

            BuildRows();
            BuildFooter(root);
            Root = root;
        }

        private void BuildRows()
        {
            _rowsPanel.Children.Clear();
            _rows.Clear();

            RowView kbEnabled = NewRow("keyboardLedsEnabled", "键盘背光");
            RowView kbColor = NewRow("keyboardColor", "单区颜色");
            RowView kbBrightAc = NewRow("keyboardBrightnessAc", "外接电源亮度");
            RowView kbBrightDc = NewRow("keyboardBrightnessDc", "电池亮度");
            RowView kbIdleAc = NewRow("keyboardIdleTimerAc", "外接电源空闲熄灭");
            RowView kbIdleDc = NewRow("keyboardIdleTimerDc", "电池空闲熄灭");

            RowView lbEnabledAc = NewRow("lightbarEnabledAc", "外接电源灯条");
            RowView lbColorAc = NewRow("lightbarColorAc", "外接电源颜色");
            RowView lbEnabledDc = NewRow("lightbarEnabledDc", "电池灯条");
            RowView lbColorDc = NewRow("lightbarColorDc", "电池颜色");
            RowView lbBreathing = NewRow("lightbarBreathing", "睡眠时应用呼吸效果");
            RowView lbIdleAc = NewRow("lightbarIdleTimerAc", "灯条外接电源空闲熄灭");
            RowView lbIdleDc = NewRow("lightbarIdleTimerDc", "灯条电池空闲熄灭");

            _rows.Add(kbEnabled);
            _rows.Add(kbColor);
            _rows.Add(kbBrightAc);
            _rows.Add(kbBrightDc);
            _rows.Add(kbIdleAc);
            _rows.Add(kbIdleDc);
            _rows.Add(lbEnabledAc);
            _rows.Add(lbColorAc);
            _rows.Add(lbEnabledDc);
            _rows.Add(lbColorDc);
            _rows.Add(lbBreathing);
            _rows.Add(lbIdleAc);
            _rows.Add(lbIdleDc);

            _rowsPanel.Children.Add(BuildKeyboardCard(kbEnabled, kbColor, kbBrightAc, kbBrightDc, kbIdleAc, kbIdleDc));
            _rowsPanel.Children.Add(BuildLightbarCard(lbEnabledAc, lbColorAc, lbEnabledDc, lbColorDc, lbBreathing, lbIdleAc, lbIdleDc));
        }

        private static TextBlock CreateSectionHeader(string text, string id)
        {
            TextBlock header = new TextBlock();
            header.Text = text;
            header.FontSize = 13;
            header.FontWeight = FontWeights.Bold;
            header.Foreground = Theme.Ink;
            header.Margin = new Thickness(0, 0, 0, 8);
            AutomationProperties.SetAutomationId(header, "Lighting.Section." + id);
            return header;
        }

        private static Border CreateDivider()
        {
            Border line = new Border();
            line.Height = 1;
            line.Background = Theme.LineSubtle;
            line.Margin = new Thickness(0, 8, 0, 8);
            return line;
        }

        private static Border CreateSideSubCard(UIElement child)
        {
            Border card = new Border();
            card.Background = Theme.White;
            card.BorderBrush = Theme.LineSubtle;
            card.BorderThickness = new Thickness(1);
            card.Padding = new Thickness(12, 8, 12, 8);
            card.SnapsToDevicePixels = true;
            card.Child = child;
            return card;
        }

        private Border BuildKeyboardCard(RowView enabledRow, RowView colorRow,
            RowView brightAcRow, RowView brightDcRow, RowView idleAcRow, RowView idleDcRow)
        {
            StackPanel body = new StackPanel();
            body.Children.Add(CreateSectionHeader("键盘背光", "键盘灯"));

            Grid enabledGrid = new Grid();
            enabledGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            enabledGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock enabledLabel = new TextBlock();
            enabledLabel.Text = "整灯开关";
            enabledLabel.FontSize = 13;
            enabledLabel.Foreground = Theme.Ink;
            enabledLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(enabledLabel, 0);
            enabledGrid.Children.Add(enabledLabel);

            StackPanel enabledRight = new StackPanel();
            enabledRight.Orientation = Orientation.Horizontal;
            enabledRight.VerticalAlignment = VerticalAlignment.Center;
            Button on = Theme.OptionButton("开", delegate { SelectEnabled("true"); });
            on.MinWidth = 68;
            AutomationProperties.SetAutomationId(on, "Setting.keyboardLedsEnabled.true");
            Button off = Theme.OptionButton("关", delegate { SelectEnabled("false"); });
            off.MinWidth = 68;
            off.Margin = new Thickness(0);
            AutomationProperties.SetAutomationId(off, "Setting.keyboardLedsEnabled.false");
            _enabledButtons["true"] = on;
            _enabledButtons["false"] = off;
            enabledRight.Children.Add(on);
            enabledRight.Children.Add(off);
            enabledRow.Note.Margin = new Thickness(12, 0, 0, 0);
            enabledRow.Note.VerticalAlignment = VerticalAlignment.Center;
            enabledRight.Children.Add(enabledRow.Note);
            Grid.SetColumn(enabledRight, 1);
            enabledGrid.Children.Add(enabledRight);
            body.Children.Add(enabledGrid);

            body.Children.Add(CreateDivider());

            Grid colorGrid = new Grid();
            colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            colorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock colorLabel = new TextBlock();
            colorLabel.Text = "单区颜色";
            colorLabel.FontSize = 13;
            colorLabel.Foreground = Theme.Ink;
            colorLabel.VerticalAlignment = VerticalAlignment.Top;
            colorLabel.Margin = new Thickness(0, 5, 0, 0);
            Grid.SetColumn(colorLabel, 0);
            colorGrid.Children.Add(colorLabel);

            StackPanel colorStack = new StackPanel();
            WrapPanel paletteAndInput = new WrapPanel();
            paletteAndInput.VerticalAlignment = VerticalAlignment.Center;
            for (int i = 0; i < Palette.Length; i++)
            {
                PaletteColor color = Palette[i];
                Button swatch = Theme.OutlinedButton("", delegate { SelectColor(color.Hex); });
                swatch.Content = Swatch(color.Hex);
                swatch.MinWidth = 36;
                swatch.MinHeight = 28;
                swatch.Padding = new Thickness(4);
                swatch.Margin = new Thickness(0, 0, 6, 4);
                ToolTip swatchTip = new ToolTip();
                swatchTip.Content = color.Label + " #" + color.Hex;
                swatchTip.Background = Theme.White;
                swatchTip.Foreground = Theme.Ink;
                swatchTip.BorderBrush = Theme.Line;
                swatchTip.BorderThickness = new Thickness(1);
                swatchTip.Padding = new Thickness(8, 4, 8, 4);
                swatch.ToolTip = swatchTip;
                AutomationProperties.SetAutomationId(swatch, "Setting.keyboardColor." + color.Hex);
                _paletteButtons[color.Hex] = swatch;
                paletteAndInput.Children.Add(swatch);
            }

            _colorInput = new TextBox();
            _colorInput.Width = 94;
            _colorInput.Height = 28;
            _colorInput.FontFamily = Theme.MonoFont;
            _colorInput.FontSize = 12;
            _colorInput.Padding = new Thickness(8, 3, 8, 3);
            _colorInput.Margin = new Thickness(4, 0, 6, 4);
            _colorInput.BorderBrush = Theme.Line;
            _colorInput.BorderThickness = new Thickness(1);
            _colorInput.VerticalContentAlignment = VerticalAlignment.Center;
            Theme.Chrome(_colorInput);
            _colorInput.TextChanged += OnColorInputChanged;
            _colorInput.LostKeyboardFocus += OnColorInputLostFocus;
            AutomationProperties.SetAutomationId(_colorInput, "Setting.keyboardColor.Input");
            paletteAndInput.Children.Add(_colorInput);

            _colorPreview = new Border();
            _colorPreview.Width = 28;
            _colorPreview.Height = 28;
            _colorPreview.Margin = new Thickness(0, 0, 8, 4);
            _colorPreview.BorderBrush = Theme.Line;
            _colorPreview.BorderThickness = new Thickness(1);
            _colorPreview.Background = Theme.White;
            AutomationProperties.SetAutomationId(_colorPreview, "Setting.keyboardColor.Preview");
            paletteAndInput.Children.Add(_colorPreview);

            _colorHint = new TextBlock();
            _colorHint.Text = "暖色由厂商校准，显示请求色";
            _colorHint.FontSize = 11;
            _colorHint.Foreground = Theme.Muted;
            _colorHint.VerticalAlignment = VerticalAlignment.Center;
            _colorHint.Margin = new Thickness(0, 0, 0, 4);
            paletteAndInput.Children.Add(_colorHint);

            colorStack.Children.Add(paletteAndInput);

            _colorInputNote = new TextBlock();
            _colorInputNote.FontSize = 11;
            _colorInputNote.Foreground = Theme.Red;
            _colorInputNote.Margin = new Thickness(0, 2, 0, 0);
            _colorInputNote.Visibility = Visibility.Collapsed;
            colorStack.Children.Add(_colorInputNote);

            colorRow.Note.Margin = new Thickness(0, 2, 0, 0);
            colorStack.Children.Add(colorRow.Note);

            Grid.SetColumn(colorStack, 1);
            colorGrid.Children.Add(colorStack);
            body.Children.Add(colorGrid);

            body.Children.Add(CreateDivider());

            Grid sides = new Grid();
            sides.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sides.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            sides.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border acCard = BuildKeyboardSideCard(true, brightAcRow, idleAcRow, out _kbAcActiveBadge);
            Grid.SetColumn(acCard, 0);
            sides.Children.Add(acCard);

            Border dcCard = BuildKeyboardSideCard(false, brightDcRow, idleDcRow, out _kbDcActiveBadge);
            Grid.SetColumn(dcCard, 2);
            sides.Children.Add(dcCard);

            body.Children.Add(sides);

            Border card = Theme.SubtleCard(body);
            card.Padding = new Thickness(14, 10, 14, 10);
            card.Margin = new Thickness(0, 0, 0, 10);
            return card;
        }

        private Border BuildKeyboardSideCard(bool ac, RowView brightRow, RowView idleRow, out TextBlock activeBadge)
        {
            StackPanel stack = new StackPanel();

            StackPanel titleRow = new StackPanel();
            titleRow.Orientation = Orientation.Horizontal;
            titleRow.Margin = new Thickness(0, 0, 0, 6);

            TextBlock title = new TextBlock();
            title.Text = ac ? "外接电源" : "电池";
            title.FontSize = 12;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            title.VerticalAlignment = VerticalAlignment.Center;
            titleRow.Children.Add(title);

            activeBadge = new TextBlock();
            activeBadge.Text = " · 生效中";
            activeBadge.FontSize = 11;
            activeBadge.Foreground = Theme.Green;
            activeBadge.VerticalAlignment = VerticalAlignment.Center;
            activeBadge.Visibility = Visibility.Collapsed;
            titleRow.Children.Add(activeBadge);
            stack.Children.Add(titleRow);

            Grid brightGrid = new Grid();
            brightGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            brightGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            brightGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });

            TextBlock brightLabel = new TextBlock();
            brightLabel.Text = "亮度";
            brightLabel.FontSize = 11;
            brightLabel.Foreground = Theme.Muted;
            brightLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(brightLabel, 0);
            brightGrid.Children.Add(brightLabel);

            Slider slider = new Slider();
            slider.Minimum = 0;
            slider.Maximum = 100;
            slider.SmallChange = 5;
            slider.LargeChange = 10;
            slider.TickFrequency = 5;
            slider.IsSnapToTickEnabled = false;
            slider.HorizontalAlignment = HorizontalAlignment.Stretch;
            slider.VerticalAlignment = VerticalAlignment.Center;
            slider.Margin = new Thickness(4, 2, 4, 2);
            Theme.Chrome(slider);
            slider.ValueChanged += delegate(object sender, RoutedPropertyChangedEventArgs<double> e)
            {
                if (_syncing) return;
                SetBrightness(ac, (int)Math.Round(e.NewValue));
            };
            AutomationProperties.SetAutomationId(slider,
                "Setting." + (ac ? "keyboardBrightnessAc" : "keyboardBrightnessDc") + ".Slider");
            Grid.SetColumn(slider, 1);
            brightGrid.Children.Add(slider);

            TextBlock value = new TextBlock();
            value.FontFamily = Theme.MonoFont;
            value.FontSize = 12;
            value.Foreground = Theme.Ink;
            value.TextAlignment = TextAlignment.Right;
            value.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(value,
                "Setting." + (ac ? "keyboardBrightnessAc" : "keyboardBrightnessDc") + ".Value");
            Grid.SetColumn(value, 2);
            brightGrid.Children.Add(value);

            if (ac)
            {
                _acSlider = slider;
                _acValue = value;
            }
            else
            {
                _dcSlider = slider;
                _dcValue = value;
            }

            stack.Children.Add(brightGrid);
            brightRow.Note.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(brightRow.Note);

            TextBlock idleLabel = new TextBlock();
            idleLabel.Text = "空闲熄灭";
            idleLabel.FontSize = 11;
            idleLabel.Foreground = Theme.Muted;
            idleLabel.Margin = new Thickness(0, 6, 0, 4);
            stack.Children.Add(idleLabel);

            stack.Children.Add(BuildIdleTimerGrid(idleRow.Item, ac, false));
            idleRow.Note.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(idleRow.Note);

            return CreateSideSubCard(stack);
        }

        private Border BuildLightbarCard(RowView enabledAcRow, RowView colorAcRow,
            RowView enabledDcRow, RowView colorDcRow, RowView breathingRow,
            RowView idleAcRow, RowView idleDcRow)
        {
            StackPanel body = new StackPanel();
            body.Children.Add(CreateSectionHeader("灯条", "光条"));

            Grid sides = new Grid();
            sides.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sides.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            sides.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border acCard = BuildLightbarSideCard(true, enabledAcRow, colorAcRow, idleAcRow, out _lbAcActiveBadge);
            Grid.SetColumn(acCard, 0);
            sides.Children.Add(acCard);

            Border dcCard = BuildLightbarSideCard(false, enabledDcRow, colorDcRow, idleDcRow, out _lbDcActiveBadge);
            Grid.SetColumn(dcCard, 2);
            sides.Children.Add(dcCard);

            body.Children.Add(sides);
            body.Children.Add(CreateDivider());

            Grid breathGrid = new Grid();
            breathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            breathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel breathLeft = new StackPanel();
            breathLeft.VerticalAlignment = VerticalAlignment.Center;
            TextBlock breathLabel = new TextBlock();
            breathLabel.Text = "睡眠时应用呼吸效果";
            breathLabel.FontSize = 13;
            breathLabel.Foreground = Theme.Ink;
            breathLeft.Children.Add(breathLabel);
            breathingRow.Note.Margin = new Thickness(0, 2, 0, 0);
            breathLeft.Children.Add(breathingRow.Note);
            Grid.SetColumn(breathLeft, 0);
            breathGrid.Children.Add(breathLeft);

            StackPanel breathOptions = new StackPanel();
            breathOptions.Orientation = Orientation.Horizontal;
            breathOptions.VerticalAlignment = VerticalAlignment.Center;
            Button breathOn = Theme.OptionButton("开", delegate { SelectLightbarBreathing("true"); });
            breathOn.MinWidth = 68;
            AutomationProperties.SetAutomationId(breathOn, "Setting.lightbarBreathing.true");
            Button breathOff = Theme.OptionButton("关", delegate { SelectLightbarBreathing("false"); });
            breathOff.MinWidth = 68;
            breathOff.Margin = new Thickness(0);
            AutomationProperties.SetAutomationId(breathOff, "Setting.lightbarBreathing.false");
            _lightbarBreathingButtons["true"] = breathOn;
            _lightbarBreathingButtons["false"] = breathOff;
            breathOptions.Children.Add(breathOn);
            breathOptions.Children.Add(breathOff);
            Grid.SetColumn(breathOptions, 1);
            breathGrid.Children.Add(breathOptions);

            body.Children.Add(breathGrid);

            Border card = Theme.SubtleCard(body);
            card.Padding = new Thickness(14, 10, 14, 10);
            card.Margin = new Thickness(0);
            return card;
        }

        private Border BuildLightbarSideCard(bool ac, RowView enabledRow, RowView colorRow,
            RowView idleRow, out TextBlock activeBadge)
        {
            StackPanel stack = new StackPanel();

            DockPanel header = new DockPanel();
            header.LastChildFill = false;
            header.Margin = new Thickness(0, 0, 0, 6);

            StackPanel titleRow = new StackPanel();
            titleRow.Orientation = Orientation.Horizontal;
            titleRow.VerticalAlignment = VerticalAlignment.Center;

            TextBlock title = new TextBlock();
            title.Text = ac ? "外接电源灯条" : "电池灯条";
            title.FontSize = 12;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            title.VerticalAlignment = VerticalAlignment.Center;
            titleRow.Children.Add(title);

            activeBadge = new TextBlock();
            activeBadge.Text = " · 生效中";
            activeBadge.FontSize = 11;
            activeBadge.Foreground = Theme.Green;
            activeBadge.VerticalAlignment = VerticalAlignment.Center;
            activeBadge.Visibility = Visibility.Collapsed;
            titleRow.Children.Add(activeBadge);

            DockPanel.SetDock(titleRow, Dock.Left);
            header.Children.Add(titleRow);

            Dictionary<string, Button> switchButtons = ac ? _lightbarAcButtons : _lightbarDcButtons;
            string switchItem = ac ? "lightbarEnabledAc" : "lightbarEnabledDc";
            StackPanel switchPanel = new StackPanel();
            switchPanel.Orientation = Orientation.Horizontal;
            switchPanel.VerticalAlignment = VerticalAlignment.Center;

            Button swOn = Theme.OptionButton("开", delegate { SelectLightbarEnabled(ac, "true"); });
            swOn.MinWidth = 42;
            swOn.MinHeight = 26;
            swOn.Padding = new Thickness(8, 2, 8, 2);
            swOn.Margin = new Thickness(0, 0, 6, 0);
            AutomationProperties.SetAutomationId(swOn, "Setting." + switchItem + ".true");

            Button swOff = Theme.OptionButton("关", delegate { SelectLightbarEnabled(ac, "false"); });
            swOff.MinWidth = 42;
            swOff.MinHeight = 26;
            swOff.Padding = new Thickness(8, 2, 8, 2);
            swOff.Margin = new Thickness(0);
            AutomationProperties.SetAutomationId(swOff, "Setting." + switchItem + ".false");

            switchButtons["true"] = swOn;
            switchButtons["false"] = swOff;
            switchPanel.Children.Add(swOn);
            switchPanel.Children.Add(swOff);
            DockPanel.SetDock(switchPanel, Dock.Right);
            header.Children.Add(switchPanel);
            stack.Children.Add(header);

            enabledRow.Note.Margin = new Thickness(0, 0, 0, 4);
            stack.Children.Add(enabledRow.Note);

            DockPanel effectRow = new DockPanel();
            effectRow.LastChildFill = false;
            effectRow.Margin = new Thickness(0, 0, 0, 6);

            StackPanel effectButtonsPanel = new StackPanel();
            effectButtonsPanel.Orientation = Orientation.Horizontal;
            effectButtonsPanel.VerticalAlignment = VerticalAlignment.Center;
            string effectItem = ac ? "lightbarEffectAc" : "lightbarEffectDc";
            Dictionary<string, Button> effectButtons = ac ? _lightbarEffectAcButtons : _lightbarEffectDcButtons;
            string[] effects = new string[] { "Monocolor", "Rainbow" };
            for (int i = 0; i < effects.Length; i++)
            {
                string effect = effects[i];
                Button button = Theme.OptionButton(ControlSpec.EffectLabel(effect),
                    delegate { SelectLightbarEffect(ac, effect); });
                button.MinWidth = 56;
                button.MinHeight = 26;
                button.Padding = new Thickness(8, 2, 8, 2);
                button.Margin = new Thickness(0, 0, i == effects.Length - 1 ? 0 : 6, 0);
                AutomationProperties.SetAutomationId(button, "Setting." + effectItem + "." + effect);
                effectButtons[effect] = button;
                effectButtonsPanel.Children.Add(button);
            }
            DockPanel.SetDock(effectButtonsPanel, Dock.Left);
            effectRow.Children.Add(effectButtonsPanel);

            string colorItem = ac ? "lightbarColorAc" : "lightbarColorDc";
            Border swatch = new Border();
            swatch.Width = 38;
            swatch.Height = 22;
            swatch.BorderBrush = Theme.Line;
            swatch.BorderThickness = new Thickness(1);
            swatch.Background = Theme.White;
            swatch.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(swatch, "Setting." + colorItem + ".Preview");
            _lightbarSwatches[ac ? 0 : 1] = swatch;
            DockPanel.SetDock(swatch, Dock.Right);
            effectRow.Children.Add(swatch);
            stack.Children.Add(effectRow);

            string[] channels = new string[] { "R", "G", "B" };
            Slider[] sliders = ac ? _lightbarAcSliders : _lightbarDcSliders;
            TextBlock[] values = ac ? _lightbarAcValues : _lightbarDcValues;
            for (int i = 0; i < 3; i++)
            {
                int channel = i;
                Grid chRow = new Grid();
                chRow.Margin = new Thickness(0, 0, 0, 3);
                chRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                chRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                chRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });

                TextBlock name = new TextBlock();
                name.Text = channels[i];
                name.FontFamily = Theme.MonoFont;
                name.FontSize = 11;
                name.Foreground = Theme.Muted;
                name.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(name, 0);
                chRow.Children.Add(name);

                Slider slider = new Slider();
                slider.Minimum = 0;
                slider.Maximum = 100;
                slider.SmallChange = 5;
                slider.LargeChange = 10;
                slider.TickFrequency = 5;
                slider.IsSnapToTickEnabled = false;
                slider.HorizontalAlignment = HorizontalAlignment.Stretch;
                slider.VerticalAlignment = VerticalAlignment.Center;
                Theme.Chrome(slider);
                slider.ValueChanged += delegate(object sender, RoutedPropertyChangedEventArgs<double> e)
                {
                    if (_syncing) return;
                    SetLightbarLevel(ac, channel, (int)Math.Round(e.NewValue));
                };
                AutomationProperties.SetAutomationId(slider, "Setting." + colorItem + "." + channels[i]);
                sliders[i] = slider;
                Grid.SetColumn(slider, 1);
                chRow.Children.Add(slider);

                TextBlock value = new TextBlock();
                value.FontFamily = Theme.MonoFont;
                value.FontSize = 12;
                value.Foreground = Theme.Ink;
                value.TextAlignment = TextAlignment.Right;
                value.VerticalAlignment = VerticalAlignment.Center;
                AutomationProperties.SetAutomationId(value, "Setting." + colorItem + "." + channels[i] + ".Value");
                values[i] = value;
                Grid.SetColumn(value, 2);
                chRow.Children.Add(value);

                stack.Children.Add(chRow);
            }

            colorRow.Note.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(colorRow.Note);

            TextBlock idleLabel = new TextBlock();
            idleLabel.Text = "空闲熄灭";
            idleLabel.FontSize = 11;
            idleLabel.Foreground = Theme.Muted;
            idleLabel.Margin = new Thickness(0, 6, 0, 4);
            stack.Children.Add(idleLabel);

            stack.Children.Add(BuildIdleTimerGrid(idleRow.Item, ac, true));
            idleRow.Note.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(idleRow.Note);

            return CreateSideSubCard(stack);
        }

        private Grid BuildIdleTimerGrid(string item, bool ac, bool lightbar)
        {
            Grid grid = new Grid();
            for (int c = 0; c < 5; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = (c % 2 == 0) ? new GridLength(1, GridUnitType.Star) : new GridLength(6)
                });
            }
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            string[] values = new string[] { "0", "5", "30", "60", "300", "1800" };
            Dictionary<string, Button> buttons = lightbar
                ? (ac ? _lightbarIdleAcButtons : _lightbarIdleDcButtons)
                : (ac ? _idleAcButtons : _idleDcButtons);
            for (int i = 0; i < values.Length; i++)
            {
                string value = values[i];
                Button option = Theme.OptionButton(UiState.IdleTimerText(value),
                    delegate
                    {
                        if (lightbar) SelectLightbarIdleTimer(ac, value);
                        else SelectIdleTimer(ac, value);
                    });
                option.MinWidth = 0;
                option.MinHeight = 28;
                option.Height = 28;
                option.Padding = new Thickness(6, 0, 6, 0);
                option.Margin = new Thickness(0);
                AutomationProperties.SetAutomationId(option, "Setting." + item + "." + value);
                Grid.SetRow(option, (i / 3) * 2);
                Grid.SetColumn(option, (i % 3) * 2);
                buttons[value] = option;
                grid.Children.Add(option);
            }
            return grid;
        }

        private RowView NewRow(string item, string label)
        {
            RowView row = new RowView();
            row.Item = item;
            row.Label = label;
            row.Current = new TextBlock();
            row.Current.FontSize = 11;
            row.Current.Foreground = Theme.Muted;
            row.Note = new TextBlock();
            row.Note.FontSize = 11;
            row.Note.Foreground = Theme.Muted;
            row.Note.TextWrapping = TextWrapping.Wrap;
            row.Note.Visibility = Visibility.Collapsed;
            return row;
        }

        private static Border Swatch(string hex)
        {
            Border border = new Border();
            border.Width = 18;
            border.Height = 16;
            border.BorderBrush = Theme.Line;
            border.BorderThickness = new Thickness(1);
            border.Background = BrushFromHex(hex);
            return border;
        }

        private static SolidColorBrush BrushFromHex(string hex)
        {
            int value;
            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return Theme.White;
            return new SolidColorBrush(Color.FromRgb(
                (byte)((value >> 16) & 0xFF), (byte)((value >> 8) & 0xFF), (byte)(value & 0xFF)));
        }

        private void BuildFooter(Grid root)
        {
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
        }

        private void SetColorInputNote(string text)
        {
            _colorInputNote.Text = text ?? "";
            _colorInputNote.Visibility = string.IsNullOrEmpty(_colorInputNote.Text)
                ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnColorInputChanged(object sender, TextChangedEventArgs e)
        {
            if (_syncingColorInput) return;
            string canonical = ControlSpec.CanonicalColor(_colorInput.Text);
            if (canonical == null)
            {
                SetColorInputNote("颜色格式无效，示例 #00FF00");
                UpdateColorPreview(_stagedColor.Length > 0 ? _stagedColor : _selectedColor);
                return;
            }

            SetColorInputNote("");
            if (!CanEditColor())
            {
                SetColorInputNote("当前状态不可修改颜色");
                return;
            }
            _stagedColor = canonical == _selectedColor ? "" : canonical;
            UpdateColorPreview(canonical);
            Refresh();
        }

        private void OnColorInputLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            SetColorInputNote("");
            SyncColorInput(true);
        }

        private void Refresh()
        {
            ReadLive();
            if (_stagedEnabled.Length > 0 && _stagedEnabled == _liveEnabled) _stagedEnabled = "";
            if (_stagedColor.Length > 0 && _stagedColor == _selectedColor) _stagedColor = "";
            if (_stagedAc >= 0 && _stagedAc == _liveAc) _stagedAc = -1;
            if (_stagedDc >= 0 && _stagedDc == _liveDc) _stagedDc = -1;
            if (_stagedIdleAc.Length > 0 && _stagedIdleAc == _liveIdleAc) _stagedIdleAc = "";
            if (_stagedIdleDc.Length > 0 && _stagedIdleDc == _liveIdleDc) _stagedIdleDc = "";
            if (_stagedLightbarAc.Length > 0 && _stagedLightbarAc == _liveLightbarAc) _stagedLightbarAc = "";
            if (_stagedLightbarDc.Length > 0 && _stagedLightbarDc == _liveLightbarDc) _stagedLightbarDc = "";
            if (_stagedLightbarEffectAc.Length > 0 && _stagedLightbarEffectAc == _liveLightbarEffectAc) _stagedLightbarEffectAc = "";
            if (_stagedLightbarEffectDc.Length > 0 && _stagedLightbarEffectDc == _liveLightbarEffectDc) _stagedLightbarEffectDc = "";
            string breathingLive = _lightbarProfileKnown ? (_liveLightbarBreathing ? "true" : "false") : "";
            if (_stagedLightbarBreathing.Length > 0 && _stagedLightbarBreathing == breathingLive) _stagedLightbarBreathing = "";
            if (_stagedLightbarIdleAc.Length > 0 && _stagedLightbarIdleAc == _liveLightbarIdleAc) _stagedLightbarIdleAc = "";
            if (_stagedLightbarIdleDc.Length > 0 && _stagedLightbarIdleDc == _liveLightbarIdleDc) _stagedLightbarIdleDc = "";

            UpdatePowerText();
            UpdateRowStates();
            SyncControls();
            UpdateStatus();
        }

        private void ReadLive()
        {
            _enabledKnown = _snapshot != null && UiState.GetBool(_snapshot, "keyboardLedsEnabledKnown");
            _liveEnabled = _enabledKnown
                ? (UiState.GetBool(_snapshot, "keyboardLedsEnabled") ? "true" : "false")
                : "";

            string color = _snapshot == null ? "" : UiState.GetString(_snapshot, "keyboardColor");
            _colorKnown = _snapshot != null && UiState.GetBool(_snapshot, "keyboardColorKnown")
                && ControlSpec.CanonicalColor(color) != null;
            _selectedColor = UiState.KeyboardColorRequested(_snapshot);

            _brightnessKnown = _snapshot != null && UiState.GetBool(_snapshot, "keyboardBrightnessKnown");
            _liveAc = _brightnessKnown ? UiState.GetInt(_snapshot, "keyboardBrightnessAc") : -1;
            _liveDc = _brightnessKnown ? UiState.GetInt(_snapshot, "keyboardBrightnessDc") : -1;
            if (_liveAc < 0 || _liveAc > 100) _liveAc = _brightnessKnown ? Clamp(_liveAc) : -1;
            if (_liveDc < 0 || _liveDc > 100) _liveDc = _brightnessKnown ? Clamp(_liveDc) : -1;

            _idleKnown = _snapshot != null && UiState.GetBool(_snapshot, "keyboardIdleTimerKnown");
            _liveIdleAc = _idleKnown
                ? UiState.GetInt(_snapshot, "keyboardIdleTimerAc").ToString(CultureInfo.InvariantCulture)
                : "";
            _liveIdleDc = _idleKnown
                ? UiState.GetInt(_snapshot, "keyboardIdleTimerDc").ToString(CultureInfo.InvariantCulture)
                : "";

            _powerPluggedIn = _snapshot != null && UiState.GetBool(_snapshot, "powerPluggedIn");
            _powerKnown = _snapshot != null && UiState.GetBool(_snapshot, "powerKnown");

            _lightbarProfileKnown = _snapshot != null && UiState.GetBool(_snapshot, "lightbarProfileKnown");
            _liveLightbarAc = _lightbarProfileKnown ? UiState.GetString(_snapshot, "lightbarColorAc") : "";
            _liveLightbarDc = _lightbarProfileKnown ? UiState.GetString(_snapshot, "lightbarColorDc") : "";
            _liveLightbarEffectAc = _lightbarProfileKnown ? UiState.GetString(_snapshot, "lightbarEffectAc") : "";
            _liveLightbarEffectDc = _lightbarProfileKnown ? UiState.GetString(_snapshot, "lightbarEffectDc") : "";
            _liveLightbarBreathing = _lightbarProfileKnown && UiState.GetBool(_snapshot, "lightbarBreathing");
            _lastLightbarAc = _snapshot == null ? "" : UiState.GetString(_snapshot, "lightbarLastColorAc");
            _lastLightbarDc = _snapshot == null ? "" : UiState.GetString(_snapshot, "lightbarLastColorDc");
            _liveLightbarLastEffectAc = _snapshot == null ? "" : UiState.GetString(_snapshot, "lightbarLastEffectAc");
            _liveLightbarLastEffectDc = _snapshot == null ? "" : UiState.GetString(_snapshot, "lightbarLastEffectDc");
            _lightbarIdleKnown = _snapshot != null && UiState.GetBool(_snapshot, "lightbarIdleTimerKnown");
            _liveLightbarIdleAc = _lightbarIdleKnown
                ? UiState.GetInt(_snapshot, "lightbarIdleTimerAc").ToString(CultureInfo.InvariantCulture)
                : "";
            _liveLightbarIdleDc = _lightbarIdleKnown
                ? UiState.GetInt(_snapshot, "lightbarIdleTimerDc").ToString(CultureInfo.InvariantCulture)
                : "";
        }

        private static int Clamp(int value)
        {
            if (value < 0) return 0;
            if (value > 100) return 100;
            return value;
        }

        private void UpdatePowerText()
        {
            bool acActive = _powerKnown && _powerPluggedIn;
            bool dcActive = _powerKnown && !_powerPluggedIn;
            if (_kbAcActiveBadge != null) _kbAcActiveBadge.Visibility = acActive ? Visibility.Visible : Visibility.Collapsed;
            if (_kbDcActiveBadge != null) _kbDcActiveBadge.Visibility = dcActive ? Visibility.Visible : Visibility.Collapsed;
            if (_lbAcActiveBadge != null) _lbAcActiveBadge.Visibility = acActive ? Visibility.Visible : Visibility.Collapsed;
            if (_lbDcActiveBadge != null) _lbDcActiveBadge.Visibility = dcActive ? Visibility.Visible : Visibility.Collapsed;

            if (!_powerKnown)
            {
                _powerText.Text = "当前电源：未知；厂商服务会按实际电源切换两侧亮度。";
                return;
            }
            _powerText.Text = _powerPluggedIn
                ? "当前电源：外接电源"
                : "当前电源：电池";
        }

        private void UpdateRowStates()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                RowView row = _rows[i];
                if (IsLightbarRow(row.Item))
                {
                    UpdateLightbarRow(row);
                    continue;
                }
                row.Supported = _supported;
                row.Known = row.Item == "keyboardLedsEnabled" ? _enabledKnown
                    : row.Item == "keyboardColor" ? _colorKnown
                    : (row.Item == "keyboardIdleTimerAc" || row.Item == "keyboardIdleTimerDc") ? _idleKnown
                    : _brightnessKnown;
                row.Enabled = row.Supported && row.Known && _connected && !_applying;
                row.LockNote = "";

                if (row.Item == "keyboardLedsEnabled")
                {
                    row.Live = _liveEnabled;
                    row.Staged = _stagedEnabled;
                }
                else if (row.Item == "keyboardColor")
                {
                    // Display the user's saved request, never the vendor-scaled live color.
                    row.Live = _selectedColor;
                    row.Staged = _stagedColor;
                }
                else if (row.Item == "keyboardBrightnessAc")
                {
                    row.Live = _liveAc < 0 ? "" : _liveAc.ToString(CultureInfo.InvariantCulture);
                    row.Staged = _stagedAc < 0 ? "" : _stagedAc.ToString(CultureInfo.InvariantCulture);
                }
                else if (row.Item == "keyboardBrightnessDc")
                {
                    row.Live = _liveDc < 0 ? "" : _liveDc.ToString(CultureInfo.InvariantCulture);
                    row.Staged = _stagedDc < 0 ? "" : _stagedDc.ToString(CultureInfo.InvariantCulture);
                }
                else if (row.Item == "keyboardIdleTimerAc")
                {
                    row.Live = _liveIdleAc;
                    row.Staged = _stagedIdleAc;
                }
                else
                {
                    row.Live = _liveIdleDc;
                    row.Staged = _stagedIdleDc;
                }

                if (row.Item == "keyboardLedsEnabled")
                {
                    row.Current.Text = "当前：" + (row.Known ? (row.Live == "true" ? "开" : "关") : "—");
                }
                else if (row.Item == "keyboardColor")
                {
                    row.Current.Text = "当前：" + (row.Live.Length > 0 ? "#" + row.Live : "—");
                }
                else if (row.Item == "keyboardBrightnessAc" || row.Item == "keyboardBrightnessDc")
                {
                    bool active = row.Item == "keyboardBrightnessAc" ? _powerPluggedIn : !_powerPluggedIn;
                    SetCurrentActive(row.Current, "当前：" + (row.Known ? row.Live + "%" : "—"), _powerKnown && active);
                }
                else
                {
                    bool active = row.Item == "keyboardIdleTimerAc" ? _powerPluggedIn : !_powerPluggedIn;
                    SetCurrentActive(row.Current, "当前：" + (row.Known ? UiState.IdleTimerText(row.Live) : "—"), _powerKnown && active);
                }

                bool lightSetting = row.Item == "keyboardColor"
                    || row.Item == "keyboardBrightnessAc" || row.Item == "keyboardBrightnessDc";
                if (!_connected)
                {
                    row.Note.Text = "控制服务未连接";
                }
                else if (!row.Supported)
                {
                    row.Note.Text = "本机不支持键盘背光控制";
                }
                else if (!row.Known)
                {
                    row.Note.Text = "状态未知，暂不可改";
                }
                else if (!row.Enabled)
                {
                    row.Note.Text = _applying ? "正在应用…" : row.LockNote;
                }
                else if (row.Staged.Length > 0)
                {
                    row.Note.Text = "待应用：" + StagedLabel(row);
                }
                else if (row.Item == "keyboardColor" && row.Live.Length == 0)
                {
                    row.Note.Text = "";
                }
                else if (lightSetting && _enabledKnown && _liveEnabled == "false")
                {
                    row.Note.Text = "键盘背光已关闭";
                }
                else if ((row.Item == "keyboardIdleTimerAc" || row.Item == "keyboardIdleTimerDc")
                    && row.Live.Length > 0 && !IsPresetIdleTimer(row.Live))
                {
                    row.Note.Text = "当前为非预设值，选择档位后应用";
                }
                else
                {
                    row.Note.Text = "";
                }
                SyncRowNoteVisual(row);
            }
        }

        private static void SyncRowNoteVisual(RowView row)
        {
            row.Note.Visibility = string.IsNullOrEmpty(row.Note.Text) ? Visibility.Collapsed : Visibility.Visible;
            row.Note.Foreground = row.Note.Text.StartsWith("待应用：", StringComparison.Ordinal)
                ? Theme.Amber : Theme.Muted;
        }

        private static string StagedLabel(RowView row)
        {
            if (row.Item == "keyboardLedsEnabled") return row.Staged == "true" ? "开" : "关";
            if (row.Item == "keyboardColor") return "#" + row.Staged;
            if (row.Item == "lightbarEnabledAc" || row.Item == "lightbarEnabledDc"
                || row.Item == "lightbarBreathing") return row.Staged == "true" ? "开" : "关";
            if (row.Item == "keyboardIdleTimerAc" || row.Item == "keyboardIdleTimerDc"
                || row.Item == "lightbarIdleTimerAc" || row.Item == "lightbarIdleTimerDc")
                return UiState.IdleTimerText(row.Staged);
            return row.Staged + "%";
        }

        private static string LightbarColorStagedLabel(string stagedColor, string stagedEffect)
        {
            if (stagedColor.Length > 0 && stagedEffect.Length > 0)
                return LevelsText(stagedColor) + " · " + ControlSpec.EffectLabel(stagedEffect);
            if (stagedColor.Length > 0)
                return LevelsText(stagedColor);
            return ControlSpec.EffectLabel(stagedEffect);
        }

        private static bool IsLightbarRow(string item)
        {
            return item == "lightbarEnabledAc" || item == "lightbarEnabledDc"
                || item == "lightbarColorAc" || item == "lightbarColorDc"
                || item == "lightbarBreathing"
                || item == "lightbarIdleTimerAc" || item == "lightbarIdleTimerDc";
        }

        private void UpdateLightbarRow(RowView row)
        {
            bool idle = row.Item == "lightbarIdleTimerAc" || row.Item == "lightbarIdleTimerDc";
            bool ac = row.Item == "lightbarEnabledAc" || row.Item == "lightbarColorAc"
                || row.Item == "lightbarIdleTimerAc";
            row.Supported = _lightbarSupported;
            row.Known = idle ? _lightbarIdleKnown : _lightbarProfileKnown;
            row.Enabled = row.Supported && row.Known && _connected && !_applying;
            row.LockNote = "";

            string liveColor = ac ? _liveLightbarAc : _liveLightbarDc;
            string stagedColor = ac ? _stagedLightbarAc : _stagedLightbarDc;
            string effect = ac ? _liveLightbarEffectAc : _liveLightbarEffectDc;
            string stagedEffect = ac ? _stagedLightbarEffectAc : _stagedLightbarEffectDc;
            bool active = ac ? _powerPluggedIn : !_powerPluggedIn;

            if (row.Item == "lightbarEnabledAc" || row.Item == "lightbarEnabledDc")
            {
                row.Live = SideSwitchState(liveColor, effect);
                row.Staged = StagedSideSwitchChange(ac);
                row.Current.Text = "当前：" + (row.Known ? (row.Live == "true" ? "开" : "关") : "—");
            }
            else if (row.Item == "lightbarColorAc" || row.Item == "lightbarColorDc")
            {
                row.Live = liveColor;
                row.Staged = stagedColor.Length > 0
                    ? (stagedEffect.Length > 0 ? stagedColor + " " + stagedEffect : stagedColor)
                    : (stagedEffect.Length > 0 ? "effect:" + stagedEffect : "");
                SetCurrentActive(row.Current, "当前：" + (row.Known
                        ? LevelsText(liveColor) + " · " + (effect.Length > 0 ? effect : "未知")
                        : "—"), _powerKnown && active);
            }
            else if (row.Item == "lightbarBreathing")
            {
                row.Live = _lightbarProfileKnown ? (_liveLightbarBreathing ? "true" : "false") : "";
                row.Staged = _stagedLightbarBreathing;
                row.Current.Text = "当前：" + (row.Known ? (row.Live == "true" ? "开" : "关") : "—");
            }
            else
            {
                row.Live = ac ? _liveLightbarIdleAc : _liveLightbarIdleDc;
                row.Staged = ac ? _stagedLightbarIdleAc : _stagedLightbarIdleDc;
                SetCurrentActive(row.Current, "当前：" + (row.Known ? UiState.IdleTimerText(row.Live) : "—"), _powerKnown && active);
            }

            if (!_connected)
            {
                row.Note.Text = "控制服务未连接";
            }
            else if (!row.Supported)
            {
                row.Note.Text = "本机不支持灯条控制";
            }
            else if (!row.Known)
            {
                row.Note.Text = "状态未知，暂不可改";
            }
            else if (!row.Enabled)
            {
                row.Note.Text = _applying ? "正在应用…" : row.LockNote;
            }
            else if (row.Staged.Length > 0)
            {
                row.Note.Text = "待应用：" + ((row.Item == "lightbarColorAc" || row.Item == "lightbarColorDc")
                    ? LightbarColorStagedLabel(stagedColor, stagedEffect)
                    : StagedLabel(row));
            }
            else if ((row.Item == "lightbarColorAc" || row.Item == "lightbarColorDc")
                && effect == "Rainbow" && stagedEffect.Length == 0)
            {
                row.Note.Text = "彩虹效果下颜色值保留，切回单色后生效";
            }
            else if (idle && row.Live.Length > 0 && !IsPresetIdleTimer(row.Live))
            {
                row.Note.Text = "当前为非预设值，选择档位后应用";
            }
            else if (row.Item == "lightbarEnabledAc" || row.Item == "lightbarEnabledDc")
            {
                row.Note.Text = "";
            }
            else
            {
                row.Note.Text = "";
            }
            SyncRowNoteVisual(row);
        }

        // The active-side suffix is green like the header status; Inlines keep the base text its own
        // color. RowCurrent re-joins the runs because TextBlock.Text is empty once Inlines are used.
        private static void SetCurrentActive(TextBlock target, string baseText, bool active)
        {
            target.Inlines.Clear();
            target.Inlines.Add(new Run(baseText));
            if (active)
            {
                Run suffix = new Run(" · 生效中");
                suffix.Foreground = Theme.Green;
                target.Inlines.Add(suffix);
            }
        }

        private static string SideSwitchState(string color, string effect)
        {
            if (color.Length == 0) return "";
            return color == "0|0|0" && effect == "Monocolor" ? "false" : "true";
        }

        private string SideSwitchLive(bool ac)
        {
            return SideSwitchState(ac ? _liveLightbarAc : _liveLightbarDc,
                ac ? _liveLightbarEffectAc : _liveLightbarEffectDc);
        }

        private string StagedSideSwitchState(bool ac)
        {
            string color = ac ? _stagedLightbarAc : _stagedLightbarDc;
            string effect = ac ? _stagedLightbarEffectAc : _stagedLightbarEffectDc;
            if (color.Length == 0 && effect.Length == 0) return SideSwitchLive(ac);
            return SideSwitchState(
                color.Length > 0 ? color : (ac ? _liveLightbarAc : _liveLightbarDc),
                effect.Length > 0 ? effect : (ac ? _liveLightbarEffectAc : _liveLightbarEffectDc));
        }

        private string StagedSideSwitchChange(bool ac)
        {
            string state = StagedSideSwitchState(ac);
            return state == SideSwitchLive(ac) ? "" : state;
        }

        private static int[] ParseLevels(string text)
        {
            int[] levels = new int[] { 0, 0, 0 };
            if (string.IsNullOrEmpty(text)) return levels;
            string[] parts = text.Split('|');
            if (parts.Length != 3) return levels;
            for (int i = 0; i < 3; i++)
            {
                int value;
                if (int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                    && value >= 0 && value <= 100) levels[i] = value;
            }
            return levels;
        }

        private static string LevelsText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "—";
            int[] levels = ParseLevels(text);
            return "R" + levels[0].ToString(CultureInfo.InvariantCulture)
                + " G" + levels[1].ToString(CultureInfo.InvariantCulture)
                + " B" + levels[2].ToString(CultureInfo.InvariantCulture);
        }

        private static byte LevelByte(int level)
        {
            int value = level * 255 / 100;
            return (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
        }

        private static bool IsPresetIdleTimer(string value)
        {
            return value == "0" || value == "5" || value == "30"
                || value == "60" || value == "300" || value == "1800";
        }

        private void SyncControls()
        {
            SetEnabledButtonState("true", _stagedEnabled.Length > 0 ? _stagedEnabled : _liveEnabled);
            SetEnabledButtonState("false", _stagedEnabled.Length > 0 ? _stagedEnabled : _liveEnabled);
            _enabledButtons["true"].IsEnabled = CanEditEnabled();
            _enabledButtons["false"].IsEnabled = CanEditEnabled();

            string selectedColor = _stagedColor.Length > 0 ? _stagedColor : _selectedColor;
            bool colorEditable = CanEditColor();
            foreach (KeyValuePair<string, Button> pair in _paletteButtons)
            {
                bool selected = pair.Key == selectedColor;
                pair.Value.BorderThickness = new Thickness(selected ? 2 : 1);
                pair.Value.BorderBrush = selected ? Theme.Accent : Theme.Line;
                pair.Value.IsEnabled = colorEditable;
            }
            _colorInput.IsEnabled = colorEditable;
            if (!colorEditable) SetColorInputNote("");
            UpdateColorPreview(selectedColor);
            SyncColorInput();
            SyncIdleButtons(_idleAcButtons, _stagedIdleAc.Length > 0 ? _stagedIdleAc : _liveIdleAc, CanEditIdle());
            SyncIdleButtons(_idleDcButtons, _stagedIdleDc.Length > 0 ? _stagedIdleDc : _liveIdleDc, CanEditIdle());
            SyncLightbarControls();

            _syncing = true;
            try
            {
                _acSlider.Value = _stagedAc >= 0 ? _stagedAc : (_liveAc >= 0 ? _liveAc : 0);
                _dcSlider.Value = _stagedDc >= 0 ? _stagedDc : (_liveDc >= 0 ? _liveDc : 0);
            }
            finally
            {
                _syncing = false;
            }
            _acSlider.IsEnabled = CanEditBrightness();
            _dcSlider.IsEnabled = CanEditBrightness();
            _acValue.Text = _stagedAc >= 0 ? _stagedAc + "%" : (_brightnessKnown && _liveAc >= 0 ? _liveAc + "%" : "—");
            _dcValue.Text = _stagedDc >= 0 ? _stagedDc + "%" : (_brightnessKnown && _liveDc >= 0 ? _liveDc + "%" : "—");
        }

        private void SetEnabledButtonState(string value, string selected)
        {
            Button button = _enabledButtons[value];
            Theme.SetOptionSelected(button, value == selected);
        }

        private void SyncIdleButtons(Dictionary<string, Button> buttons, string selected, bool editable)
        {
            foreach (KeyValuePair<string, Button> pair in buttons)
            {
                Theme.SetOptionSelected(pair.Value, pair.Key == selected);
                pair.Value.IsEnabled = editable;
            }
        }

        private void SyncLightbarControls()
        {
            bool editable = CanEditLightbarProfile();
            SyncLightbarSwitch(_lightbarAcButtons, StagedSideSwitchChange(true), SideSwitchLive(true), editable);
            SyncLightbarSwitch(_lightbarDcButtons, StagedSideSwitchChange(false), SideSwitchLive(false), editable);
            SyncLightbarEffectButtons(_lightbarEffectAcButtons, _stagedLightbarEffectAc, _liveLightbarEffectAc, editable);
            SyncLightbarEffectButtons(_lightbarEffectDcButtons, _stagedLightbarEffectDc, _liveLightbarEffectDc, editable);
            string breathingLive = _lightbarProfileKnown ? (_liveLightbarBreathing ? "true" : "false") : "";
            SyncLightbarSwitch(_lightbarBreathingButtons, _stagedLightbarBreathing, breathingLive, editable);
            SyncIdleButtons(_lightbarIdleAcButtons,
                _stagedLightbarIdleAc.Length > 0 ? _stagedLightbarIdleAc : _liveLightbarIdleAc, CanEditLightbarIdle());
            SyncIdleButtons(_lightbarIdleDcButtons,
                _stagedLightbarIdleDc.Length > 0 ? _stagedLightbarIdleDc : _liveLightbarIdleDc, CanEditLightbarIdle());

            _syncing = true;
            try
            {
                SyncLightbarSliders(true);
                SyncLightbarSliders(false);
            }
            finally
            {
                _syncing = false;
            }
        }

        private void SyncLightbarSwitch(Dictionary<string, Button> buttons, string staged, string live, bool editable)
        {
            string selected = staged.Length > 0 ? staged : live;
            foreach (KeyValuePair<string, Button> pair in buttons)
            {
                Theme.SetOptionSelected(pair.Value, pair.Key == selected);
                pair.Value.IsEnabled = editable;
            }
        }

        private void SyncLightbarEffectButtons(Dictionary<string, Button> buttons, string staged, string live, bool editable)
        {
            string selected = staged.Length > 0 ? staged : live;
            foreach (KeyValuePair<string, Button> pair in buttons)
            {
                Theme.SetOptionSelected(pair.Value, pair.Key == selected);
                pair.Value.IsEnabled = editable;
            }
        }

        private void SyncLightbarSliders(bool ac)
        {
            string staged = ac ? _stagedLightbarAc : _stagedLightbarDc;
            string live = ac ? _liveLightbarAc : _liveLightbarDc;
            int[] levels = ParseLevels(staged.Length > 0 ? staged : live);
            Slider[] sliders = ac ? _lightbarAcSliders : _lightbarDcSliders;
            TextBlock[] values = ac ? _lightbarAcValues : _lightbarDcValues;
            bool editable = CanEditLightbarProfile();
            bool unknown = !_lightbarProfileKnown && staged.Length == 0;
            for (int i = 0; i < 3; i++)
            {
                sliders[i].Value = levels[i];
                sliders[i].IsEnabled = editable;
                values[i].Text = unknown ? "—" : levels[i].ToString(CultureInfo.InvariantCulture);
            }
            _lightbarSwatches[ac ? 0 : 1].Background = unknown
                ? Theme.SurfaceSubtle
                : new SolidColorBrush(Color.FromRgb(LevelByte(levels[0]), LevelByte(levels[1]), LevelByte(levels[2])));
        }

        private void SyncColorInput()
        {
            SyncColorInput(false);
        }

        private void SyncColorInput(bool force)
        {
            if (!force && _colorInput.IsKeyboardFocusWithin) return;
            string display = _stagedColor.Length > 0 ? _stagedColor : _selectedColor;
            _syncingColorInput = true;
            try
            {
                _colorInput.Text = display.Length > 0 ? "#" + display : "";
            }
            finally
            {
                _syncingColorInput = false;
            }
        }

        private void UpdateColorPreview(string color)
        {
            if (string.IsNullOrEmpty(color))
            {
                _colorPreview.Background = Theme.White;
                return;
            }
            _colorPreview.Background = BrushFromHex(color);
        }

        private bool CanEditEnabled()
        {
            return _supported && _connected && _enabledKnown && !_applying;
        }

        private bool CanEditColor()
        {
            return _supported && _connected && _colorKnown && !_applying;
        }

        private bool CanEditBrightness()
        {
            return _supported && _connected && _brightnessKnown && !_applying;
        }

        private bool CanEditIdle()
        {
            return _supported && _connected && _idleKnown && !_applying;
        }

        private bool CanEditLightbarProfile()
        {
            return _lightbarSupported && _connected && _lightbarProfileKnown && !_applying;
        }

        private bool CanEditLightbarIdle()
        {
            return _lightbarSupported && _connected && _lightbarIdleKnown && !_applying;
        }

        private void UpdateStatus()
        {
            if (_applying)
            {
                if (!string.IsNullOrEmpty(_progressText)) _status.Text = _progressText;
                _applyButton.IsEnabled = false;
                return;
            }

            int pending = PendingChanges().Count;
            _applyButton.IsEnabled = pending > 0 && _connected;
            if (pending > 0)
            {
                _status.Text = "有 " + pending.ToString(CultureInfo.InvariantCulture) + " 项未应用";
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
            if (_applying || !_connected) return;
            List<KeyValuePair<string, string>> changes = PendingChanges();
            if (changes.Count == 0) return;

            _applying = true;
            _progressText = "正在应用…";
            _stagedEnabled = "";
            _stagedColor = "";
            _stagedAc = -1;
            _stagedDc = -1;
            _stagedIdleAc = "";
            _stagedIdleDc = "";
            Refresh();
            _applyButton.IsEnabled = false;
            _status.Text = _progressText;

            Action<List<KeyValuePair<string, string>>> handler = ApplyRequested;
            if (handler != null) handler(changes);
        }

        private void RequestBack()
        {
            Action handler = BackRequested;
            if (handler != null) handler();
        }
    }
}
