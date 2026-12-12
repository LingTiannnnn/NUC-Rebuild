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
            new ControlGroup("fan", "风扇", "风扇档位、曲线设置"),
            new ControlGroup("lighting", "灯效", "键盘背光效、笔记本灯条"),
            new ControlGroup("shortcuts", "快捷开关", "按键锁定、屏显提示、性能快捷键"),
            new ControlGroup("display", "显示设置", "厂商色彩组件、色彩模式"),
            new ControlGroup("battery", "电池", "充电上限")
        };

        private sealed class TileView
        {
            public readonly Button Button;
            public readonly Border Badge;
            public readonly TextBlock BadgeText;
            public readonly TextBlock Enter;

            public TileView(Button button, Border badge, TextBlock badgeText, TextBlock enter)
            {
                Button = button;
                Badge = badge;
                BadgeText = badgeText;
                Enter = enter;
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
        public event Action RestoreDefaultsRequested;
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
                view.Enter.Text = "进入 ›";
            }
            else if (state == "unsupported")
            {
                view.Badge.Visibility = Visibility.Visible;
                view.Badge.BorderBrush = Theme.Red;
                view.BadgeText.Text = "设备不支持";
                view.BadgeText.Foreground = Theme.Red;
                view.Enter.Text = "查看 ›";
            }
            else if (state == "unknown")
            {
                view.Badge.Visibility = Visibility.Visible;
                view.Badge.BorderBrush = Theme.Muted;
                view.BadgeText.Text = catalogPresent ? "特性未知" : "目录未知";
                view.BadgeText.Foreground = Theme.Muted;
                view.Enter.Text = "查看 ›";
            }
            else
            {
                view.Badge.Visibility = Visibility.Visible;
                view.Badge.BorderBrush = Theme.Amber;
                view.BadgeText.Text = "未接管";
                view.BadgeText.Foreground = Theme.Amber;
                view.Enter.Text = "查看 ›";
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

        public Button RestoreButton { get; private set; }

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
                TextBlock enter;
                UIElement content = BuildTileContent(group, out badge, out badgeText, out enter);
                Button tile = Theme.CardButton(content, delegate { ActivateTile(group.Key); });
                tile.Margin = new Thickness(7);
                tile.HorizontalAlignment = HorizontalAlignment.Stretch;
                tile.VerticalAlignment = VerticalAlignment.Stretch;
                AutomationProperties.SetAutomationId(tile, "Tile." + group.Key);
                _tileViews[group.Key] = new TileView(tile, badge, badgeText, enter);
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

        private UIElement BuildTileContent(ControlGroup group, out Border badge, out TextBlock badgeText, out TextBlock enter)
        {
            Grid content = new Grid();
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Path icon = TileIcons.Create(group.Key);
            _icons.Add(icon);
            Grid.SetRow(icon, 0);
            content.Children.Add(icon);

            DockPanel header = new DockPanel();
            header.LastChildFill = false;

            TextBlock title = new TextBlock();
            title.Text = group.Title;
            title.FontSize = 16;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(title, Dock.Left);
            header.Children.Add(title);

            badge = Theme.Badge("未接管", Theme.Amber, Theme.Amber);
            badgeText = badge.Child as TextBlock;
            DockPanel.SetDock(badge, Dock.Right);
            header.Children.Add(badge);

            header.Margin = new Thickness(0, 3.5, 0, 0);
            Grid.SetRow(header, 1);
            content.Children.Add(header);

            TextBlock summary = new TextBlock();
            summary.Text = group.Summary;
            summary.FontSize = 11;
            summary.Foreground = Theme.Muted;
            summary.TextWrapping = TextWrapping.Wrap;
            summary.VerticalAlignment = VerticalAlignment.Top;
            summary.Margin = new Thickness(0, 14, 0, 0);
            Grid.SetRow(summary, 2);
            content.Children.Add(summary);

            enter = new TextBlock();
            enter.Text = "进入 ›";
            enter.FontSize = 11;
            enter.Foreground = Theme.Muted;
            enter.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(enter, 4);
            content.Children.Add(enter);

            return content;
        }

        private Grid BuildBottomBar()
        {
            Grid bottom = new Grid();
            bottom.Height = 44;
            bottom.Margin = new Thickness(18, 10, 18, 14);
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _messageBar = Theme.BarButton(BuildMessageContent(), delegate { ToggleHistory(); });
            _messageBar.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _messageBar.Margin = new Thickness(0, 0, 6, 0);
            AutomationProperties.SetAutomationId(_messageBar, "MessageBar");
            Grid.SetColumn(_messageBar, 0);
            bottom.Children.Add(_messageBar);

            RestoreButton = Theme.BarButton("恢复默认值", delegate { RequestRestoreDefaults(); });
            RestoreButton.Margin = new Thickness(6, 0, 6, 0);
            AutomationProperties.SetAutomationId(RestoreButton, "RestoreDefaultsButton");
            Grid.SetColumn(RestoreButton, 1);
            bottom.Children.Add(RestoreButton);

            MonitorButton = Theme.BarButton("监控面板 ›", delegate { RequestMonitor(); });
            MonitorButton.Margin = new Thickness(6, 0, 0, 0);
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
            _messageAccent.Background = Theme.Line;
            _messageAccent.Margin = new Thickness(0, 8, 0, 8);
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
            hint.Text = "历史";
            hint.FontSize = 10;
            hint.Foreground = Theme.Muted;
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(0, 0, 4, 0);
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

        private void RequestRestoreDefaults()
        {
            Action handler = RestoreDefaultsRequested;
            if (handler != null) handler();
        }

        private void RequestMonitor()
        {
            Action handler = MonitorRequested;
            if (handler != null) handler();
        }
    }
}
