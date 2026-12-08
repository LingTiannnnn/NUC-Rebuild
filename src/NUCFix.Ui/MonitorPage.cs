using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
        private TextBlock _auroraText;
        private TextBlock _featureText;
        private TextBlock _restoreText;
        private TextBlock _lastErrorText;
        private TextBlock _errorDetailText;
        private TextBlock _metricsText;
        private TextBlock _metricsNote;
        private TextBlock _footerText;
        private TextBlock _ageText;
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
            _reconnectText.Text = UiState.GetInt(snapshot, "reconnectCount").ToString(CultureInfo.InvariantCulture);
            _profileText.Text = UiState.ProfileText(UiState.GetString(snapshot, "profile"));
            _benchmarkText.Text = UiState.BoolText(UiState.GetBool(snapshot, "benchmarkMode"), UiState.GetBool(snapshot, "benchmarkModeKnown"));
            _passiveText.Text = UiState.BoolText(UiState.GetBool(snapshot, "passiveCooling"), UiState.GetBool(snapshot, "passiveCoolingKnown"));
            _batteryText.Text = BatteryText(snapshot);
            _whisperText.Text = WhisperText(snapshot);
            _auroraText.Text = UiState.BoolText(UiState.GetBool(snapshot, "auroraEnabled"), UiState.GetBool(snapshot, "auroraEnabledKnown"));

            int features = UiState.GetInt(snapshot, "featureCount");
            _featureText.Text = features < 0 ? "—" : features.ToString(CultureInfo.InvariantCulture);
            _restoreText.Text = UiState.RestoreText(snapshot);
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
            if (changed)
            {
                Action handler = RawToggled;
                if (handler != null) handler();
            }
        }

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Border summary = BuildSummary();
            Grid.SetRow(summary, 0);
            root.Children.Add(summary);

            FrameworkElement body = BuildBody();
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            DockPanel footer = BuildFooter();
            Grid.SetRow(footer, 2);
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
            summary.Padding = new Thickness(14, 8, 14, 8);

            Grid grid = new Grid();
            for (int i = 0; i < 5; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            for (int i = 0; i < 2; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            AddCell(grid, 0, 0, "服务进程", out _pidText);
            AddCell(grid, 0, 1, "重连次数", out _reconnectText);
            AddCell(grid, 0, 2, "性能配置", out _profileText);
            AddCell(grid, 0, 3, "狂暴模式", out _benchmarkText);
            AddCell(grid, 0, 4, "被动散热", out _passiveText);
            AddCell(grid, 1, 0, "充电上限", out _batteryText);
            AddCell(grid, 1, 1, "NVIDIA Whisper Mode", out _whisperText);
            AddCell(grid, 1, 2, "灯效", out _auroraText);
            AddCell(grid, 1, 3, "功能项", out _featureText);
            AddCell(grid, 1, 4, "启动恢复", out _restoreText);

            StackPanel content = new StackPanel();
            content.Children.Add(grid);

            StackPanel errorPanel = new StackPanel();
            errorPanel.Margin = new Thickness(0, 4, 0, 0);
            TextBlock errorCaption = new TextBlock();
            errorCaption.Text = "最近问题";
            errorCaption.FontSize = 11;
            errorCaption.Foreground = Theme.Muted;
            _lastErrorText = new TextBlock();
            _lastErrorText.Text = "—";
            _lastErrorText.FontSize = 12;
            _lastErrorText.Foreground = Theme.Ink;
            _lastErrorText.TextWrapping = TextWrapping.Wrap;
            _lastErrorText.Margin = new Thickness(0, 2, 0, 0);
            _errorDetailText = new TextBlock();
            _errorDetailText.FontSize = 10;
            _errorDetailText.Foreground = Theme.Muted;
            _errorDetailText.TextWrapping = TextWrapping.Wrap;
            _errorDetailText.Margin = new Thickness(0, 1, 0, 0);
            _errorDetailText.Visibility = Visibility.Collapsed;
            errorPanel.Children.Add(errorCaption);
            errorPanel.Children.Add(_lastErrorText);
            errorPanel.Children.Add(_errorDetailText);
            content.Children.Add(errorPanel);

            summary.Child = content;
            return summary;
        }

        private FrameworkElement BuildBody()
        {
            ScrollViewer body = new ScrollViewer();
            body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            body.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            Theme.Chrome(body);

            StackPanel stack = new StackPanel();
            stack.Children.Add(BuildHardware());
            stack.Children.Add(BuildRaw());
            body.Content = stack;
            return body;
        }

        private Border BuildHardware()
        {
            Border border = new Border();
            border.Background = Theme.White;
            border.BorderBrush = Theme.Line;
            border.BorderThickness = new Thickness(1);
            border.Margin = new Thickness(18, 12, 18, 0);
            border.Padding = new Thickness(14, 10, 14, 10);

            DockPanel panel = new DockPanel();

            TextBlock title = new TextBlock();
            title.Text = "硬件遥测";
            title.FontSize = 12;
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
            header.Margin = new Thickness(0, 0, 0, 6);
            header.Children.Add(title);
            header.Children.Add(_ageText);
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);

            _metricsNote = new TextBlock();
            _metricsNote.FontSize = 11;
            _metricsNote.Foreground = Theme.Red;
            _metricsNote.TextWrapping = TextWrapping.Wrap;
            _metricsNote.Margin = new Thickness(0, 0, 0, 6);
            _metricsNote.Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(_metricsNote, "MetricsStale");
            DockPanel.SetDock(_metricsNote, Dock.Top);
            panel.Children.Add(_metricsNote);

            Grid groups = new Grid();
            for (int i = 0; i < 4; i++)
            {
                groups.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            StackPanel compute = new StackPanel();
            StackPanel cpu = Group("处理器");
            cpu.Margin = new Thickness(0, 0, 12, 8);
            AddRow(cpu, "使用率", "MonCpuUsage");
            AddRow(cpu, "温度", "MonCpuTemp");
            AddRow(cpu, "时钟频率", "MonCpuClock");
            AddRow(cpu, "最大睿频", "MonCpuTurbo");
            compute.Children.Add(cpu);

            StackPanel memory = Group("内存");
            AddRow(memory, "使用率", "MonMemUsage");
            AddRow(memory, "可用", "MonMemUsable");
            AddRow(memory, "总量", "MonMemTotal");
            AddRow(memory, "频率", "MonMemClock");
            compute.Children.Add(memory);
            Grid.SetColumn(compute, 0);
            groups.Children.Add(compute);

            StackPanel gpu = Group("显卡");
            AddRow(gpu, "dGPU 使用率", "MonGpuUsage");
            AddRow(gpu, "dGPU 温度", "MonGpuTemp");
            AddRow(gpu, "核心频率", "MonGpuClock");
            AddRow(gpu, "显存频率", "MonGpuMemClock");
            AddRow(gpu, "显存容量", "MonGpuMemory");
            AddRow(gpu, "P-State", "MonGpuPState");
            AddRow(gpu, "iGPU 使用率", "MonIgpuUsage");
            AddRow(gpu, "iGPU 温度", "MonIgpuTemp");
            AddRow(gpu, "iGPU 频率", "MonIgpuClock");
            Grid.SetColumn(gpu, 1);
            groups.Children.Add(gpu);

            StackPanel thermal = Group("风扇与电池");
            AddRow(thermal, "CPU 风扇", "MonFanCpu");
            AddRow(thermal, "GPU 风扇", "MonFanGpu");
            AddRow(thermal, "电源", "MonBatPower");
            AddRow(thermal, "电量", "MonBatPercent");
            AddRow(thermal, "电压", "MonBatVoltage");
            AddRow(thermal, "电流", "MonBatCurrent");
            AddRow(thermal, "循环次数", "MonBatCycles");
            AddRow(thermal, "电池状态", "MonBatState");
            Grid.SetColumn(thermal, 2);
            groups.Children.Add(thermal);

            StackPanel io = Group("网络与存储");
            io.Margin = new Thickness(0);
            AddRow(io, "上传", "MonNetUp");
            AddRow(io, "下载", "MonNetDown");
            AddRow(io, "存储型号", "MonStorageModel");
            AddRow(io, "存储类型", "MonStorageType");
            AddRow(io, "使用率", "MonStorageUsage");
            AddRow(io, "温度", "MonStorageTemp");
            AddRow(io, "通电时长", "MonStorageHours");
            Grid.SetColumn(io, 3);
            groups.Children.Add(io);

            panel.Children.Add(groups);
            border.Child = panel;
            return border;
        }

        private Border BuildRaw()
        {
            Border border = new Border();
            border.Background = Theme.White;
            border.BorderBrush = Theme.Line;
            border.BorderThickness = new Thickness(1);
            border.Margin = new Thickness(18, 10, 18, 12);
            border.Padding = new Thickness(14, 8, 14, 8);

            DockPanel panel = new DockPanel();

            TextBlock title = new TextBlock();
            title.Text = "原始运行数据";
            title.FontSize = 12;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(title, Dock.Left);

            _rawToggle = Theme.BarButton("展开", delegate { SetRawExpanded(!_rawExpanded); });
            _rawToggle.MinWidth = 56;
            _rawToggle.MinHeight = 26;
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
            _rawScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _rawScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _rawScroll.MaxHeight = 220;
            _rawScroll.Margin = new Thickness(0, 6, 0, 0);
            Theme.Chrome(_rawScroll);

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

        private StackPanel Group(string title)
        {
            StackPanel group = new StackPanel();
            group.Margin = new Thickness(0, 0, 12, 0);

            TextBlock header = new TextBlock();
            header.Text = title;
            header.FontSize = 12;
            header.FontWeight = FontWeights.Bold;
            header.Foreground = Theme.Ink;
            header.Margin = new Thickness(0, 0, 0, 4);
            group.Children.Add(header);
            return group;
        }

        private void AddRow(StackPanel group, string caption, string id)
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
            value.FontSize = 12;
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
            footer.Margin = new Thickness(18, 10, 18, 12);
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

        private void AddCell(Grid grid, int row, int column, string caption, out TextBlock value)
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
            grid.Children.Add(panel);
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
