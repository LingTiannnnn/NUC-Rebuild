using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace NUCFix.Ui
{
    internal sealed class ProfileConfigPage : IWriteProgress
    {
        private sealed class ProfileRow
        {
            public string Index;
            public string Title;
            public int LiveAcCpu;
            public int LiveAcFan;
            public int LiveDcCpu;
            public int LiveDcFan;
            public int AcCpu;
            public int AcFan;
            public int DcCpu;
            public int DcFan;
            public bool Changed;
            public string RenderKey = "";
            public TextBlock ActiveBadge;
            public TextBlock Note;
            public WrapPanel AcCpuOptions;
            public WrapPanel AcFanOptions;
            public WrapPanel DcCpuOptions;
            public WrapPanel DcFanOptions;
        }

        private static readonly string[] PowerLabels = new string[] { "性能", "平衡", "省电" };
        private static readonly string[] FanLabels = new string[] { "性能", "标准", "静音" };

        private TextBlock _title;
        private StackPanel _rowsPanel;
        private TextBlock _status;
        private Button _backButton;
        private Button _applyButton;
        private TextBlock _acActiveBadge;
        private TextBlock _dcActiveBadge;
        private readonly List<ProfileRow> _rows = new List<ProfileRow>();
        private Dictionary<string, object> _snapshot;
        private bool _connected;
        private bool _benchmarkOn;
        private bool _profilesAvailable;
        private bool _applying;
        private bool _hasApplyResult;
        private string _progressText = "";

        public event Action<List<KeyValuePair<string, string>>> ApplyRequested;
        public event Action BackRequested;

        public FrameworkElement Root { get; private set; }
        public Button ApplyButton { get { return _applyButton; } }
        public string BackButtonText { get { return _backButton != null ? Convert.ToString(_backButton.Content, CultureInfo.InvariantCulture) : ""; } }
        public int RowCount { get { return _rows.Count; } }
        public bool IsLocked { get { return _benchmarkOn || !_connected || !_profilesAvailable; } }
        public string StatusText { get { return _status.Text; } }

        public ProfileConfigPage()
        {
            BuildLayout();
        }

        public void Show(Dictionary<string, object> snapshot, bool connected, bool benchmarkOn)
        {
            Show(snapshot, connected, benchmarkOn, "返回性能");
        }

        public void Show(Dictionary<string, object> snapshot, bool connected, bool benchmarkOn, string backText)
        {
            _snapshot = snapshot;
            _connected = connected;
            _benchmarkOn = benchmarkOn;
            _applying = false;
            _hasApplyResult = false;
            _progressText = "";
            if (_backButton != null)
            {
                _backButton.Content = string.IsNullOrEmpty(backText) ? "返回性能" : backText;
            }
            BuildRows();
            UpdateStatus();
        }

        public void Update(Dictionary<string, object> snapshot, bool connected, bool benchmarkOn)
        {
            _snapshot = snapshot;
            _connected = connected;
            if (benchmarkOn && !_benchmarkOn) ClearStaged();
            _benchmarkOn = benchmarkOn;

            List<ProfileRow> parsed = ParseProfiles(snapshot);
            _profilesAvailable = parsed.Count > 0;
            if (parsed.Count != _rows.Count)
            {
                BuildRows();
            }
            else
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    ProfileRow row = _rows[i];
                    ProfileRow live = FindParsed(parsed, row.Index);
                    if (live == null) continue;
                    row.LiveAcCpu = live.LiveAcCpu;
                    row.LiveAcFan = live.LiveAcFan;
                    row.LiveDcCpu = live.LiveDcCpu;
                    row.LiveDcFan = live.LiveDcFan;
                    if (!row.Changed)
                    {
                        row.AcCpu = row.LiveAcCpu;
                        row.AcFan = row.LiveAcFan;
                        row.DcCpu = row.LiveDcCpu;
                        row.DcFan = row.LiveDcFan;
                    }
                    else
                    {
                        NormalizeRow(row);
                    }
                }
                RenderRows();
                UpdatePowerBadges();
            }
            UpdateStatus();
        }

        public bool IsOptionEnabled(string index, bool ac, bool fan, int value)
        {
            ProfileRow row = FindRow(index);
            if (row == null) return false;
            WrapPanel panel = fan ? (ac ? row.AcFanOptions : row.DcFanOptions) : (ac ? row.AcCpuOptions : row.DcCpuOptions);
            if (panel == null) return false;
            string id = "ProfileConfig." + (ac ? "Ac" : "Dc") + (fan ? "Fan" : "Cpu") + "." + index + "."
                + value.ToString(CultureInfo.InvariantCulture);
            for (int i = 0; i < panel.Children.Count; i++)
            {
                Button option = panel.Children[i] as Button;
                if (option != null && AutomationProperties.GetAutomationId(option) == id)
                {
                    return option.IsEnabled;
                }
            }
            return false;
        }

        public string RowLabel(int index)
        {
            return _rows[index].Title;
        }

        public string RowValues(int index)
        {
            ProfileRow row = _rows[index];
            return row.AcCpu.ToString(CultureInfo.InvariantCulture) + "/" + row.AcFan.ToString(CultureInfo.InvariantCulture)
                + "/" + row.DcCpu.ToString(CultureInfo.InvariantCulture) + "/" + row.DcFan.ToString(CultureInfo.InvariantCulture);
        }

        public bool RowChanged(int index)
        {
            return _rows[index].Changed;
        }

        public bool SelectMode(string index, bool ac, bool fan, int value)
        {
            if (IsLocked || _applying) return false;
            if (value < 1 || value > 3) return false;
            ProfileRow row = FindRow(index);
            if (row == null) return false;
            if (fan && value == 3 && (ac ? row.AcCpu : row.DcCpu) == 1) return false;

            if (fan)
            {
                if (ac) row.AcFan = value; else row.DcFan = value;
            }
            else
            {
                if (ac) row.AcCpu = value; else row.DcCpu = value;
            }

            NormalizeRow(row);
            UpdateChanged(row);
            _hasApplyResult = false;
            RenderRows();
            UpdateStatus();
            return true;
        }

        public List<KeyValuePair<string, string>> PendingChanges()
        {
            List<KeyValuePair<string, string>> changes = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < _rows.Count; i++)
            {
                ProfileRow row = _rows[i];
                if (!row.Changed) continue;
                string value = row.Index + "|" + row.AcCpu.ToString(CultureInfo.InvariantCulture)
                    + "|" + row.AcFan.ToString(CultureInfo.InvariantCulture)
                    + "|" + row.DcCpu.ToString(CultureInfo.InvariantCulture)
                    + "|" + row.DcFan.ToString(CultureInfo.InvariantCulture);
                changes.Add(new KeyValuePair<string, string>("profileConfig", value));
            }
            return changes;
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
            _hasApplyResult = false;
            _progressText = "";
            ClearStaged();
            RenderRows();
            string text = "已应用 " + confirmed.ToString() + " 项";
            if (failed > 0) text += "，失败 " + failed.ToString() + " 项";
            if (stopped && !string.IsNullOrEmpty(reason)) text += "；" + reason;
            _status.Text = text;
            _hasApplyResult = true;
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
            _title.Text = "性能档位高级设置";
            _title.FontSize = 18;
            _title.FontWeight = FontWeights.Bold;
            _title.Foreground = Theme.Ink;
            _title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_title, Dock.Left);
            header.Children.Add(_title);

            Grid.SetRow(header, 0);
            cardGrid.Children.Add(header);

            TextBlock subtitle = new TextBlock();
            subtitle.Text = "配置各档位在外接电源与电池下的电源与风扇模式；电源模式为性能时，风扇不可选静音。";
            subtitle.FontSize = 11;
            subtitle.Foreground = Theme.Muted;
            subtitle.TextWrapping = TextWrapping.Wrap;
            subtitle.Margin = new Thickness(0, 6, 0, 0);
            Grid.SetRow(subtitle, 1);
            cardGrid.Children.Add(subtitle);

            _rowsPanel = new StackPanel();
            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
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

            _backButton = Theme.OutlinedButton("返回性能", delegate { RequestBack(); });
            AutomationProperties.SetAutomationId(_backButton, "ProfileConfigBack");
            Grid.SetColumn(_backButton, 0);
            footer.Children.Add(_backButton);

            _status = new TextBlock();
            _status.FontSize = 11;
            _status.Foreground = Theme.Muted;
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.Margin = new Thickness(12, 0, 12, 0);
            AutomationProperties.SetAutomationId(_status, "ProfileConfigStatus");
            Grid.SetColumn(_status, 1);
            footer.Children.Add(_status);

            _applyButton = Theme.PrimaryButton("应用更改", delegate { Apply(); });
            _applyButton.MinWidth = 100;
            _applyButton.IsEnabled = false;
            AutomationProperties.SetAutomationId(_applyButton, "ProfileConfigApply");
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
            _acActiveBadge = null;
            _dcActiveBadge = null;

            List<ProfileRow> parsed = ParseProfiles(_snapshot);
            _profilesAvailable = parsed.Count > 0;
            if (parsed.Count == 0)
            {
                TextBlock empty = new TextBlock();
                empty.Text = _connected ? "性能配置数据不可用" : "控制服务未连接";
                empty.FontSize = 12;
                empty.Foreground = Theme.Muted;
                empty.Margin = new Thickness(0, 10, 0, 10);
                _rowsPanel.Children.Add(empty);
                return;
            }

            StackPanel tableBody = new StackPanel();
            AddHeaderRow(tableBody);
            for (int i = 0; i < parsed.Count; i++)
            {
                ProfileRow row = parsed[i];
                BuildRowView(tableBody, row, i == parsed.Count - 1);
                _rows.Add(row);
            }
            Border tableCard = Theme.SubtleCard(tableBody);
            tableCard.Padding = new Thickness(16, 12, 16, 12);
            _rowsPanel.Children.Add(tableCard);
            UpdatePowerBadges();
            RenderRows();
        }

        private void AddHeaderRow(Panel target)
        {
            Grid header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddHeaderCell(header, 0, "档位", 0);
            _acActiveBadge = AddPowerHeaderCell(header, 1, "外接电源", 0);
            _dcActiveBadge = AddPowerHeaderCell(header, 2, "电池", 18);

            Border border = new Border();
            border.BorderBrush = Theme.LineSubtle;
            border.BorderThickness = new Thickness(0, 0, 0, 1);
            border.Padding = new Thickness(0, 0, 0, 8);
            border.Child = header;
            target.Children.Add(border);
        }

        private static void AddHeaderCell(Grid grid, int column, string text, double left)
        {
            TextBlock block = new TextBlock();
            block.Text = text;
            block.FontSize = 12;
            block.FontWeight = FontWeights.Bold;
            block.Foreground = Theme.Ink;
            block.Margin = new Thickness(left, 0, 10, 0);
            Grid.SetColumn(block, column);
            grid.Children.Add(block);
        }

        private static TextBlock AddPowerHeaderCell(Grid grid, int column, string text, double left)
        {
            StackPanel panel = new StackPanel();
            panel.Orientation = Orientation.Horizontal;
            panel.Margin = new Thickness(left, 0, 10, 0);

            TextBlock block = new TextBlock();
            block.Text = text;
            block.FontSize = 12;
            block.FontWeight = FontWeights.Bold;
            block.Foreground = Theme.Ink;
            block.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(block);

            TextBlock badge = new TextBlock();
            badge.Text = " · 生效中";
            badge.FontSize = 11;
            badge.Foreground = Theme.Green;
            badge.VerticalAlignment = VerticalAlignment.Center;
            badge.Visibility = Visibility.Collapsed;
            panel.Children.Add(badge);

            Grid.SetColumn(panel, column);
            grid.Children.Add(panel);
            return badge;
        }

        private void UpdatePowerBadges()
        {
            if (_acActiveBadge == null || _dcActiveBadge == null) return;
            bool powerKnown = _snapshot != null && UiState.GetBool(_snapshot, "powerKnown");
            bool pluggedIn = _snapshot != null && UiState.GetBool(_snapshot, "powerPluggedIn");
            _acActiveBadge.Visibility = powerKnown && pluggedIn ? Visibility.Visible : Visibility.Collapsed;
            _dcActiveBadge.Visibility = powerKnown && !pluggedIn ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BuildRowView(Panel target, ProfileRow row, bool isLast)
        {
            Border block = new Border();
            block.BorderBrush = Theme.LineSubtle;
            block.BorderThickness = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 1);
            block.Padding = isLast ? new Thickness(0, 12, 0, 4) : new Thickness(0, 12, 0, 12);

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel label = new StackPanel();
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 8, 0);

            StackPanel titleLine = new StackPanel();
            titleLine.Orientation = Orientation.Horizontal;
            TextBlock title = new TextBlock();
            title.Text = row.Title;
            title.FontSize = 13;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            title.VerticalAlignment = VerticalAlignment.Center;
            titleLine.Children.Add(title);

            row.ActiveBadge = new TextBlock();
            row.ActiveBadge.Text = " · 当前";
            row.ActiveBadge.FontSize = 11;
            row.ActiveBadge.Foreground = Theme.Green;
            row.ActiveBadge.VerticalAlignment = VerticalAlignment.Center;
            row.ActiveBadge.Visibility = Visibility.Collapsed;
            titleLine.Children.Add(row.ActiveBadge);
            label.Children.Add(titleLine);

            row.Note = new TextBlock();
            row.Note.FontSize = 11;
            row.Note.Foreground = Theme.Amber;
            row.Note.Margin = new Thickness(0, 3, 0, 0);
            row.Note.Visibility = Visibility.Collapsed;
            label.Children.Add(row.Note);
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            StackPanel ac = new StackPanel();
            ac.Margin = new Thickness(0, 0, 18, 0);
            row.AcCpuOptions = AddModeLine(ac, "电源模式", 0);
            row.AcFanOptions = AddModeLine(ac, "风扇模式", 8);
            Grid.SetColumn(ac, 1);
            grid.Children.Add(ac);

            Border divider = new Border();
            divider.BorderBrush = Theme.LineSubtle;
            divider.BorderThickness = new Thickness(1, 0, 0, 0);
            divider.Padding = new Thickness(18, 0, 0, 0);
            StackPanel dc = new StackPanel();
            row.DcCpuOptions = AddModeLine(dc, "电源模式", 0);
            row.DcFanOptions = AddModeLine(dc, "风扇模式", 8);
            divider.Child = dc;
            Grid.SetColumn(divider, 2);
            grid.Children.Add(divider);

            block.Child = grid;
            target.Children.Add(block);
        }

        private static WrapPanel AddModeLine(StackPanel column, string label, double topMargin)
        {
            Grid line = new Grid();
            line.Margin = new Thickness(0, topMargin, 0, 0);
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock text = new TextBlock();
            text.Text = label;
            text.FontSize = 11;
            text.Foreground = Theme.Muted;
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(text, 0);
            line.Children.Add(text);

            WrapPanel options = new WrapPanel();
            options.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(options, 1);
            line.Children.Add(options);

            column.Children.Add(line);
            return options;
        }

        private void RenderRows()
        {
            string activeProfile = _snapshot != null ? UiState.GetString(_snapshot, "profile") : "";
            for (int i = 0; i < _rows.Count; i++)
            {
                ProfileRow row = _rows[i];
                if (row.ActiveBadge != null)
                {
                    bool isActive = !_benchmarkOn && activeProfile == row.Index;
                    row.ActiveBadge.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
                }
                row.Note.Text = row.Changed ? "待应用" : "";
                row.Note.Visibility = row.Changed ? Visibility.Visible : Visibility.Collapsed;
                string renderKey = (IsLocked ? "1" : "0") + (_applying ? "1" : "0") + "|" +
                    row.AcCpu.ToString(CultureInfo.InvariantCulture) + "/" + row.AcFan.ToString(CultureInfo.InvariantCulture)
                    + "/" + row.DcCpu.ToString(CultureInfo.InvariantCulture) + "/" + row.DcFan.ToString(CultureInfo.InvariantCulture);
                if (renderKey == row.RenderKey) continue;
                row.RenderKey = renderKey;
                RenderOptions(row.AcCpuOptions, row.Index, true, false, PowerLabels, row.AcCpu, row.AcCpu);
                RenderOptions(row.AcFanOptions, row.Index, true, true, FanLabels, row.AcFan, row.AcCpu);
                RenderOptions(row.DcCpuOptions, row.Index, false, false, PowerLabels, row.DcCpu, row.DcCpu);
                RenderOptions(row.DcFanOptions, row.Index, false, true, FanLabels, row.DcFan, row.DcCpu);
            }
        }

        private void RenderOptions(WrapPanel panel, string index, bool ac, bool fan, string[] labels, int selected, int cpuMode)
        {
            panel.Children.Clear();
            for (int i = 0; i < labels.Length; i++)
            {
                int value = i + 1;
                bool isAc = ac;
                bool isFan = fan;
                string profileIndex = index;
                Button option = Theme.OptionButton(labels[i], delegate { SelectMode(profileIndex, isAc, isFan, value); });
                Theme.SetOptionSelected(option, value == selected);
                option.MinWidth = 62;
                option.MinHeight = 30;
                option.Padding = new Thickness(10, 4, 10, 4);
                option.Margin = i == labels.Length - 1 ? new Thickness(0) : new Thickness(0, 0, 6, 0);
                option.IsEnabled = !IsLocked && !_applying && !(fan && value == 3 && cpuMode == 1);
                AutomationProperties.SetAutomationId(option,
                    "ProfileConfig." + (ac ? "Ac" : "Dc") + (fan ? "Fan" : "Cpu") + "." + index + "." +
                    value.ToString(CultureInfo.InvariantCulture));
                panel.Children.Add(option);
            }
        }

        private void UpdateStatus()
        {
            if (_applying)
            {
                _applyButton.IsEnabled = false;
                if (!string.IsNullOrEmpty(_progressText)) _status.Text = _progressText;
                return;
            }

            int pending = PendingChanges().Count;
            _applyButton.IsEnabled = !IsLocked && pending > 0;
            if (!_connected)
            {
                _hasApplyResult = false;
                _status.Text = "控制服务未连接";
            }
            else if (!_profilesAvailable)
            {
                _hasApplyResult = false;
                _status.Text = "性能配置数据不可用";
            }
            else if (_benchmarkOn)
            {
                _hasApplyResult = false;
                _status.Text = "狂暴模式已开启，无法调整高级设置";
            }
            else if (pending > 0)
            {
                _hasApplyResult = false;
                _status.Text = "有 " + pending.ToString() + " 项未应用";
            }
            else if (!_hasApplyResult)
            {
                _status.Text = "调整后点击应用更改";
            }
        }

        private void Apply()
        {
            if (_applying || IsLocked) return;
            List<KeyValuePair<string, string>> changes = PendingChanges();
            if (changes.Count == 0) return;

            _applying = true;
            _hasApplyResult = false;
            _progressText = "正在应用…";
            _status.Text = _progressText;
            _applyButton.IsEnabled = false;
            Action<List<KeyValuePair<string, string>>> handler = ApplyRequested;
            if (handler != null) handler(changes);
        }

        private void ClearStaged()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                ProfileRow row = _rows[i];
                row.AcCpu = row.LiveAcCpu;
                row.AcFan = row.LiveAcFan;
                row.DcCpu = row.LiveDcCpu;
                row.DcFan = row.LiveDcFan;
                row.Changed = false;
                row.Note.Text = "";
                row.Note.Visibility = Visibility.Collapsed;
                row.RenderKey = "";
            }
        }

        private void UpdateChanged(ProfileRow row)
        {
            row.Changed = row.AcCpu != row.LiveAcCpu || row.AcFan != row.LiveAcFan
                || row.DcCpu != row.LiveDcCpu || row.DcFan != row.LiveDcFan;
        }

        private static void NormalizeRow(ProfileRow row)
        {
            if (row.AcCpu == 1 && row.AcFan == 3) row.AcFan = 1;
            if (row.DcCpu == 1 && row.DcFan == 3) row.DcFan = 1;
        }

        private ProfileRow FindRow(string index)
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Index == index) return _rows[i];
            }
            return null;
        }

        private static ProfileRow FindParsed(List<ProfileRow> rows, string index)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Index == index) return rows[i];
            }
            return null;
        }

        private static List<ProfileRow> ParseProfiles(Dictionary<string, object> snapshot)
        {
            List<ProfileRow> rows = new List<ProfileRow>();
            if (snapshot == null) return rows;
            object profilesValue;
            if (!snapshot.TryGetValue("profiles", out profilesValue)) return rows;
            IList profiles = profilesValue as IList;
            if (profiles == null) return rows;

            for (int i = 0; i < profiles.Count; i++)
            {
                Dictionary<string, object> map = profiles[i] as Dictionary<string, object>;
                if (map == null) continue;
                string index = Convert.ToString(map.ContainsKey("index") ? map["index"] : "", CultureInfo.InvariantCulture);
                Dictionary<string, object> ac = map.ContainsKey("ac") ? map["ac"] as Dictionary<string, object> : null;
                Dictionary<string, object> dc = map.ContainsKey("dc") ? map["dc"] as Dictionary<string, object> : null;
                if (index.Length == 0 || ac == null || dc == null) continue;

                ProfileRow row = new ProfileRow();
                row.Index = index;
                row.Title = UiState.ProfileText(index);
                row.LiveAcCpu = ReadInt(ac, "cpuMode");
                row.LiveAcFan = ReadInt(ac, "fanMode");
                row.LiveDcCpu = ReadInt(dc, "cpuMode");
                row.LiveDcFan = ReadInt(dc, "fanMode");
                row.AcCpu = row.LiveAcCpu;
                row.AcFan = row.LiveAcFan;
                row.DcCpu = row.LiveDcCpu;
                row.DcFan = row.LiveDcFan;
                rows.Add(row);
            }
            return rows;
        }

        private static int ReadInt(Dictionary<string, object> map, string key)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return 0;
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        private void RequestBack()
        {
            Action handler = BackRequested;
            if (handler != null) handler();
        }
    }
}
