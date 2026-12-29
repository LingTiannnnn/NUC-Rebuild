using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace NUCFix.Ui
{
    internal sealed class MainWindow : Window
    {
        private readonly string _pipe;
        private readonly string _dumpPath;
        private readonly CorePipeClient _client;
        private readonly bool _refreshOnce;
        private readonly MessageLog _messages;
        private readonly ControlPage _controlPage;
        private MonitorPage _monitorPageStore;
        private readonly PlaceholderPage _placeholderPage;
        private SettingsPage _settingsPageStore;
        private ProfileConfigPage _profileConfigPageStore;
        private PowerWallPage _powerWallPageStore;
        private LightingPage _lightingPageStore;
        private FanPage _fanPageStore;
        private DisplayPage _displayPageStore;
        private ConsoleSettingsPage _appSettingsPageStore;
        private readonly DefaultsDocument _defaults;
        private readonly List<KeyValuePair<string, string>> _setOnce;
        private IWriteClient _writeClient;

        private ContentControl _host;
        private TextBlock _statusText;
        private Border _statusDot;
        private Border _statusBadge;
        private TextBlock _subtitleText;
        private Button _retryButton;
        private HwndSource _hwndSource;
        private Action _themeChangedHandler;

        private Dictionary<string, object> _snapshot;
        private bool _pipeDisconnected;
        private string _phase = "connecting";
        private string _phaseDetail = "";
        private int _snapshots;
        private DateTime _lastReadUtc = DateTime.MinValue;
        private string _lastRefreshOutcome = "none";
        private DateTime _lastRefreshUtc = DateTime.MinValue;
        private string _requestError = "";
        private int _refreshCount;
        private int _refreshOnceAttempts;

        private string _page = "control";
        private string _group = "";
        private string _groupState = "";
        private string _profileConfigReturnPage = "settings";
        private CatalogModel _catalog;
        private HashSet<string> _features = new HashSet<string>(StringComparer.Ordinal);
        private bool _featuresKnown;
        private string _lastFooter;
        private string _errorPrimary = "—";
        private string _errorDetail = "";
        private string _lastPhaseLogged = "connecting";
        private string _lastWriteAtUtc = "";
        private bool _lastWriteSeen;
        private int _defaultsConfirmations;
        private DateTime _lastDefaultsUtc = DateTime.MinValue;
        private string _defaultsState = "missing";
        private int _defaultsEntries;
        private int _defaultsApplied;
        private int _defaultsFailed;
        private int _defaultsSkipped;
        private string _defaultsLastError = "";
        private ConfirmPrompt _confirmPrompt;

        private bool _setOnceStarted;
        private bool _setOnceDone;
        private int _setOnceConfirmed;
        private int _setOnceFailed;
        private string _setOnceLastError = "";
        private readonly List<Dictionary<string, object>> _setOnceResults = new List<Dictionary<string, object>>();

        private List<KeyValuePair<string, string>> _writeQueue;
        private bool _writeActive;
        private string _writeSource = "";
        private string _writeState = "idle";
        private int _writeTotal;
        private int _writeConfirmed;
        private int _writeFailed;
        private string _writeLastError = "";
        private string _writeCurrentItem = "";
        private IWriteProgress _writePage;
        private int _profileSettleMs = 3000;

        private OsdAutostart _osdAutostart = new OsdAutostart();
        private bool _osdSyncedKnown;
        private bool _osdSynced;
        private DateTime _osdAttemptUtc = DateTime.MinValue;
        private string _osdSyncError = "";

        internal OsdAutostart OsdRuntime
        {
            get { return _osdAutostart; }
            set { _osdAutostart = value; }
        }

        // These pages are not on the first screen. Building them eagerly costs several hundred ms
        // of one-time WPF/JIT warm-up before the window can paint, so they are created on first use.
        // The accessors keep the original field names so every existing call site is unchanged;
        // snapshot consumers and Dump use the *Store fields to avoid forcing construction.
        private MonitorPage _monitorPage
        {
            get
            {
                if (_monitorPageStore == null)
                {
                    _monitorPageStore = new MonitorPage();
                    _monitorPageStore.RawToggled += delegate { Dump(); };
                    _monitorPageStore.BackRequested += delegate { BackToControl(); };
                    _monitorPageStore.RefreshRequested += delegate { RequestRefresh(); };
                    PushMonitorState();
                }
                return _monitorPageStore;
            }
        }

        // The monitor page is fed only by snapshots, so a lazily built one must be caught up
        // with the latest frame, footer and error before it is shown.
        private void PushMonitorState()
        {
            if (_monitorPageStore == null) return;
            if (_snapshot != null)
            {
                _monitorPageStore.SetSnapshot(_snapshot);
                _monitorPageStore.SetMetrics(UiState.MetricsText(_snapshot));
                _monitorPageStore.SetMetricsNote(UiState.MetricsStaleNote(_snapshot));
            }
            _monitorPageStore.SetFooter(_lastFooter);
            _monitorPageStore.SetError(_errorPrimary, _errorDetail);
        }

        private SettingsPage _settingsPage
        {
            get
            {
                if (_settingsPageStore == null)
                {
                    _settingsPageStore = new SettingsPage();
                    _settingsPageStore.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { StartSettingsApply(writes); };
                    _settingsPageStore.BackRequested += delegate { BackToControl(); };
                    _settingsPageStore.ProfileConfigRequested += delegate { OpenProfileConfig(); };
                    _settingsPageStore.PowerWallRequested += delegate { OpenPowerWall(); };
                }
                return _settingsPageStore;
            }
        }

        private ProfileConfigPage _profileConfigPage
        {
            get
            {
                if (_profileConfigPageStore == null)
                {
                    _profileConfigPageStore = new ProfileConfigPage();
                    _profileConfigPageStore.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { StartProfileConfigApply(writes); };
                    _profileConfigPageStore.BackRequested += delegate { BackFromProfileConfig(); };
                }
                return _profileConfigPageStore;
            }
        }

        private PowerWallPage _powerWallPage
        {
            get
            {
                if (_powerWallPageStore == null)
                {
                    _powerWallPageStore = new PowerWallPage();
                    _powerWallPageStore.SetRecommendedPreset(
                        _defaults.RecommendedCpuPowerWalls,
                        _defaults.RecommendedGpuPowerWalls,
                        _defaults.RecommendedPowerWallError);
                    _powerWallPageStore.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { StartPowerWallApply(writes); };
                    _powerWallPageStore.BackRequested += delegate { BackToSettings(); };
                }
                return _powerWallPageStore;
            }
        }

        private LightingPage _lightingPage
        {
            get
            {
                if (_lightingPageStore == null)
                {
                    _lightingPageStore = new LightingPage();
                    _lightingPageStore.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { StartLightingApply(writes); };
                    _lightingPageStore.BackRequested += delegate { BackToControl(); };
                }
                return _lightingPageStore;
            }
        }

        private FanPage _fanPage
        {
            get
            {
                if (_fanPageStore == null)
                {
                    _fanPageStore = new FanPage();
                    _fanPageStore.SetRecommendedPreset(_defaults.RecommendedFanCurves, _defaults.RecommendedError);
                    _fanPageStore.SetPresetConfirm(delegate(string title, string body, string confirmText, string cancelText)
                    {
                        return _confirmPrompt(title, body, confirmText, cancelText);
                    });
                    _fanPageStore.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { StartFanApply(writes); };
                    _fanPageStore.BackRequested += delegate { BackToControl(); };
                    _fanPageStore.ProfileConfigRequested += delegate { OpenProfileConfigFromFan(); };
                }
                return _fanPageStore;
            }
        }

        private DisplayPage _displayPage
        {
            get
            {
                if (_displayPageStore == null)
                {
                    _displayPageStore = new DisplayPage();
                    _displayPageStore.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { StartDisplayApply(writes); };
                    _displayPageStore.BackRequested += delegate { BackToControl(); };
                    _displayPageStore.RecoverRequested += delegate { ConfirmDisplayRecover(); };
                }
                return _displayPageStore;
            }
        }

        private ConsoleSettingsPage _appSettingsPage
        {
            get
            {
                if (_appSettingsPageStore == null)
                {
                    _appSettingsPageStore = new ConsoleSettingsPage();
                    _appSettingsPageStore.BackRequested += delegate { BackToControl(); };
                    _appSettingsPageStore.ThemeChanged += delegate
                    {
                        NativeTheme.ApplyDarkCaption(this, Theme.IsDark);
                        UpdateHeaderBadgeChrome();
                        Dump();
                    };
                    _appSettingsPageStore.RestoreDefaultsRequested += delegate { OnRestoreDefaults(); };
                    _appSettingsPageStore.ExitRequested += delegate { RequestConsoleExit(); };
                    _appSettingsPageStore.Refresh(IsCoreConnected(), _writeActive);
                }
                return _appSettingsPageStore;
            }
        }

        // Dump reports every page's structure, so diagnostic mode materializes them all.
        private void EnsureAllPages()
        {
            MonitorPage monitor = _monitorPage;
            SettingsPage settings = _settingsPage;
            ProfileConfigPage profileConfig = _profileConfigPage;
            PowerWallPage powerWall = _powerWallPage;
            LightingPage lighting = _lightingPage;
            FanPage fan = _fanPage;
            DisplayPage display = _displayPage;
            ConsoleSettingsPage appSettings = _appSettingsPage;
        }

        private bool _closed;
        private int _pausedPreloadStep = -1;

        // After the first frame, build the hidden pages one per idle turn. ApplicationIdle yields
        // to input, render and the Normal-priority snapshot, so a fast click never waits behind
        // preload. Reading a lazy accessor is a no-op once its page already exists.
        private void PostPreload(int step)
        {
            if (_closed || step < 0 || step >= 8 || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(delegate { PreloadStep(step); }));
        }

        private void PreloadStep(int step)
        {
            if (_closed || step < 0 || step >= 8 || Dispatcher.HasShutdownStarted) return;
            if (_writeActive)
            {
                _pausedPreloadStep = step;
                return;
            }
            switch (step)
            {
                case 0: { LightingPage page = _lightingPage; break; }
                case 1: { MonitorPage page = _monitorPage; break; }
                case 2: { DisplayPage page = _displayPage; break; }
                case 3: { SettingsPage page = _settingsPage; break; }
                case 4: { FanPage page = _fanPage; break; }
                case 5: { PowerWallPage page = _powerWallPage; break; }
                case 6: { ProfileConfigPage page = _profileConfigPage; break; }
                case 7: { ConsoleSettingsPage page = _appSettingsPage; break; }
            }
            PostPreload(step + 1);
        }

        public MainWindow(string pipe, int intervalMs, string dumpPath, bool refreshOnce)
            : this(pipe, intervalMs, dumpPath, refreshOnce, "control", null, null)
        {
        }

        public MainWindow(string pipe, int intervalMs, string dumpPath, bool refreshOnce, string initialPage)
            : this(pipe, intervalMs, dumpPath, refreshOnce, initialPage, null, null)
        {
        }

        public MainWindow(string pipe, int intervalMs, string dumpPath, bool refreshOnce, string initialPage,
            string defaultsPath, List<KeyValuePair<string, string>> setOnce)
        {
            _pipe = pipe;
            _dumpPath = dumpPath;
            _refreshOnce = refreshOnce;
            _messages = new MessageLog();
            _setOnce = setOnce ?? new List<KeyValuePair<string, string>>();
            _defaults = DefaultsFile.Load(defaultsPath);
            _defaultsEntries = _defaults.Items.Count;
            _defaultsState = _defaults.IsValid ? "ready" : (_defaults.FileExists ? "invalid" : "missing");
            _confirmPrompt = delegate(string title, string body, string confirmText, string cancelText)
            {
                return ConfirmDialog.Show(this, title, body, confirmText, cancelText);
            };

            Theme.ApplyFromPrefs(true);
            _themeChangedHandler = delegate { OnThemeChanged(); };
            Theme.Changed += _themeChangedHandler;

            Title = "NUC控制台";
            Width = 960;
            Height = 720;
            MinWidth = 820;
            MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Theme.Paper;
            FontFamily = Theme.UiFont;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            SourceInitialized += delegate
            {
                NativeTheme.ApplyDarkCaption(this, Theme.IsDark);
                IntPtr handle = new WindowInteropHelper(this).Handle;
                if (handle != IntPtr.Zero)
                {
                    _hwndSource = HwndSource.FromHwnd(handle);
                    if (_hwndSource != null) _hwndSource.AddHook(WndProc);
                }
            };
            // Tab must not walk the controls (an accidental Tab plus Space/Enter would fire the
            // newly focused control), and no element may paint the dotted keyboard-cue rectangle.
            FocusVisualStyle = null;
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.None);
            // The history Popup is a topmost HWND; without this it stays floating over other
            // windows when the console loses focus.
            Deactivated += delegate { _controlPage.CloseHistory(); };

            _controlPage = new ControlPage(_messages);
            _placeholderPage = new PlaceholderPage();

            _controlPage.TileActivated += delegate(string key) { OpenTile(key); };
            _controlPage.SettingsRequested += delegate { OpenAppSettings(); };
            _controlPage.MonitorRequested += delegate { NavigateTo("monitor"); };
            _placeholderPage.BackRequested += delegate { BackToControl(); };

            BuildLayout();

            _lastFooter = UiState.FooterText(DateTime.MinValue, 0);
            _messages.Add(StatusLevel.Wait, "正在连接控制服务…");
            NavigateTo(initialPage);

            _client = new CorePipeClient(pipe, intervalMs, OnSnapshot, OnPhase);
            _writeClient = _client;
            Loaded += delegate { _client.Start(); };
            ContentRendered += delegate { PostPreload(0); };
            Closed += delegate
            {
                _closed = true;
                _pausedPreloadStep = -1;
                if (_hwndSource != null)
                {
                    _hwndSource.RemoveHook(WndProc);
                    _hwndSource = null;
                }
                if (_themeChangedHandler != null)
                {
                    Theme.Changed -= _themeChangedHandler;
                    _themeChangedHandler = null;
                }
                _client.Dispose();
                _controlPage.CloseHistory();
            };

            UpdateStatus();
            Dump();
        }

        internal void SetConfirmPrompt(ConfirmPrompt prompt)
        {
            if (prompt != null) _confirmPrompt = prompt;
        }

        internal void SetWriteClientForTest(IWriteClient client)
        {
            if (client != null) _writeClient = client;
        }

        internal void SetProfileSettleMsForTest(int milliseconds)
        {
            _profileSettleMs = milliseconds < 0 ? 0 : milliseconds;
        }

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Border header = BuildHeader();
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            _host = new ContentControl();
            _host.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _host.VerticalContentAlignment = VerticalAlignment.Stretch;
            Grid.SetRow(_host, 1);
            root.Children.Add(_host);

            Content = root;
        }

        private Border BuildHeader()
        {
            Border header = new Border();
            header.Background = Theme.Header;
            header.Padding = new Thickness(18, 10, 18, 10);
            header.MinHeight = 48;

            DockPanel panel = new DockPanel();
            panel.LastChildFill = true;

            _statusDot = new Border();
            _statusDot.Width = 6;
            _statusDot.Height = 6;
            _statusDot.Background = Theme.Amber;
            _statusDot.VerticalAlignment = VerticalAlignment.Center;
            _statusDot.Margin = new Thickness(0, 0, 7, 0);
            _statusDot.SnapsToDevicePixels = true;

            _statusText = new TextBlock();
            _statusText.Text = "正在连接控制服务…";
            _statusText.FontSize = 12;
            _statusText.FontWeight = FontWeights.Bold;
            _statusText.Foreground = Theme.Amber;
            _statusText.VerticalAlignment = VerticalAlignment.Center;
            _statusText.MaxWidth = 360;
            _statusText.TextTrimming = TextTrimming.CharacterEllipsis;
            AutomationProperties.SetAutomationId(_statusText, "StatusText");

            StackPanel statusRow = new StackPanel();
            statusRow.Orientation = Orientation.Horizontal;
            statusRow.VerticalAlignment = VerticalAlignment.Center;
            statusRow.Children.Add(_statusDot);
            statusRow.Children.Add(_statusText);

            _statusBadge = new Border();
            _statusBadge.Background = Theme.StatusBadgeFill;
            _statusBadge.BorderBrush = Theme.StatusBadgeBorder;
            _statusBadge.VerticalAlignment = VerticalAlignment.Center;
            _statusBadge.SnapsToDevicePixels = true;
            _statusBadge.Child = statusRow;
            UpdateHeaderBadgeChrome();
            DockPanel.SetDock(_statusBadge, Dock.Right);
            panel.Children.Add(_statusBadge);

            _retryButton = Theme.BarButton("重试服务连接", delegate { RetryServiceConnection(); });
            _retryButton.MinHeight = 26;
            _retryButton.Height = 26;
            _retryButton.Padding = new Thickness(10, 0, 10, 0);
            _retryButton.FontSize = 11;
            _retryButton.Margin = new Thickness(0, 0, 10, 0);
            _retryButton.VerticalAlignment = VerticalAlignment.Center;
            _retryButton.Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(_retryButton, "RetryConnection");
            DockPanel.SetDock(_retryButton, Dock.Right);
            panel.Children.Add(_retryButton);

            Grid titles = new Grid();
            titles.VerticalAlignment = VerticalAlignment.Center;
            titles.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock title = new TextBlock();
            title.Text = SystemInfo.ProductTitle;
            title.FontSize = 15;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.HeaderInk;
            title.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(title, 0);
            titles.Children.Add(title);

            string compactOs = CompactWindowsDisplay(SystemInfo.WindowsDisplay);
            _subtitleText = new TextBlock();
            _subtitleText.Text = compactOs.Length > 0 ? "·  " + compactOs : "";
            _subtitleText.FontSize = 11;
            _subtitleText.Foreground = Theme.HeaderMuted;
            _subtitleText.VerticalAlignment = VerticalAlignment.Center;
            _subtitleText.Margin = new Thickness(10, 1, 14, 0);
            _subtitleText.TextTrimming = TextTrimming.CharacterEllipsis;
            if (!string.IsNullOrEmpty(SystemInfo.WindowsDisplay))
                _subtitleText.ToolTip = SystemInfo.WindowsDisplay;
            Grid.SetColumn(_subtitleText, 1);
            titles.Children.Add(_subtitleText);

            panel.Children.Add(titles);

            header.Child = panel;
            return header;
        }

        private static string CompactWindowsDisplay(string full)
        {
            if (string.IsNullOrEmpty(full)) return "";
            string trimmed = full.Trim();
            string major = "";
            if (trimmed.IndexOf("Windows 11", StringComparison.OrdinalIgnoreCase) >= 0) major = "Win11";
            else if (trimmed.IndexOf("Windows 10", StringComparison.OrdinalIgnoreCase) >= 0) major = "Win10";
            if (major.Length == 0) return trimmed;

            string[] parts = trimmed.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string release = "";
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 4
                    && char.IsDigit(part[0]) && char.IsDigit(part[1])
                    && (part[2] == 'H' || part[2] == 'h')
                    && char.IsDigit(part[3]))
                {
                    release = part.ToUpperInvariant();
                    break;
                }
            }
            return release.Length > 0 ? major + " " + release : major;
        }

        private void UpdateHeaderBadgeChrome()
        {
            if (_statusBadge == null) return;
            if (Theme.FollowAccent)
            {
                _statusBadge.BorderThickness = new Thickness(1);
                _statusBadge.Padding = new Thickness(9, 3, 9, 4);
            }
            else
            {
                _statusBadge.BorderThickness = new Thickness(0);
                _statusBadge.Padding = new Thickness(0);
            }
        }

        private void OnThemeChanged()
        {
            UpdateHeaderBadgeChrome();
            UpdateStatus();
            NativeTheme.ApplyDarkCaption(this, Theme.IsDark);
            if (_appSettingsPageStore != null)
            {
                _appSettingsPageStore.Refresh(IsCoreConnected(), _writeActive);
            }
        }

        private const int WmSettingChange = 0x001A;
        private const int WmDwmColorizationColorChanged = 0x0320;

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmDwmColorizationColorChanged)
            {
                Dispatcher.BeginInvoke(new Action(RefreshThemeFromSystem));
            }
            else if (msg == WmSettingChange)
            {
                string area = lParam == IntPtr.Zero ? null : Marshal.PtrToStringUni(lParam);
                if (string.IsNullOrEmpty(area) || string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase))
                    Dispatcher.BeginInvoke(new Action(RefreshThemeFromSystem));
            }
            return IntPtr.Zero;
        }

        private void RefreshThemeFromSystem()
        {
            if (Dispatcher.HasShutdownStarted) return;
            bool changed = Theme.ApplyFromPrefs(false);
            if (_appSettingsPageStore != null)
            {
                _appSettingsPageStore.Refresh(IsCoreConnected(), _writeActive);
            }
            if (changed) Dump();
        }

        private void OpenAppSettings()
        {
            if (!_writeActive) _appSettingsPage.ClearFeedback();
            _appSettingsPage.Refresh(IsCoreConnected(), _writeActive);
            NavigateTo("appSettings");
        }

        private void RetryServiceConnection()
        {
            _client.RetryConnection();
            if (_retryButton != null) _retryButton.Visibility = Visibility.Collapsed;
        }

        private void NavigateTo(string page)
        {
            _controlPage.CloseHistory();
            if (page == "monitor")
            {
                _host.Content = _monitorPage.Root;
                _page = "monitor";
                _group = "";
                _groupState = "";
            }
            else if (page == "lighting")
            {
                _host.Content = _lightingPage.Root;
                _page = "lighting";
                _group = "lighting";
                _groupState = "ready";
            }
            else if (page == "fan")
            {
                _host.Content = _fanPage.Root;
                _page = "fan";
                _group = "fan";
                _groupState = "ready";
            }
            else if (page == "display")
            {
                _host.Content = _displayPage.Root;
                _page = "display";
                _group = "display";
                _groupState = "ready";
            }
            else if (page == "settings" && _settingsPage.CurrentGroup.Length > 0)
            {
                ControlGroup group = ControlPage.FindGroup(_settingsPage.CurrentGroup);
                _host.Content = _settingsPage.Root;
                _page = "settings";
                _group = _settingsPage.CurrentGroup;
                _groupState = "ready";
            }
            else if (page == "profileConfig" && (_profileConfigReturnPage == "fan" || _settingsPage.CurrentGroup == "performance"))
            {
                _host.Content = _profileConfigPage.Root;
                _page = "profileConfig";
                _group = _profileConfigReturnPage == "fan" ? "fan" : "performance";
                _groupState = "ready";
            }
            else if (page == "powerWall" && _settingsPage.CurrentGroup == "performance")
            {
                _host.Content = _powerWallPage.Root;
                _page = "powerWall";
                _group = "performance";
                _groupState = "ready";
            }
            else if (page == "placeholder" && _group.Length > 0)
            {
                ControlGroup group = ControlPage.FindGroup(_group);
                _host.Content = _placeholderPage.Root;
                _page = "placeholder";
            }
            else if (page == "appSettings")
            {
                _host.Content = _appSettingsPage.Root;
                _page = "appSettings";
                _group = "";
                _groupState = "";
            }
            else
            {
                _host.Content = _controlPage.Root;
                _page = "control";
                _group = "";
                _groupState = "";
            }
            Dump();
        }

        private void OpenTile(string key)
        {
            ControlGroup group = ControlPage.FindGroup(key);
            if (group == null) return;

            string state = _controlPage.TileState(group.Key);
            _group = group.Key;
            _groupState = state;
            if (state == "ready")
            {
                if (group.Key == "lighting")
                {
                    _lightingPage.Show(_snapshot, IsCoreConnected(),
                        LightingSupported(), LightbarSupported());
                    NavigateTo("lighting");
                    return;
                }

                if (group.Key == "fan")
                {
                    _fanPage.Show(_snapshot, IsCoreConnected(),
                        BenchmarkOn(), WhisperOn());
                    NavigateTo("fan");
                    // The curve tables live in a registry blob that only a refresh re-reads, so
                    // the watch stream alone can be behind the hardware when this page opens.
                    RequestRefresh();
                    return;
                }

                if (group.Key == "display")
                {
                    _displayPage.Show(_snapshot, IsCoreConnected());
                    NavigateTo("display");
                    return;
                }

                List<CatalogItem> items = _catalog != null ? _catalog.Items(group.Key) : new List<CatalogItem>();
                string summary = group.Key == "performance" ? "" : group.Summary;
                _settingsPage.Show(group.Key, group.Title, summary, items, _snapshot, _features,
                    IsCoreConnected());
                NavigateTo("settings");
            }
            else
            {
                _placeholderPage.Show(group.Key, group.Title, group.Summary, state,
                    _catalog != null && _catalog.Present);
                NavigateTo("placeholder");
            }
        }

        private void BackToControl()
        {
            NavigateTo("control");
        }

        private void OpenProfileConfig()
        {
            if (_settingsPage.CurrentGroup != "performance") return;
            _profileConfigReturnPage = "settings";
            _profileConfigPage.Show(_snapshot,
                IsCoreConnected(), BenchmarkOn(), "返回性能");
            NavigateTo("profileConfig");
        }

        private void OpenProfileConfigFromFan()
        {
            _profileConfigReturnPage = "fan";
            _profileConfigPage.Show(_snapshot,
                IsCoreConnected(), BenchmarkOn(), "返回风扇");
            NavigateTo("profileConfig");
        }

        private void BackFromProfileConfig()
        {
            if (_profileConfigReturnPage == "fan")
            {
                NavigateTo("fan");
                return;
            }
            BackToSettings();
        }

        private void OpenPowerWall()
        {
            if (_settingsPage.CurrentGroup != "performance") return;
            _powerWallPage.Show(_snapshot,
                IsCoreConnected(), BenchmarkOn(), WhisperOn());
            NavigateTo("powerWall");
            // The walls live in a registry blob that only a refresh re-reads, so the watch stream
            // alone can be behind the hardware when this page opens.
            RequestRefresh();
        }

        private void BackToSettings()
        {
            if (_settingsPage.CurrentGroup.Length == 0)
            {
                BackToControl();
                return;
            }
            NavigateTo("settings");
        }

        private bool BenchmarkOn()
        {
            return _snapshot != null
                && UiState.GetBool(_snapshot, "benchmarkModeKnown")
                && UiState.GetBool(_snapshot, "benchmarkMode");
        }

        // Whisper writes its own hardcoded walls straight to EC, so the page must lock rather
        // than let a commit look confirmed while the vendor owns the register pair.
        private bool WhisperOn()
        {
            if (_snapshot == null) return false;
            object value;
            if (!_snapshot.TryGetValue("whisperMode", out value) || value == null) return false;
            string text = Convert.ToString(value);
            return text.Length > 0 && text != "Off" && text != "Unknown";
        }

        private bool IsCoreConnected()
        {
            return !_pipeDisconnected && _snapshot != null && UiState.GetBool(_snapshot, "connected");
        }

        private bool LightingSupported()
        {
            return IsCoreConnected()
                && _catalog != null && _catalog.GroupState("lighting", _features, true, _featuresKnown) == "ready";
        }

        // The lighting group is ready when either subsystem is supported, so the lightbar
        // rows need their own catalog item check rather than the group state.
        private bool LightbarSupported()
        {
            if (!IsCoreConnected() || _catalog == null) return false;
            List<CatalogItem> items = _catalog.Items("lighting");
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Id == "lightbarSingleColor") return _catalog.Supports(items[i], _features, true);
            }
            return false;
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
                        AppendMessage(StatusLevel.Error, UiState.MessageText("request-error", detail));
                        UpdateErrorPanel();
                        Dump();
                        return;
                    }

                    _phase = phase;
                    _phaseDetail = detail;
                    if (phase == "disconnected" || phase == "timeout")
                    {
                        _pipeDisconnected = true;
                        BroadcastDisconnected();
                    }
                    LogPhase(phase, detail);
                    UpdateStatus();
                    Dump();
                }));
            }
            catch
            {
            }
        }

        private void BroadcastDisconnected()
        {
            _controlPage.UpdateSnapshot(null, false);
            if (_settingsPageStore != null && _settingsPageStore.CurrentGroup.Length > 0)
            {
                List<CatalogItem> items = _catalog != null
                    ? _catalog.Items(_settingsPageStore.CurrentGroup)
                    : new List<CatalogItem>();
                _settingsPageStore.Update(_snapshot, items, _features, false);
            }
            if (_lightingPageStore != null) _lightingPageStore.Update(_snapshot, false, false, false);
            if (_profileConfigPageStore != null) _profileConfigPageStore.Update(_snapshot, false, BenchmarkOn());
            if (_powerWallPageStore != null) _powerWallPageStore.Update(_snapshot, false, BenchmarkOn(), WhisperOn());
            if (_fanPageStore != null) _fanPageStore.Update(_snapshot, false, BenchmarkOn(), WhisperOn());
            if (_displayPageStore != null) _displayPageStore.Update(_snapshot, false);
            if (_appSettingsPageStore != null) _appSettingsPageStore.Refresh(false, _writeActive);
        }

        private void LogPhase(string phase, string detail)
        {
            if (phase == "watching")
            {
                if (_lastPhaseLogged == "watching") return;
                AppendMessage(StatusLevel.Ok, "已连接控制服务");
                _lastPhaseLogged = "watching";
                return;
            }

            if (phase == "busy")
            {
                if (_lastPhaseLogged == "busy") return;
                AppendMessage(StatusLevel.Wait, "控制服务正忙，稍后重试");
                _lastPhaseLogged = "busy";
                return;
            }

            if (phase == "disconnected")
            {
                if (_lastPhaseLogged == "disconnected") return;
                AppendMessage(StatusLevel.Error, UiState.MessageText("disconnected", detail));
                _lastPhaseLogged = "disconnected";
                return;
            }

            if (phase == "timeout")
            {
                if (_lastPhaseLogged == "timeout") return;
                AppendMessage(StatusLevel.Error, "服务连接超时，已停止重试");
                _lastPhaseLogged = "timeout";
                return;
            }

            if (phase != "connecting") return;

            // The connecting step after busy is an automatic retry, not new information.
            if (_lastPhaseLogged == "busy") return;
            if (_lastPhaseLogged == "connecting") return;

            bool reconnect = _lastPhaseLogged == "watching" || _lastPhaseLogged == "disconnected";
            AppendMessage(StatusLevel.Wait, reconnect ? "正在重新连接控制服务…" : "正在连接控制服务…");
            _lastPhaseLogged = "connecting";
        }

        internal const int OsdRetryCooldownMs = 10000;

        // The renderer also hosts the global hotkeys, so it stays resident while either flag is
        // on. The renderer can exit on its own (Core restart, exhausted backoff) while the flag
        // stays on, so the observed process is part of the reconciliation, not just the last click.
        internal static string OsdSyncAction(bool known, bool enabled, bool hotkeyEnabled, bool processRunning,
            bool runKeyPresent, bool syncedKnown, bool synced, long msSinceAttempt)
        {
            if (!known) return "";
            if (enabled || hotkeyEnabled)
            {
                if (!syncedKnown || !synced) return "enable";
                if (processRunning) return "";
                return msSinceAttempt >= OsdRetryCooldownMs ? "enable" : "";
            }
            if (!processRunning && !runKeyPresent && syncedKnown && !synced) return "";
            return "disable";
        }

        // Hotkeys default on: a missing value means the user has not turned them off.
        internal static bool ReadHotkeyFlag()
        {
            Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NUCFix");
            if (key == null) return true;
            using (key)
            {
                object flag = key.GetValue("HotkeyEnabled");
                return !(flag is int) || (int)flag != 0;
            }
        }

        // The flag can flip without a UI write (startup replay, or the vendor's own console), so
        // the Run value and the renderer follow the observed flag rather than the last click.
        private void SyncOsdAutostart()
        {
            if (_snapshot == null) return;
            bool known = UiState.GetBool(_snapshot, "keyOsdKnown");
            if (!known) return;

            bool enabled = UiState.GetBool(_snapshot, "keyOsd");
            bool hotkey = ReadHotkeyFlag();
            bool want = enabled || hotkey;
            long sinceAttempt = (long)(DateTime.UtcNow - _osdAttemptUtc).TotalMilliseconds;
            string action = OsdSyncAction(known, enabled, hotkey, _osdAutostart.ProcessRunning,
                _osdAutostart.RunKeyPresent, _osdSyncedKnown, _osdSynced, sinceAttempt);
            if (action.Length == 0) return;

            _osdAttemptUtc = DateTime.UtcNow;
            string error;
            bool ok = action == "enable" ? _osdAutostart.Enable(out error) : _osdAutostart.Disable(out error);
            _osdSyncedKnown = ok;
            _osdSynced = want;
            if (!ok && error != _osdSyncError)
            {
                AppendMessage(StatusLevel.Error, "屏显提示进程" + (want ? "启动" : "结束") + "失败：" + error);
            }
            _osdSyncError = ok ? "" : error;
        }

        private void ApplySnapshot(Dictionary<string, object> snapshot, bool stale, bool isRefresh)
        {
            _pipeDisconnected = false;
            _snapshot = snapshot;
            if (isRefresh)
            {
                _refreshCount++;
                _lastRefreshOutcome = stale ? "stale" : "fresh";
                _lastRefreshUtc = DateTime.UtcNow;
                _requestError = "";

                if (stale)
                {
                    AppendMessage(StatusLevel.Wait, "刷新未读取设备");
                }
                else
                {
                    string lastError = UiState.GetString(snapshot, "lastError");
                    if (string.IsNullOrEmpty(lastError))
                    {
                        AppendMessage(StatusLevel.Ok, "刷新完成");
                    }
                    else
                    {
                        AppendMessage(StatusLevel.Wait, "刷新完成，" + UiState.FriendlyError(lastError));
                    }
                }
            }

            _lastReadUtc = UiState.ParseUtc(snapshot, "lastReadUtc");
            _snapshots++;
            SyncOsdAutostart();

            bool connected = UiState.GetBool(snapshot, "connected");
            _catalog = CatalogModel.Parse(snapshot);
            _features = CatalogModel.FeatureSet(snapshot);
            _featuresKnown = CatalogModel.FeaturesKnown(snapshot);
            _controlPage.SetCatalog(_catalog, _features, connected, _featuresKnown);
            _controlPage.UpdateSnapshot(snapshot, connected);
            if (_settingsPageStore != null && _settingsPageStore.CurrentGroup.Length > 0)
            {
                _settingsPageStore.Update(snapshot, _catalog.Items(_settingsPageStore.CurrentGroup), _features, connected);
            }
            if (_lightingPageStore != null) _lightingPageStore.Update(snapshot, connected, LightingSupported(), LightbarSupported());
            if (_profileConfigPageStore != null) _profileConfigPageStore.Update(snapshot, connected, BenchmarkOn());
            if (_powerWallPageStore != null) _powerWallPageStore.Update(snapshot, connected, BenchmarkOn(), WhisperOn());
            if (_fanPageStore != null) _fanPageStore.Update(snapshot, connected, BenchmarkOn(), WhisperOn());
            if (_displayPageStore != null) _displayPageStore.Update(snapshot, connected);
            if (_appSettingsPageStore != null) _appSettingsPageStore.Refresh(connected, _writeActive);

            if (_monitorPageStore != null)
            {
                _monitorPageStore.SetSnapshot(snapshot);
                _monitorPageStore.SetMetrics(UiState.MetricsText(snapshot));
                _monitorPageStore.SetMetricsNote(UiState.MetricsStaleNote(snapshot));
            }

            UpdateErrorPanel();
            _lastFooter = UiState.FooterText(_lastReadUtc, _snapshots, UiState.ParseUtc(snapshot, "connectedSinceUtc"));
            if (_monitorPageStore != null) _monitorPageStore.SetFooter(_lastFooter);

            UpdateStatus();
            ObserveWrite(snapshot);
            Dump();

            if (!isRefresh && RefreshOnceDue(snapshot))
            {
                _refreshOnceAttempts++;
                RequestRefresh();
            }

            if (!_setOnceStarted && _setOnce.Count > 0 && connected && !_writeActive)
            {
                StartSetOnce();
            }
        }

        // Test-only bounded retry: the first watch snapshot sends once; later watch snapshots
        // resend until a fresh terminal has no backend error, and only while connected.
        private bool RefreshOnceDue(Dictionary<string, object> snapshot)
        {
            if (!_refreshOnce) return false;
            if (_refreshOnceAttempts == 0) return true;
            if (_refreshOnceAttempts >= 3) return false;
            if (_lastRefreshOutcome == "none") return false;
            if (!UiState.GetBool(snapshot, "connected")) return false;
            return _lastRefreshOutcome != "fresh" || UiState.GetString(snapshot, "lastError").Length != 0;
        }

        private void RequestRefresh()
        {
            if (_client == null) return;
            if (_client.Refresh())
            {
                _lastFooter = "正在刷新…";
                if (_monitorPageStore != null) _monitorPageStore.SetRefreshing();
                return;
            }

            _lastRefreshOutcome = "error";
            _refreshCount++;
            _lastRefreshUtc = DateTime.UtcNow;
            if (_phase == "busy")
            {
                _requestError = "busy: local";
                _lastFooter = "控制服务正忙，刷新未发出";
                AppendMessage(StatusLevel.Wait, "控制服务正忙，刷新未发出");
            }
            else
            {
                _requestError = "send-failed";
                _lastFooter = "控制服务未连接，暂时无法刷新";
                AppendMessage(StatusLevel.Error, "控制服务未连接，刷新未发出");
            }
            if (_monitorPageStore != null) _monitorPageStore.SetFooter(_lastFooter);
            UpdateErrorPanel();
            Dump();
        }

        private void UpdateErrorPanel()
        {
            string raw = _snapshot != null ? UiState.GetString(_snapshot, "lastError") : "";
            bool hasReadHistory = _lastReadUtc != DateTime.MinValue;
            bool stale = _lastRefreshOutcome == "stale";
            _errorPrimary = UiState.ErrorPrimary(_requestError, stale, raw, hasReadHistory, _lastRefreshUtc);
            _errorDetail = UiState.ErrorDetail(_requestError, raw);
            if (_monitorPageStore != null) _monitorPageStore.SetError(_errorPrimary, _errorDetail);
        }

        private void UpdateStatus()
        {
            if (_statusText == null) return;
            _statusText.Text = UiState.StatusText(_snapshot, _phase);
            SolidColorBrush statusBrush;
            if (_phase == "timeout")
            {
                statusBrush = Theme.Alert;
            }
            else
            {
                StatusLevel level = UiState.Level(_snapshot, _phase);
                if (Theme.FollowAccent)
                    statusBrush = level == StatusLevel.Ok ? Theme.Green : level == StatusLevel.Wait ? Theme.Amber : Theme.Red;
                else
                    statusBrush = level == StatusLevel.Ok ? Theme.HeaderGreen : level == StatusLevel.Wait ? Theme.HeaderAmber : Theme.HeaderRed;
            }
            _statusText.Foreground = statusBrush;
            if (_statusDot != null) _statusDot.Background = statusBrush;
            if (_retryButton != null)
                _retryButton.Visibility = _phase == "timeout" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ObserveWrite(Dictionary<string, object> snapshot)
        {
            object value;
            if (!snapshot.TryGetValue("lastWrite", out value)) return;
            Dictionary<string, object> lastWrite = value as Dictionary<string, object>;
            if (lastWrite == null) return;

            string atUtc = UiState.GetString(lastWrite, "atUtc");
            if (!_lastWriteSeen)
            {
                _lastWriteSeen = true;
                _lastWriteAtUtc = atUtc;
                return;
            }
            if (string.IsNullOrEmpty(atUtc) || atUtc == _lastWriteAtUtc) return;

            _lastWriteAtUtc = atUtc;
            string item = UiState.GetString(lastWrite, "item");
            if (string.IsNullOrEmpty(item)) return;

            string requested = UiState.GetString(lastWrite, "requested");
            string observed = UiState.GetString(lastWrite, "observed");
            string error = UiState.GetString(lastWrite, "error");
            string itemText = UiState.ItemText(item);

            if (UiState.GetBool(lastWrite, "confirmed"))
            {
                string valueText = UiState.WriteValueText(item, requested, observed);
                AppendMessage(StatusLevel.Ok, "写入" + itemText + " 已确认（" + valueText + "）");
            }
            else
            {
                string reason = string.IsNullOrEmpty(error) ? "未确认" : UiState.WriteErrorText(error);
                AppendMessage(StatusLevel.Error, "写入" + itemText + " 失败：" + reason);
            }
        }

        private void OnRestoreDefaults()
        {
            if (_writeActive)
            {
                AppendMessage(StatusLevel.Wait, "已有写入正在进行");
                Dump();
                return;
            }

            if (!_defaults.IsValid)
            {
                _defaultsState = _defaults.FileExists ? "invalid" : "missing";
                _defaultsLastError = _defaults.Error;
                _appSettingsPage.ShowFeedback("默认配置不可用：" + _defaults.Error, StatusLevel.Error);
                AppendMessage(StatusLevel.Error, "默认配置不可用：" + _defaults.Error);
                Dump();
                return;
            }

            string problem;
            if (!DefaultsSupported(out problem))
            {
                _defaultsLastError = problem;
                _appSettingsPage.ShowFeedback("默认配置包含不可用项：" + problem, StatusLevel.Error);
                AppendMessage(StatusLevel.Error, "默认配置包含不可用项：" + problem);
                Dump();
                return;
            }

            List<RestoreEntry> entries = RestoreEntries();
            string body = "是否要全部恢复默认值？\n" + DefaultsSummary(entries) +
                "\n不适用项会跳过；其余项按顺序逐项写入，失败项会继续并汇报。";
            bool confirmed = _confirmPrompt("恢复默认值", body, "恢复默认值", "取消");
            if (!confirmed)
            {
                AppendMessage(StatusLevel.Wait, "已取消恢复默认");
                Dump();
                return;
            }

            _defaultsConfirmations++;
            _lastDefaultsUtc = DateTime.UtcNow;
            List<KeyValuePair<string, string>> writes = new List<KeyValuePair<string, string>>();
            _defaultsSkipped = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Skip.Length > 0)
                {
                    _defaultsSkipped++;
                    continue;
                }
                writes.Add(new KeyValuePair<string, string>(entries[i].Item, entries[i].Value));
            }

            string error;
            if (!StartWriteSequence(writes, "defaults", _appSettingsPage, out error))
            {
                _defaultsState = "failed";
                _defaultsLastError = error;
                _appSettingsPage.ShowFeedback("恢复默认未开始：" + error, StatusLevel.Error);
                AppendMessage(StatusLevel.Error, "恢复默认未开始：" + error);
                Dump();
            }
        }

        private void StartSetOnce()
        {
            _setOnceStarted = true;
            _setOnceDone = false;
            _setOnceConfirmed = 0;
            _setOnceFailed = 0;
            _setOnceLastError = "";
            _setOnceResults.Clear();

            string error;
            if (!StartWriteSequence(new List<KeyValuePair<string, string>>(_setOnce), "set-once", null, out error))
            {
                _setOnceDone = true;
                _setOnceLastError = error;
                AppendMessage(StatusLevel.Error, "测试写入未开始：" + error);
                Dump();
            }
        }

        private void RequestConsoleExit()
        {
            if (_writeActive)
            {
                AppendMessage(StatusLevel.Wait, "写入进行中，完成后才能退出");
                return;
            }
            Application.Current.Shutdown();
        }

        private void StartSettingsApply(List<KeyValuePair<string, string>> writes)
        {
            if (writes.Count == 0 && (_settingsPage.HasPendingNumLock()
                || _settingsPage.HasPendingFullscreen()
                || _settingsPage.HasPendingHotkeys()))
            {
                _settingsPage.ApplyNumLockPreference();
                _settingsPage.ApplyFullscreenPreference();
                _settingsPage.ApplyHotkeyPreferences();
                _settingsPage.ApplyCompleted(0, 0, false, "");
                AppendMessage(StatusLevel.Ok, "本地偏好已应用");
                Dump();
                return;
            }
            string error;
            if (!StartWriteSequence(writes, "settings", _settingsPage, out error))
            {
                _settingsPage.DiscardPendingLocalPreferences();
                _settingsPage.ApplyCompleted(0, 0, true, error);
                AppendMessage(StatusLevel.Error, "应用未开始：" + error);
                Dump();
            }
        }

        private void StartLightingApply(List<KeyValuePair<string, string>> writes)
        {
            string error;
            if (!StartWriteSequence(writes, "settings", _lightingPage, out error))
            {
                _lightingPage.ApplyCompleted(0, 0, true, error);
                AppendMessage(StatusLevel.Error, "应用未开始：" + error);
                Dump();
            }
        }

        private void StartProfileConfigApply(List<KeyValuePair<string, string>> writes)
        {
            string error;
            if (!StartWriteSequence(writes, "settings", _profileConfigPage, out error))
            {
                _profileConfigPage.ApplyCompleted(0, 0, true, error);
                AppendMessage(StatusLevel.Error, "应用未开始：" + error);
                Dump();
            }
        }

        private void StartPowerWallApply(List<KeyValuePair<string, string>> writes)
        {
            string error;
            if (!StartWriteSequence(writes, "settings", _powerWallPage, out error))
            {
                _powerWallPage.ApplyCompleted(0, 0, true, error);
                AppendMessage(StatusLevel.Error, "应用未开始：" + error);
                Dump();
            }
        }

        private void StartFanApply(List<KeyValuePair<string, string>> writes)
        {
            string error;
            if (!StartWriteSequence(writes, "settings", _fanPage, out error))
            {
                _fanPage.ApplyCompleted(0, 0, true, error);
                AppendMessage(StatusLevel.Error, "应用未开始：" + error);
                Dump();
            }
        }

        private void StartDisplayApply(List<KeyValuePair<string, string>> writes)
        {
            string error;
            if (!StartWriteSequence(writes, "settings", _displayPage, out error))
            {
                _displayPage.ApplyCompleted(0, 0, true, error);
                AppendMessage(StatusLevel.Error, "应用未开始：" + error);
                Dump();
            }
        }

        private void ConfirmDisplayRecover()
        {
            string mode = _displayPage.EditMode;
            if (mode.Length == 0) return;
            bool confirmed = ConfirmDialog.Show(this, "恢复默认色彩",
                "把「" + UiState.DisplayModeText(mode) + "」的亮度、对比度、色温与 RGB 恢复为出厂值？该操作会覆盖此模式的自定义编辑。",
                "恢复默认", "取消");
            if (!confirmed) return;
            _displayPage.StageRecover();
            Dump();
        }

        private bool StartWriteSequence(List<KeyValuePair<string, string>> writes, string source,
            IWriteProgress page, out string error)
        {
            error = "";
            if (writes == null || writes.Count == 0)
            {
                error = "没有需要应用的更改";
                return false;
            }
            if (_writeActive)
            {
                error = "已有写入正在进行";
                return false;
            }
            if (_writeClient == null)
            {
                error = "控制服务未连接";
                return false;
            }
            if (!IsCoreConnected())
            {
                error = "控制服务未连接";
                return false;
            }

            List<KeyValuePair<string, string>> validated = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < writes.Count; i++)
            {
                string item = writes[i].Key;
                string canonical = ControlSpec.CanonicalValue(item, writes[i].Value);
                if (canonical == null)
                {
                    error = "无效写入：" + item;
                    return false;
                }
                validated.Add(new KeyValuePair<string, string>(item, canonical));
            }

            _writeQueue = validated;
            _writeActive = true;
            _writeSource = source;
            _writeState = "running";
            _writeTotal = validated.Count;
            _writeConfirmed = 0;
            _writeFailed = 0;
            _writeLastError = "";
            _writeCurrentItem = "";
            _writePage = page;
            if (_appSettingsPageStore != null)
            {
                _appSettingsPageStore.ClearFeedback();
                _appSettingsPageStore.Refresh(IsCoreConnected(), true);
            }

            if (source == "defaults")
            {
                _defaultsState = "applying";
                _defaultsApplied = 0;
                _defaultsFailed = 0;
                _defaultsLastError = "";
            }

            AppendMessage(StatusLevel.Wait,
                source == "defaults" ? "开始恢复默认值" : source == "set-once" ? "测试写入开始" : "开始应用更改");
            Dump();
            SendNextWrite();
            return true;
        }

        private void SendNextWrite()
        {
            if (!_writeActive) return;
            if (_writeQueue == null || _writeQueue.Count == 0)
            {
                FinishWriteSequence(false, "");
                return;
            }

            KeyValuePair<string, string> write = _writeQueue[0];
            _writeQueue.RemoveAt(0);
            _writeCurrentItem = write.Key;

            if (_writePage != null)
            {
                int index = _writeTotal - _writeQueue.Count - 1;
                _writePage.SetApplyingProgress(index, _writeTotal, UiState.ItemText(write.Key));
            }

            bool replyDelivered = false;
            bool sent = _writeClient.SendSet(write.Key, write.Value, 10000, delegate(WriteReply reply)
            {
                replyDelivered = true;
                if (Dispatcher.CheckAccess()) HandleWriteReply(reply);
                else Dispatcher.BeginInvoke(new Action(delegate { HandleWriteReply(reply); }));
            });

            // SendSet can reject a write without ever calling back (its single-slot path).
            // Only a bare false needs the sequence closed here; a synchronous callback has
            // already advanced or finished it.
            if (!sent && !replyDelivered) FinishWriteSequence(true, "写入未发出");
        }

        private void HandleWriteReply(WriteReply reply)
        {
            if (!_writeActive || reply == null) return;

            string item = string.IsNullOrEmpty(reply.Item) ? _writeCurrentItem : reply.Item;
            string itemLabel = UiState.ItemText(item);

            if (reply.TimedOut)
            {
                _writeFailed++;
                _writeLastError = "timeout";
                RecordSetOnceResult(item, reply);
                AppendMessage(StatusLevel.Error, "写入" + itemLabel + " 超时，正在重新读取状态");
                if (_writeQueue != null) _writeQueue.Clear();
                FinishWriteSequence(true, "写入超时");
                RequestRefresh();
                return;
            }

            if (reply.Disconnected)
            {
                _writeFailed++;
                _writeLastError = "not connected";
                RecordSetOnceResult(item, reply);
                AppendMessage(StatusLevel.Error, "写入" + itemLabel + " 失败：控制服务未连接");
                if (_writeQueue != null) _writeQueue.Clear();
                FinishWriteSequence(true, "控制服务未连接");
                return;
            }

            ObserveWriteFromReply(reply);
            UpdateAfterWrite(reply.Snapshot);

            if (reply.Confirmed)
            {
                _writeConfirmed++;
                AppendMessage(StatusLevel.Ok, "写入" + itemLabel + " 已确认（" +
                    UiState.WriteValueText(item, reply.Requested, reply.Observed) + "）");
                RecordSetOnceResult(item, reply);
                if (item == "profile" && _writeQueue != null && _writeQueue.Count > 0)
                {
                    ScheduleNextWriteAfterProfile();
                }
                else
                {
                    SendNextWrite();
                }
            }
            else
            {
                _writeFailed++;
                _writeLastError = reply.Error;
                string reason = string.IsNullOrEmpty(reply.Error) ? "未确认" : UiState.WriteErrorText(reply.Error);
                AppendMessage(StatusLevel.Error, "写入" + itemLabel + " 失败：" + reason);
                RecordSetOnceResult(item, reply);
                SendNextWrite();
            }
            Dump();
        }

        // Profile application can reset benchmark/passive shortly after the write, so give it
        // a settle window before applying the remaining items.
        private void ScheduleNextWriteAfterProfile()
        {
            if (_profileSettleMs <= 0)
            {
                SendNextWrite();
                return;
            }

            DispatcherTimer timer = new DispatcherTimer();
            timer.Interval = TimeSpan.FromMilliseconds(_profileSettleMs);
            timer.Tick += delegate
            {
                timer.Stop();
                if (_writeActive) SendNextWrite();
            };
            timer.Start();
        }

        private void FinishWriteSequence(bool stopped, string reason)
        {
            if (!_writeActive) return;

            _writeActive = false;
            _writeQueue = null;
            if (_pausedPreloadStep >= 0 && !_closed)
            {
                int next = _pausedPreloadStep;
                _pausedPreloadStep = -1;
                PostPreload(next);
            }
            _writeState = stopped ? "stopped"
                : (_writeFailed == 0 ? "done" : (_writeConfirmed == 0 ? "failed" : "partial"));

            if (_writePage != null)
            {
                bool wallPage = _writePage == _powerWallPageStore;
                _writePage.ApplyCompleted(_writeConfirmed, _writeFailed, stopped, reason);
                if (_writePage == _settingsPageStore)
                {
                    _settingsPageStore.ApplyNumLockPreference();
                    _settingsPageStore.ApplyFullscreenPreference();
                    _settingsPageStore.ApplyHotkeyPreferences();
                }
                _writePage = null;
                if (wallPage) RequestRefresh();
            }

            // The home restore also resets the local preferences the settings page owns. They
            // are HKCU/session state, not Core writes, so they land once the sequence finishes;
            // NumLock only injects a press when it is currently on.
            if (_writeSource == "defaults" && !(stopped && _writeConfirmed == 0))
            {
                SettingsPage.WriteFullscreenFlag(false);
                SettingsPage.WriteHotkeyEnabledFlag(false);
                UiResidency.Write(false);
                SystemNumLock.Set(false);
                RequestRefresh();
            }
            if (_appSettingsPageStore != null)
                _appSettingsPageStore.Refresh(IsCoreConnected(), false);

            if (_writeSource == "defaults")
            {
                _defaultsApplied = _writeConfirmed;
                _defaultsFailed = _writeFailed;
                _defaultsState = _writeState;
                _defaultsLastError = _writeLastError;
            }
            else if (_writeSource == "set-once")
            {
                _setOnceDone = true;
                _setOnceConfirmed = _writeConfirmed;
                _setOnceFailed = _writeFailed;
                _setOnceLastError = _writeLastError;
            }

            string prefix = _writeSource == "defaults" ? "恢复默认完成"
                : _writeSource == "set-once" ? "测试写入完成" : "应用完成";
            string summary = prefix + "：" + _writeConfirmed.ToString(CultureInfo.InvariantCulture) + " 成功";
            if (_writeFailed > 0) summary += " / " + _writeFailed.ToString(CultureInfo.InvariantCulture) + " 失败";
            if (stopped && !string.IsNullOrEmpty(reason)) summary += "（" + reason + "）";

            StatusLevel level = _writeFailed == 0 && !stopped
                ? StatusLevel.Ok
                : (_writeConfirmed > 0 ? StatusLevel.Wait : StatusLevel.Error);
            AppendMessage(level, summary);
            _writeCurrentItem = "";
            Dump();
        }

        private void RecordSetOnceResult(string item, WriteReply reply)
        {
            if (_writeSource != "set-once") return;

            Dictionary<string, object> result = new Dictionary<string, object>();
            result["item"] = item;
            result["requested"] = reply.Requested;
            result["observed"] = reply.Observed;
            result["confirmed"] = reply.Confirmed;
            result["error"] = reply.Error;
            result["timedOut"] = reply.TimedOut;
            _setOnceResults.Add(result);
        }

        private void ObserveWriteFromReply(WriteReply reply)
        {
            if (reply.Snapshot == null) return;
            object value;
            if (!reply.Snapshot.TryGetValue("lastWrite", out value)) return;
            Dictionary<string, object> lastWrite = value as Dictionary<string, object>;
            if (lastWrite == null) return;

            string atUtc = UiState.GetString(lastWrite, "atUtc");
            if (string.IsNullOrEmpty(atUtc)) return;
            _lastWriteSeen = true;
            _lastWriteAtUtc = atUtc;
        }

        private void UpdateAfterWrite(Dictionary<string, object> snapshot)
        {
            if (snapshot == null) return;
            // The reply snapshot already carries the confirmed desired state; use it for the
            // page and dump instead of waiting for the next watch frame.
            _snapshot = snapshot;
            bool connected = UiState.GetBool(snapshot, "connected");
            _controlPage.UpdateSnapshot(snapshot, connected);
            if (_settingsPageStore != null && _settingsPageStore.CurrentGroup.Length > 0)
            {
                List<CatalogItem> items = _catalog != null
                    ? _catalog.Items(_settingsPageStore.CurrentGroup)
                    : new List<CatalogItem>();
                _settingsPageStore.Update(snapshot, items, _features, connected);
            }
            if (_lightingPageStore != null)
                _lightingPageStore.Update(snapshot, connected, LightingSupported(), LightbarSupported());
            bool benchmarkOn = UiState.GetBool(snapshot, "benchmarkModeKnown")
                && UiState.GetBool(snapshot, "benchmarkMode");
            if (_profileConfigPageStore != null)
                _profileConfigPageStore.Update(snapshot, connected, benchmarkOn);
            object whisperValue;
            string whisperText = snapshot != null && snapshot.TryGetValue("whisperMode", out whisperValue)
                ? Convert.ToString(whisperValue) : "";
            bool whisperOn = whisperText.Length > 0 && whisperText != "Off" && whisperText != "Unknown";
            if (_powerWallPageStore != null)
                _powerWallPageStore.Update(snapshot, connected, benchmarkOn, whisperOn);
            if (_fanPageStore != null)
                _fanPageStore.Update(snapshot, connected, benchmarkOn, whisperOn);
            if (_displayPageStore != null)
                _displayPageStore.Update(snapshot, connected);
        }

        private string DefaultsSummary(List<RestoreEntry> entries)
        {
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < entries.Count; i++)
            {
                RestoreEntry entry = entries[i];
                if (entry.Extended) continue;
                ControlSpec spec = ControlSpec.FindForDefaults(entry.Item);
                if (spec == null) continue;
                if (text.Length > 0) text.Append("\n");
                text.Append(spec.Label).Append("：").Append(spec.Labeler(entry.Value));
                if (entry.Skip.Length > 0) text.Append("（不适用：").Append(entry.Skip).Append("）");
            }
            string extended = ExtendedSummary(entries);
            if (extended.Length > 0)
            {
                if (text.Length > 0) text.Append("\n");
                text.Append(extended);
            }
            return text.ToString();
        }

        // The extended targets are summarized per domain rather than per write so the confirm
        // dialog stays readable; local preferences are listed even though they land at finish.
        private string ExtendedSummary(List<RestoreEntry> entries)
        {
            StringBuilder text = new StringBuilder();
            AddGroupLine(text, entries, "功耗墙", "cpuPower", "恢复 CPU/GPU 各 4 档原厂值", "快照缺失");
            AddGroupLine(text, entries, "风扇曲线", "fanCurve", "恢复原厂 6 张曲线表", "基线未知");
            AddGroupLine(text, entries, "快捷开关", "keyWinLock", "Windows 键 开 · Fn 锁定 · 触控板切换键 开 · 屏显 关", "无目录项");
            AddGroupLine(text, entries, "显示", "vendorConsole", "颜色服务 屏蔽 · 色彩管理 关 · 模式 视频 · 恢复 4 模式色彩", "无目录项");
            AddGroupLine(text, entries, "键盘背光", "keyboardLedsEnabled", "开 · #FF0000 · 外接/电池 50 不超时", "无目录项");
            AddGroupLine(text, entries, "灯条", "lightbarResetAc", "外接/电池 彩虹 白 不超时 · 呼吸 关", "无目录项");
            if (text.Length > 0) text.Append("\n");
            text.Append("本地偏好：全屏屏显 关 · 全局快捷键 关 · 控制台增强 关 · 数字键盘 关");
            return text.ToString();
        }

        private void AddGroupLine(StringBuilder text, List<RestoreEntry> entries, string label,
            string probeItem, string detail, string notFound)
        {
            bool found = false;
            string skip = "";
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Item != probeItem) continue;
                found = true;
                if (entries[i].Skip.Length == 0) { skip = ""; break; }
                skip = entries[i].Skip;
            }
            if (text.Length > 0) text.Append("\n");
            text.Append(label).Append("：");
            if (!found) text.Append("（不适用：").Append(notFound).Append("）");
            else if (skip.Length > 0) text.Append("（不适用：").Append(skip).Append("）");
            else text.Append(detail);
        }

        private string DefaultsSkipReason(DefaultsEntry entry)
        {
            if (entry.Item == "whisperFps")
            {
                string whisperMode = DefaultValue("whisperMode");
                if (whisperMode == "Off") return "Whisper 关闭";
            }
            if (entry.Item == "batteryChargeLimit")
            {
                string batteryMode = DefaultValue("batteryMode");
                if (batteryMode != "Custom") return "充电上限非自定义";
            }
            return "";
        }

        private string DefaultValue(string item)
        {
            for (int i = 0; i < _defaults.Items.Count; i++)
            {
                if (_defaults.Items[i].Item == item) return _defaults.Items[i].Value;
            }
            return "";
        }

        private bool DefaultsSupported(out string problem)
        {
            problem = "";
            if (!IsCoreConnected())
            {
                problem = "控制服务未连接";
                return false;
            }
            if (_catalog == null || !_catalog.Present)
            {
                problem = "能力目录不可用";
                return false;
            }

            for (int i = 0; i < _defaults.Items.Count; i++)
            {
                DefaultsEntry entry = _defaults.Items[i];
                ControlSpec spec = ControlSpec.FindForDefaults(entry.Item);
                if (spec == null)
                {
                    problem = "未知项目：" + entry.Item;
                    return false;
                }
                CatalogItem catalogItem = FindTakenOverItem(_catalog.Items(spec.Group), entry.Item);
                if (catalogItem == null)
                {
                    problem = "未接管：" + spec.Label;
                    return false;
                }
                if (!_catalog.Supports(catalogItem, _features, true))
                {
                    problem = (_featuresKnown ? "本机不支持：" : "特性未知：") + spec.Label;
                    return false;
                }
            }
            return true;
        }

        private static CatalogItem FindTakenOverItem(List<CatalogItem> items, string id)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Id == id && items[i].TakenOver) return items[i];
            }
            return null;
        }

        // One restore target. Group/CatalogId drive the per-item capability check for the
        // extended (non-file) items; file entries leave Group null and use DefaultsSkipReason.
        private sealed class RestoreEntry
        {
            public string Item;
            public string Value;
            public string Group;
            public string CatalogId;
            public bool Extended;
            public bool CheckCapability;
            public string Skip = "";
        }

        // The full home-restore sequence. Guard unlockers (benchmark, whisper) lead, then the
        // snapshot-driven wall/curve blobs before any profile write, then the remaining file
        // items, then the extended static defaults. Local preferences are applied at finish.
        private List<RestoreEntry> RestoreEntries()
        {
            List<RestoreEntry> entries = new List<RestoreEntry>();
            AddFileEntry(entries, "benchmarkMode");
            AddFileEntry(entries, "whisperMode");
            // The wall and curve helpers already return nothing when the snapshot has no
            // restorable defaults/baseline, and the pages themselves do not gate these on the
            // capability catalog, so they skip the catalog check here too.
            AddSnapshotEntries(entries, PowerWallPage.DefaultWrites(_snapshot), false);
            AddSnapshotEntries(entries, FanPage.BaselineWrites(_snapshot), false);
            for (int i = 0; i < _defaults.Items.Count; i++)
            {
                DefaultsEntry fileEntry = _defaults.Items[i];
                if (fileEntry.Item == "benchmarkMode" || fileEntry.Item == "whisperMode") continue;
                AddFileEntry(entries, fileEntry);
            }
            AddStaticEntry(entries, "keyWinLock", "false", "shortcuts", null);
            AddStaticEntry(entries, "keyFnLock", "true", "shortcuts", null);
            AddStaticEntry(entries, "keyTouchpadLock", "false", "shortcuts", null);
            AddStaticEntry(entries, "keyOsd", "false", "shortcuts", null);
            AddStaticEntry(entries, "vendorConsole", "false", "display", null);
            AddStaticEntry(entries, "displayModeManagement", "false", "display", "displaySettings");
            AddStaticEntry(entries, "displayModeRecover", "Gaming", "display", "displaySettings");
            AddStaticEntry(entries, "displayModeRecover", "Video", "display", "displaySettings");
            AddStaticEntry(entries, "displayModeRecover", "Reading", "display", "displaySettings");
            AddStaticEntry(entries, "displayModeRecover", "Custom", "display", "displaySettings");
            AddStaticEntry(entries, "displayMode", "Video", "display", "displaySettings");
            AddStaticEntry(entries, "keyboardLedsEnabled", "true", "lighting", "keyboardLed");
            AddStaticEntry(entries, "keyboardColor", "FF0000", "lighting", "keyboardLed");
            AddStaticEntry(entries, "keyboardBrightnessAc", "50", "lighting", "keyboardLed");
            AddStaticEntry(entries, "keyboardBrightnessDc", "50", "lighting", "keyboardLed");
            AddStaticEntry(entries, "keyboardIdleTimerAc", "0", "lighting", "keyboardLed");
            AddStaticEntry(entries, "keyboardIdleTimerDc", "0", "lighting", "keyboardLed");
            AddStaticEntry(entries, "lightbarResetAc", "true", "lighting", "lightbarSingleColor");
            AddStaticEntry(entries, "lightbarColorDc", "100|100|100", "lighting", "lightbarSingleColor");
            AddStaticEntry(entries, "lightbarEffectDc", "Rainbow", "lighting", "lightbarSingleColor");
            AddStaticEntry(entries, "lightbarIdleTimerDc", "0", "lighting", "lightbarSingleColor");
            return entries;
        }

        private void AddFileEntry(List<RestoreEntry> entries, string item)
        {
            string value = DefaultValue(item);
            if (value.Length == 0) return;
            AddFileEntry(entries, new DefaultsEntry(item, value));
        }

        // Take the item's own value: profileConfig appears once per profile and a name lookup
        // would hand every entry the first profile's numbers.
        private void AddFileEntry(List<RestoreEntry> entries, DefaultsEntry fileEntry)
        {
            RestoreEntry entry = new RestoreEntry();
            entry.Item = fileEntry.Item;
            entry.Value = fileEntry.Value;
            entry.Skip = DefaultsSkipReason(fileEntry);
            entries.Add(entry);
        }

        private void AddSnapshotEntries(List<RestoreEntry> entries,
            List<KeyValuePair<string, string>> writes, bool checkCapability)
        {
            for (int i = 0; i < writes.Count; i++)
            {
                RestoreEntry entry = new RestoreEntry();
                entry.Item = writes[i].Key;
                entry.Value = writes[i].Value;
                entry.Extended = true;
                entry.CheckCapability = checkCapability;
                entry.Skip = ExtendedSkipReason(entry);
                entries.Add(entry);
            }
        }

        private void AddStaticEntry(List<RestoreEntry> entries, string item, string value,
            string group, string catalogId)
        {
            RestoreEntry entry = new RestoreEntry();
            entry.Item = item;
            entry.Value = value;
            entry.Group = group;
            entry.CatalogId = catalogId;
            entry.Extended = true;
            entry.CheckCapability = true;
            entry.Skip = ExtendedSkipReason(entry);
            entries.Add(entry);
        }

        // Extended items skip individually (unlike the file's whole-batch gate) so a machine
        // missing one capability still restores everything else.
        private string ExtendedSkipReason(RestoreEntry entry)
        {
            if (!entry.CheckCapability) return "";
            if (_catalog == null || !_catalog.Present) return "能力目录不可用";
            string id = entry.CatalogId ?? entry.Item;
            CatalogItem item = FindTakenOverItem(_catalog.Items(entry.Group), id);
            if (item == null) return "未接管";
            if (!_catalog.Supports(item, _features, true)) return _featuresKnown ? "本机不支持" : "特性未知";
            return "";
        }

        private void AppendMessage(StatusLevel level, string text)
        {
            _messages.Add(level, text);
        }

        private void Dump()
        {
            if (_dumpPath == null) return;
            EnsureAllPages();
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
                state["metricsStaleNote"] = _monitorPage.MetricsNote;
                state["monitorCpuUsage"] = _monitorPage.Value("MonCpuUsage");
                state["monitorCpuTemp"] = _monitorPage.Value("MonCpuTemp");
                state["monitorMemUsage"] = _monitorPage.Value("MonMemUsage");
                state["monitorMemTotal"] = _monitorPage.Value("MonMemTotal");
                state["monitorGpuUsage"] = _monitorPage.Value("MonGpuUsage");
                state["monitorGpuTemp"] = _monitorPage.Value("MonGpuTemp");
                state["monitorFanCpu"] = _monitorPage.Value("MonFanCpu");
                state["monitorBatteryPercent"] = _monitorPage.Value("MonBatPercent");
                state["monitorNetDownload"] = _monitorPage.Value("MonNetDown");
                state["monitorStorageUsage"] = _monitorPage.Value("MonStorageUsage");
                state["monitorCells"] = _monitorPage.CellCount;
                state["monitorFilled"] = _monitorPage.FilledCells;
                state["monitorRawExpanded"] = _monitorPage.RawExpanded;
                state["lastRefreshOutcome"] = _lastRefreshOutcome;
                state["lastRefreshUtc"] = _lastRefreshUtc == DateTime.MinValue
                    ? ""
                    : _lastRefreshUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
                state["requestError"] = _requestError;
                state["errorSource"] = UiState.ErrorSource(_requestError, stale, rawLastError);
                state["refreshCount"] = _refreshCount;
                state["errorPrimary"] = _errorPrimary;
                state["errorDetail"] = _errorDetail;
                state["footer"] = _lastFooter;
                state["snapshots"] = _snapshots;
                state["page"] = _page;
                state["group"] = _group;
                state["groupState"] = _groupState;
                state["uiThemeMode"] = ThemePrefs.ModeToString(ThemePrefs.ReadUiThemeMode());
                state["uiDark"] = Theme.IsDark;
                state["uiFollowAccent"] = Theme.FollowAccent;
                state["trayThemeMode"] = ThemePrefs.ModeToString(ThemePrefs.ReadTrayThemeMode());
                state["trayFollowAccent"] = ThemePrefs.ReadTrayFollowAccent();
                state["tiles"] = _controlPage.TileCount;
                state["tilePending"] = _controlPage.PendingTileCount;
                state["tileReady"] = _controlPage.ReadyTileCount;
                state["tileUnsupported"] = _controlPage.UnsupportedTileCount;
                state["tileUnknown"] = _controlPage.UnknownTileCount;
                state["featuresKnown"] = _featuresKnown;
                state["catalogItems"] = _controlPage.CatalogItems;
                state["catalogTakenOver"] = _controlPage.CatalogTakenOver;
                state["profile"] = _snapshot != null ? UiState.GetString(_snapshot, "profile") : "";
                object profilesValue;
                if (_snapshot != null && _snapshot.TryGetValue("profiles", out profilesValue))
                {
                    state["profiles"] = profilesValue;
                    System.Collections.IList profileList = profilesValue as System.Collections.IList;
                    state["profileCount"] = profileList == null ? 0 : profileList.Count;
                }
                else
                {
                    state["profiles"] = new List<object>();
                    state["profileCount"] = 0;
                }
                state["whisperFps"] = _snapshot != null ? UiState.GetInt(_snapshot, "whisperFps") : -1;
                state["batteryCharge"] = _snapshot != null ? UiState.GetInt(_snapshot, "batteryCharge") : -1;
                state["keyWinLock"] = _snapshot != null && UiState.GetBool(_snapshot, "keyWinLock");
                state["keyWinLockKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "keyWinLockKnown");
                state["keyFnLock"] = _snapshot != null && UiState.GetBool(_snapshot, "keyFnLock");
                state["keyFnLockKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "keyFnLockKnown");
                state["keyTouchpadLock"] = _snapshot != null && UiState.GetBool(_snapshot, "keyTouchpadLock");
                state["keyTouchpadLockKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "keyTouchpadLockKnown");
                state["numLock"] = SystemNumLock.IsOn();
                state["keyOsd"] = _snapshot != null && UiState.GetBool(_snapshot, "keyOsd");
                state["keyOsdKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "keyOsdKnown");
                state["osdSeq"] = _snapshot != null ? UiState.GetInt(_snapshot, "osdSeq") : 0;
                state["osdType"] = _snapshot != null ? UiState.GetString(_snapshot, "osdType") : "";
                state["osdStatus"] = _snapshot != null ? UiState.GetInt(_snapshot, "osdStatus") : 0;
                state["osdRunKeyPresent"] = _osdAutostart.RunKeyPresent;
                state["osdProcessRunning"] = _osdAutostart.ProcessRunning;
                state["osdShowInFullscreen"] = SettingsPage.ReadFullscreenFlag();
                state["osdSyncError"] = _osdSyncError;
                state["displayMode"] = _snapshot != null ? UiState.GetString(_snapshot, "displayMode") : "";
                state["displayModeKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "displayModeKnown");
                state["vendorConsoleEnabled"] = _snapshot != null && UiState.GetBool(_snapshot, "vendorConsoleEnabled");
                state["vendorConsoleKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "vendorConsoleKnown");
                state["vendorConsoleRunning"] = _snapshot != null && UiState.GetBool(_snapshot, "vendorConsoleRunning");
                object displayModesValue;
                int displayModeCount = 0;
                if (_snapshot != null && _snapshot.TryGetValue("displayModes", out displayModesValue))
                {
                    System.Collections.IList displayModeList = displayModesValue as System.Collections.IList;
                    if (displayModeList != null) displayModeCount = displayModeList.Count;
                }
                state["displayModeCount"] = displayModeCount;
                state["keyboardLedsEnabled"] = _snapshot != null && UiState.GetBool(_snapshot, "keyboardLedsEnabled");
                state["keyboardLedsEnabledKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "keyboardLedsEnabledKnown");
                state["keyboardColor"] = _snapshot != null ? UiState.GetString(_snapshot, "keyboardColor") : "";
                state["keyboardColorKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "keyboardColorKnown");
                state["keyboardColorRequested"] = UiState.KeyboardColorRequested(_snapshot);
                state["lightingSelectedColor"] = _lightingPage.SelectedColor;
                state["keyboardBrightnessAc"] = _snapshot != null ? UiState.GetInt(_snapshot, "keyboardBrightnessAc") : -1;
                state["keyboardBrightnessDc"] = _snapshot != null ? UiState.GetInt(_snapshot, "keyboardBrightnessDc") : -1;
                state["keyboardBrightnessKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "keyboardBrightnessKnown");
                state["keyboardIdleTimerAc"] = _snapshot != null ? UiState.GetInt(_snapshot, "keyboardIdleTimerAc") : -1;
                state["keyboardIdleTimerDc"] = _snapshot != null ? UiState.GetInt(_snapshot, "keyboardIdleTimerDc") : -1;
                state["keyboardIdleTimerKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "keyboardIdleTimerKnown");
                state["keyboardEffect"] = _snapshot != null ? UiState.GetString(_snapshot, "keyboardEffect") : "";
                state["keyboardEffectKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "keyboardEffectKnown");
                state["lightbarColorAc"] = _snapshot != null ? UiState.GetString(_snapshot, "lightbarColorAc") : "";
                state["lightbarColorDc"] = _snapshot != null ? UiState.GetString(_snapshot, "lightbarColorDc") : "";
                state["lightbarEffectAc"] = _snapshot != null ? UiState.GetString(_snapshot, "lightbarEffectAc") : "";
                state["lightbarEffectDc"] = _snapshot != null ? UiState.GetString(_snapshot, "lightbarEffectDc") : "";
                state["lightbarBreathing"] = _snapshot != null && UiState.GetBool(_snapshot, "lightbarBreathing");
                state["lightbarProfileKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "lightbarProfileKnown");
                state["lightbarIdleTimerAc"] = _snapshot != null ? UiState.GetInt(_snapshot, "lightbarIdleTimerAc") : -1;
                state["lightbarIdleTimerDc"] = _snapshot != null ? UiState.GetInt(_snapshot, "lightbarIdleTimerDc") : -1;
                state["lightbarIdleTimerKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "lightbarIdleTimerKnown");
                state["lightbarLastColorAc"] = _snapshot != null ? UiState.GetString(_snapshot, "lightbarLastColorAc") : "";
                state["lightbarLastColorDc"] = _snapshot != null ? UiState.GetString(_snapshot, "lightbarLastColorDc") : "";
                state["lightbarLastEffectAc"] = _snapshot != null ? UiState.GetString(_snapshot, "lightbarLastEffectAc") : "";
                state["lightbarLastEffectDc"] = _snapshot != null ? UiState.GetString(_snapshot, "lightbarLastEffectDc") : "";
                state["lightbarSwitchEnabled"] = _lightingPage.LightbarSwitchEnabled;
                state["powerPluggedIn"] = _snapshot != null && UiState.GetBool(_snapshot, "powerPluggedIn");
                state["powerKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "powerKnown");
                state["lightingRowCount"] = _lightingPage.RowCount;
                state["shortcutRowCount"] = _settingsPage.CurrentGroup == "shortcuts" ? _settingsPage.RowCount : 0;
                state["displayRowCount"] = _page == "display" ? _displayPage.RowCount : 0;
                state["displayStaged"] = _displayPage.PendingChanges().Count;
                state["displayLocked"] = _displayPage.Locked;
                state["displayEditMode"] = _displayPage.EditMode;
                state["displayEffectState"] = _displayPage.EffectState;
                state["displayEffectText"] = _displayPage.EffectText;
                state["displayManagement"] = _snapshot != null && UiState.GetBool(_snapshot, "displayModeManagement");
                state["displayManagementKnown"] = _snapshot != null && UiState.GetBool(_snapshot, "displayModeManagementKnown");
                state["displayVendorConsole"] = _snapshot != null && UiState.GetBool(_snapshot, "vendorConsoleEnabled");
                state["displayVendorConsoleRunning"] = _snapshot != null && UiState.GetBool(_snapshot, "vendorConsoleRunning");
                List<Dictionary<string, object>> displayFields = new List<Dictionary<string, object>>();
                foreach (KeyValuePair<string, string> change in _displayPage.PendingChanges())
                {
                    Dictionary<string, object> field = new Dictionary<string, object>();
                    field["item"] = change.Key;
                    field["value"] = change.Value;
                    displayFields.Add(field);
                }
                state["displayStagedFields"] = displayFields;
                state["lightingStaged"] = _lightingPage.PendingChanges().Count;
                state["lightingStagedEnabled"] = _lightingPage.StagedEnabled;
                state["lightingStagedColor"] = _lightingPage.StagedColor;
                state["lightingStagedBrightnessAc"] = _lightingPage.StagedBrightnessAc;
                state["lightingStagedBrightnessDc"] = _lightingPage.StagedBrightnessDc;
                state["lightingStagedIdleTimerAc"] = _lightingPage.StagedIdleTimerAc;
                state["lightingStagedIdleTimerDc"] = _lightingPage.StagedIdleTimerDc;
                state["lightbarSwitchAc"] = _lightingPage.LightbarSwitchAc;
                state["lightbarSwitchDc"] = _lightingPage.LightbarSwitchDc;
                state["lightingStagedLightbarColorAc"] = _lightingPage.StagedLightbarColorAc;
                state["lightingStagedLightbarColorDc"] = _lightingPage.StagedLightbarColorDc;
                state["lightingStagedLightbarEffectAc"] = _lightingPage.StagedLightbarEffectAc;
                state["lightingStagedLightbarEffectDc"] = _lightingPage.StagedLightbarEffectDc;
                state["lightingStagedLightbarBreathing"] = _lightingPage.StagedLightbarBreathing;
                state["lightingStagedLightbarIdleTimerAc"] = _lightingPage.StagedLightbarIdleTimerAc;
                state["lightingStagedLightbarIdleTimerDc"] = _lightingPage.StagedLightbarIdleTimerDc;
                state["profileConfigRows"] = _profileConfigPage.RowCount;
                state["profileConfigStaged"] = _profileConfigPage.PendingChanges().Count;
                state["profileConfigLocked"] = _profileConfigPage.IsLocked;
                state["powerWallRows"] = _powerWallPage.RowCount;
                state["powerWallStaged"] = _powerWallPage.PendingChanges().Count;
                state["powerWallLocked"] = _powerWallPage.IsLocked;
                state["powerWallPresetReady"] = _powerWallPage.PresetReady;
                state["powerWallPresetNote"] = _powerWallPage.PresetNote;
                List<object> wallRows = new List<object>();
                for (int i = 0; i < _powerWallPage.RowCount; i++)
                {
                    Dictionary<string, object> wallRow = new Dictionary<string, object>();
                    wallRow["label"] = _powerWallPage.RowLabel(i);
                    wallRow["values"] = _powerWallPage.RowValues(i);
                    wallRow["gpuValues"] = _powerWallPage.RowGpuValues(i);
                    wallRow["changed"] = _powerWallPage.RowChanged(i);
                    wallRow["cpuChanged"] = _powerWallPage.RowCpuChanged(i);
                    wallRow["gpuChanged"] = _powerWallPage.RowGpuChanged(i);
                    wallRow["locked"] = _powerWallPage.RowLocked(i);
                    wallRows.Add(wallRow);
                }
                state["powerWallRowDetail"] = wallRows;
                state["fanStaged"] = _fanPage.StagedCount;
                state["fanLocked"] = _fanPage.IsLocked;
                state["fanRpm"] = _fanPage.RpmText;
                state["fanPower"] = _fanPage.PowerText;
                state["fanProfileSummary"] = _fanPage.ProfileSummaryText;
                state["fanCurveDefaultsKnown"] = _fanPage.CurveKnown;
                state["fanCurveTableCount"] = _fanPage.CurveTableCount;
                state["fanCurveRowCount"] = _fanPage.CurveRowCount;
                state["fanCurveMode"] = _fanPage.CurveMode;
                state["fanCurveType"] = _fanPage.CurveType;
                state["fanCurveKnown"] = _fanPage.FanCurveKnown;
                state["fanCurveCustomized"] = _fanPage.CurveCustom;
                state["fanCurveSelectedRow"] = _fanPage.SelectedCurveRow;
                state["fanCurveRowText"] = _fanPage.CurveRowText(_fanPage.SelectedCurveRow);
                state["fanCurveStaged"] = _fanPage.CurveStagedCount;
                state["fanCurveLocked"] = _fanPage.CurveLocked;
                state["fanCurveNote"] = _fanPage.CurveNote;
                state["fanCurvePresetReady"] = _fanPage.CurvePresetReady;
                state["fanCurvePresetNote"] = _fanPage.CurvePresetNote;

                object desiredValue;
                if (_snapshot != null && _snapshot.TryGetValue("desired", out desiredValue))
                {
                    state["desired"] = desiredValue;
                }
                else
                {
                    state["desired"] = new Dictionary<string, string>();
                }

                Dictionary<string, object> restore = _snapshot != null ? UiState.GetMap(_snapshot, "restore") : null;
                state["restoreState"] = restore != null ? UiState.GetString(restore, "state") : "";
                state["restoreError"] = restore != null ? UiState.GetString(restore, "error") : "";
                state["restoreTotal"] = restore != null ? UiState.GetInt(restore, "total") : 0;
                state["restoreDone"] = restore != null ? UiState.GetInt(restore, "done") : 0;
                state["restoreFailed"] = restore != null ? UiState.GetInt(restore, "failed") : 0;
                state["restorePending"] = restore != null ? UiState.GetInt(restore, "pending") : 0;
                state["restoreAttempts"] = restore != null ? UiState.GetInt(restore, "attempts") : 0;
                state["restoreSavedUtc"] = restore != null ? UiState.GetString(restore, "savedUtc") : "";
                state["restoreStartedUtc"] = restore != null ? UiState.GetString(restore, "startedUtc") : "";
                state["restoreFinishedUtc"] = restore != null ? UiState.GetString(restore, "finishedUtc") : "";
                object restoreItems;
                state["restoreItems"] = restore != null && restore.TryGetValue("items", out restoreItems)
                    ? restoreItems
                    : new List<object>();

                Dictionary<string, object> lastWrite = null;
                if (_snapshot != null)
                {
                    object lastWriteValue;
                    if (_snapshot.TryGetValue("lastWrite", out lastWriteValue))
                    {
                        lastWrite = lastWriteValue as Dictionary<string, object>;
                    }
                }
                state["lastWriteItem"] = lastWrite != null ? UiState.GetString(lastWrite, "item") : "";
                state["lastWriteRequested"] = lastWrite != null ? UiState.GetString(lastWrite, "requested") : "";
                state["lastWriteObserved"] = lastWrite != null ? UiState.GetString(lastWrite, "observed") : "";
                state["lastWriteConfirmed"] = lastWrite != null && UiState.GetBool(lastWrite, "confirmed");
                state["lastWriteError"] = lastWrite != null ? UiState.GetString(lastWrite, "error") : "";
                state["lastWriteAtUtc"] = lastWrite != null ? UiState.GetString(lastWrite, "atUtc") : "";

                state["messageCount"] = _messages.Count;
                UiMessage latest = _messages.Latest;
                state["lastMessage"] = latest == null ? "" : latest.Text;
                state["lastMessageLevel"] = latest == null ? "" : latest.Level.ToString();

                state["defaultsState"] = _defaultsState;
                state["defaultsEntries"] = _defaultsEntries;
                state["defaultsConfirmations"] = _defaultsConfirmations;
                state["defaultsApplied"] = _defaultsApplied;
                state["defaultsFailed"] = _defaultsFailed;
                state["defaultsSkipped"] = _defaultsSkipped;
                state["defaultsLastError"] = _defaultsLastError;
                state["defaultsPath"] = _defaults.Path;
                state["lastDefaultsUtc"] = _lastDefaultsUtc == DateTime.MinValue
                    ? ""
                    : _lastDefaultsUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

                state["writeActive"] = _writeActive;
                state["writeSource"] = _writeSource;
                state["writeState"] = _writeState;
                state["writeTotal"] = _writeTotal;
                state["writeDone"] = _writeConfirmed + _writeFailed;
                state["writeConfirmed"] = _writeConfirmed;
                state["writeFailed"] = _writeFailed;
                state["writeLastError"] = _writeLastError;
                state["writeCurrentItem"] = _writeCurrentItem;

                state["setOnceTotal"] = _setOnce.Count;
                state["setOnceDone"] = _setOnceDone;
                state["setOnceConfirmed"] = _setOnceConfirmed;
                state["setOnceFailed"] = _setOnceFailed;
                state["setOnceLastError"] = _setOnceLastError;
                state["setOnceResults"] = _setOnceResults;

                state["updatedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                File.WriteAllText(_dumpPath, new JavaScriptSerializer().Serialize(state), new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }
}
