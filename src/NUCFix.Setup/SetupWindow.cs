using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace NUCFix.Setup
{
    internal sealed class SetupWindow : Window
    {
        private readonly bool _uninstallMode;
        private readonly string _selfExePath;
        private readonly SetupAction? _autoAction;
        private readonly bool _autoKeepConfig;
        private readonly Func<SetupAction, bool, bool, bool> _requestElevation;

        private DetectedInstallInfo _info;
        private bool _running;
        private bool _allowClose;
        private string _noticeMessage = "";

        private Grid _bodyHost;
        private Grid _footerHost;

        private CheckBox _clearConfigBox;
        private CheckBox _launchUiBox;
        private TextBlock _progressLabel;
        private TextBlock _progressPercent;
        private ColumnDefinition _progressFillCol;
        private ColumnDefinition _progressRestCol;
        private TextBox _logBox;

        public SetupWindow(DetectedInstallInfo info, bool uninstallMode, string selfExePath,
            SetupAction? autoAction, bool autoKeepConfig,
            Func<SetupAction, bool, bool, bool> requestElevation)
        {
            _info = info ?? new DetectedInstallInfo();
            _uninstallMode = uninstallMode;
            _selfExePath = selfExePath ?? "";
            _autoAction = autoAction;
            _autoKeepConfig = autoKeepConfig;
            _requestElevation = requestElevation;

            Title = "NUC 控制台安装程序";
            Width = 540;
            Height = 460;
            ResizeMode = ResizeMode.CanMinimize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = SetupTheme.Paper;
            Foreground = SetupTheme.Ink;
            FontFamily = SetupTheme.UiFont;
            SnapsToDevicePixels = true;

            SourceInitialized += OnSourceInitialized;
            Closing += OnWindowClosing;
            Loaded += OnLoaded;

            BuildChrome();
            ShowOverview();
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            DarkCaption.Apply(this, SetupTheme.IsDark);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_autoAction.HasValue)
                StartAction(_autoAction.Value, _autoKeepConfig);
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (_running && !_allowClose)
                e.Cancel = true;
        }

        private void BuildChrome()
        {
            Grid root = new Grid();
            RowDefinition headerRow = new RowDefinition();
            headerRow.Height = new GridLength(68);
            RowDefinition bodyRow = new RowDefinition();
            bodyRow.Height = new GridLength(1, GridUnitType.Star);
            RowDefinition footerLineRow = new RowDefinition();
            footerLineRow.Height = new GridLength(1);
            RowDefinition footerRow = new RowDefinition();
            footerRow.Height = new GridLength(60);
            root.RowDefinitions.Add(headerRow);
            root.RowDefinitions.Add(bodyRow);
            root.RowDefinitions.Add(footerLineRow);
            root.RowDefinitions.Add(footerRow);

            Border header = new Border();
            header.Background = SetupTheme.Header;
            header.Padding = new Thickness(20, 0, 20, 0);
            Grid headerGrid = new Grid();
            ColumnDefinition logoCol = new ColumnDefinition();
            logoCol.Width = GridLength.Auto;
            ColumnDefinition titleCol = new ColumnDefinition();
            titleCol.Width = new GridLength(1, GridUnitType.Star);
            ColumnDefinition verCol = new ColumnDefinition();
            verCol.Width = GridLength.Auto;
            headerGrid.ColumnDefinitions.Add(logoCol);
            headerGrid.ColumnDefinitions.Add(titleCol);
            headerGrid.ColumnDefinitions.Add(verCol);

            UIElement logo = SetupTheme.CreateLogoMark(34);
            Grid.SetColumn(logo, 0);
            headerGrid.Children.Add(logo);

            StackPanel titleStack = new StackPanel();
            titleStack.VerticalAlignment = VerticalAlignment.Center;
            titleStack.Margin = new Thickness(12, 0, 0, 0);
            TextBlock titleText = new TextBlock();
            titleText.Text = _uninstallMode ? "NUC 控制台卸载程序" : "NUC 控制台安装程序";
            titleText.FontSize = 16;
            titleText.FontWeight = FontWeights.SemiBold;
            titleText.Foreground = SetupTheme.HeaderInk;
            TextBlock subText = new TextBlock();
            subText.Text = "Intel NUC X15 Laptop Kit (UniwillService 1.0.3.11)";
            subText.FontSize = 11;
            subText.Foreground = SetupTheme.HeaderMuted;
            subText.Margin = new Thickness(0, 2, 0, 0);
            titleStack.Children.Add(titleText);
            titleStack.Children.Add(subText);
            Grid.SetColumn(titleStack, 1);
            headerGrid.Children.Add(titleStack);

            Border versionBadge = new Border();
            versionBadge.BorderBrush = SetupTheme.HeaderMuted;
            versionBadge.BorderThickness = new Thickness(1);
            versionBadge.Padding = new Thickness(8, 2, 8, 2);
            versionBadge.VerticalAlignment = VerticalAlignment.Center;
            TextBlock versionText = new TextBlock();
            versionText.Text = "v" + ProductVersion.Current;
            versionText.FontFamily = SetupTheme.MonoFont;
            versionText.FontSize = 11.5;
            versionText.Foreground = SetupTheme.HeaderInk;
            versionBadge.Child = versionText;
            Grid.SetColumn(versionBadge, 2);
            headerGrid.Children.Add(versionBadge);

            header.Child = headerGrid;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            _bodyHost = new Grid();
            _bodyHost.Margin = new Thickness(20, 18, 20, 14);
            Grid.SetRow(_bodyHost, 1);
            root.Children.Add(_bodyHost);

            Border divider = new Border();
            divider.Background = SetupTheme.Line;
            Grid.SetRow(divider, 2);
            root.Children.Add(divider);

            Border footerBorder = new Border();
            footerBorder.Background = SetupTheme.CardBg;
            footerBorder.Padding = new Thickness(20, 0, 20, 0);
            _footerHost = new Grid();
            _footerHost.VerticalAlignment = VerticalAlignment.Center;
            footerBorder.Child = _footerHost;
            Grid.SetRow(footerBorder, 3);
            root.Children.Add(footerBorder);

            Content = root;
        }

        private void ShowOverview()
        {
            _bodyHost.Children.Clear();
            _footerHost.Children.Clear();
            _clearConfigBox = null;

            StackPanel stack = new StackPanel();
            stack.Children.Add(BuildStatusCard());

            if (_info.OldNssRunning && !(_uninstallMode && _info.Kind == InstallStatusKind.NotInstalled))
                stack.Children.Add(BuildNssWarningBanner());

            if (_info.Kind == InstallStatusKind.Installed && !_uninstallMode)
                stack.Children.Add(BuildUpgradeConfigCard());

            if (!string.IsNullOrEmpty(_noticeMessage))
            {
                Border notice = new Border();
                notice.Background = SetupTheme.AmberBg;
                notice.BorderBrush = SetupTheme.AmberLine;
                notice.BorderThickness = new Thickness(1);
                notice.Padding = new Thickness(12, 8, 12, 8);
                notice.Margin = new Thickness(0, 10, 0, 0);
                TextBlock noticeText = new TextBlock();
                noticeText.Text = _noticeMessage;
                noticeText.FontSize = 12;
                noticeText.Foreground = SetupTheme.Amber;
                noticeText.TextWrapping = TextWrapping.Wrap;
                notice.Child = noticeText;
                stack.Children.Add(notice);
            }

            _bodyHost.Children.Add(stack);
            BuildOverviewFooter();
        }

        private UIElement BuildStatusCard()
        {
            StackPanel content = new StackPanel();
            TextBlock heading = new TextBlock();
            heading.FontSize = 14.5;
            heading.FontWeight = FontWeights.SemiBold;
            heading.Foreground = SetupTheme.Ink;

            TextBlock detail = new TextBlock();
            detail.FontSize = 12;
            detail.Foreground = SetupTheme.Muted;
            detail.Margin = new Thickness(0, 6, 0, 0);
            detail.TextWrapping = TextWrapping.Wrap;

            string currentVer = string.IsNullOrEmpty(_info.InstalledVersion)
                ? "早期版本（未记录版本号）"
                : ("v" + _info.InstalledVersion);

            if (_info.Kind == InstallStatusKind.NotInstalled)
            {
                if (_uninstallMode)
                {
                    heading.Text = "未检测到已安装的 NUC 控制台";
                    detail.Text = "系统中没有找到 NUCFixCore 服务或安装状态记录，无需卸载。";
                }
                else
                {
                    heading.Text = "准备安装 NUC 控制台 v" + ProductVersion.Current;
                    detail.Text = "将创建原厂驱动基线快照、修补 UniwillService、注册 NUCFixCore 服务与开始菜单快捷方式，并接入系统「应用和功能」卸载入口。\n目标目录：" + _info.InstallDir;
                }
            }
            else if (_info.Kind == InstallStatusKind.Installed)
            {
                if (_uninstallMode)
                {
                    heading.Text = "确认卸载 NUC 控制台";
                    detail.Text = "已安装版本：" + currentVer + "\n安装目录：" + _info.InstallDir
                        + "\n\n卸载将停止并删除 NUCFixCore 服务、用安装快照还原原厂 UniwillService 与自启动链，并移除程序文件与系统卸载项。运行日志与界面偏好（HKCU\\Software\\NUCFix）将保留。";
                }
                else
                {
                    heading.Text = "检测到已安装 NUC 控制台";
                    detail.Text = "当前版本：" + currentVer + "  →  目标版本：v" + ProductVersion.Current
                        + "\n安装目录：" + _info.InstallDir
                        + "\n覆盖更新将先按旧快照完整卸载并还原基线，再重新安装新版本；任何阶段失败都会中止并保护系统基线。";
                }
            }
            else if (_info.Kind == InstallStatusKind.PartialOrFailed)
            {
                heading.Text = "检测到上次安装/卸载未完成";
                heading.Foreground = SetupTheme.Amber;
                string err = string.IsNullOrEmpty(_info.LastError) ? "" : ("\n详情：" + _info.LastError);
                detail.Text = "当前状态阶段：" + (string.IsNullOrEmpty(_info.Stage) ? "未知" : _info.Stage)
                    + err + "\n建议先点击「回滚恢复基线」，将驱动服务与系统状态恢复到原厂基线。";
            }
            else if (_info.Kind == InstallStatusKind.Degraded)
            {
                heading.Text = "检测到降级状态";
                heading.Foreground = SetupTheme.Red;
                detail.Text = "上次还原时 T0 快照不可用，仅通过受管 .bak 还原了原厂二进制。安装状态与备份已保留供人工核查，请先查看日志再决定后续操作。";
            }
            else
            {
                heading.Text = "检测到不受管的安装残留";
                heading.Foreground = SetupTheme.Red;
                detail.Text = "未找到 installer-state.json，但检测到 NUCFixCore 服务或目录 " + _info.InstallDir
                    + "。为避免误删或破坏驱动基线，安装器已拒绝覆盖操作，请检查日志并手动清理残留。";
            }

            content.Children.Add(heading);
            content.Children.Add(detail);
            return SetupTheme.Card(content);
        }

        private UIElement BuildNssWarningBanner()
        {
            Border banner = new Border();
            banner.Background = SetupTheme.AmberBg;
            banner.BorderBrush = SetupTheme.AmberLine;
            banner.BorderThickness = new Thickness(1);
            banner.Padding = new Thickness(12, 8, 12, 8);
            banner.Margin = new Thickness(0, 10, 0, 0);

            Grid grid = new Grid();
            ColumnDefinition textCol = new ColumnDefinition();
            textCol.Width = new GridLength(1, GridUnitType.Star);
            ColumnDefinition btnCol = new ColumnDefinition();
            btnCol.Width = GridLength.Auto;
            grid.ColumnDefinitions.Add(textCol);
            grid.ColumnDefinitions.Add(btnCol);

            TextBlock text = new TextBlock();
            text.Text = "检测到原厂 NucSoftwareStudio 正在运行，请先关闭它再继续。";
            text.FontSize = 12;
            text.Foreground = SetupTheme.Amber;
            text.VerticalAlignment = VerticalAlignment.Center;
            text.TextWrapping = TextWrapping.Wrap;
            Grid.SetColumn(text, 0);
            grid.Children.Add(text);

            Button recheck = SetupTheme.OutlinedButton("重新检测", delegate(object s, RoutedEventArgs e)
            {
                _noticeMessage = "";
                _info = InstallDetector.Detect();
                ShowOverview();
            });
            recheck.MinWidth = 72;
            recheck.MinHeight = 26;
            recheck.Padding = new Thickness(10, 2, 10, 2);
            recheck.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(recheck, 1);
            grid.Children.Add(recheck);

            banner.Child = grid;
            return banner;
        }

        private UIElement BuildUpgradeConfigCard()
        {
            StackPanel panel = new StackPanel();

            _clearConfigBox = SetupTheme.FlatCheckBox("更新时清除旧配置（推荐）", true);
            panel.Children.Add(_clearConfigBox);

            TextBlock warn = new TextBlock();
            warn.Text = "因不确定配置文件跨版本的兼容性，建议清除后安装";
            warn.FontSize = 12;
            warn.Foreground = SetupTheme.Amber;
            warn.Margin = new Thickness(24, 6, 0, 0);
            warn.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(warn);

            TextBlock note = new TextBlock();
            note.Text = _info.HasDesiredConfig
                ? "取消勾选将保留 desired.json 中的功耗墙、风扇曲线、灯效与显示配置；运行日志与界面偏好不受影响。"
                : "当前未检测到 desired.json；无论是否勾选，运行日志与界面偏好均会保留。";
            note.FontSize = 11.5;
            note.Foreground = SetupTheme.Muted;
            note.Margin = new Thickness(24, 4, 0, 0);
            note.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(note);

            Border card = SetupTheme.Card(panel);
            card.Margin = new Thickness(0, 12, 0, 0);
            return card;
        }

        private void BuildOverviewFooter()
        {
            StackPanel left = new StackPanel();
            left.Orientation = Orientation.Horizontal;
            left.HorizontalAlignment = HorizontalAlignment.Left;
            left.VerticalAlignment = VerticalAlignment.Center;

            StackPanel right = new StackPanel();
            right.Orientation = Orientation.Horizontal;
            right.HorizontalAlignment = HorizontalAlignment.Right;
            right.VerticalAlignment = VerticalAlignment.Center;

            if (_info.Kind == InstallStatusKind.NotInstalled)
            {
                if (_uninstallMode)
                {
                    right.Children.Add(SetupTheme.PrimaryButton("关闭", CloseClick));
                }
                else
                {
                    right.Children.Add(MarginRight(SetupTheme.OutlinedButton("取消", CloseClick)));
                    Button installBtn = SetupTheme.PrimaryButton("安装", delegate(object s, RoutedEventArgs e)
                    {
                        RequestOrRun(SetupAction.Install, false);
                    });
                    installBtn.IsEnabled = !_info.OldNssRunning;
                    right.Children.Add(installBtn);
                }
            }
            else if (_info.Kind == InstallStatusKind.Installed)
            {
                if (_uninstallMode)
                {
                    right.Children.Add(MarginRight(SetupTheme.OutlinedButton("取消", CloseClick)));
                    right.Children.Add(SetupTheme.DangerPrimaryButton("确认卸载", delegate(object s, RoutedEventArgs e)
                    {
                        RequestOrRun(SetupAction.Uninstall, false);
                    }));
                }
                else
                {
                    left.Children.Add(SetupTheme.DangerOutlinedButton("卸载", delegate(object s, RoutedEventArgs e)
                    {
                        RequestOrRun(SetupAction.Uninstall, false);
                    }));

                    right.Children.Add(MarginRight(SetupTheme.OutlinedButton("取消", CloseClick)));
                    string label = string.Equals(_info.InstalledVersion, ProductVersion.Current, StringComparison.OrdinalIgnoreCase)
                        ? "覆盖重装"
                        : "覆盖更新";
                    Button upgradeBtn = SetupTheme.PrimaryButton(label, delegate(object s, RoutedEventArgs e)
                    {
                        bool keepConfig = _clearConfigBox != null && _clearConfigBox.IsChecked != true;
                        RequestOrRun(SetupAction.Upgrade, keepConfig);
                    });
                    upgradeBtn.IsEnabled = !_info.OldNssRunning;
                    right.Children.Add(upgradeBtn);
                }
            }
            else if (_info.Kind == InstallStatusKind.PartialOrFailed)
            {
                left.Children.Add(SetupTheme.OutlinedButton("打开日志", OpenLogsClick));
                right.Children.Add(MarginRight(SetupTheme.OutlinedButton("关闭", CloseClick)));
                right.Children.Add(SetupTheme.PrimaryButton("回滚恢复基线", delegate(object s, RoutedEventArgs e)
                {
                    RequestOrRun(SetupAction.Rollback, false);
                }));
            }
            else
            {
                left.Children.Add(SetupTheme.OutlinedButton("打开日志", OpenLogsClick));
                right.Children.Add(SetupTheme.PrimaryButton("关闭", CloseClick));
            }

            _footerHost.Children.Add(left);
            _footerHost.Children.Add(right);
        }

        private void RequestOrRun(SetupAction action, bool keepConfig)
        {
            _noticeMessage = "";
            if (!Program.IsAdministrator())
            {
                bool launched = _requestElevation != null && _requestElevation(action, keepConfig, _uninstallMode);
                if (launched)
                {
                    _allowClose = true;
                    Close();
                }
                else
                {
                    _noticeMessage = "已取消管理员授权，未做任何更改。";
                    ShowOverview();
                }
                return;
            }
            StartAction(action, keepConfig);
        }

        private void StartAction(SetupAction action, bool keepConfig)
        {
            _running = true;
            string initialLabel = action == SetupAction.Uninstall ? "正在准备卸载..."
                : (action == SetupAction.Rollback ? "正在准备回滚..." : "正在准备安装环境...");
            ShowProgress(initialLabel, 2);

            SetupRunner.RunAsync(action, _selfExePath, keepConfig,
                delegate(string line)
                {
                    Dispatcher.BeginInvoke(new Action(delegate()
                    {
                        if (_logBox != null)
                        {
                            _logBox.AppendText(line + Environment.NewLine);
                            _logBox.ScrollToEnd();
                        }
                    }));
                },
                delegate(string label, int percent)
                {
                    Dispatcher.BeginInvoke(new Action(delegate()
                    {
                        UpdateProgress(label, percent);
                    }));
                },
                delegate(SetupRunResult result)
                {
                    Dispatcher.BeginInvoke(new Action(delegate()
                    {
                        _running = false;
                        ShowResult(action, result);
                    }));
                });
        }

        private void ShowProgress(string initialLabel, int initialPercent)
        {
            _bodyHost.Children.Clear();
            _footerHost.Children.Clear();

            Grid panel = new Grid();
            RowDefinition labelRow = new RowDefinition();
            labelRow.Height = GridLength.Auto;
            RowDefinition barRow = new RowDefinition();
            barRow.Height = GridLength.Auto;
            RowDefinition logRow = new RowDefinition();
            logRow.Height = new GridLength(1, GridUnitType.Star);
            panel.RowDefinitions.Add(labelRow);
            panel.RowDefinitions.Add(barRow);
            panel.RowDefinitions.Add(logRow);

            Grid top = new Grid();
            ColumnDefinition leftCol = new ColumnDefinition();
            leftCol.Width = new GridLength(1, GridUnitType.Star);
            ColumnDefinition rightCol = new ColumnDefinition();
            rightCol.Width = GridLength.Auto;
            top.ColumnDefinitions.Add(leftCol);
            top.ColumnDefinitions.Add(rightCol);

            _progressLabel = new TextBlock();
            _progressLabel.Text = initialLabel;
            _progressLabel.FontSize = 13;
            _progressLabel.FontWeight = FontWeights.SemiBold;
            _progressLabel.Foreground = SetupTheme.Ink;
            Grid.SetColumn(_progressLabel, 0);
            top.Children.Add(_progressLabel);

            _progressPercent = new TextBlock();
            _progressPercent.Text = initialPercent + "%";
            _progressPercent.FontFamily = SetupTheme.MonoFont;
            _progressPercent.FontSize = 12;
            _progressPercent.Foreground = SetupTheme.Muted;
            _progressPercent.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(_progressPercent, 1);
            top.Children.Add(_progressPercent);

            Grid.SetRow(top, 0);
            panel.Children.Add(top);

            Grid bar = new Grid();
            bar.Height = 6;
            bar.Background = SetupTheme.BarFill;
            bar.Margin = new Thickness(0, 10, 0, 14);
            _progressFillCol = new ColumnDefinition();
            _progressRestCol = new ColumnDefinition();
            bar.ColumnDefinitions.Add(_progressFillCol);
            bar.ColumnDefinitions.Add(_progressRestCol);
            Border fill = new Border();
            fill.Background = SetupTheme.Accent;
            Grid.SetColumn(fill, 0);
            bar.Children.Add(fill);
            Grid.SetRow(bar, 1);
            panel.Children.Add(bar);

            _logBox = new TextBox();
            _logBox.IsReadOnly = true;
            _logBox.FontFamily = SetupTheme.MonoFont;
            _logBox.FontSize = 11;
            _logBox.Background = SetupTheme.CardBg;
            _logBox.Foreground = SetupTheme.Ink;
            _logBox.BorderBrush = SetupTheme.Line;
            _logBox.BorderThickness = new Thickness(1);
            _logBox.Padding = new Thickness(8);
            _logBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _logBox.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _logBox.TextWrapping = TextWrapping.NoWrap;
            Grid.SetRow(_logBox, 2);
            panel.Children.Add(_logBox);

            _bodyHost.Children.Add(panel);
            UpdateProgress(initialLabel, initialPercent);

            TextBlock hint = new TextBlock();
            hint.Text = "正在执行系统操作，请勿关闭此窗口...";
            hint.FontSize = 12;
            hint.Foreground = SetupTheme.Muted;
            hint.VerticalAlignment = VerticalAlignment.Center;
            _footerHost.Children.Add(hint);
        }

        private void UpdateProgress(string label, int percent)
        {
            int clamped = percent < 0 ? 0 : (percent > 100 ? 100 : percent);
            if (_progressLabel != null) _progressLabel.Text = label;
            if (_progressPercent != null) _progressPercent.Text = clamped + "%";
            if (_progressFillCol != null && _progressRestCol != null)
            {
                _progressFillCol.Width = new GridLength(clamped, GridUnitType.Star);
                _progressRestCol.Width = new GridLength(100 - clamped, GridUnitType.Star);
            }
        }

        private void ShowResult(SetupAction action, SetupRunResult result)
        {
            bool success = result.ExitCode == 0;
            string title;
            string summary;
            if (success)
            {
                if (action == SetupAction.Install)
                {
                    title = "安装完成";
                    summary = "NUC 控制台 v" + ProductVersion.Current + " 已成功安装并通过健康校验。\n已创建开始菜单快捷方式并注册到系统「应用和功能」。";
                }
                else if (action == SetupAction.Upgrade)
                {
                    title = "覆盖更新完成";
                    summary = "旧版本已卸载还原并重新安装 NUC 控制台 v" + ProductVersion.Current + "。";
                }
                else if (action == SetupAction.Uninstall)
                {
                    title = result.Degraded ? "卸载完成（降级模式）" : "卸载完成";
                    summary = result.Degraded
                        ? "T0 快照不可用，仅通过受管 .bak 还原了原厂 UniwillService 二进制。注册表与自启动链未完全恢复，状态与备份已保留供核查。"
                        : "NUC 控制台已卸载，原厂驱动服务与自启动链已按基线快照还原。运行日志与界面偏好已保留。";
                }
                else
                {
                    title = result.Degraded ? "回滚完成（降级模式）" : "回滚完成";
                    summary = result.Degraded
                        ? "仅通过受管 .bak 还原了原厂二进制，请查看日志核查其余项目。"
                        : "系统已回滚并恢复到原厂基线。";
                }
            }
            else
            {
                title = action == SetupAction.Uninstall ? "卸载失败"
                    : (action == SetupAction.Rollback ? "回滚失败" : "操作未完成");
                string rolled = result.RolledBack ? "\n系统已自动回滚到原厂基线。" : "";
                string err = string.IsNullOrEmpty(result.LastErrorLine)
                    ? ("\n退出码：" + result.ExitCode)
                    : ("\n" + result.LastErrorLine);
                summary = "执行过程中出现错误。" + rolled + err + "\n可打开安装日志查看完整信息。";
            }

            ShowResultView(success, title, summary, action, result.Degraded);
        }

        private void ShowResultView(bool success, string title, string summary, SetupAction action, bool degraded)
        {
            _bodyHost.Children.Clear();
            _footerHost.Children.Clear();
            _launchUiBox = null;

            StackPanel stack = new StackPanel();
            Border banner = new Border();
            if (!success)
            {
                banner.Background = SetupTheme.RedBg;
                banner.BorderBrush = SetupTheme.Red;
            }
            else if (degraded)
            {
                banner.Background = SetupTheme.AmberBg;
                banner.BorderBrush = SetupTheme.AmberLine;
            }
            else
            {
                banner.Background = SetupTheme.GreenBg;
                banner.BorderBrush = SetupTheme.Green;
            }
            banner.BorderThickness = new Thickness(1);
            banner.Padding = new Thickness(16, 14, 16, 14);

            StackPanel inner = new StackPanel();
            TextBlock heading = new TextBlock();
            heading.Text = title;
            heading.FontSize = 15.5;
            heading.FontWeight = FontWeights.SemiBold;
            heading.Foreground = !success ? SetupTheme.Red : (degraded ? SetupTheme.Amber : SetupTheme.Green);

            TextBlock body = new TextBlock();
            body.Text = summary;
            body.FontSize = 12;
            body.Foreground = SetupTheme.Ink;
            body.Margin = new Thickness(0, 8, 0, 0);
            body.TextWrapping = TextWrapping.Wrap;

            inner.Children.Add(heading);
            inner.Children.Add(body);
            banner.Child = inner;
            stack.Children.Add(banner);

            if (success && (action == SetupAction.Install || action == SetupAction.Upgrade))
            {
                _launchUiBox = SetupTheme.FlatCheckBox("关闭后启动 NUC 控制台", true);
                _launchUiBox.Margin = new Thickness(2, 16, 0, 0);
                stack.Children.Add(_launchUiBox);
            }

            _bodyHost.Children.Add(stack);

            StackPanel left = new StackPanel();
            left.Orientation = Orientation.Horizontal;
            left.HorizontalAlignment = HorizontalAlignment.Left;
            left.Children.Add(SetupTheme.OutlinedButton("打开日志", OpenLogsClick));

            StackPanel right = new StackPanel();
            right.Orientation = Orientation.Horizontal;
            right.HorizontalAlignment = HorizontalAlignment.Right;

            if (!success)
            {
                right.Children.Add(MarginRight(SetupTheme.OutlinedButton("返回", delegate(object s, RoutedEventArgs e)
                {
                    _noticeMessage = "";
                    _info = InstallDetector.Detect();
                    ShowOverview();
                })));
                right.Children.Add(SetupTheme.PrimaryButton("关闭", CloseClick));
            }
            else
            {
                right.Children.Add(SetupTheme.PrimaryButton("完成", delegate(object s, RoutedEventArgs e)
                {
                    if (_launchUiBox != null && _launchUiBox.IsChecked == true)
                        LaunchUiViaExplorer();
                    _allowClose = true;
                    Close();
                }));
            }

            _footerHost.Children.Add(left);
            _footerHost.Children.Add(right);
        }

        private void CloseClick(object sender, RoutedEventArgs e)
        {
            _allowClose = true;
            Close();
        }

        private void OpenLogsClick(object sender, RoutedEventArgs e)
        {
            try
            {
                string target = File.Exists(InstallDetector.DefaultLogFile)
                    ? InstallDetector.DefaultLogFile
                    : InstallDetector.DefaultLogsDir;
                if (File.Exists(target) || Directory.Exists(target))
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private void LaunchUiViaExplorer()
        {
            try
            {
                string uiPath = Path.Combine(InstallDetector.DefaultInstallDir, "NUCFix.Ui.exe");
                if (File.Exists(uiPath))
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + uiPath + "\"") { UseShellExecute = true });
            }
            catch
            {
            }
        }

        private static FrameworkElement MarginRight(FrameworkElement element)
        {
            element.Margin = new Thickness(0, 0, 8, 0);
            return element;
        }

        internal void ShowOverviewForTest(DetectedInstallInfo info, bool uninstallMode)
        {
            _info = info;
            ShowOverview();
        }

        internal void ShowProgressForTest(string label, int percent)
        {
            ShowProgress(label, percent);
        }

        internal void ShowResultForTest(bool success, string title, string summary, SetupAction action, bool degraded)
        {
            ShowResultView(success, title, summary, action, degraded);
        }
    }
}
