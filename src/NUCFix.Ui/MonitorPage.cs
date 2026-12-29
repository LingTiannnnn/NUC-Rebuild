using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NUCFix.Ui
{
    internal sealed class MonitorPage
    {
        private TextBlock _pidText;
        private TextBlock _reconnectText;
        private TextBlock _profileText;
        private TextBlock _benchmarkText;
        private TextBlock _passiveText;
        private TextBlock _batteryText;
        private TextBlock _whisperText;
        private TextBlock _restoreText;
        private TextBlock _lastErrorText;
        private TextBlock _errorDetailText;
        private TextBlock _metricsText;
        private TextBlock _metricsNote;
        private TextBlock _footerText;
        private TextBlock _ageText;
        private ScrollViewer _bodyScroll;
        private Border _rawCard;
        private ScrollViewer _rawScroll;
        private Button _rawToggle;
        private bool _rawExpanded;
        private readonly Dictionary<string, TextBlock> _cells = new Dictionary<string, TextBlock>(StringComparer.Ordinal);

        public event Action BackRequested;
        public event Action RefreshRequested;
        public event Action RawToggled;

        public FrameworkElement Root { get; private set; }

        public MonitorPage()
        {
            BuildLayout();
        }

        public void SetSnapshot(Dictionary<string, object> snapshot)
        {
            int pid = UiState.GetInt(snapshot, "servicePid");
            _pidText.Text = pid > 0 ? pid.ToString(CultureInfo.InvariantCulture) : "—";
            int reconnects = UiState.GetInt(snapshot, "reconnectCount");
            _reconnectText.Text = reconnects.ToString(CultureInfo.InvariantCulture);
            _reconnectText.Foreground = reconnects > 0 ? Theme.Amber : Theme.Ink;
            _profileText.Text = UiState.ProfileText(UiState.GetString(snapshot, "profile"));
            bool benchKnown = UiState.GetBool(snapshot, "benchmarkModeKnown");
            bool benchOn = UiState.GetBool(snapshot, "benchmarkMode");
            _benchmarkText.Text = UiState.BoolText(benchOn, benchKnown);
            _benchmarkText.Foreground = benchKnown && benchOn ? Theme.Amber : Theme.Ink;
            _passiveText.Text = UiState.BoolText(UiState.GetBool(snapshot, "passiveCooling"), UiState.GetBool(snapshot, "passiveCoolingKnown"));
            _batteryText.Text = BatteryText(snapshot);
            _whisperText.Text = WhisperText(snapshot);
            string restore = UiState.RestoreText(snapshot);
            _restoreText.Text = restore;
            _restoreText.Foreground = restore.StartsWith("部分失败", StringComparison.Ordinal)
                ? Theme.Red
                : (restore.StartsWith("正在", StringComparison.Ordinal) || restore.StartsWith("等待", StringComparison.Ordinal)
                    ? Theme.Amber : Theme.Ink);
            UpdateHardware(snapshot);
        }

        public void SetMetrics(string text)
        {
            _metricsText.Text = text;
        }

        public void SetMetricsNote(string text)
        {
            _metricsNote.Text = text;
            _metricsNote.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        public string MetricsNote { get { return _metricsNote.Text; } }

        public void SetFooter(string text)
        {
            _footerText.Text = text;
        }

        public void SetError(string primary, string detail)
        {
            _lastErrorText.Text = primary;
            _lastErrorText.Foreground = !string.IsNullOrEmpty(primary) && primary != "—" ? Theme.Red : Theme.Ink;
            _errorDetailText.Text = detail;
            _errorDetailText.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        }

        public void SetRefreshing()
        {
            _footerText.Text = "正在刷新…";
        }

        public string Value(string id)
        {
            TextBlock cell;
            return _cells.TryGetValue(id, out cell) ? cell.Text : "";
        }

        public int CellCount { get { return _cells.Count; } }

        public int FilledCells
        {
            get
            {
                int filled = 0;
                foreach (TextBlock cell in _cells.Values)
                {
                    if (cell.Text.Length > 0 && cell.Text != "—") filled++;
                }
                return filled;
            }
        }

        public bool RawExpanded { get { return _rawExpanded; } }

        public Button RawToggle { get { return _rawToggle; } }

        public void SetRawExpanded(bool expanded)
        {
            bool changed = expanded != _rawExpanded;
            _rawExpanded = expanded;
            if (_rawScroll != null) _rawScroll.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            if (_rawToggle != null) _rawToggle.Content = expanded ? "收起" : "展开";
            if (expanded && _bodyScroll != null && _rawCard != null)
            {
                _bodyScroll.Dispatcher.BeginInvoke(new Action(delegate { _rawCard.BringIntoView(); }),
                    System.Windows.Threading.DispatcherPriority.Background);
            }
            if (changed)
            {
                Action handler = RawToggled;
                if (handler != null) handler();
            }
        }

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            FrameworkElement body = BuildBody();
            Grid.SetRow(body, 0);
            root.Children.Add(body);

            DockPanel footer = BuildFooter();
            Grid.SetRow(footer, 1);
            root.Children.Add(footer);

            Root = root;
        }

        private Border BuildSummary()
        {
            Border summary = new Border();
            summary.Background = Theme.White;
            summary.BorderBrush = Theme.Line;
            summary.BorderThickness = new Thickness(1);
            summary.Margin = new Thickness(18, 12, 18, 0);
            summary.Padding = new Thickness(16, 10, 16, 10);
            summary.SnapsToDevicePixels = true;

            Grid grid = new Grid();
            for (int i = 0; i < 5; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            for (int i = 0; i < 2; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            AddCell(grid, 0, 0, "性能配置", out _profileText);
            AddCell(grid, 0, 1, "狂暴模式", out _benchmarkText);
            AddCell(grid, 0, 2, "被动散热", out _passiveText);
            AddCell(grid, 0, 3, "充电上限", out _batteryText);
            AddCell(grid, 0, 4, "Whisper 模式", out _whisperText);

            AddCell(grid, 1, 0, "服务进程", out _pidText);
            _pidText.FontFamily = Theme.MonoFont;
            AddCell(grid, 1, 1, "重连次数", out _reconnectText);
            _reconnectText.FontFamily = Theme.MonoFont;
            AddCell(grid, 1, 2, "启动恢复", out _restoreText);

            // The problem line is free-form text, so it takes the rest of the row.
            StackPanel errorCell = AddCell(grid, 1, 3, "最近问题", out _lastErrorText, 2);
            _lastErrorText.TextWrapping = TextWrapping.Wrap;
            _errorDetailText = new TextBlock();
            _errorDetailText.FontSize = 11;
            _errorDetailText.Foreground = Theme.Muted;
            _errorDetailText.TextWrapping = TextWrapping.Wrap;
            _errorDetailText.Margin = new Thickness(0, 1, 0, 0);
            _errorDetailText.Visibility = Visibility.Collapsed;
            errorCell.Children.Add(_errorDetailText);

            summary.Child = grid;
            return summary;
        }

        private FrameworkElement BuildBody()
        {
            _bodyScroll = new ScrollViewer();
            _bodyScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _bodyScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            Theme.Chrome(_bodyScroll);

            StackPanel stack = new StackPanel();
            stack.Children.Add(BuildSummary());
            stack.Children.Add(BuildHardware());
            _rawCard = BuildRaw();
            stack.Children.Add(_rawCard);
            _bodyScroll.Content = stack;
            return _bodyScroll;
        }

        private Border BuildHardware()
        {
            Border border = new Border();
            border.Background = Theme.White;
            border.BorderBrush = Theme.Line;
            border.BorderThickness = new Thickness(1);
            border.Margin = new Thickness(18, 10, 18, 0);
            border.Padding = new Thickness(16, 12, 16, 12);
            border.SnapsToDevicePixels = true;

            DockPanel panel = new DockPanel();

            TextBlock title = new TextBlock();
            title.Text = "硬件遥测";
            title.FontSize = 13;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(title, Dock.Left);

            _ageText = new TextBlock();
            _ageText.Text = "数据 —";
            _ageText.FontSize = 11;
            _ageText.Foreground = Theme.Muted;
            _ageText.HorizontalAlignment = HorizontalAlignment.Right;
            _ageText.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(_ageText, "MonAge");
            DockPanel.SetDock(_ageText, Dock.Right);

            DockPanel header = new DockPanel();
            header.LastChildFill = false;
            header.Margin = new Thickness(0, 0, 0, 8);
            header.Children.Add(title);
            header.Children.Add(_ageText);
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);

            _metricsNote = new TextBlock();
            _metricsNote.FontSize = 11;
            _metricsNote.Foreground = Theme.Red;
            _metricsNote.TextWrapping = TextWrapping.Wrap;
            _metricsNote.Margin = new Thickness(0, 0, 0, 8);
            _metricsNote.Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(_metricsNote, "MetricsStale");
            DockPanel.SetDock(_metricsNote, Dock.Top);
            panel.Children.Add(_metricsNote);

            Grid groups = new Grid();
            groups.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            groups.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            groups.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            groups.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            groups.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            groups.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            StackPanel cpuCol = SubGroup("处理器");
            AddRow(cpuCol, "使用率", "MonCpuUsage", true);
            AddRow(cpuCol, "温度", "MonCpuTemp", true);
            AddRow(cpuCol, "时钟频率", "MonCpuClock", false);
            AddRow(cpuCol, "最大睿频", "MonCpuTurbo", false);

            StackPanel memCol = SubGroup("内存");
            AddRow(memCol, "使用率", "MonMemUsage", true);
            AddRow(memCol, "可用", "MonMemUsable", false);
            AddRow(memCol, "总量", "MonMemTotal", false);
            AddRow(memCol, "频率", "MonMemClock", false);

            Border computeCard = BuildSplitSubCard(cpuCol, memCol);
            Grid.SetRow(computeCard, 0);
            Grid.SetColumn(computeCard, 0);
            groups.Children.Add(computeCard);

            StackPanel dgpuCol = SubGroup("独显 dGPU");
            AddRow(dgpuCol, "使用率", "MonGpuUsage", true);
            AddRow(dgpuCol, "温度", "MonGpuTemp", true);
            AddRow(dgpuCol, "核心频率", "MonGpuClock", false);
            AddRow(dgpuCol, "显存频率", "MonGpuMemClock", false);
            AddRow(dgpuCol, "显存容量", "MonGpuMemory", false);
            AddRow(dgpuCol, "P-State", "MonGpuPState", false);

            StackPanel igpuCol = SubGroup("核显 iGPU");
            AddRow(igpuCol, "使用率", "MonIgpuUsage", false);
            AddRow(igpuCol, "温度", "MonIgpuTemp", false);
            AddRow(igpuCol, "频率", "MonIgpuClock", false);

            Border gpuCard = BuildSplitSubCard(dgpuCol, igpuCol);
            Grid.SetRow(gpuCard, 0);
            Grid.SetColumn(gpuCard, 2);
            groups.Children.Add(gpuCard);

            StackPanel thermalLeft = SubGroup("风扇与供电");
            AddRow(thermalLeft, "CPU 风扇", "MonFanCpu", true);
            AddRow(thermalLeft, "GPU 风扇", "MonFanGpu", true);
            AddRow(thermalLeft, "电源", "MonBatPower", false);
            AddRow(thermalLeft, "电量", "MonBatPercent", true);
            AddRow(thermalLeft, "电池状态", "MonBatState", false);

            StackPanel thermalRight = SubGroup("电池电气");
            AddRow(thermalRight, "电压", "MonBatVoltage", false);
            AddRow(thermalRight, "电流", "MonBatCurrent", false);
            AddRow(thermalRight, "循环次数", "MonBatCycles", false);

            Border thermalCard = BuildSplitSubCard(thermalLeft, thermalRight);
            Grid.SetRow(thermalCard, 2);
            Grid.SetColumn(thermalCard, 0);
            groups.Children.Add(thermalCard);

            StackPanel ioStack = new StackPanel();
            AddRow(ioStack, "存储型号", "MonStorageModel", false);
            Border ioDivider = new Border();
            ioDivider.Height = 1;
            ioDivider.Background = Theme.LineSubtle;
            ioDivider.Margin = new Thickness(0, 4, 0, 8);
            ioStack.Children.Add(ioDivider);

            StackPanel netCol = SubGroup("网络");
            AddRow(netCol, "上传", "MonNetUp", false);
            AddRow(netCol, "下载", "MonNetDown", false);

            StackPanel storageCol = SubGroup("存储");
            AddRow(storageCol, "类型", "MonStorageType", false);
            AddRow(storageCol, "使用率", "MonStorageUsage", false);
            AddRow(storageCol, "温度", "MonStorageTemp", false);
            AddRow(storageCol, "通电时长", "MonStorageHours", false);

            ioStack.Children.Add(BuildSplitGrid(netCol, storageCol));
            Border ioCard = Theme.SubtleCard(ioStack);
            ioCard.Padding = new Thickness(12, 10, 12, 10);
            Grid.SetRow(ioCard, 2);
            Grid.SetColumn(ioCard, 2);
            groups.Children.Add(ioCard);

            panel.Children.Add(groups);
            border.Child = panel;
            return border;
        }

        private static Grid BuildSplitGrid(UIElement left, UIElement right)
        {
            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(17) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            Border sep = new Border();
            sep.Width = 1;
            sep.Background = Theme.LineSubtle;
            sep.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(sep, 1);
            grid.Children.Add(sep);

            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
            return grid;
        }

        private static Border BuildSplitSubCard(UIElement left, UIElement right)
        {
            Border card = Theme.SubtleCard(BuildSplitGrid(left, right));
            card.Padding = new Thickness(12, 10, 12, 10);
            return card;
        }

        private Border BuildRaw()
        {
            Border border = new Border();
            border.Background = Theme.White;
            border.BorderBrush = Theme.Line;
            border.BorderThickness = new Thickness(1);
            border.Margin = new Thickness(18, 10, 18, 12);
            border.Padding = new Thickness(16, 10, 16, 10);
            border.SnapsToDevicePixels = true;

            DockPanel panel = new DockPanel();

            TextBlock title = new TextBlock();
            title.Text = "原始运行数据";
            title.FontSize = 13;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(title, Dock.Left);

            _rawToggle = Theme.OutlinedButton("展开", delegate { SetRawExpanded(!_rawExpanded); });
            _rawToggle.MinWidth = 56;
            _rawToggle.MinHeight = 26;
            _rawToggle.Padding = new Thickness(8, 0, 8, 0);
            _rawToggle.HorizontalAlignment = HorizontalAlignment.Right;
            AutomationProperties.SetAutomationId(_rawToggle, "MonitorRawToggle");
            DockPanel.SetDock(_rawToggle, Dock.Right);

            DockPanel header = new DockPanel();
            header.LastChildFill = false;
            header.Margin = new Thickness(0);
            header.Children.Add(title);
            header.Children.Add(_rawToggle);
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);

            _rawScroll = new ScrollViewer();
            _rawScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _rawScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _rawScroll.Margin = new Thickness(0, 8, 0, 0);
            Theme.Chrome(_rawScroll);
            _rawScroll.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                if (_bodyScroll == null || e.Handled || Keyboard.Modifiers == ModifierKeys.Shift) return;
                e.Handled = true;
                MouseWheelEventArgs forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta);
                forwarded.RoutedEvent = UIElement.MouseWheelEvent;
                forwarded.Source = _rawScroll;
                _bodyScroll.RaiseEvent(forwarded);
            };

            _metricsText = new TextBlock();
            _metricsText.Text = "暂无指标";
            _metricsText.FontFamily = Theme.MonoFont;
            _metricsText.FontSize = 12;
            _metricsText.Foreground = Theme.Ink;
            _metricsText.TextWrapping = TextWrapping.NoWrap;
            AutomationProperties.SetAutomationId(_metricsText, "MetricsText");
            _rawScroll.Content = _metricsText;
            _rawScroll.Visibility = Visibility.Collapsed;
            panel.Children.Add(_rawScroll);

            border.Child = panel;
            return border;
        }

        private StackPanel SubGroup(string title)
        {
            StackPanel group = new StackPanel();

            TextBlock header = new TextBlock();
            header.Text = title;
            header.FontSize = 12;
            header.FontWeight = FontWeights.Bold;
            header.Foreground = Theme.Ink;
            header.Margin = new Thickness(0, 0, 0, 6);
            group.Children.Add(header);
            return group;
        }

        private void AddRow(StackPanel group, string caption, string id, bool emphasize)
        {
            Grid row = new Grid();
            row.Margin = new Thickness(0, 0, 0, 4);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock label = new TextBlock();
            label.Text = caption;
            label.FontSize = 11;
            label.Foreground = Theme.Muted;
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(label, 0);
            row.Children.Add(label);

            TextBlock value = new TextBlock();
            value.Text = "—";
            value.FontFamily = Theme.MonoFont;
            value.FontSize = 12;
            value.FontWeight = emphasize ? FontWeights.SemiBold : FontWeights.Normal;
            value.Foreground = Theme.Ink;
            value.TextAlignment = TextAlignment.Right;
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            value.Margin = new Thickness(8, 0, 0, 0);
            value.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(value, id);
            Grid.SetColumn(value, 1);
            row.Children.Add(value);
            _cells[id] = value;

            group.Children.Add(row);
        }

        private void UpdateHardware(Dictionary<string, object> snapshot)
        {
            Dictionary<string, string> cpu = UiState.MetricFields(snapshot, "Cpu");
            Dictionary<string, string> memory = UiState.MetricFields(snapshot, "Memory");
            Dictionary<string, string> gpu = UiState.MergedGpuFields(snapshot);
            Dictionary<string, string> igpu = UiState.MetricFields(snapshot, "iGpu");
            Dictionary<string, string> fan = UiState.MetricFields(snapshot, "Fan");
            Dictionary<string, string> battery = UiState.MetricFields(snapshot, "Battery");
            Dictionary<string, string> network = UiState.MetricFields(snapshot, "Network");
            Dictionary<string, string> storage = UiState.MetricFields(snapshot, "Storage");

            SetValue("MonCpuUsage", UiState.FieldText(cpu, "Usage", "%"));
            SetValue("MonCpuTemp", UiState.FieldText(cpu, "Temperature", "°C"));
            SetValue("MonCpuClock", UiState.FieldText(cpu, "HostClockFrequency", "MHz"));
            SetValue("MonCpuTurbo", UiState.FieldText(cpu, "MaxTurboFrequency", "MHz"));

            SetValue("MonMemUsage", UiState.FieldText(memory, "Usage", "%"));
            SetValue("MonMemUsable", UiState.FieldText(memory, "MemoryUsableSize", ""));
            SetValue("MonMemTotal", UiState.FieldText(memory, "MemoryTotalSize", ""));
            SetValue("MonMemClock", UiState.FieldText(memory, "MemoryFrequency", ""));

            SetValue("MonGpuUsage", UiState.FieldText(gpu, "Usage", "%"));
            SetValue("MonGpuTemp", UiState.FieldText(gpu, "Temperature", "°C"));
            SetValue("MonGpuClock", UiState.FieldText(gpu, "CoreFrequency", ""));
            SetValue("MonGpuMemClock", UiState.FieldText(gpu, "MemoryFrequency", ""));
            SetValue("MonGpuMemory", UiState.FieldText(gpu, "Memory", ""));
            SetValue("MonGpuPState", UiState.FieldText(gpu, "PState", ""));
            SetValue("MonIgpuUsage", UiState.FieldText(igpu, "Usage", "%"));
            SetValue("MonIgpuTemp", UiState.FieldText(igpu, "Temperature", "°C"));
            SetValue("MonIgpuClock", UiState.FieldText(igpu, "SliceGraphicsFrequency", ""));

            SetValue("MonFanCpu", UiState.FieldText(fan, "CpuFanSpeed", "RPM"));
            SetValue("MonFanGpu", UiState.FieldText(fan, "GpuFanSpeed", "RPM"));
            SetValue("MonBatPower", UiState.PowerText(snapshot));
            SetValue("MonBatPercent", UiState.FieldText(battery, "Percent", "%"));
            SetValue("MonBatVoltage", UiState.FieldText(battery, "Voltage", "V"));
            SetValue("MonBatCurrent", UiState.FieldText(battery, "Current", "A"));
            SetValue("MonBatCycles", UiState.FieldText(battery, "CycleCount", "次"));
            SetValue("MonBatState", UiState.BatteryStateText(battery));

            SetValue("MonNetUp", UiState.FieldText(network, "Upload", ""));
            SetValue("MonNetDown", UiState.FieldText(network, "Download", ""));
            SetValue("MonStorageModel", UiState.FieldText(storage, "Model", ""));
            SetValue("MonStorageType", UiState.FieldText(storage, "Type", ""));
            SetValue("MonStorageUsage", UiState.FieldText(storage, "Usage", "%"));
            SetValue("MonStorageTemp", UiState.FieldText(storage, "Temperature", "°C"));
            SetValue("MonStorageHours", UiState.FieldText(storage, "PowerOnHours", "小时"));

            long age = UiState.NewestMetricAgeMs(snapshot);
            _ageText.Text = age < 0 ? "数据 —" : "数据 " + UiState.FormatAge(age);
        }

        private void SetValue(string id, string text)
        {
            TextBlock cell;
            if (_cells.TryGetValue(id, out cell)) cell.Text = text;
        }

        private DockPanel BuildFooter()
        {
            DockPanel footer = new DockPanel();
            footer.Margin = new Thickness(18, 10, 18, 14);
            footer.LastChildFill = false;

            Button refresh = Theme.OutlinedButton("刷新", delegate { RequestRefresh(); });
            refresh.HorizontalAlignment = HorizontalAlignment.Right;
            AutomationProperties.SetAutomationId(refresh, "MonitorRefresh");
            DockPanel.SetDock(refresh, Dock.Right);
            footer.Children.Add(refresh);

            StackPanel left = new StackPanel();
            left.Orientation = Orientation.Horizontal;

            Button back = Theme.OutlinedButton("返回控制台", delegate { RequestBack(); });
            back.Margin = new Thickness(0, 0, 12, 0);
            AutomationProperties.SetAutomationId(back, "MonitorBack");
            left.Children.Add(back);

            _footerText = new TextBlock();
            _footerText.Text = UiState.FooterText(DateTime.MinValue, 0);
            _footerText.FontSize = 11;
            _footerText.Foreground = Theme.Muted;
            _footerText.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(_footerText, "FooterText");
            left.Children.Add(_footerText);

            DockPanel.SetDock(left, Dock.Left);
            footer.Children.Add(left);

            return footer;
        }

        private StackPanel AddCell(Grid grid, int row, int column, string caption, out TextBlock value,
            int span = 1)
        {
            StackPanel panel = new StackPanel();
            panel.Margin = new Thickness(0, 1, 14, 6);

            TextBlock label = new TextBlock();
            label.Text = caption;
            label.FontSize = 11;
            label.Foreground = Theme.Muted;

            value = new TextBlock();
            value.Text = "—";
            value.FontSize = 13;
            value.Foreground = Theme.Ink;
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            value.Margin = new Thickness(0, 2, 0, 0);

            panel.Children.Add(label);
            panel.Children.Add(value);
            Grid.SetRow(panel, row);
            Grid.SetColumn(panel, column);
            Grid.SetColumnSpan(panel, span);
            grid.Children.Add(panel);
            return panel;
        }

        private void RequestRefresh()
        {
            Action handler = RefreshRequested;
            if (handler != null) handler();
        }

        private void RequestBack()
        {
            Action handler = BackRequested;
            if (handler != null) handler();
        }

        private static string BatteryText(Dictionary<string, object> snapshot)
        {
            int charge = UiState.GetInt(snapshot, "batteryCharge");
            string mode = UiState.BatteryModeText(UiState.GetString(snapshot, "batteryMode"));
            string chargeText = charge < 0 ? "" : charge.ToString(CultureInfo.InvariantCulture) + "%";
            if (mode == "—") return chargeText.Length == 0 ? "—" : chargeText;
            if (mode == "自定义") return chargeText.Length == 0 ? mode : mode + " · " + chargeText;
            return mode;
        }

        private static string WhisperText(Dictionary<string, object> snapshot)
        {
            string mode = UiState.WhisperModeText(UiState.GetString(snapshot, "whisperMode"));
            int fps = UiState.GetInt(snapshot, "whisperFps");
            if (mode == "关闭" || mode == "—" || fps <= 0) return mode;
            return mode + " · " + fps.ToString(CultureInfo.InvariantCulture) + " fps";
        }
    }
}
