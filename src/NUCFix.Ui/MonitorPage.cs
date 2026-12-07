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

        public event Action BackRequested;
        public event Action RefreshRequested;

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

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Border summary = BuildSummary();
            Grid.SetRow(summary, 0);
            root.Children.Add(summary);

            Border metrics = BuildMetrics();
            Grid.SetRow(metrics, 1);
            root.Children.Add(metrics);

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
            summary.Margin = new Thickness(18, 14, 18, 0);
            summary.Padding = new Thickness(14, 10, 14, 10);

            Grid grid = new Grid();
            for (int i = 0; i < 3; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            for (int i = 0; i < 4; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            AddCell(grid, 0, 0, "服务进程", out _pidText);
            AddCell(grid, 0, 1, "重连次数", out _reconnectText);
            AddCell(grid, 0, 2, "性能配置", out _profileText);
            AddCell(grid, 1, 0, "狂暴模式", out _benchmarkText);
            AddCell(grid, 1, 1, "被动散热", out _passiveText);
            AddCell(grid, 1, 2, "充电上限", out _batteryText);
            AddCell(grid, 2, 0, "NVIDIA Whisper Mode", out _whisperText);
            AddCell(grid, 2, 1, "灯效", out _auroraText);
            AddCell(grid, 2, 2, "功能项", out _featureText);
            AddCell(grid, 3, 0, "启动恢复", out _restoreText);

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

        private Border BuildMetrics()
        {
            Border border = new Border();
            border.Background = Theme.White;
            border.BorderBrush = Theme.Line;
            border.BorderThickness = new Thickness(1);
            border.Margin = new Thickness(18, 12, 18, 0);
            border.Padding = new Thickness(14, 10, 14, 10);

            DockPanel panel = new DockPanel();
            TextBlock title = new TextBlock();
            title.Text = "运行数据";
            title.FontSize = 12;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            title.Margin = new Thickness(0, 0, 0, 6);
            DockPanel.SetDock(title, Dock.Top);
            panel.Children.Add(title);

            _metricsNote = new TextBlock();
            _metricsNote.FontSize = 11;
            _metricsNote.Foreground = Theme.Red;
            _metricsNote.TextWrapping = TextWrapping.Wrap;
            _metricsNote.Margin = new Thickness(0, 0, 0, 6);
            _metricsNote.Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(_metricsNote, "MetricsStale");
            DockPanel.SetDock(_metricsNote, Dock.Top);
            panel.Children.Add(_metricsNote);

            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            Theme.Chrome(scroll);
            _metricsText = new TextBlock();
            _metricsText.Text = "暂无指标";
            _metricsText.FontFamily = Theme.MonoFont;
            _metricsText.FontSize = 12;
            _metricsText.Foreground = Theme.Ink;
            _metricsText.TextWrapping = TextWrapping.NoWrap;
            AutomationProperties.SetAutomationId(_metricsText, "MetricsText");
            scroll.Content = _metricsText;
            panel.Children.Add(scroll);

            border.Child = panel;
            return border;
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
            panel.Margin = new Thickness(0, 2, 18, 8);

            TextBlock label = new TextBlock();
            label.Text = caption;
            label.FontSize = 11;
            label.Foreground = Theme.Muted;

            value = new TextBlock();
            value.Text = "—";
            value.FontSize = 14;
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
