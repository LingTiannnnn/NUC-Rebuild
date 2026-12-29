using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace NUCFix.Ui
{
    internal sealed class ConsoleSettingsPage : IWriteProgress
    {
        private readonly Dictionary<ThemeMode, Button> _uiThemeButtons = new Dictionary<ThemeMode, Button>();
        private readonly Dictionary<ThemeMode, Button> _trayThemeButtons = new Dictionary<ThemeMode, Button>();
        private readonly Dictionary<bool, Button> _uiAccentButtons = new Dictionary<bool, Button>();
        private readonly Dictionary<bool, Button> _trayAccentButtons = new Dictionary<bool, Button>();
        private readonly Dictionary<bool, Button> _residentButtons = new Dictionary<bool, Button>();

        private StackPanel _rowsPanel;
        private TextBlock _uiThemeAutoHint;
        private TextBlock _trayThemeAutoHint;
        private Button _backButton;
        private TextBlock _status;
        private Button _exitButton;
        private Button _restoreButton;
        private bool _connected;
        private bool _writeActive;
        private string _feedbackText = "";
        private StatusLevel _feedbackLevel = StatusLevel.Ok;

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

            UpdateAutoHint(_uiThemeAutoHint, uiMode, appsLight);
            UpdateAutoHint(_trayThemeAutoHint, trayMode, taskbarLight);

            if (_restoreButton != null) _restoreButton.IsEnabled = connected && !writeActive;
            if (_exitButton != null) _exitButton.IsEnabled = !writeActive;

            if (_status != null)
            {
                if (writeActive)
                {
                    _status.Text = "正在写入硬件，完成后可执行恢复或退出";
                    _status.Foreground = Theme.Muted;
                }
                else if (!string.IsNullOrEmpty(_feedbackText))
                {
                    _status.Text = _feedbackText;
                    _status.Foreground = StatusBrush(_feedbackLevel);
                }
                else if (!connected)
                {
                    _status.Text = "控制服务未连接；外观与启动设置仍可更改，恢复默认值不可用";
                    _status.Foreground = Theme.Muted;
                }
                else
                {
                    _status.Text = "外观与启动设置点击即生效";
                    _status.Foreground = Theme.Muted;
                }
            }
        }

        public void ClearFeedback()
        {
            _feedbackText = "";
            _feedbackLevel = StatusLevel.Ok;
        }

        public void ShowFeedback(string message, StatusLevel level)
        {
            _feedbackText = message ?? "";
            _feedbackLevel = level;
            if (_status != null)
            {
                _status.Text = _feedbackText;
                _status.Foreground = StatusBrush(level);
            }
        }

        public void SetApplyingProgress(int index, int total, string itemLabel)
        {
            if (_status == null) return;
            _status.Text = "正在恢复 "
                + (index + 1).ToString(CultureInfo.InvariantCulture) + "/"
                + total.ToString(CultureInfo.InvariantCulture) + "：" + itemLabel + "…";
            _status.Foreground = Theme.Muted;
        }

        public void ApplyCompleted(int confirmed, int failed, bool stopped, string reason)
        {
            string summary;
            StatusLevel level;
            if (failed == 0 && !stopped)
            {
                summary = "恢复完成：" + confirmed.ToString(CultureInfo.InvariantCulture) + " 成功";
                level = StatusLevel.Ok;
            }
            else
            {
                summary = "恢复结果：" + confirmed.ToString(CultureInfo.InvariantCulture) + " 成功";
                if (failed > 0) summary += "，" + failed.ToString(CultureInfo.InvariantCulture) + " 失败";
                if (stopped && !string.IsNullOrEmpty(reason)) summary += "（" + reason + "）";
                level = confirmed > 0 ? StatusLevel.Wait : StatusLevel.Error;
            }
            ShowFeedback(summary, level);
        }

        private static SolidColorBrush StatusBrush(StatusLevel level)
        {
            if (level == StatusLevel.Wait) return Theme.Amber;
            if (level == StatusLevel.Error) return Theme.Red;
            return Theme.Muted;
        }

        private static void UpdateAutoHint(TextBlock hint, ThemeMode mode, bool systemLight)
        {
            if (hint == null) return;
            if (mode == ThemeMode.Auto)
            {
                hint.Text = systemLight ? "· 系统浅色" : "· 系统深色";
                hint.Visibility = Visibility.Visible;
            }
            else
            {
                hint.Text = "";
                hint.Visibility = Visibility.Collapsed;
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
            card.Padding = new Thickness(20, 16, 20, 16);
            card.SnapsToDevicePixels = true;

            Grid cardGrid = new Grid();
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            TextBlock title = new TextBlock();
            title.Text = "设置";
            title.FontSize = 18;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            Grid.SetRow(title, 0);
            cardGrid.Children.Add(title);

            _rowsPanel = new StackPanel();
            _rowsPanel.Margin = new Thickness(0, 0, 0, 0);

            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scroll.Margin = new Thickness(0, 12, 0, 0);
            Theme.Chrome(scroll);
            scroll.Content = _rowsPanel;
            Grid.SetRow(scroll, 1);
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
            _rowsPanel.Children.Add(BuildAppearanceCard());
            _rowsPanel.Children.Add(BuildBehaviorCard());
            _rowsPanel.Children.Add(BuildMaintenanceCard());
        }

        private Border BuildAppearanceCard()
        {
            StackPanel body = new StackPanel();
            body.Children.Add(CreateSectionHeader("外观", "Appearance"));

            Grid columns = new Grid();
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            UIElement uiCol = BuildAppearanceColumn("控制台",
                "AppSetting.UiTheme", _uiThemeButtons, delegate(ThemeMode mode) { SelectUiTheme(mode); }, out _uiThemeAutoHint,
                "AppSetting.UiAccent", _uiAccentButtons, delegate(bool follow) { SelectUiAccent(follow); });
            Grid.SetColumn(uiCol, 0);
            columns.Children.Add(uiCol);

            Border vDivider = new Border();
            vDivider.Width = 1;
            vDivider.Background = Theme.LineSubtle;
            vDivider.Margin = new Thickness(16, 2, 16, 2);
            Grid.SetColumn(vDivider, 1);
            columns.Children.Add(vDivider);

            UIElement trayCol = BuildAppearanceColumn("托盘面板",
                "AppSetting.TrayTheme", _trayThemeButtons, delegate(ThemeMode mode) { SelectTrayTheme(mode); }, out _trayThemeAutoHint,
                "AppSetting.TrayAccent", _trayAccentButtons, delegate(bool follow) { SelectTrayAccent(follow); });
            Grid.SetColumn(trayCol, 2);
            columns.Children.Add(trayCol);

            body.Children.Add(columns);

            Border card = Theme.SubtleCard(body);
            card.Margin = new Thickness(0, 0, 0, 10);
            return card;
        }

        private UIElement BuildAppearanceColumn(string columnTitle,
            string themeIdPrefix, Dictionary<ThemeMode, Button> modeMap, Action<ThemeMode> onMode, out TextBlock autoHint,
            string accentIdPrefix, Dictionary<bool, Button> accentMap, Action<bool> onAccent)
        {
            StackPanel col = new StackPanel();

            TextBlock heading = new TextBlock();
            heading.Text = columnTitle;
            heading.FontSize = 12;
            heading.FontWeight = FontWeights.Bold;
            heading.Foreground = Theme.Muted;
            heading.Margin = new Thickness(0, 0, 0, 6);
            col.Children.Add(heading);

            StackPanel modeHeader = new StackPanel();
            modeHeader.Orientation = Orientation.Horizontal;
            modeHeader.Margin = new Thickness(0, 0, 0, 5);

            TextBlock modeLabel = new TextBlock();
            modeLabel.Text = "深浅色";
            modeLabel.FontSize = 13;
            modeLabel.Foreground = Theme.Ink;
            modeLabel.VerticalAlignment = VerticalAlignment.Center;
            modeHeader.Children.Add(modeLabel);

            autoHint = new TextBlock();
            autoHint.FontSize = 11;
            autoHint.Foreground = Theme.Muted;
            autoHint.VerticalAlignment = VerticalAlignment.Center;
            autoHint.Margin = new Thickness(6, 0, 0, 0);
            autoHint.Visibility = Visibility.Collapsed;
            modeHeader.Children.Add(autoHint);

            col.Children.Add(modeHeader);

            WrapPanel modeOptions = new WrapPanel();
            modeOptions.Margin = new Thickness(0, 0, 0, 10);
            ThemeMode[] modes = new ThemeMode[] { ThemeMode.Auto, ThemeMode.Light, ThemeMode.Dark };
            for (int i = 0; i < modes.Length; i++)
            {
                ThemeMode mode = modes[i];
                Button button = Theme.OptionButton(ModeLabel(mode), delegate { onMode(mode); });
                if (i == modes.Length - 1) button.Margin = new Thickness(0);
                AutomationProperties.SetAutomationId(button, themeIdPrefix + "." + mode.ToString());
                modeMap[mode] = button;
                modeOptions.Children.Add(button);
            }
            col.Children.Add(modeOptions);

            Grid accentRow = new Grid();
            accentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            accentRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock accentLabel = new TextBlock();
            accentLabel.Text = "Windows 取色";
            accentLabel.FontSize = 13;
            accentLabel.Foreground = Theme.Ink;
            accentLabel.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(accentLabel, 0);
            accentRow.Children.Add(accentLabel);

            StackPanel accentOptions = new StackPanel();
            accentOptions.Orientation = Orientation.Horizontal;
            accentOptions.VerticalAlignment = VerticalAlignment.Center;
            accentOptions.Margin = new Thickness(8, 0, 0, 0);
            bool[] values = new bool[] { false, true };
            for (int i = 0; i < values.Length; i++)
            {
                bool value = values[i];
                Button button = Theme.OptionButton(value ? "开" : "关", delegate { onAccent(value); });
                button.MinWidth = 60;
                if (i == values.Length - 1) button.Margin = new Thickness(0);
                AutomationProperties.SetAutomationId(button, accentIdPrefix + "." + (value ? "true" : "false"));
                accentMap[value] = button;
                accentOptions.Children.Add(button);
            }
            Grid.SetColumn(accentOptions, 1);
            accentRow.Children.Add(accentOptions);

            col.Children.Add(accentRow);
            return col;
        }

        private Border BuildBehaviorCard()
        {
            StackPanel body = new StackPanel();
            body.Children.Add(CreateSectionHeader("控制台行为", "Behavior"));

            StackPanel residentOptions = new StackPanel();
            residentOptions.Orientation = Orientation.Horizontal;
            residentOptions.VerticalAlignment = VerticalAlignment.Center;
            bool[] values = new bool[] { false, true };
            for (int i = 0; i < values.Length; i++)
            {
                bool value = values[i];
                Button button = Theme.OptionButton(value ? "开" : "关", delegate { SelectResident(value); });
                if (i == values.Length - 1) button.Margin = new Thickness(0);
                AutomationProperties.SetAutomationId(button, "AppSetting.UiResident." + (value ? "true" : "false"));
                _residentButtons[value] = button;
                residentOptions.Children.Add(button);
            }
            body.Children.Add(BuildSettingRow("控制台启动增强", "关闭窗口后驻留后台以加速下次启动", residentOptions));

            Border divider = new Border();
            divider.Height = 1;
            divider.Background = Theme.LineSubtle;
            divider.Margin = new Thickness(0, 8, 0, 8);
            body.Children.Add(divider);

            _exitButton = Theme.DangerOutlinedButton("退出控制台", delegate { RequestExit(); });
            _exitButton.MinWidth = 108;
            AutomationProperties.SetAutomationId(_exitButton, "ExitConsoleButton");
            body.Children.Add(BuildSettingRow("退出控制台", "立即结束控制台进程", _exitButton));

            Border card = Theme.SubtleCard(body);
            card.Margin = new Thickness(0, 0, 0, 10);
            return card;
        }

        private Border BuildMaintenanceCard()
        {
            StackPanel body = new StackPanel();
            body.Children.Add(CreateSectionHeader("维护与重置", "Maintenance"));

            _restoreButton = Theme.DangerOutlinedButton("恢复默认值", delegate { RequestRestoreDefaults(); });
            _restoreButton.MinWidth = 108;
            AutomationProperties.SetAutomationId(_restoreButton, "RestoreDefaultsButton");
            body.Children.Add(BuildSettingRow("全部恢复默认值",
                "恢复性能、功耗墙、风扇曲线、键锁、显示与灯效至出厂默认", _restoreButton));

            Border card = Theme.SubtleCard(body);
            card.Margin = new Thickness(0);
            return card;
        }

        private static TextBlock CreateSectionHeader(string text, string id)
        {
            TextBlock header = new TextBlock();
            header.Text = text;
            header.FontSize = 13;
            header.FontWeight = FontWeights.Bold;
            header.Foreground = Theme.Ink;
            header.Margin = new Thickness(0, 0, 0, 8);
            AutomationProperties.SetAutomationId(header, "AppSetting.Section." + id);
            return header;
        }

        private static Grid BuildSettingRow(string labelText, string caption, FrameworkElement control)
        {
            Grid rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel left = new StackPanel();
            left.VerticalAlignment = VerticalAlignment.Center;

            TextBlock label = new TextBlock();
            label.Text = labelText;
            label.FontSize = 13;
            label.Foreground = Theme.Ink;
            left.Children.Add(label);

            if (!string.IsNullOrEmpty(caption))
            {
                TextBlock hint = new TextBlock();
                hint.Text = caption;
                hint.FontSize = 11;
                hint.Foreground = Theme.Muted;
                hint.TextWrapping = TextWrapping.Wrap;
                hint.Margin = new Thickness(0, 2, 0, 0);
                left.Children.Add(hint);
            }

            Grid.SetColumn(left, 0);
            rowGrid.Children.Add(left);

            control.VerticalAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(control, 1);
            rowGrid.Children.Add(control);

            return rowGrid;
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
            ClearFeedback();
            ThemePrefs.WriteUiThemeMode(mode);
            Theme.ApplyFromPrefs(false);
            Refresh(_connected, _writeActive);
            NotifyThemeChanged();
        }

        private void SelectTrayTheme(ThemeMode mode)
        {
            ClearFeedback();
            ThemePrefs.WriteTrayThemeMode(mode);
            Refresh(_connected, _writeActive);
            NotifyThemeChanged();
        }

        private void SelectUiAccent(bool follow)
        {
            ClearFeedback();
            ThemePrefs.WriteUiFollowAccent(follow);
            Theme.ApplyFromPrefs(false);
            Refresh(_connected, _writeActive);
            NotifyThemeChanged();
        }

        private void SelectTrayAccent(bool follow)
        {
            ClearFeedback();
            ThemePrefs.WriteTrayFollowAccent(follow);
            Refresh(_connected, _writeActive);
            NotifyThemeChanged();
        }

        private void SelectResident(bool enabled)
        {
            ClearFeedback();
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
