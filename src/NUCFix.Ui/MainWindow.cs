using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace NUCFix.Ui
{
    internal sealed class MainWindow : Window
    {
        private static readonly SolidColorBrush Ink = Brush(0x22, 0x26, 0x2E);
        private static readonly SolidColorBrush Muted = Brush(0x6B, 0x72, 0x80);
        private static readonly SolidColorBrush Line = Brush(0xE2, 0xE5, 0xEA);
        private static readonly SolidColorBrush Paper = Brush(0xF5, 0xF6, 0xF8);
        private static readonly SolidColorBrush Green = Brush(0x2E, 0x7D, 0x32);
        private static readonly SolidColorBrush Amber = Brush(0xB2, 0x6A, 0x00);
        private static readonly SolidColorBrush Red = Brush(0xC6, 0x28, 0x28);

        private readonly string _pipe;
        private readonly string _dumpPath;
        private readonly CorePipeClient _client;
        private readonly bool _refreshOnce;

        private TextBlock _statusText;
        private TextBlock _pidText;
        private TextBlock _reconnectText;
        private TextBlock _profileText;
        private TextBlock _benchmarkText;
        private TextBlock _passiveText;
        private TextBlock _batteryText;
        private TextBlock _whisperText;
        private TextBlock _auroraText;
        private TextBlock _featureText;
        private TextBlock _lastErrorText;
        private TextBlock _errorDetailText;
        private TextBlock _metricsText;
        private TextBlock _footerText;

        private Dictionary<string, object> _snapshot;
        private string _phase = "connecting";
        private string _phaseDetail = "";
        private int _snapshots;
        private DateTime _lastReadUtc = DateTime.MinValue;
        private string _lastRefreshOutcome = "none";
        private DateTime _lastRefreshUtc = DateTime.MinValue;
        private string _requestError = "";
        private int _refreshCount;
        private int _refreshOnceAttempts;

        public MainWindow(string pipe, int intervalMs, string dumpPath, bool refreshOnce)
        {
            _pipe = pipe;
            _dumpPath = dumpPath;
            _refreshOnce = refreshOnce;

            Title = "NUC控制台";
            Width = 820;
            Height = 640;
            MinWidth = 680;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Paper;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            BuildLayout();

            _client = new CorePipeClient(pipe, intervalMs, OnSnapshot, OnPhase);
            Loaded += delegate { _client.Start(); };
            Closed += delegate { _client.Dispose(); };

            UpdateStatus();
            Dump();
        }

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Border header = BuildHeader();
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            Border summary = BuildSummary();
            Grid.SetRow(summary, 1);
            root.Children.Add(summary);

            Border metrics = BuildMetrics();
            Grid.SetRow(metrics, 2);
            root.Children.Add(metrics);

            DockPanel footer = BuildFooter();
            Grid.SetRow(footer, 3);
            root.Children.Add(footer);

            Content = root;
        }

        private Border BuildHeader()
        {
            Border header = new Border();
            header.Background = Ink;
            header.Padding = new Thickness(18, 14, 18, 14);

            DockPanel panel = new DockPanel();
            panel.LastChildFill = false;

            _statusText = new TextBlock();
            _statusText.Text = "正在连接控制服务…";
            _statusText.FontSize = 14;
            _statusText.FontWeight = FontWeights.Bold;
            _statusText.Foreground = Amber;
            _statusText.VerticalAlignment = VerticalAlignment.Center;
            _statusText.HorizontalAlignment = HorizontalAlignment.Right;
            _statusText.TextAlignment = TextAlignment.Right;
            _statusText.MaxWidth = 480;
            _statusText.TextTrimming = TextTrimming.CharacterEllipsis;
            AutomationProperties.SetAutomationId(_statusText, "StatusText");
            DockPanel.SetDock(_statusText, Dock.Right);
            panel.Children.Add(_statusText);

            StackPanel titles = new StackPanel();
            TextBlock title = new TextBlock();
            title.Text = "NUC控制台";
            title.FontSize = 20;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Brushes.White;
            TextBlock subtitle = new TextBlock();
            subtitle.Text = "监控面板";
            subtitle.FontSize = 11;
            subtitle.Foreground = Brush(0xAA, 0xB2, 0xC0);
            subtitle.Margin = new Thickness(0, 3, 0, 0);
            titles.Children.Add(title);
            titles.Children.Add(subtitle);
            DockPanel.SetDock(titles, Dock.Left);
            panel.Children.Add(titles);

            header.Child = panel;
            return header;
        }

        private Border BuildSummary()
        {
            Border summary = new Border();
            summary.Background = Brushes.White;
            summary.BorderBrush = Line;
            summary.BorderThickness = new Thickness(1);
            summary.Margin = new Thickness(18, 14, 18, 0);
            summary.Padding = new Thickness(14, 10, 14, 10);

            Grid grid = new Grid();
            for (int i = 0; i < 3; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            AddCell(grid, 0, 0, "服务进程", out _pidText);
            AddCell(grid, 0, 1, "重连次数", out _reconnectText);
            AddCell(grid, 0, 2, "性能配置", out _profileText);
            AddCell(grid, 1, 0, "性能模式", out _benchmarkText);
            AddCell(grid, 1, 1, "被动散热", out _passiveText);
            AddCell(grid, 1, 2, "电池", out _batteryText);
            AddCell(grid, 2, 0, "静音模式", out _whisperText);
            AddCell(grid, 2, 1, "灯效", out _auroraText);
            AddCell(grid, 2, 2, "功能项", out _featureText);

            StackPanel content = new StackPanel();
            content.Children.Add(grid);

            StackPanel errorPanel = new StackPanel();
            errorPanel.Margin = new Thickness(0, 4, 0, 0);
            TextBlock errorCaption = new TextBlock();
            errorCaption.Text = "最近问题";
            errorCaption.FontSize = 11;
            errorCaption.Foreground = Muted;
            _lastErrorText = new TextBlock();
            _lastErrorText.Text = "—";
            _lastErrorText.FontSize = 12;
            _lastErrorText.Foreground = Ink;
            _lastErrorText.TextWrapping = TextWrapping.Wrap;
            _lastErrorText.Margin = new Thickness(0, 2, 0, 0);
            _errorDetailText = new TextBlock();
            _errorDetailText.FontSize = 10;
            _errorDetailText.Foreground = Muted;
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
            border.Background = Brushes.White;
            border.BorderBrush = Line;
            border.BorderThickness = new Thickness(1);
            border.Margin = new Thickness(18, 12, 18, 0);
            border.Padding = new Thickness(14, 10, 14, 10);

            DockPanel panel = new DockPanel();
            TextBlock title = new TextBlock();
            title.Text = "运行数据";
            title.FontSize = 12;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Ink;
            title.Margin = new Thickness(0, 0, 0, 6);
            DockPanel.SetDock(title, Dock.Top);
            panel.Children.Add(title);

            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _metricsText = new TextBlock();
            _metricsText.Text = "暂无指标";
            _metricsText.FontFamily = new FontFamily("Consolas");
            _metricsText.FontSize = 12;
            _metricsText.Foreground = Ink;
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

            Button refresh = new Button();
            refresh.Content = "刷新";
            refresh.Padding = new Thickness(16, 5, 16, 5);
            refresh.MinWidth = 76;
            refresh.HorizontalAlignment = HorizontalAlignment.Right;
            refresh.Click += delegate { RequestRefresh(); };
            DockPanel.SetDock(refresh, Dock.Right);
            footer.Children.Add(refresh);

            _footerText = new TextBlock();
            _footerText.Text = UiState.FooterText(DateTime.MinValue, 0);
            _footerText.FontSize = 11;
            _footerText.Foreground = Muted;
            _footerText.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(_footerText, "FooterText");
            DockPanel.SetDock(_footerText, Dock.Left);
            footer.Children.Add(_footerText);

            return footer;
        }

        private void AddCell(Grid grid, int row, int column, string caption, out TextBlock value)
        {
            StackPanel panel = new StackPanel();
            panel.Margin = new Thickness(0, 2, 18, 8);

            TextBlock label = new TextBlock();
            label.Text = caption;
            label.FontSize = 11;
            label.Foreground = Muted;

            value = new TextBlock();
            value.Text = "—";
            value.FontSize = 14;
            value.Foreground = Ink;
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            value.Margin = new Thickness(0, 2, 0, 0);

            panel.Children.Add(label);
            panel.Children.Add(value);
            Grid.SetRow(panel, row);
            Grid.SetColumn(panel, column);
            grid.Children.Add(panel);
        }

        private void OnSnapshot(Dictionary<string, object> snapshot, bool stale, bool isRefresh)
        {
            if (Dispatcher.HasShutdownStarted) return;
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate { ApplySnapshot(snapshot, stale, isRefresh); }));
            }
            catch
            {
            }
        }

        private void OnPhase(string phase, string detail)
        {
            if (Dispatcher.HasShutdownStarted) return;
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (phase == "request-error")
                    {
                        _requestError = detail.Length > 0 ? detail : "请求失败";
                        _lastRefreshOutcome = "error";
                        _lastRefreshUtc = DateTime.UtcNow;
                        _refreshCount++;
                        UpdateErrorPanel();
                        Dump();
                        return;
                    }

                    _phase = phase;
                    _phaseDetail = detail;
                    UpdateStatus();
                    Dump();
                }));
            }
            catch
            {
            }
        }

        private void ApplySnapshot(Dictionary<string, object> snapshot, bool stale, bool isRefresh)
        {
            _snapshot = snapshot;
            if (isRefresh)
            {
                _refreshCount++;
                _lastRefreshOutcome = stale ? "stale" : "fresh";
                _lastRefreshUtc = DateTime.UtcNow;
                _requestError = "";
            }

            _lastReadUtc = UiState.ParseUtc(snapshot, "lastReadUtc");
            _snapshots++;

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

            UpdateErrorPanel();
            _metricsText.Text = UiState.MetricsText(snapshot);
            _footerText.Text = UiState.FooterText(_lastReadUtc, _snapshots);

            UpdateStatus();
            Dump();

            if (!isRefresh && RefreshOnceDue(snapshot))
            {
                _refreshOnceAttempts++;
                RequestRefresh();
            }
        }

        // Test-only bounded retry: the first watch snapshot sends once; later watch snapshots
        // resend only after a stale or error terminal, and only while the probe is healthy.
        private bool RefreshOnceDue(Dictionary<string, object> snapshot)
        {
            if (!_refreshOnce) return false;
            if (_refreshOnceAttempts == 0) return true;
            if (_refreshOnceAttempts >= 3) return false;
            if (_lastRefreshOutcome != "stale" && _lastRefreshOutcome != "error") return false;
            return UiState.GetBool(snapshot, "connected") && UiState.GetString(snapshot, "lastError").Length == 0;
        }

        private void RequestRefresh()
        {
            if (_client == null) return;
            if (_client.Refresh())
            {
                _footerText.Text = "正在刷新…";
                return;
            }

            _lastRefreshOutcome = "error";
            _refreshCount++;
            _lastRefreshUtc = DateTime.UtcNow;
            if (_phase == "busy")
            {
                _requestError = "busy: local";
                _footerText.Text = "控制服务正忙，刷新未发出";
            }
            else
            {
                _requestError = "send-failed";
                _footerText.Text = "控制服务未连接，暂时无法刷新";
            }
            UpdateErrorPanel();
            Dump();
        }

        private void UpdateErrorPanel()
        {
            string raw = _snapshot != null ? UiState.GetString(_snapshot, "lastError") : "";
            bool hasReadHistory = _lastReadUtc != DateTime.MinValue;
            bool stale = _lastRefreshOutcome == "stale";
            _lastErrorText.Text = UiState.ErrorPrimary(_requestError, stale, raw, hasReadHistory, _lastRefreshUtc);
            string detail = UiState.ErrorDetail(_requestError, raw);
            _errorDetailText.Text = detail;
            _errorDetailText.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateStatus()
        {
            if (_statusText == null) return;
            _statusText.Text = UiState.StatusText(_snapshot, _phase);
            StatusLevel level = UiState.Level(_snapshot, _phase);
            _statusText.Foreground = level == StatusLevel.Ok ? Green : level == StatusLevel.Wait ? Amber : Red;
        }

        private void Dump()
        {
            if (_dumpPath == null) return;
            try
            {
                string rawLastError = _snapshot != null ? UiState.GetString(_snapshot, "lastError") : "";
                bool stale = _lastRefreshOutcome == "stale";
                Dictionary<string, object> state = new Dictionary<string, object>();
                state["pipe"] = _pipe;
                state["phase"] = _phase;
                state["phaseDetail"] = _phaseDetail;
                state["status"] = _statusText != null ? _statusText.Text : "";
                state["level"] = UiState.Level(_snapshot, _phase).ToString();
                state["connected"] = _snapshot != null && UiState.GetBool(_snapshot, "connected");
                state["everConnected"] = _snapshot != null && UiState.GetBool(_snapshot, "everConnected");
                state["lastError"] = rawLastError;
                state["lastReadUtc"] = _lastReadUtc == DateTime.MinValue
                    ? ""
                    : _lastReadUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
                state["servicePid"] = _snapshot != null ? UiState.GetInt(_snapshot, "servicePid") : 0;
                state["reconnectCount"] = _snapshot != null ? UiState.GetInt(_snapshot, "reconnectCount") : 0;
                state["notifications"] = _snapshot != null ? UiState.GetLong(_snapshot, "notifications") : 0;
                state["metrics"] = UiState.MetricCount(_snapshot);
                state["firstMetricValue"] = UiState.FirstMetricValue(_snapshot);
                state["lastRefreshOutcome"] = _lastRefreshOutcome;
                state["lastRefreshUtc"] = _lastRefreshUtc == DateTime.MinValue
                    ? ""
                    : _lastRefreshUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
                state["requestError"] = _requestError;
                state["errorSource"] = UiState.ErrorSource(_requestError, stale, rawLastError);
                state["refreshCount"] = _refreshCount;
                state["errorPrimary"] = _lastErrorText != null ? _lastErrorText.Text : "";
                state["errorDetail"] = _errorDetailText != null ? _errorDetailText.Text : "";
                state["footer"] = _footerText != null ? _footerText.Text : "";
                state["snapshots"] = _snapshots;
                state["updatedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                File.WriteAllText(_dumpPath, new JavaScriptSerializer().Serialize(state), new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private static string BatteryText(Dictionary<string, object> snapshot)
        {
            int charge = UiState.GetInt(snapshot, "batteryCharge");
            string mode = UiState.BatteryModeText(UiState.GetString(snapshot, "batteryMode"));
            if (charge < 0) return mode;
            string chargeText = charge.ToString(CultureInfo.InvariantCulture) + "%";
            return mode == "—" ? chargeText : chargeText + " · " + mode;
        }

        private static string WhisperText(Dictionary<string, object> snapshot)
        {
            string mode = UiState.WhisperModeText(UiState.GetString(snapshot, "whisperMode"));
            int fps = UiState.GetInt(snapshot, "whisperFps");
            if (fps < 0) return mode;
            string fpsText = fps.ToString(CultureInfo.InvariantCulture) + " fps";
            return mode == "—" ? fpsText : mode + " · " + fpsText;
        }

        private static SolidColorBrush Brush(byte red, byte green, byte blue)
        {
            return new SolidColorBrush(Color.FromRgb(red, green, blue));
        }
    }
}
