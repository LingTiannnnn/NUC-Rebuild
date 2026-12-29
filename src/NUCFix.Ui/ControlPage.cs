using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NUCFix.Ui
{
    internal sealed class ControlGroup
    {
        public readonly string Key;
        public readonly string Title;
        public readonly string Summary;

        public ControlGroup(string key, string title, string summary)
        {
            Key = key;
            Title = title;
            Summary = summary;
        }
    }

    internal sealed class ControlPage
    {
        // UI-defined group shells until the Core capability catalog lands in P3.2.3.
        private static readonly ControlGroup[] Groups = new ControlGroup[]
        {
            new ControlGroup("performance", "性能", "性能配置、自定义功耗墙"),
            new ControlGroup("fan", "风扇", "风扇转速、曲线设置"),
            new ControlGroup("lighting", "灯效", "键盘背光、笔记本灯条"),
            new ControlGroup("shortcuts", "快捷开关", "按键锁定、屏显提示、性能快捷键"),
            new ControlGroup("display", "显示设置", "厂商色彩组件、色彩模式"),
            new ControlGroup("battery", "电池", "充电上限")
        };

        private sealed class TileView
        {
            public readonly Button Button;
            public readonly Border Badge;
            public readonly TextBlock BadgeText;
            public readonly TextBlock Chevron;
            public readonly TextBlock LiveText;

            public TileView(Button button, Border badge, TextBlock badgeText, TextBlock chevron, TextBlock liveText)
            {
                Button = button;
                Badge = badge;
                BadgeText = badgeText;
                Chevron = chevron;
                LiveText = liveText;
            }
        }

        private readonly MessageLog _log;
        private readonly List<Button> _tiles = new List<Button>();
        private readonly List<Path> _icons = new List<Path>();
        private readonly Dictionary<string, TileView> _tileViews = new Dictionary<string, TileView>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _states = new Dictionary<string, string>(StringComparer.Ordinal);
        private CatalogModel _catalog;
        private HashSet<string> _features = new HashSet<string>(StringComparer.Ordinal);
        private Button _messageBar;
        private TextBlock _messageText;
        private Border _messageAccent;
        private Popup _historyPopup;
        private ScrollViewer _historyScroll;
        private StackPanel _historyPanel;
        private TextBlock _historyTitle;

        public event Action<string> TileActivated;
        public event Action SettingsRequested;
        public event Action MonitorRequested;

        public FrameworkElement Root { get; private set; }

        public ControlPage(MessageLog log)
        {
            _log = log;
            BuildLayout();
            _log.Changed += OnLogChanged;
            UpdateLatestMessage();
        }

        public static ControlGroup FindGroup(string key)
        {
            for (int i = 0; i < Groups.Length; i++)
            {
                if (Groups[i].Key == key) return Groups[i];
            }
            return null;
        }

        public int TileCount
        {
            get { return Groups.Length; }
        }

        public int PendingTileCount
        {
            get { return CountState("pending"); }
        }

        public int ReadyTileCount
        {
            get { return CountState("ready"); }
        }

        public int UnsupportedTileCount
        {
            get { return CountState("unsupported"); }
        }

        public int UnknownTileCount
        {
            get { return CountState("unknown"); }
        }

        public int CatalogItems
        {
            get { return _catalog == null ? 0 : _catalog.ItemCount; }
        }

        public int CatalogTakenOver
        {
            get { return _catalog == null ? 0 : _catalog.TakenOverCount; }
        }

        public string TileKey(int index)
        {
            return Groups[index].Key;
        }

        public string TileTitle(int index)
        {
            return Groups[index].Title;
        }

        public string TileState(int index)
        {
            return TileState(Groups[index].Key);
        }

        public string TileState(string key)
        {
            string state;
            return _states.TryGetValue(key, out state) ? state : "pending";
        }

        public string TileBadgeText(int index)
        {
            TileView view;
            return _tileViews.TryGetValue(Groups[index].Key, out view) ? view.BadgeText.Text : "";
        }

        public string TileLiveSummary(string key)
        {
            TileView view;
            return _tileViews.TryGetValue(key, out view) ? view.LiveText.Text : "—";
        }

        public void SetLiveSummaries(Dictionary<string, string> summaries)
        {
            for (int i = 0; i < Groups.Length; i++)
            {
                string key = Groups[i].Key;
                TileView view;
                if (!_tileViews.TryGetValue(key, out view)) continue;
                string text = null;
                if (summaries != null) summaries.TryGetValue(key, out text);
                if (string.IsNullOrEmpty(text)) text = "—";
                view.LiveText.Text = text;
                view.LiveText.Foreground = text == "—" ? Theme.Muted : Theme.Ink;
            }
        }

        public void UpdateSnapshot(Dictionary<string, object> snapshot, bool connected)
        {
            if (!connected || snapshot == null)
            {
                SetLiveSummaries(null);
                return;
            }

            Dictionary<string, string> summaries = new Dictionary<string, string>(StringComparer.Ordinal);
            summaries["performance"] = FormatPerformanceSummary(snapshot);
            summaries["fan"] = FormatFanSummary(snapshot);
            summaries["lighting"] = FormatLightingSummary(snapshot);
            summaries["shortcuts"] = FormatShortcutsSummary(snapshot);
            summaries["display"] = FormatDisplaySummary(snapshot);
            summaries["battery"] = FormatBatterySummary(snapshot);
            SetLiveSummaries(summaries);
        }

        private static string FormatPerformanceSummary(Dictionary<string, object> snapshot)
        {
            if (UiState.GetBool(snapshot, "benchmarkModeKnown") && UiState.GetBool(snapshot, "benchmarkMode"))
                return "狂暴模式";

            List<string> parts = new List<string>();
            string profile = UiState.ProfileText(UiState.GetString(snapshot, "profile"));
            if (profile != "—") parts.Add(profile);
            if (UiState.GetBool(snapshot, "passiveCoolingKnown"))
                parts.Add(UiState.GetBool(snapshot, "passiveCooling") ? "被动开" : "被动关");
            string whisperRaw = UiState.GetString(snapshot, "whisperMode");
            if (whisperRaw.Length > 0 && whisperRaw != "Off" && whisperRaw != "Unknown")
            {
                string whisper = UiState.WhisperModeText(whisperRaw);
                if (whisper != "—") parts.Add("Whisper " + whisper);
            }
            return parts.Count > 0 ? string.Join(" · ", parts.ToArray()) : "—";
        }

        private static string FormatFanSummary(Dictionary<string, object> snapshot)
        {
            Dictionary<string, string> fields = UiState.MetricFields(snapshot, "Fan");
            string cpu = CleanMetricRaw(fields, "CpuFanSpeed");
            string gpu = CleanMetricRaw(fields, "GpuFanSpeed");
            if (cpu.Length > 0 && gpu.Length > 0) return "CPU " + cpu + " / GPU " + gpu + " RPM";
            if (cpu.Length > 0) return "CPU " + cpu + " RPM";
            if (gpu.Length > 0) return "GPU " + gpu + " RPM";
            return "—";
        }

        private static string FormatLightingSummary(Dictionary<string, object> snapshot)
        {
            List<string> parts = new List<string>();
            bool powerKnown = UiState.GetBool(snapshot, "powerKnown");
            bool plugged = UiState.GetBool(snapshot, "powerPluggedIn");

            if (UiState.GetBool(snapshot, "keyboardLedsEnabledKnown"))
            {
                if (!UiState.GetBool(snapshot, "keyboardLedsEnabled"))
                {
                    parts.Add("键盘关");
                }
                else
                {
                    int brightness = -1;
                    if (UiState.GetBool(snapshot, "keyboardBrightnessKnown") && powerKnown)
                        brightness = UiState.GetInt(snapshot, plugged ? "keyboardBrightnessAc" : "keyboardBrightnessDc");
                    parts.Add(brightness >= 0
                        ? "键盘 " + brightness.ToString(CultureInfo.InvariantCulture) + "%"
                        : "键盘开");
                }
            }

            if (UiState.GetBool(snapshot, "lightbarProfileKnown"))
            {
                bool acOn = IsLightbarSideOn(
                    UiState.GetString(snapshot, "lightbarColorAc"),
                    UiState.GetString(snapshot, "lightbarEffectAc"));
                bool dcOn = IsLightbarSideOn(
                    UiState.GetString(snapshot, "lightbarColorDc"),
                    UiState.GetString(snapshot, "lightbarEffectDc"));
                bool on = powerKnown ? (plugged ? acOn : dcOn) : (acOn || dcOn);
                parts.Add(on ? "灯条开" : "灯条关");
            }

            return parts.Count > 0 ? string.Join(" · ", parts.ToArray()) : "—";
        }

        private static bool IsLightbarSideOn(string color, string effect)
        {
            if (string.Equals(effect, "Rainbow", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.IsNullOrEmpty(color)) return false;
            return color != "0|0|0";
        }

        private static string FormatShortcutsSummary(Dictionary<string, object> snapshot)
        {
            List<string> parts = new List<string>();
            if (UiState.GetBool(snapshot, "keyWinLockKnown"))
                parts.Add(UiState.GetBool(snapshot, "keyWinLock") ? "Win 锁" : "Win 开");
            if (UiState.GetBool(snapshot, "keyFnLockKnown"))
                parts.Add(UiState.GetBool(snapshot, "keyFnLock") ? "Fn 锁" : "Fn 关");
            if (UiState.GetBool(snapshot, "keyOsdKnown"))
                parts.Add(UiState.GetBool(snapshot, "keyOsd") ? "OSD 开" : "OSD 关");
            return parts.Count > 0 ? string.Join(" · ", parts.ToArray()) : "—";
        }

        private static string FormatDisplaySummary(Dictionary<string, object> snapshot)
        {
            List<string> parts = new List<string>();
            if (UiState.GetBool(snapshot, "displayModeKnown"))
            {
                string mode = UiState.DisplayModeText(UiState.GetString(snapshot, "displayMode"));
                if (mode != "—") parts.Add("模式 " + mode);
            }
            if (UiState.GetBool(snapshot, "vendorConsoleKnown"))
            {
                if (!UiState.GetBool(snapshot, "vendorConsoleEnabled"))
                    parts.Add("组件已屏蔽");
                else if (UiState.GetBool(snapshot, "vendorConsoleRunning"))
                    parts.Add("组件运行中");
                else
                    parts.Add("组件已启用");
            }
            return parts.Count > 0 ? string.Join(" · ", parts.ToArray()) : "—";
        }

        private static string FormatBatterySummary(Dictionary<string, object> snapshot)
        {
            List<string> parts = new List<string>();
            string mode = UiState.GetString(snapshot, "batteryMode");
            if (mode == "Custom")
            {
                int charge = UiState.GetInt(snapshot, "batteryCharge");
                parts.Add(charge > 0
                    ? "充电上限 " + charge.ToString(CultureInfo.InvariantCulture) + "%"
                    : "充电上限 自定义");
            }
            else
            {
                string modeText = UiState.BatteryModeText(mode);
                if (modeText != "—") parts.Add("充电上限 " + modeText);
            }

            Dictionary<string, string> batFields = UiState.MetricFields(snapshot, "Battery");
            string percent = UiState.FieldText(batFields, "Percent", "%");
            if (percent != "—") parts.Add("电量 " + percent);
            return parts.Count > 0 ? string.Join(" · ", parts.ToArray()) : "—";
        }

        private static string CleanMetricRaw(Dictionary<string, string> fields, string key)
        {
            if (fields == null) return "";
            string value;
            if (!fields.TryGetValue(key, out value) || string.IsNullOrEmpty(value)) return "";
            string trimmed = value.Trim();
            if (trimmed.Length == 0 || string.Equals(trimmed, "Unknown", StringComparison.OrdinalIgnoreCase))
                return "";
            return trimmed;
        }

        public void SetCatalog(CatalogModel catalog, HashSet<string> features, bool connected, bool featuresKnown)
        {
            _catalog = catalog;
            _features = features ?? new HashSet<string>(StringComparer.Ordinal);
            if (!connected) return;

            bool present = catalog != null && catalog.Present;
            for (int i = 0; i < Groups.Length; i++)
            {
                ControlGroup group = Groups[i];
                string state = catalog != null
                    ? catalog.GroupState(group.Key, _features, true, featuresKnown)
                    : "unknown";
                _states[group.Key] = state;

                TileView view;
                if (_tileViews.TryGetValue(group.Key, out view)) ApplyTileState(view, state, present);
            }
        }

        private int CountState(string state)
        {
            int count = 0;
            for (int i = 0; i < Groups.Length; i++)
            {
                if (TileState(Groups[i].Key) == state) count++;
            }
            return count;
        }

        private static void ApplyTileState(TileView view, string state, bool catalogPresent)
        {
            if (state == "ready")
            {
                // Taken-over is the normal case now, so the badge would carry no information.
                view.Badge.Visibility = Visibility.Collapsed;
                view.BadgeText.Text = "";
                view.Chevron.Visibility = Visibility.Visible;
            }
            else if (state == "unsupported")
            {
                view.Badge.Visibility = Visibility.Visible;
                view.Badge.BorderBrush = Theme.Red;
                view.BadgeText.Text = "设备不支持";
                view.BadgeText.Foreground = Theme.Red;
                view.Chevron.Visibility = Visibility.Collapsed;
            }
            else if (state == "unknown")
            {
                view.Badge.Visibility = Visibility.Visible;
                view.Badge.BorderBrush = Theme.Muted;
                view.BadgeText.Text = catalogPresent ? "特性未知" : "目录未知";
                view.BadgeText.Foreground = Theme.Muted;
                view.Chevron.Visibility = Visibility.Collapsed;
            }
            else
            {
                view.Badge.Visibility = Visibility.Visible;
                view.Badge.BorderBrush = Theme.Amber;
                view.BadgeText.Text = "未接管";
                view.BadgeText.Foreground = Theme.Amber;
                view.Chevron.Visibility = Visibility.Collapsed;
            }
        }

        public Button TileButton(int index)
        {
            return _tiles[index];
        }

        public Path TileIcon(int index)
        {
            return _icons[index];
        }

        public string LatestMessageText
        {
            get { return _messageText.Text; }
        }

        public bool HistoryOpen
        {
            get { return _historyPopup != null && _historyPopup.IsOpen; }
        }

        public Button MessageBarButton
        {
            get { return _messageBar; }
        }

        public Button SettingsButton { get; private set; }

        public Button MonitorButton { get; private set; }

        public void CloseHistory()
        {
            if (_historyPopup != null) _historyPopup.IsOpen = false;
        }

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            UniformGrid grid = new UniformGrid();
            grid.Columns = 3;
            grid.Rows = 2;
            grid.Margin = new Thickness(11, 11, 11, 0);

            for (int i = 0; i < Groups.Length; i++)
            {
                ControlGroup group = Groups[i];
                Border badge;
                TextBlock badgeText;
                TextBlock chevron;
                TextBlock liveText;
                UIElement content = BuildTileContent(group, out badge, out badgeText, out chevron, out liveText);
                Button tile = Theme.CardButton(content, delegate { ActivateTile(group.Key); });
                tile.Margin = new Thickness(7);
                tile.HorizontalAlignment = HorizontalAlignment.Stretch;
                tile.VerticalAlignment = VerticalAlignment.Stretch;
                AutomationProperties.SetAutomationId(tile, "Tile." + group.Key);
                _tileViews[group.Key] = new TileView(tile, badge, badgeText, chevron, liveText);
                _states[group.Key] = "pending";
                _tiles.Add(tile);
                grid.Children.Add(tile);
            }

            Grid.SetRow(grid, 0);
            root.Children.Add(grid);

            Grid bottom = BuildBottomBar();
            Grid.SetRow(bottom, 1);
            root.Children.Add(bottom);

            root.PreviewMouseLeftButtonDown += OnRootPreviewMouseDown;
            Root = root;
        }

        private UIElement BuildTileContent(ControlGroup group, out Border badge, out TextBlock badgeText,
            out TextBlock chevron, out TextBlock liveText)
        {
            Grid content = new Grid();
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            DockPanel topRow = new DockPanel();
            topRow.LastChildFill = false;

            Path icon = TileIcons.Create(group.Key);
            _icons.Add(icon);
            DockPanel.SetDock(icon, Dock.Left);
            topRow.Children.Add(icon);

            Grid topRight = new Grid();
            topRight.VerticalAlignment = VerticalAlignment.Top;
            topRight.HorizontalAlignment = HorizontalAlignment.Right;

            badge = Theme.Badge("未接管", Theme.Amber, Theme.Amber);
            badgeText = badge.Child as TextBlock;
            badge.VerticalAlignment = VerticalAlignment.Top;
            topRight.Children.Add(badge);

            chevron = new TextBlock();
            chevron.Text = "›";
            chevron.FontSize = 18;
            chevron.Foreground = Theme.Muted;
            chevron.VerticalAlignment = VerticalAlignment.Top;
            chevron.Margin = new Thickness(0, -3, 0, 0);
            chevron.Visibility = Visibility.Collapsed;
            topRight.Children.Add(chevron);

            DockPanel.SetDock(topRight, Dock.Right);
            topRow.Children.Add(topRight);

            Grid.SetRow(topRow, 0);
            content.Children.Add(topRow);

            TextBlock title = new TextBlock();
            title.Text = group.Title;
            title.FontSize = 15;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            title.Margin = new Thickness(0, 6, 0, 0);
            Grid.SetRow(title, 1);
            content.Children.Add(title);

            TextBlock summary = new TextBlock();
            summary.Text = group.Summary;
            summary.FontSize = 11;
            summary.Foreground = Theme.Muted;
            summary.TextWrapping = TextWrapping.Wrap;
            summary.VerticalAlignment = VerticalAlignment.Top;
            summary.Margin = new Thickness(0, 6, 0, 0);
            Grid.SetRow(summary, 2);
            content.Children.Add(summary);

            liveText = new TextBlock();
            liveText.Text = "—";
            liveText.FontSize = 11;
            liveText.Foreground = Theme.Muted;
            liveText.TextTrimming = TextTrimming.CharacterEllipsis;
            liveText.TextWrapping = TextWrapping.NoWrap;

            Border liveStrip = new Border();
            liveStrip.Background = Theme.SurfaceSubtle;
            liveStrip.BorderBrush = Theme.LineSubtle;
            liveStrip.BorderThickness = new Thickness(1);
            liveStrip.CornerRadius = new CornerRadius(4);
            liveStrip.Padding = new Thickness(8, 5, 8, 5);
            liveStrip.Margin = new Thickness(0, 10, 0, 0);
            liveStrip.SnapsToDevicePixels = true;
            liveStrip.Child = liveText;
            Grid.SetRow(liveStrip, 4);
            content.Children.Add(liveStrip);

            return content;
        }

        private Grid BuildBottomBar()
        {
            Grid bottom = new Grid();
            bottom.Height = 38;
            bottom.Margin = new Thickness(18, 10, 18, 14);
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _messageBar = Theme.BarButton(BuildMessageContent(), delegate { ToggleHistory(); });
            _messageBar.Background = Theme.White;
            _messageBar.BorderBrush = Theme.Line;
            _messageBar.BorderThickness = new Thickness(1);
            _messageBar.MinHeight = 38;
            _messageBar.Padding = new Thickness(8, 0, 10, 0);
            _messageBar.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _messageBar.Margin = new Thickness(0);
            AutomationProperties.SetAutomationId(_messageBar, "MessageBar");
            Grid.SetColumn(_messageBar, 0);
            bottom.Children.Add(_messageBar);

            SettingsButton = Theme.BarButton("设置 ›", delegate { RequestSettings(); });
            SettingsButton.MinWidth = 104;
            SettingsButton.MinHeight = 38;
            SettingsButton.Padding = new Thickness(14, 0, 14, 0);
            SettingsButton.Margin = new Thickness(10, 0, 0, 0);
            AutomationProperties.SetAutomationId(SettingsButton, "ConsoleSettingsButton");
            Grid.SetColumn(SettingsButton, 1);
            bottom.Children.Add(SettingsButton);

            MonitorButton = Theme.BarButton("监控面板 ›", delegate { RequestMonitor(); });
            MonitorButton.MinWidth = 120;
            MonitorButton.MinHeight = 38;
            MonitorButton.Padding = new Thickness(14, 0, 14, 0);
            MonitorButton.Margin = new Thickness(10, 0, 0, 0);
            AutomationProperties.SetAutomationId(MonitorButton, "OpenMonitorButton");
            Grid.SetColumn(MonitorButton, 2);
            bottom.Children.Add(MonitorButton);

            return bottom;
        }

        private UIElement BuildMessageContent()
        {
            Grid content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _messageAccent = new Border();
            _messageAccent.Width = 3;
            _messageAccent.CornerRadius = new CornerRadius(1.5);
            _messageAccent.Background = Theme.Line;
            _messageAccent.Margin = new Thickness(0, 7, 0, 7);
            Grid.SetColumn(_messageAccent, 0);
            content.Children.Add(_messageAccent);

            _messageText = new TextBlock();
            _messageText.Text = "等待控制服务…";
            _messageText.FontSize = 12;
            _messageText.Foreground = Theme.Muted;
            _messageText.TextTrimming = TextTrimming.CharacterEllipsis;
            _messageText.TextWrapping = TextWrapping.NoWrap;
            _messageText.VerticalAlignment = VerticalAlignment.Center;
            _messageText.Margin = new Thickness(10, 0, 8, 0);
            Grid.SetColumn(_messageText, 1);
            content.Children.Add(_messageText);

            TextBlock hint = new TextBlock();
            hint.Text = "历史 ▴";
            hint.FontSize = 11;
            hint.Foreground = Theme.Muted;
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(0, 0, 2, 0);
            Grid.SetColumn(hint, 2);
            content.Children.Add(hint);

            return content;
        }

        private void BuildHistoryPopup()
        {
            _historyPanel = new StackPanel();
            _historyScroll = new ScrollViewer();
            _historyScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _historyScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _historyScroll.MaxHeight = 240;
            Theme.Chrome(_historyScroll);
            _historyScroll.Focusable = false;
            _historyScroll.Content = _historyPanel;

            _historyTitle = new TextBlock();
            _historyTitle.FontSize = 11;
            _historyTitle.FontWeight = FontWeights.Bold;
            _historyTitle.Foreground = Theme.Ink;
            _historyTitle.Margin = new Thickness(0, 0, 0, 8);

            StackPanel body = new StackPanel();
            body.Children.Add(_historyTitle);
            body.Children.Add(_historyScroll);

            Border frame = new Border();
            frame.Background = Theme.White;
            frame.BorderBrush = Theme.Line;
            frame.BorderThickness = new Thickness(1);
            frame.Padding = new Thickness(10);
            frame.Child = body;

            _historyPopup = new Popup();
            _historyPopup.Child = frame;
            _historyPopup.Placement = PlacementMode.Top;
            _historyPopup.StaysOpen = true;
            _historyPopup.AllowsTransparency = false;
            _historyPopup.PopupAnimation = PopupAnimation.None;
            _historyPopup.Opened += delegate
            {
                RefreshHistory();
                ScrollHistoryToEnd();
            };
        }

        private void OpenHistory()
        {
            // Built on first open: parsing the ScrollViewer template costs ~170ms of first paint.
            if (_historyPopup == null) BuildHistoryPopup();
            RefreshHistory();
            _historyPopup.PlacementTarget = _messageBar;
            _historyPopup.Width = Math.Max(420, _messageBar.ActualWidth);
            _historyPopup.IsOpen = true;
        }

        private void ToggleHistory()
        {
            if (HistoryOpen) CloseHistory();
            else OpenHistory();
        }

        private void ScrollHistoryToEnd()
        {
            _historyScroll.Dispatcher.BeginInvoke(new Action(delegate { _historyScroll.ScrollToEnd(); }),
                DispatcherPriority.Background);
        }

        // StaysOpen is true so the bar can toggle; close when the user clicks elsewhere on the page.
        private void OnRootPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_historyPopup == null || !_historyPopup.IsOpen) return;
            if (IsWithin(e.OriginalSource as DependencyObject, _messageBar)) return;
            CloseHistory();
        }

        private static bool IsWithin(DependencyObject node, DependencyObject ancestor)
        {
            while (node != null)
            {
                if (ReferenceEquals(node, ancestor)) return true;
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }

        private void RefreshHistory()
        {
            _historyTitle.Text = "消息记录 · " + _log.Count.ToString(CultureInfo.InvariantCulture) + " 条";
            _historyPanel.Children.Clear();

            UiMessage[] messages = _log.Recent();
            if (messages.Length == 0)
            {
                TextBlock empty = new TextBlock();
                empty.Text = "暂无消息";
                empty.FontSize = 11;
                empty.Foreground = Theme.Muted;
                _historyPanel.Children.Add(empty);
                return;
            }

            // Recent() is newest-first; the popup opens upward, so render oldest-first and keep the
            // newest entry at the bottom where the scroll rests.
            for (int i = messages.Length - 1; i >= 0; i--)
            {
                _historyPanel.Children.Add(BuildHistoryRow(messages[i]));
            }
        }

        private UIElement BuildHistoryRow(UiMessage message)
        {
            Grid row = new Grid();
            row.Margin = new Thickness(0, 0, 0, 8);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(9) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock time = new TextBlock();
            time.Text = message.AtLocal.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            time.FontSize = 10;
            time.Foreground = Theme.Muted;
            time.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(time, 0);
            row.Children.Add(time);

            Border accent = new Border();
            accent.Width = 3;
            accent.Background = Theme.LevelBrush(message.Level);
            accent.HorizontalAlignment = HorizontalAlignment.Left;
            accent.VerticalAlignment = VerticalAlignment.Stretch;
            accent.Margin = new Thickness(0, 2, 0, 2);
            Grid.SetColumn(accent, 1);
            row.Children.Add(accent);

            TextBlock text = new TextBlock();
            text.Text = message.Text;
            text.FontSize = 11;
            text.Foreground = Theme.Ink;
            text.TextWrapping = TextWrapping.Wrap;
            text.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(text, 2);
            row.Children.Add(text);

            return row;
        }

        private void OnLogChanged()
        {
            UpdateLatestMessage();
            if (_historyPopup != null && _historyPopup.IsOpen)
            {
                RefreshHistory();
                ScrollHistoryToEnd();
            }
        }

        private void UpdateLatestMessage()
        {
            if (_messageText == null) return;
            UiMessage latest = _log.Latest;
            if (latest == null)
            {
                _messageText.Text = "等待控制服务…";
                _messageText.Foreground = Theme.Muted;
                _messageAccent.Background = Theme.Line;
                return;
            }

            _messageText.Text = latest.Text;
            _messageText.Foreground = Theme.Ink;
            _messageAccent.Background = Theme.LevelBrush(latest.Level);
        }

        private void ActivateTile(string key)
        {
            Action<string> handler = TileActivated;
            if (handler != null) handler(key);
        }

        private void RequestSettings()
        {
            Action handler = SettingsRequested;
            if (handler != null) handler();
        }

        private void RequestMonitor()
        {
            Action handler = MonitorRequested;
            if (handler != null) handler();
        }
    }
}
