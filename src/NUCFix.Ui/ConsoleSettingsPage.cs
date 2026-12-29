using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace NUCFix.Ui
{
    internal sealed class ConsoleSettingsPage
    {
        private readonly Dictionary<ThemeMode, Button> _uiThemeButtons = new Dictionary<ThemeMode, Button>();
        private readonly Dictionary<ThemeMode, Button> _trayThemeButtons = new Dictionary<ThemeMode, Button>();
        private readonly Dictionary<bool, Button> _uiAccentButtons = new Dictionary<bool, Button>();
        private readonly Dictionary<bool, Button> _trayAccentButtons = new Dictionary<bool, Button>();
        private readonly Dictionary<bool, Button> _residentButtons = new Dictionary<bool, Button>();

        private StackPanel _rowsPanel;
        private TextBlock _uiThemeCurrent;
        private TextBlock _trayThemeCurrent;
        private TextBlock _uiAccentCurrent;
        private TextBlock _trayAccentCurrent;
        private TextBlock _residentCurrent;
        private Button _backButton;
        private TextBlock _status;
        private Button _exitButton;
        private Button _restoreButton;
        private bool _connected;
        private bool _writeActive;

        public event Action BackRequested;
        public event Action ThemeChanged;
        public event Action RestoreDefaultsRequested;
        public event Action ExitRequested;

        public FrameworkElement Root { get; private set; }
        public Button ExitButton { get { return _exitButton; } }
        public Button RestoreButton { get { return _restoreButton; } }

        public ConsoleSettingsPage()
        {
            BuildLayout();
            Refresh(false, false);
        }

        public void Refresh(bool connected, bool writeActive)
        {
            _connected = connected;
            _writeActive = writeActive;

            ThemeMode uiMode = ThemePrefs.ReadUiThemeMode();
            ThemeMode trayMode = ThemePrefs.ReadTrayThemeMode();
            bool uiAccent = ThemePrefs.ReadUiFollowAccent();
            bool trayAccent = ThemePrefs.ReadTrayFollowAccent();
            bool resident = UiResidency.Enabled;
            bool appsLight = ThemePrefs.SystemAppsUseLight();
            bool taskbarLight = ThemePrefs.SystemTaskbarUseLight();

            SyncModeButtons(_uiThemeButtons, uiMode);
            SyncModeButtons(_trayThemeButtons, trayMode);
            SyncBoolButtons(_uiAccentButtons, uiAccent);
            SyncBoolButtons(_trayAccentButtons, trayAccent);
            SyncBoolButtons(_residentButtons, resident);

            _uiThemeCurrent.Text = "当前：" + ModeLabel(uiMode)
                + (uiMode == ThemeMode.Auto ? (appsLight ? "（浅色）" : "（深色）") : "");
            _trayThemeCurrent.Text = "当前：" + ModeLabel(trayMode)
                + (trayMode == ThemeMode.Auto ? (taskbarLight ? "（浅色）" : "（深色）") : "");
            _uiAccentCurrent.Text = "当前：" + (uiAccent ? "开" : "关");
            _trayAccentCurrent.Text = "当前：" + (trayAccent ? "开" : "关");
            _residentCurrent.Text = "当前：" + (resident ? "开" : "关");

            if (_restoreButton != null) _restoreButton.IsEnabled = connected && !writeActive;

            if (_status != null)
            {
                if (writeActive)
                    _status.Text = "正在写入硬件，完成后可执行恢复或退出";
                else if (!connected)
                    _status.Text = "控制服务未连接；外观与启动设置仍可更改，恢复默认值不可用";
                else
                    _status.Text = "外观与启动设置点击即生效";
            }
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
            card.Padding = new Thickness(20);

            Grid cardGrid = new Grid();
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            TextBlock title = new TextBlock();
            title.Text = "设置";
            title.FontSize = 20;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            Grid.SetRow(title, 0);
            cardGrid.Children.Add(title);

            TextBlock summary = new TextBlock();
            summary.Text = "控制台外观、托盘主题、后台驻留与出厂恢复";
            summary.FontSize = 11;
            summary.Foreground = Theme.Muted;
            summary.TextWrapping = TextWrapping.Wrap;
            summary.Margin = new Thickness(0, 6, 0, 4);
            Grid.SetRow(summary, 1);
            cardGrid.Children.Add(summary);

            _rowsPanel = new StackPanel();
            _rowsPanel.Margin = new Thickness(0, 0, 0, 0);

            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scroll.Margin = new Thickness(0, 12, 0, 0);
            Theme.Chrome(scroll);
            scroll.Content = _rowsPanel;
            Grid.SetRow(scroll, 2);
            cardGrid.Children.Add(scroll);

            BuildSections();

            card.Child = cardGrid;
            Grid.SetRow(card, 0);
            root.Children.Add(card);

            Grid footer = new Grid();
            footer.Margin = new Thickness(18, 10, 18, 14);
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _backButton = Theme.OutlinedButton("返回控制台", delegate { RequestBack(); });
            AutomationProperties.SetAutomationId(_backButton, "AppSettingsBack");
            Grid.SetColumn(_backButton, 0);
            footer.Children.Add(_backButton);

            _status = new TextBlock();
            _status.FontSize = 11;
            _status.Foreground = Theme.Muted;
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.Margin = new Thickness(12, 0, 0, 0);
            AutomationProperties.SetAutomationId(_status, "AppSettingsStatus");
            Grid.SetColumn(_status, 1);
            footer.Children.Add(_status);

            Grid.SetRow(footer, 1);
            root.Children.Add(footer);

            Root = root;
        }

        private void BuildSections()
        {
            AddSectionHeader("外观", "Appearance", true);
            _uiThemeCurrent = AddModeRow("控制台深浅色", null, "AppSetting.UiTheme",
                _uiThemeButtons, delegate(ThemeMode mode) { SelectUiTheme(mode); });
            _trayThemeCurrent = AddModeRow("托盘面板深浅色", null,
                "AppSetting.TrayTheme",
                _trayThemeButtons, delegate(ThemeMode mode) { SelectTrayTheme(mode); });
            _uiAccentCurrent = AddBoolRow("控制台跟随 Windows 取色", null, "AppSetting.UiAccent",
                _uiAccentButtons, delegate(bool follow) { SelectUiAccent(follow); });
            _trayAccentCurrent = AddBoolRow("托盘面板跟随 Windows 取色", null,
                "AppSetting.TrayAccent",
                _trayAccentButtons, delegate(bool follow) { SelectTrayAccent(follow); });

            AddSectionHeader("控制台行为", "Behavior", false);
            _residentCurrent = AddBoolRow("控制台启动增强", "关闭窗口后驻留后台以加速下次启动",
                "AppSetting.UiResident",
                _residentButtons, delegate(bool enabled) { SelectResident(enabled); });
            _exitButton = AddActionRow("退出控制台",
                "立即结束控制台进程",
                "退出控制台", "ExitConsoleButton", 120, delegate { RequestExit(); });

            AddSectionHeader("维护与重置", "Maintenance", false);
            _restoreButton = AddActionRow("全部恢复默认值",
                "恢复性能、功耗墙、风扇曲线、键锁、显示与灯效至出厂默认",
                "恢复默认值", "RestoreDefaultsButton", 120, delegate { RequestRestoreDefaults(); });
        }

        private void AddSectionHeader(string text, string id, bool first)
        {
            if (!first)
            {
                Border divider = new Border();
                divider.Height = 1;
                divider.Background = Theme.Line;
                divider.Margin = new Thickness(0, 4, 0, 12);
                _rowsPanel.Children.Add(divider);
            }

            TextBlock header = new TextBlock();
            header.Text = text;
            header.FontSize = 13;
            header.FontWeight = FontWeights.Bold;
            header.Foreground = Theme.Ink;
            header.Margin = new Thickness(0, first ? 0 : 2, 0, 10);
            AutomationProperties.SetAutomationId(header, "AppSetting.Section." + id);
            _rowsPanel.Children.Add(header);
        }

        private TextBlock AddModeRow(string labelText, string caption, string idPrefix,
            Dictionary<ThemeMode, Button> map, Action<ThemeMode> onSelect)
        {
            TextBlock current;
            WrapPanel options = AddRowShell(labelText, caption, out current);

            ThemeMode[] modes = new ThemeMode[] { ThemeMode.Auto, ThemeMode.Light, ThemeMode.Dark };
            for (int i = 0; i < modes.Length; i++)
            {
                ThemeMode mode = modes[i];
                Button button = Theme.OutlinedButton(ModeLabel(mode), delegate { onSelect(mode); });
                button.MinWidth = 80;
                button.MinHeight = 32;
                button.Padding = new Thickness(12, 5, 12, 5);
                button.Margin = new Thickness(0, 0, 8, 6);
                AutomationProperties.SetAutomationId(button, idPrefix + "." + mode.ToString());
                map[mode] = button;
                options.Children.Add(button);
            }
            return current;
        }

        private TextBlock AddBoolRow(string labelText, string caption, string idPrefix,
            Dictionary<bool, Button> map, Action<bool> onSelect)
        {
            TextBlock current;
            WrapPanel options = AddRowShell(labelText, caption, out current);

            bool[] values = new bool[] { false, true };
            for (int i = 0; i < values.Length; i++)
            {
                bool value = values[i];
                Button button = Theme.OutlinedButton(value ? "开" : "关", delegate { onSelect(value); });
                button.MinWidth = 80;
                button.MinHeight = 32;
                button.Padding = new Thickness(12, 5, 12, 5);
                button.Margin = new Thickness(0, 0, 8, 6);
                AutomationProperties.SetAutomationId(button, idPrefix + "." + (value ? "true" : "false"));
                map[value] = button;
                options.Children.Add(button);
            }
            return current;
        }

        private Button AddActionRow(string labelText, string caption, string buttonText,
            string automationId, double width, Action onClick)
        {
            TextBlock current;
            WrapPanel options = AddRowShell(labelText, caption, out current);
            current.Visibility = Visibility.Collapsed;

            Button button = Theme.OutlinedButton(buttonText, delegate { onClick(); });
            button.Width = width;
            button.MinHeight = 32;
            button.Padding = new Thickness(12, 5, 12, 5);
            button.Margin = new Thickness(0, 0, 8, 6);
            AutomationProperties.SetAutomationId(button, automationId);
            options.Children.Add(button);
            return button;
        }

        private WrapPanel AddRowShell(string labelText, string caption, out TextBlock current)
        {
            Grid rowGrid = new Grid();
            rowGrid.Margin = new Thickness(0, 0, 0, 14);
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel left = new StackPanel();
            TextBlock label = new TextBlock();
            label.Text = labelText;
            label.FontSize = 13;
            label.FontWeight = FontWeights.Bold;
            label.Foreground = Theme.Ink;
            left.Children.Add(label);

            current = new TextBlock();
            current.FontSize = 11;
            current.Foreground = Theme.Muted;
            current.TextWrapping = TextWrapping.Wrap;
            current.Margin = new Thickness(0, 4, 0, 0);
            left.Children.Add(current);

            if (!string.IsNullOrEmpty(caption))
            {
                TextBlock hint = new TextBlock();
                hint.Text = caption;
                hint.FontSize = 10;
                hint.Foreground = Theme.Muted;
                hint.TextWrapping = TextWrapping.Wrap;
                hint.Margin = new Thickness(0, 3, 0, 0);
                left.Children.Add(hint);
            }

            Grid.SetColumn(left, 0);
            rowGrid.Children.Add(left);

            WrapPanel options = new WrapPanel();
            options.VerticalAlignment = VerticalAlignment.Center;
            options.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(options, 1);
            rowGrid.Children.Add(options);

            _rowsPanel.Children.Add(rowGrid);
            return options;
        }

        private static void SyncModeButtons(Dictionary<ThemeMode, Button> map, ThemeMode selected)
        {
            foreach (KeyValuePair<ThemeMode, Button> pair in map)
                Theme.SetOptionSelected(pair.Value, pair.Key == selected);
        }

        private static void SyncBoolButtons(Dictionary<bool, Button> map, bool selected)
        {
            foreach (KeyValuePair<bool, Button> pair in map)
                Theme.SetOptionSelected(pair.Value, pair.Key == selected);
        }

        private static string ModeLabel(ThemeMode mode)
        {
            switch (mode)
            {
                case ThemeMode.Light: return "浅色";
                case ThemeMode.Dark: return "深色";
                default: return "跟随系统";
            }
        }

        private void SelectUiTheme(ThemeMode mode)
        {
            ThemePrefs.WriteUiThemeMode(mode);
            Theme.ApplyFromPrefs(false);
            Refresh(_connected, _writeActive);
            NotifyThemeChanged();
        }

        private void SelectTrayTheme(ThemeMode mode)
        {
            ThemePrefs.WriteTrayThemeMode(mode);
            Refresh(_connected, _writeActive);
            NotifyThemeChanged();
        }

        private void SelectUiAccent(bool follow)
        {
            ThemePrefs.WriteUiFollowAccent(follow);
            Theme.ApplyFromPrefs(false);
            Refresh(_connected, _writeActive);
            NotifyThemeChanged();
        }

        private void SelectTrayAccent(bool follow)
        {
            ThemePrefs.WriteTrayFollowAccent(follow);
            Refresh(_connected, _writeActive);
            NotifyThemeChanged();
        }

        private void SelectResident(bool enabled)
        {
            UiResidency.Write(enabled);
            Refresh(_connected, _writeActive);
            NotifyThemeChanged();
        }

        private void NotifyThemeChanged()
        {
            Action handler = ThemeChanged;
            if (handler != null) handler();
        }

        private void RequestBack()
        {
            Action handler = BackRequested;
            if (handler != null) handler();
        }

        private void RequestRestoreDefaults()
        {
            Action handler = RestoreDefaultsRequested;
            if (handler != null) handler();
        }

        private void RequestExit()
        {
            Action handler = ExitRequested;
            if (handler != null) handler();
        }
    }
}
