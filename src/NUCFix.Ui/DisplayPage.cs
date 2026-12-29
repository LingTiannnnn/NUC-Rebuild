using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace NUCFix.Ui
{
    internal sealed class DisplayPage : IWriteProgress
    {
        private sealed class SliderRow
        {
            public string Field;
            public int Min;
            public int Max;
            public int Step;
            public Slider Slider;
            public TextBlock Value;
            public Grid Line;
        }

        private TextBlock _title;
        private TextBlock _effect;
        private TextBlock _status;
        private Button _applyButton;
        private StackPanel _body;

        private readonly List<string> _rowKeys = new List<string>();
        private readonly Dictionary<string, Button> _consoleButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _managementButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _modeButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private readonly Dictionary<string, Button> _editButtons = new Dictionary<string, Button>(StringComparer.Ordinal);
        private TextBlock _consoleNote;
        private TextBlock _managementNote;
        private TextBlock _modeNote;
        private TextBlock _editNote;
        private WrapPanel _modeOptions;
        private WrapPanel _editOptions;
        private readonly List<SliderRow> _sliders = new List<SliderRow>();
        private Border _preview;
        private TextBlock _previewText;
        private Button _recoverButton;
        private TextBlock _recoverNote;

        private Dictionary<string, object> _snapshot;
        private bool _connected;
        private bool _applying;
        private bool _syncing;
        private string _progressText = "";
        private string _renderKey = "";

        private string _stagedConsole = "";
        private string _stagedManagement = "";
        private string _stagedMode = "";
        private string _editMode = "";
        private readonly Dictionary<string, int[]> _stagedFields = new Dictionary<string, int[]>(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _stagedRecover = new Dictionary<string, bool>(StringComparer.Ordinal);

        public event Action<List<KeyValuePair<string, string>>> ApplyRequested;
        public event Action BackRequested;
        public event Action RecoverRequested;

        public FrameworkElement Root { get; private set; }
        public Button ApplyButton { get { return _applyButton; } }
        public Button RecoverButton { get { return _recoverButton; } }
        public int RowCount { get { return _rowKeys.Count; } }
        public string EditMode { get { return _editMode; } }
        public bool Locked { get { return !_connected; } }

        // Editing is always available once connected with a saved mode: blocking the component or
        // turning management off only changes when the edit takes effect, never whether it is allowed.
        public string EffectState
        {
            get
            {
                if (!_connected || _snapshot == null || SavedModes().Count == 0
                    || !UiState.GetBool(_snapshot, "displayModeManagementKnown")) return "locked";
                if (!UiState.GetBool(_snapshot, "vendorConsoleKnown")) return "unknown";
                if (!UiState.GetBool(_snapshot, "vendorConsoleEnabled")) return "blocked";
                if (!UiState.GetBool(_snapshot, "displayModeManagement")) return "management-off";
                if (!UiState.GetBool(_snapshot, "vendorConsoleRunning")) return "enabled-idle";
                return "active";
            }
        }

        public string EffectText { get { return EffectTextFor(EffectState); } }

        private static string EffectTextFor(string state)
        {
            switch (state)
            {
                case "unknown": return "厂商色彩组件状态未知，编辑只改厂商存档";
                case "blocked": return "组件已屏蔽；编辑只改厂商存档，启用后下次登录才生效";
                case "management-off": return "色彩管理已关闭，当前套用厂商标准模式；编辑只改厂商存档";
                case "enabled-idle": return "组件已启用；本次会话尚未运行，下次登录后生效";
                case "active": return "编辑会写厂商存档；活动模式应用后生效";
                default: return "显示状态未知或控制服务未连接，编辑暂不可用";
            }
        }

        public DisplayPage()
        {
            BuildLayout();
        }

        public void Show(Dictionary<string, object> snapshot, bool connected)
        {
            if (!_applying) _progressText = "";
            ApplySnapshot(snapshot, connected);
        }

        public void Update(Dictionary<string, object> snapshot, bool connected)
        {
            if (!connected && !_applying) _progressText = "";
            ApplySnapshot(snapshot, connected);
        }

        private void ApplySnapshot(Dictionary<string, object> snapshot, bool connected)
        {
            _snapshot = snapshot;
            _connected = connected;
            if (_editMode.Length == 0 || !SavedModes().Contains(_editMode))
            {
                _editMode = LiveMode();
                if (_editMode.Length == 0 || !SavedModes().Contains(_editMode))
                {
                    List<string> modes = SavedModes();
                    _editMode = modes.Count > 0 ? modes[0] : "";
                }
            }
            Refresh();
        }

        public List<KeyValuePair<string, string>> PendingChanges()
        {
            List<KeyValuePair<string, string>> writes = new List<KeyValuePair<string, string>>();
            if (_stagedConsole.Length > 0) writes.Add(new KeyValuePair<string, string>("vendorConsole", _stagedConsole));
            if (_stagedManagement.Length > 0) writes.Add(new KeyValuePair<string, string>("displayModeManagement", _stagedManagement));
            if (_stagedMode.Length > 0) writes.Add(new KeyValuePair<string, string>("displayMode", _stagedMode));
            foreach (string mode in ControlSpec.DisplayModeNames)
            {
                int[] fields;
                if (!_stagedFields.TryGetValue(mode, out fields)) continue;
                writes.Add(new KeyValuePair<string, string>("displayModeConfig", FormatConfig(mode, fields)));
            }
            foreach (string mode in ControlSpec.DisplayModeNames)
            {
                bool recover;
                if (_stagedRecover.TryGetValue(mode, out recover) && recover)
                    writes.Add(new KeyValuePair<string, string>("displayModeRecover", mode));
            }
            return writes;
        }

        public bool SelectConsole(string value)
        {
            if (!ConsoleEnabled() || (value != "true" && value != "false")) return false;
            _progressText = "";
            _stagedConsole = value == LiveConsole() ? "" : value;
            Refresh();
            return true;
        }

        public bool SelectManagement(string value)
        {
            if (!ManagementEnabled() || (value != "true" && value != "false")) return false;
            _progressText = "";
            _stagedManagement = value == LiveManagement() ? "" : value;
            Refresh();
            return true;
        }

        public bool SelectMode(string value)
        {
            if (!ModeEnabled() || !SavedModes().Contains(value)) return false;
            _progressText = "";
            _stagedMode = value == LiveMode() ? "" : value;
            Refresh();
            return true;
        }

        public bool SelectEditMode(string value)
        {
            if (!_connected || _applying || !SavedModes().Contains(value)) return false;
            _progressText = "";
            _editMode = value;
            Refresh();
            return true;
        }

        public bool SetField(string field, int value)
        {
            if (!_connected || _applying || _editMode.Length == 0 || FieldLocked(_editMode, field)) return false;
            SliderRow row = FindSlider(field);
            if (row == null || value < row.Min || value > row.Max) return false;
            if ((value - row.Min) % row.Step != 0) return false;
            int[] fields = CurrentFields();
            int index = FieldIndex(field);
            if (index < 0) return false;
            fields[index] = value;
            int[] live = LiveFields(_editMode);
            bool same = live != null;
            if (same)
            {
                for (int i = 0; i < 7; i++)
                {
                    if (fields[i] != live[i]) { same = false; break; }
                }
            }
            if (same) _stagedFields.Remove(_editMode);
            else _stagedFields[_editMode] = fields;
            _stagedRecover.Remove(_editMode);
            _progressText = "";
            Refresh();
            return true;
        }

        public void StageRecover()
        {
            if (!_connected || _applying || _editMode.Length == 0 || _editMode == "Standard") return;
            _progressText = "";
            _stagedFields.Remove(_editMode);
            _stagedRecover[_editMode] = true;
            Refresh();
        }

        public void SetApplyingProgress(int index, int total, string itemLabel)
        {
            _applying = true;
            _progressText = "正在应用 " + (index + 1) + "/" + total + "：" + itemLabel;
            Refresh();
        }

        public void ApplyCompleted(int confirmed, int failed, bool stopped, string reason)
        {
            _applying = false;
            _progressText = "";
            if (stopped)
            {
                _progressText = reason.Length > 0 ? reason : "应用已停止";
            }
            else if (failed == 0)
            {
                _stagedConsole = "";
                _stagedManagement = "";
                _stagedMode = "";
                _stagedFields.Clear();
                _stagedRecover.Clear();
                _progressText = "已应用 " + confirmed + " 项";
            }
            else
            {
                _progressText = confirmed + " 项确认，" + failed + " 项失败";
            }
            Refresh();
        }

        public string RowState(int index)
        {
            string key = _rowKeys[index];
            if (key == "console") return ConsoleEnabled() ? (_stagedConsole.Length > 0 ? "staged" : "ready") : "locked";
            if (key == "management") return ManagementEnabled() ? (_stagedManagement.Length > 0 ? "staged" : "ready") : "locked";
            if (key == "mode") return ModeEnabled() ? (_stagedMode.Length > 0 ? "staged" : "ready") : "locked";
            if (key == "edit") return _connected && !_applying && SavedModes().Count > 0 ? "ready" : "locked";
            if (key == "color") return _connected && !_applying && _editMode.Length > 0 ? "ready" : "locked";
            return _connected && !_applying && _editMode.Length > 0 ? "ready" : "locked";
        }

        public string ConsoleNote { get { return _consoleNote.Text; } }
        public string RecoverNote { get { return _recoverNote.Text; } }

        private bool ConsoleEnabled()
        {
            return _connected && !_applying && _snapshot != null && UiState.GetBool(_snapshot, "vendorConsoleKnown");
        }

        private bool ManagementEnabled()
        {
            return _connected && !_applying && _snapshot != null && UiState.GetBool(_snapshot, "displayModeManagementKnown");
        }

        private bool ModeEnabled()
        {
            return _connected && !_applying && _snapshot != null && UiState.GetBool(_snapshot, "displayModeKnown") && SavedModes().Count > 0;
        }

        private string LiveConsole()
        {
            return _snapshot != null && UiState.GetBool(_snapshot, "vendorConsoleEnabled") ? "true" : "false";
        }

        private string LiveManagement()
        {
            return _snapshot != null && UiState.GetBool(_snapshot, "displayModeManagement") ? "true" : "false";
        }

        private string LiveMode()
        {
            return _snapshot != null ? UiState.GetString(_snapshot, "displayMode") : "";
        }

        private List<string> SavedModes()
        {
            List<string> modes = new List<string>();
            if (_snapshot == null) return modes;
            object value;
            if (!_snapshot.TryGetValue("displayModes", out value)) return modes;
            IList list = value as IList;
            if (list == null) return modes;
            foreach (object entry in list)
            {
                Dictionary<string, object> mode = entry as Dictionary<string, object>;
                if (mode == null) continue;
                object type;
                if (mode.TryGetValue("type", out type) && type is string) modes.Add((string)type);
            }
            return modes;
        }

        private int[] LiveFields(string mode)
        {
            if (_snapshot == null || mode.Length == 0) return null;
            object value;
            if (!_snapshot.TryGetValue("displayModes", out value)) return null;
            IList list = value as IList;
            if (list == null) return null;
            foreach (object entry in list)
            {
                Dictionary<string, object> item = entry as Dictionary<string, object>;
                if (item == null) continue;
                object type;
                if (!item.TryGetValue("type", out type) || !(type is string) || (string)type != mode) continue;
                return new int[]
                {
                    UiState.GetInt(item, "brightnessAc"), UiState.GetInt(item, "brightnessDc"),
                    UiState.GetInt(item, "contrast"), UiState.GetInt(item, "colorTemp"),
                    UiState.GetInt(item, "red"), UiState.GetInt(item, "green"), UiState.GetInt(item, "blue")
                };
            }
            return null;
        }

        private int[] CurrentFields()
        {
            int[] staged;
            if (_stagedFields.TryGetValue(_editMode, out staged)) return (int[])staged.Clone();
            int[] live = LiveFields(_editMode);
            if (live != null) return live;
            return new int[] { 50, 50, 50, 6500, 128, 128, 128 };
        }

        private static string FormatConfig(string mode, int[] fields)
        {
            return mode + "|" + fields[0].ToString(CultureInfo.InvariantCulture)
                + "|" + fields[1].ToString(CultureInfo.InvariantCulture)
                + "|" + fields[2].ToString(CultureInfo.InvariantCulture)
                + "|" + fields[3].ToString(CultureInfo.InvariantCulture)
                + "|" + fields[4].ToString(CultureInfo.InvariantCulture)
                + "|" + fields[5].ToString(CultureInfo.InvariantCulture)
                + "|" + fields[6].ToString(CultureInfo.InvariantCulture);
        }

        // Per-mode locking follows the vendor console: Standard is fixed, Video and Reading
        // expose only some fields. UI only: Core still accepts every field for every mode.
        private static bool FieldLocked(string mode, string field)
        {
            if (mode == "Standard") return true;
            if (mode != "Video" && mode != "Reading") return false;
            return field == "Contrast" || field == "R" || field == "G" || (field == "B" && mode == "Video");
        }

        private static int FieldIndex(string field)
        {
            if (field == "BrightnessAc") return 0;
            if (field == "BrightnessDc") return 1;
            if (field == "Contrast") return 2;
            if (field == "ColorTemp") return 3;
            if (field == "R") return 4;
            if (field == "G") return 5;
            if (field == "B") return 6;
            return -1;
        }

        private SliderRow FindSlider(string field)
        {
            foreach (SliderRow row in _sliders)
            {
                if (row.Field == field) return row;
            }
            return null;
        }

        private void Refresh()
        {
            List<string> modes = SavedModes();
            bool modeEnabled = ModeEnabled();
            bool editEnabled = _connected && !_applying && modes.Count > 0;
            string key = (_connected ? "1" : "0") + (_applying ? "1" : "0") + "|" + LiveConsole() + "|" + LiveManagement()
                + "|" + LiveMode() + "|" + _editMode + "|" + string.Join(",", modes.ToArray())
                + "|" + _stagedConsole + "|" + _stagedManagement + "|" + _stagedMode
                + "|" + PendingChanges().Count;
            if (key != _renderKey)
            {
                _renderKey = key;
                RebuildOptions(_modeOptions, _modeButtons, modes, "Display.Mode.", LiveMode(), _stagedMode,
                    modeEnabled, delegate(string value) { SelectMode(value); });
                RebuildOptions(_editOptions, _editButtons, modes, "Display.EditMode.", _editMode, "",
                    editEnabled, delegate(string value) { SelectEditMode(value); });
            }
            else
            {
                SyncPair(_modeButtons, _stagedMode.Length > 0 ? _stagedMode : LiveMode(), modeEnabled);
                SyncPair(_editButtons, _editMode, editEnabled);
            }

            SyncPair(_consoleButtons, _stagedConsole.Length > 0 ? _stagedConsole : LiveConsole(), ConsoleEnabled());
            SyncPair(_managementButtons, _stagedManagement.Length > 0 ? _stagedManagement : LiveManagement(), ManagementEnabled());

            if (_snapshot != null && UiState.GetBool(_snapshot, "vendorConsoleKnown"))
            {
                if (LiveConsole() != "true") _consoleNote.Text = "已屏蔽，厂商色彩管理不生效";
                else _consoleNote.Text = UiState.GetBool(_snapshot, "vendorConsoleRunning")
                    ? "已启用并运行中" : "已启用，下次登录后才会生效";
            }
            else _consoleNote.Text = "状态未知，暂不可改";
            SetNoteVisibility(_consoleNote);

            _managementNote.Text = ManagementEnabled()
                ? (LiveManagement() == "true" ? "套用已保存模式的色彩" : "关闭时套用厂商标准模式")
                : "状态未知，暂不可改";
            SetNoteVisibility(_managementNote);

            _modeNote.Text = ModeEnabled() ? "" : "本机未保存显示模式或状态未知";
            SetNoteVisibility(_modeNote);

            _editNote.Text = _editMode.Length > 0 ? "" : "无可编辑模式";
            SetNoteVisibility(_editNote);
            _effect.Text = EffectText;

            _syncing = true;
            int[] fields = CurrentFields();
            for (int i = 0; i < _sliders.Count; i++)
            {
                SliderRow row = _sliders[i];
                bool locked = FieldLocked(_editMode, row.Field);
                row.Slider.Value = fields[i];
                row.Value.Text = fields[i].ToString(CultureInfo.InvariantCulture);
                row.Slider.IsEnabled = _connected && _editMode.Length > 0 && !_applying && !locked;
                // Keep the row container opaque so SliderMarkup's disabled opacity does not compound.
                row.Line.Opacity = 1.0;
                double textOpacity = locked ? 0.45 : 1.0;
                foreach (UIElement child in row.Line.Children)
                {
                    if (child != row.Slider) child.Opacity = textOpacity;
                }
            }
            _syncing = false;
            _preview.Background = Theme.Brush((byte)fields[4], (byte)fields[5], (byte)fields[6]);
            _previewText.Text = fields[4] + " / " + fields[5] + " / " + fields[6];

            bool recoverStaged;
            bool hasRecover = _stagedRecover.TryGetValue(_editMode, out recoverStaged) && recoverStaged;
            _recoverButton.IsEnabled = _connected && _editMode.Length > 0 && !_applying && _editMode != "Standard";
            _recoverNote.Text = hasRecover ? "待应用：恢复默认" : "";
            SetNoteVisibility(_recoverNote);

            _applyButton.IsEnabled = !_applying && _connected && PendingChanges().Count > 0;
            _status.Text = _progressText.Length > 0 ? _progressText
                : (!_connected ? "控制服务未连接" : (PendingChanges().Count > 0 ? "待应用 " + PendingChanges().Count + " 项" : "选择后点击应用更改"));
        }

        private static void SetNoteVisibility(TextBlock note)
        {
            if (note != null)
                note.Visibility = string.IsNullOrEmpty(note.Text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private static void SyncPair(Dictionary<string, Button> buttons, string selected, bool enabled)
        {
            foreach (KeyValuePair<string, Button> pair in buttons)
            {
                bool isSelected = pair.Key == selected;
                pair.Value.IsEnabled = enabled;
                Theme.SetOptionSelected(pair.Value, isSelected);
            }
        }

        private void RebuildOptions(WrapPanel panel, Dictionary<string, Button> buttons, List<string> values,
            string idPrefix, string live, string staged, bool enabled, Action<string> onSelect)
        {
            panel.Children.Clear();
            buttons.Clear();
            foreach (string value in values)
            {
                string captured = value;
                Button button = Theme.OptionButton(UiState.DisplayModeText(value), delegate { onSelect(captured); });
                button.MinWidth = 56;
                button.MinHeight = 28;
                button.Padding = new Thickness(9, 3, 9, 3);
                button.Margin = new Thickness(0, 0, 6, 6);
                AutomationProperties.SetAutomationId(button, idPrefix + value);
                buttons[value] = button;
                panel.Children.Add(button);
            }
            SyncPair(buttons, staged.Length > 0 ? staged : live, enabled);
        }

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // The other pages keep their content inside one white card; the display page joins
            // them so the frame, title and footer read the same.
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

            _title = new TextBlock();
            _title.Text = "显示设置";
            _title.FontSize = 18;
            _title.FontWeight = FontWeights.Bold;
            _title.Foreground = Theme.Ink;
            Grid.SetRow(_title, 0);
            cardGrid.Children.Add(_title);

            _effect = new TextBlock();
            _effect.FontSize = 11;
            _effect.Foreground = Theme.Muted;
            _effect.TextWrapping = TextWrapping.Wrap;
            AutomationProperties.SetAutomationId(_effect, "Display.EffectState");
            Border effectBar = Theme.SubtleCard(_effect);
            effectBar.Padding = new Thickness(10, 6, 10, 6);
            effectBar.Margin = new Thickness(0, 8, 0, 10);
            Grid.SetRow(effectBar, 1);
            cardGrid.Children.Add(effectBar);

            _body = new StackPanel();
            _body.Margin = new Thickness(0);
            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            Theme.Chrome(scroll);
            scroll.Content = _body;
            Grid.SetRow(scroll, 2);
            cardGrid.Children.Add(scroll);

            card.Child = cardGrid;
            Grid.SetRow(card, 0);
            root.Children.Add(card);

            Grid halves = new Grid();
            halves.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42, GridUnitType.Star) });
            halves.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            halves.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58, GridUnitType.Star) });

            StackPanel left = new StackPanel();
            AddPairSection("console", "厂商色彩组件", _consoleButtons, "Display.VendorConsole.",
                new string[] { "false", "true" }, ControlSpec.ConsoleLabel, left, out _consoleNote,
                delegate(string value) { SelectConsole(value); });
            left.Children.Add(Divider());
            AddPairSection("management", "显示色彩管理", _managementButtons, "Display.Management.",
                new string[] { "false", "true" }, ControlSpec.BoolLabel, left, out _managementNote,
                delegate(string value) { SelectManagement(value); });
            left.Children.Add(Divider());

            _rowKeys.Add("mode");
            StackPanel modeSection = Section("活动显示模式");
            modeSection.Margin = new Thickness(0);
            _modeOptions = new WrapPanel();
            modeSection.Children.Add(_modeOptions);
            _modeNote = Note();
            modeSection.Children.Add(_modeNote);
            left.Children.Add(modeSection);

            Border leftCard = Theme.SubtleCard(left);
            leftCard.Padding = new Thickness(14, 12, 14, 12);
            leftCard.VerticalAlignment = VerticalAlignment.Stretch;
            Grid.SetColumn(leftCard, 0);
            halves.Children.Add(leftCard);

            StackPanel right = new StackPanel();

            _rowKeys.Add("edit");
            DockPanel editHeader = new DockPanel();
            editHeader.LastChildFill = false;
            editHeader.Margin = new Thickness(0, 0, 0, 8);
            TextBlock editTitle = new TextBlock();
            editTitle.Text = "模式色彩编辑";
            editTitle.FontSize = 13;
            editTitle.FontWeight = FontWeights.Bold;
            editTitle.Foreground = Theme.Ink;
            editTitle.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(editTitle, Dock.Left);
            editHeader.Children.Add(editTitle);

            _recoverButton = Theme.DangerOutlinedButton("恢复该模式默认设置", delegate { RequestRecover(); });
            _recoverButton.MinWidth = 132;
            _recoverButton.MinHeight = 28;
            _recoverButton.Padding = new Thickness(10, 2, 10, 2);
            _recoverButton.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(_recoverButton, "Display.Recover");
            DockPanel.SetDock(_recoverButton, Dock.Right);
            editHeader.Children.Add(_recoverButton);
            right.Children.Add(editHeader);

            _editOptions = new WrapPanel();
            _editOptions.Margin = new Thickness(0, 0, 0, 2);
            right.Children.Add(_editOptions);
            _editNote = Note();
            right.Children.Add(_editNote);

            _recoverNote = Note();
            _recoverNote.Foreground = Theme.Amber;
            _recoverNote.Margin = new Thickness(0, 2, 0, 2);
            right.Children.Add(_recoverNote);

            right.Children.Add(Divider());

            _rowKeys.Add("color");
            StackPanel colorSection = new StackPanel();
            AddSlider(colorSection, "BrightnessAc", "外接电源亮度", 0, 100, 1);
            AddSlider(colorSection, "BrightnessDc", "电池亮度", 0, 100, 1);
            AddSlider(colorSection, "Contrast", "对比度", 0, 100, 1);
            AddSlider(colorSection, "ColorTemp", "色温（K）", 4000, 10000, 100);
            AddSlider(colorSection, "R", "红", 0, 255, 1);
            AddSlider(colorSection, "G", "绿", 0, 255, 1);
            AddSlider(colorSection, "B", "蓝", 0, 255, 1);

            Grid previewRow = new Grid();
            previewRow.Margin = new Thickness(0, 6, 0, 0);
            previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            previewRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock previewLabel = new TextBlock();
            previewLabel.Text = "RGB 预览";
            previewLabel.FontSize = 12;
            previewLabel.Foreground = Theme.Muted;
            previewLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(previewLabel, 0);
            previewRow.Children.Add(previewLabel);

            StackPanel previewRight = new StackPanel();
            previewRight.Orientation = Orientation.Horizontal;
            previewRight.VerticalAlignment = VerticalAlignment.Center;
            _preview = new Border();
            _preview.Width = 44;
            _preview.Height = 20;
            _preview.BorderBrush = Theme.Line;
            _preview.BorderThickness = new Thickness(1);
            previewRight.Children.Add(_preview);
            _previewText = new TextBlock();
            _previewText.FontFamily = Theme.MonoFont;
            _previewText.FontSize = 12;
            _previewText.Foreground = Theme.Muted;
            _previewText.VerticalAlignment = VerticalAlignment.Center;
            _previewText.Margin = new Thickness(8, 0, 0, 0);
            previewRight.Children.Add(_previewText);
            Grid.SetColumn(previewRight, 1);
            previewRow.Children.Add(previewRight);
            colorSection.Children.Add(previewRow);
            right.Children.Add(colorSection);

            _rowKeys.Add("recover");

            Border rightCard = Theme.SubtleCard(right);
            rightCard.Padding = new Thickness(14, 12, 14, 12);
            rightCard.VerticalAlignment = VerticalAlignment.Stretch;
            Grid.SetColumn(rightCard, 2);
            halves.Children.Add(rightCard);

            _body.Children.Add(halves);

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
            _status.Margin = new Thickness(12, 0, 12, 0);
            AutomationProperties.SetAutomationId(_status, "SettingsStatus");
            Grid.SetColumn(_status, 1);
            footer.Children.Add(_status);
            _applyButton = Theme.PrimaryButton("应用更改", delegate { RequestApply(); });
            _applyButton.MinWidth = 100;
            AutomationProperties.SetAutomationId(_applyButton, "SettingsApply");
            Grid.SetColumn(_applyButton, 2);
            footer.Children.Add(_applyButton);
            Grid.SetRow(footer, 1);
            root.Children.Add(footer);

            Root = root;
        }

        private static Border Divider()
        {
            Border line = new Border();
            line.Height = 1;
            line.Background = Theme.LineSubtle;
            line.Margin = new Thickness(0, 10, 0, 10);
            return line;
        }

        private void AddPairSection(string key, string title, Dictionary<string, Button> buttons,
            string idPrefix, string[] values, Func<string, string> labeler, Panel target, out TextBlock note,
            Action<string> onSelect)
        {
            _rowKeys.Add(key);
            StackPanel section = Section(title);
            section.Margin = new Thickness(0);
            WrapPanel options = new WrapPanel();
            foreach (string value in values)
            {
                string captured = value;
                Button button = Theme.OptionButton(labeler(value), delegate { onSelect(captured); });
                button.MinWidth = 76;
                button.MinHeight = 30;
                button.Margin = new Thickness(0, 0, 8, 0);
                AutomationProperties.SetAutomationId(button, idPrefix + value);
                buttons[value] = button;
                options.Children.Add(button);
            }
            section.Children.Add(options);
            note = Note();
            section.Children.Add(note);
            target.Children.Add(section);
        }

        private StackPanel Section(string title)
        {
            StackPanel section = new StackPanel();
            section.Margin = new Thickness(0, 0, 0, 10);
            TextBlock label = new TextBlock();
            label.Text = title;
            label.FontSize = 13;
            label.FontWeight = FontWeights.Bold;
            label.Foreground = Theme.Ink;
            label.Margin = new Thickness(0, 0, 0, 6);
            section.Children.Add(label);
            return section;
        }

        private TextBlock Note()
        {
            TextBlock note = new TextBlock();
            note.FontSize = 11;
            note.Foreground = Theme.Muted;
            note.Margin = new Thickness(0, 5, 0, 0);
            note.TextWrapping = TextWrapping.Wrap;
            note.Visibility = Visibility.Collapsed;
            return note;
        }

        private void AddSlider(StackPanel section, string field, string label, int min, int max, int step)
        {
            SliderRow row = new SliderRow();
            row.Field = field;
            row.Min = min;
            row.Max = max;
            row.Step = step;

            Grid line = new Grid();
            line.Margin = new Thickness(0, 0, 0, 6);
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            row.Line = line;

            TextBlock name = new TextBlock();
            name.Text = label;
            name.FontSize = 12;
            name.Foreground = Theme.Muted;
            name.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(name, 0);
            line.Children.Add(name);

            Slider slider = new Slider();
            slider.Minimum = min;
            slider.Maximum = max;
            slider.SmallChange = step;
            slider.LargeChange = step * 10;
            slider.TickFrequency = step;
            slider.IsSnapToTickEnabled = step > 1;
            slider.HorizontalAlignment = HorizontalAlignment.Stretch;
            slider.VerticalAlignment = VerticalAlignment.Center;
            Theme.Chrome(slider);
            string captured = field;
            slider.ValueChanged += delegate(object sender, RoutedPropertyChangedEventArgs<double> e)
            {
                if (_syncing) return;
                SetField(captured, (int)Math.Round(e.NewValue));
            };
            string idPrefix = field == "R" || field == "G" || field == "B" ? "Display.Color." : "Display.";
            AutomationProperties.SetAutomationId(slider, idPrefix + field);
            row.Slider = slider;
            Grid.SetColumn(slider, 1);
            line.Children.Add(slider);

            TextBlock value = new TextBlock();
            value.FontFamily = Theme.MonoFont;
            value.FontSize = 12;
            value.Foreground = Theme.Ink;
            value.TextAlignment = TextAlignment.Right;
            value.VerticalAlignment = VerticalAlignment.Center;
            value.Margin = new Thickness(8, 0, 0, 0);
            row.Value = value;
            Grid.SetColumn(value, 2);
            line.Children.Add(value);

            section.Children.Add(line);
            _sliders.Add(row);
        }

        private void RequestApply()
        {
            List<KeyValuePair<string, string>> writes = PendingChanges();
            if (writes.Count == 0 || _applying) return;
            if (ApplyRequested != null) ApplyRequested(writes);
        }

        private void RequestBack()
        {
            if (BackRequested != null) BackRequested();
        }

        private void RequestRecover()
        {
            if (!_connected || _editMode.Length == 0 || _applying || _editMode == "Standard") return;
            if (RecoverRequested != null) RecoverRequested();
        }
    }
}