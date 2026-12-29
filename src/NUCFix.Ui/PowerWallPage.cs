using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace NUCFix.Ui
{
    internal sealed class PowerWallPage : IWriteProgress
    {
        private sealed class WallRow
        {
            public string Mode;
            public string Title;
            public int LivePl1;
            public int LivePl2;
            public int Pl1;
            public int Pl2;
            public int DefaultPl1;
            public int DefaultPl2;
            public int LiveTgp;
            public int LiveDb;
            public int Tgp;
            public int Db;
            public int DefaultTgp;
            public int DefaultDb;
            public bool ChangedCpu;
            public bool ChangedGpu;
            public TextBlock ActiveBadge;
            public TextBlock StagedBadge;
            public TextBlock Note;
            public Slider Pl1Slider;
            public Slider Pl2Slider;
            public TextBlock Pl1Value;
            public TextBlock Pl2Value;
            public Slider TgpSlider;
            public Slider DbSlider;
            public TextBlock TgpValue;
            public TextBlock DbValue;
        }

        private static readonly string[] Modes = { "Performance", "Balanced", "BatterySaver", "Benchmark" };
        private static readonly string[] Labels = { "性能", "平衡", "省电", "狂暴" };

        // Anchored to the extremes the vendor itself writes: Whisper Quieter's PL1 of 15 and
        // benchmark Mode 4's 100/110. The EC does not clamp, so the console must.
        private const int MinPl1 = 15;
        private const int MaxPl1 = 100;
        private const int MinPl2 = 15;
        private const int MaxPl2 = 110;

        // GPU knobs are watt offsets above the card's 80 W base, so 0 is a real setting meaning
        // "no boost" - the vendor's own table encodes disabled the same way. Bounds are the
        // extremes the vendor writes: cTGP 45 in benchmark, Dynamic Boost 20.
        private const int MinTgp = 0;
        private const int MaxTgp = 45;
        private const int MinDb = 0;
        private const int MaxDb = 20;

        private TextBlock _title;
        private StackPanel _rowsPanel;
        private TextBlock _status;
        private Button _presetButton;
        private Button _resetButton;
        private Button _applyButton;
        private readonly List<WallRow> _rows = new List<WallRow>();
        private Dictionary<string, int[]> _presetCpu = new Dictionary<string, int[]>(StringComparer.Ordinal);
        private Dictionary<string, int[]> _presetGpu = new Dictionary<string, int[]>(StringComparer.Ordinal);
        private string _presetError = "未配置推荐预设";
        private Dictionary<string, object> _snapshot;
        private bool _connected;
        private bool _benchmarkOn;
        private bool _whisperOn;
        private bool _wallsKnown;
        private bool _gpuWallsKnown;
        private bool _applying;
        private bool _syncing;
        private bool _hasApplyResult;
        private string _progressText = "";

        public event Action<List<KeyValuePair<string, string>>> ApplyRequested;
        public event Action BackRequested;

        public FrameworkElement Root { get; private set; }
        public Button ApplyButton { get { return _applyButton; } }
        public Button ResetButton { get { return _resetButton; } }
        public Button PresetButton { get { return _presetButton; } }
        public bool PresetReady { get { return !IsLocked && !_applying && PresetProblem() == null; } }
        public string PresetNote { get { return PresetProblem() ?? ""; } }
        public int RowCount { get { return _rows.Count; } }
        public bool IsLocked { get { return _whisperOn || !_connected || !_wallsKnown || !_gpuWallsKnown; } }
        public string StatusText { get { return _status.Text; } }

        public PowerWallPage()
        {
            BuildLayout();
        }

        public void Show(Dictionary<string, object> snapshot, bool connected, bool benchmarkOn, bool whisperOn)
        {
            _snapshot = snapshot;
            _connected = connected;
            _benchmarkOn = benchmarkOn;
            _whisperOn = whisperOn;
            _applying = false;
            _hasApplyResult = false;
            _progressText = "";
            BuildRows();
            UpdateStatus();
        }

        public void Update(Dictionary<string, object> snapshot, bool connected, bool benchmarkOn, bool whisperOn)
        {
            _snapshot = snapshot;
            _connected = connected;
            if ((benchmarkOn && !_benchmarkOn) || (whisperOn && !_whisperOn)) ClearStaged();
            _benchmarkOn = benchmarkOn;
            _whisperOn = whisperOn;

            Dictionary<string, int[]> live = ParseWalls(snapshot, "cpuPower", "pl1", "pl2");
            _wallsKnown = UiState.GetBool(snapshot, "cpuPowerKnown") && live.Count > 0;
            Dictionary<string, int[]> defaults = ParseWalls(snapshot, "cpuPowerDefaults", "pl1", "pl2");
            Dictionary<string, int[]> gpuLive = ParseWalls(snapshot, "gpuPower", "tgp", "db");
            _gpuWallsKnown = UiState.GetBool(snapshot, "gpuPowerKnown") && gpuLive.Count > 0;
            Dictionary<string, int[]> gpuDefaults = ParseWalls(snapshot, "gpuPowerDefaults", "tgp", "db");

            if (_rows.Count == 0)
            {
                BuildRows();
            }
            else
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    WallRow row = _rows[i];
                    int[] pair;
                    if (live.TryGetValue(row.Mode, out pair))
                    {
                        row.LivePl1 = pair[0];
                        row.LivePl2 = pair[1];
                    }
                    if (defaults.TryGetValue(row.Mode, out pair))
                    {
                        row.DefaultPl1 = pair[0];
                        row.DefaultPl2 = pair[1];
                    }
                    if (gpuLive.TryGetValue(row.Mode, out pair))
                    {
                        row.LiveTgp = pair[0];
                        row.LiveDb = pair[1];
                    }
                    if (gpuDefaults.TryGetValue(row.Mode, out pair))
                    {
                        row.DefaultTgp = pair[0];
                        row.DefaultDb = pair[1];
                    }
                    if (!row.ChangedCpu)
                    {
                        row.Pl1 = row.LivePl1;
                        row.Pl2 = row.LivePl2;
                    }
                    else
                    {
                        NormalizeRow(row);
                    }
                    if (!row.ChangedGpu)
                    {
                        row.Tgp = row.LiveTgp;
                        row.Db = row.LiveDb;
                    }
                }
                RenderRows();
            }
            UpdateStatus();
        }

        public string RowLabel(int index)
        {
            return _rows[index].Title;
        }

        public string RowValues(int index)
        {
            WallRow row = _rows[index];
            return row.Pl1.ToString(CultureInfo.InvariantCulture) + "/" + row.Pl2.ToString(CultureInfo.InvariantCulture);
        }

        public string RowGpuValues(int index)
        {
            WallRow row = _rows[index];
            return row.Tgp.ToString(CultureInfo.InvariantCulture) + "/" + row.Db.ToString(CultureInfo.InvariantCulture);
        }

        public bool RowChanged(int index)
        {
            return _rows[index].ChangedCpu || _rows[index].ChangedGpu;
        }

        public bool RowCpuChanged(int index)
        {
            return _rows[index].ChangedCpu;
        }

        public bool RowGpuChanged(int index)
        {
            return _rows[index].ChangedGpu;
        }

        public bool RowLocked(int index)
        {
            return IsLocked || (_benchmarkOn && _rows[index].Mode != "Benchmark");
        }

        public bool SetWall(string mode, bool pl2, int value)
        {
            if (_applying) return false;
            WallRow row = FindRow(mode);
            if (row == null || RowLocked(Index(mode))) return false;

            if (pl2) row.Pl2 = Clamp(value, MinPl2, MaxPl2);
            else row.Pl1 = Clamp(value, MinPl1, MaxPl1);

            NormalizeRow(row);
            UpdateChanged(row);
            _hasApplyResult = false;
            RenderRows();
            UpdateStatus();
            return true;
        }

        public bool SetGpuWall(string mode, bool db, int value)
        {
            if (_applying) return false;
            WallRow row = FindRow(mode);
            if (row == null || RowLocked(Index(mode))) return false;
            if (KnobLocked(mode, db)) return false;

            if (db) row.Db = Clamp(value, MinDb, MaxDb);
            else row.Tgp = Clamp(value, MinTgp, MaxTgp);

            UpdateChanged(row);
            _hasApplyResult = false;
            RenderRows();
            UpdateStatus();
            return true;
        }

        public void SetRecommendedPreset(List<string> cpu, List<string> gpu, string error)
        {
            Dictionary<string, int[]> parsedCpu = new Dictionary<string, int[]>(StringComparer.Ordinal);
            Dictionary<string, int[]> parsedGpu = new Dictionary<string, int[]>(StringComparer.Ordinal);
            string nextError = error ?? "";

            if (nextError.Length == 0)
            {
                if (!ParsePresetPairs(cpu, true, parsedCpu) || !ParsePresetPairs(gpu, false, parsedGpu))
                {
                    parsedCpu.Clear();
                    parsedGpu.Clear();
                    nextError = "推荐预设功耗墙格式无效";
                }
                else
                {
                    for (int i = 0; i < Modes.Length; i++)
                    {
                        string mode = Modes[i];
                        if (!parsedCpu.ContainsKey(mode) || !parsedGpu.ContainsKey(mode))
                        {
                            parsedCpu.Clear();
                            parsedGpu.Clear();
                            nextError = "未配置推荐预设";
                            break;
                        }
                        int[] gpuPair = parsedGpu[mode];
                        if ((KnobLocked(mode, false) && gpuPair[0] != 0)
                            || (KnobLocked(mode, true) && gpuPair[1] != 0))
                        {
                            parsedCpu.Clear();
                            parsedGpu.Clear();
                            nextError = "推荐预设包含厂商固定旋钮的非零值";
                            break;
                        }
                    }
                }
            }

            _presetCpu = parsedCpu;
            _presetGpu = parsedGpu;
            _presetError = nextError;
            _hasApplyResult = false;
            if (_status != null) UpdateStatus();
        }

        public bool ApplyRecommendedPreset()
        {
            if (_applying || IsLocked || PresetProblem() != null) return false;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (RowLocked(i)) continue;
                WallRow row = _rows[i];
                int[] cpuPair;
                int[] gpuPair;
                if (_presetCpu.TryGetValue(row.Mode, out cpuPair))
                {
                    row.Pl1 = cpuPair[0];
                    row.Pl2 = cpuPair[1];
                }
                if (_presetGpu.TryGetValue(row.Mode, out gpuPair))
                {
                    if (!KnobLocked(row.Mode, false)) row.Tgp = gpuPair[0];
                    if (!KnobLocked(row.Mode, true)) row.Db = gpuPair[1];
                }
                NormalizeRow(row);
                UpdateChanged(row);
            }
            _hasApplyResult = false;
            RenderRows();
            UpdateStatus();
            if (PendingChanges().Count == 0)
            {
                _status.Text = "已是推荐预设";
                _hasApplyResult = true;
            }
            return true;
        }

        // Two GPU knobs are fixed by the vendor's own per-mode table, so the page shows them
        // read-only: Balanced ships cTGP off, BatterySaver ships both off. UI only.
        private static bool KnobLocked(string mode, bool db)
        {
            if (mode == "BatterySaver") return true;
            return mode == "Balanced" && !db;
        }

        public List<KeyValuePair<string, string>> PendingChanges()
        {
            List<KeyValuePair<string, string>> changes = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < _rows.Count; i++)
            {
                WallRow row = _rows[i];
                if (RowLocked(i)) continue;
                if (row.ChangedCpu)
                {
                    changes.Add(new KeyValuePair<string, string>("cpuPower", row.Mode + "|"
                        + row.Pl1.ToString(CultureInfo.InvariantCulture)
                        + "|" + row.Pl2.ToString(CultureInfo.InvariantCulture)));
                }
                if (row.ChangedGpu)
                {
                    changes.Add(new KeyValuePair<string, string>("gpuPower", row.Mode + "|"
                        + row.Tgp.ToString(CultureInfo.InvariantCulture)
                        + "|" + row.Db.ToString(CultureInfo.InvariantCulture)));
                }
            }
            return changes;
        }

        public void SetApplyingProgress(int index, int total, string itemLabel)
        {
            if (!_applying) return;
            _progressText = "正在应用 " + (index + 1).ToString() + "/" + total.ToString() + "：" + itemLabel + "…";
            _status.Text = _progressText;
        }

        public void ApplyCompleted(int confirmed, int failed, bool stopped, string reason)
        {
            _applying = false;
            _progressText = "";
            ClearStaged();
            RenderRows();
            string text = "已应用 " + confirmed.ToString() + " 项";
            if (failed > 0) text += "，失败 " + failed.ToString() + " 项";
            if (stopped && !string.IsNullOrEmpty(reason)) text += "；" + reason;
            _status.Text = text;
            _hasApplyResult = true;
            UpdateStatus();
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

            DockPanel header = new DockPanel();
            header.LastChildFill = false;
            _title = new TextBlock();
            _title.Text = "功耗墙";
            _title.FontSize = 18;
            _title.FontWeight = FontWeights.Bold;
            _title.Foreground = Theme.Ink;
            _title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_title, Dock.Left);
            header.Children.Add(_title);

            Grid.SetRow(header, 0);
            cardGrid.Children.Add(header);

            _rowsPanel = new StackPanel();
            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            Theme.Chrome(scroll);
            scroll.Content = _rowsPanel;
            scroll.Margin = new Thickness(0, 12, 0, 0);
            Grid.SetRow(scroll, 1);
            cardGrid.Children.Add(scroll);

            card.Child = cardGrid;
            Grid.SetRow(card, 0);
            root.Children.Add(card);

            Grid footer = new Grid();
            footer.Margin = new Thickness(18, 10, 18, 14);
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Button back = Theme.OutlinedButton("返回性能", delegate { RequestBack(); });
            AutomationProperties.SetAutomationId(back, "PowerWallBack");
            Grid.SetColumn(back, 0);
            footer.Children.Add(back);

            _status = new TextBlock();
            _status.FontSize = 11;
            _status.Foreground = Theme.Muted;
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.Margin = new Thickness(12, 0, 12, 0);
            AutomationProperties.SetAutomationId(_status, "PowerWallStatus");
            Grid.SetColumn(_status, 1);
            footer.Children.Add(_status);

            _presetButton = Theme.OutlinedButton("应用推荐预设", delegate { ApplyRecommendedPreset(); });
            _presetButton.MinWidth = 100;
            _presetButton.Margin = new Thickness(0, 0, 8, 0);
            _presetButton.IsEnabled = false;
            AutomationProperties.SetAutomationId(_presetButton, "PowerWallPreset");
            Grid.SetColumn(_presetButton, 2);
            footer.Children.Add(_presetButton);

            _resetButton = Theme.OutlinedButton("恢复原厂默认", delegate { ResetToDefaults(); });
            _resetButton.MinWidth = 100;
            _resetButton.Margin = new Thickness(0, 0, 8, 0);
            _resetButton.IsEnabled = false;
            AutomationProperties.SetAutomationId(_resetButton, "PowerWallReset");
            Grid.SetColumn(_resetButton, 3);
            footer.Children.Add(_resetButton);

            _applyButton = Theme.PrimaryButton("应用更改", delegate { Apply(); });
            _applyButton.MinWidth = 100;
            _applyButton.IsEnabled = false;
            AutomationProperties.SetAutomationId(_applyButton, "PowerWallApply");
            Grid.SetColumn(_applyButton, 4);
            footer.Children.Add(_applyButton);

            Grid.SetRow(footer, 1);
            root.Children.Add(footer);

            Root = root;
        }

        private void BuildRows()
        {
            _rowsPanel.Children.Clear();
            _rows.Clear();

            Dictionary<string, int[]> live = ParseWalls(_snapshot, "cpuPower", "pl1", "pl2");
            _wallsKnown = UiState.GetBool(_snapshot, "cpuPowerKnown") && live.Count > 0;
            Dictionary<string, int[]> defaults = ParseWalls(_snapshot, "cpuPowerDefaults", "pl1", "pl2");
            Dictionary<string, int[]> gpuLive = ParseWalls(_snapshot, "gpuPower", "tgp", "db");
            _gpuWallsKnown = UiState.GetBool(_snapshot, "gpuPowerKnown") && gpuLive.Count > 0;
            Dictionary<string, int[]> gpuDefaults = ParseWalls(_snapshot, "gpuPowerDefaults", "tgp", "db");

            Grid cardsGrid = new Grid();
            cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            cardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int i = 0; i < Modes.Length; i++)
            {
                WallRow row = new WallRow();
                row.Mode = Modes[i];
                row.Title = Labels[i];
                int[] pair;
                if (defaults.TryGetValue(row.Mode, out pair))
                {
                    row.DefaultPl1 = pair[0];
                    row.DefaultPl2 = pair[1];
                }
                if (live.TryGetValue(row.Mode, out pair))
                {
                    row.LivePl1 = pair[0];
                    row.LivePl2 = pair[1];
                }
                else
                {
                    row.LivePl1 = row.DefaultPl1;
                    row.LivePl2 = row.DefaultPl2;
                }
                row.Pl1 = row.LivePl1;
                row.Pl2 = row.LivePl2;

                if (gpuDefaults.TryGetValue(row.Mode, out pair))
                {
                    row.DefaultTgp = pair[0];
                    row.DefaultDb = pair[1];
                }
                if (gpuLive.TryGetValue(row.Mode, out pair))
                {
                    row.LiveTgp = pair[0];
                    row.LiveDb = pair[1];
                }
                else
                {
                    row.LiveTgp = row.DefaultTgp;
                    row.LiveDb = row.DefaultDb;
                }
                row.Tgp = row.LiveTgp;
                row.Db = row.LiveDb;

                StackPanel block = new StackPanel();

                DockPanel cardHeader = new DockPanel();
                cardHeader.LastChildFill = true;
                cardHeader.Margin = new Thickness(0, 0, 0, 10);

                StackPanel titleGroup = new StackPanel();
                titleGroup.Orientation = Orientation.Horizontal;
                titleGroup.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(titleGroup, Dock.Left);

                TextBlock heading = new TextBlock();
                heading.Text = row.Title;
                heading.FontSize = 13;
                heading.FontWeight = FontWeights.Bold;
                heading.Foreground = Theme.Ink;
                heading.VerticalAlignment = VerticalAlignment.Center;
                AutomationProperties.SetAutomationId(heading, "PowerWall." + row.Mode + ".Title");
                titleGroup.Children.Add(heading);

                row.ActiveBadge = new TextBlock();
                row.ActiveBadge.Text = " · 当前";
                row.ActiveBadge.FontSize = 11;
                row.ActiveBadge.Foreground = Theme.Green;
                row.ActiveBadge.VerticalAlignment = VerticalAlignment.Center;
                row.ActiveBadge.Visibility = Visibility.Collapsed;
                titleGroup.Children.Add(row.ActiveBadge);

                row.StagedBadge = new TextBlock();
                row.StagedBadge.Text = " · 未应用";
                row.StagedBadge.FontSize = 11;
                row.StagedBadge.Foreground = Theme.Amber;
                row.StagedBadge.VerticalAlignment = VerticalAlignment.Center;
                row.StagedBadge.Visibility = Visibility.Collapsed;
                titleGroup.Children.Add(row.StagedBadge);

                cardHeader.Children.Add(titleGroup);

                row.Note = new TextBlock();
                row.Note.FontSize = 11;
                row.Note.Foreground = Theme.Muted;
                row.Note.TextAlignment = TextAlignment.Right;
                row.Note.TextTrimming = TextTrimming.CharacterEllipsis;
                row.Note.VerticalAlignment = VerticalAlignment.Center;
                row.Note.Margin = new Thickness(8, 0, 0, 0);
                AutomationProperties.SetAutomationId(row.Note, "PowerWall." + row.Mode + ".Note");
                cardHeader.Children.Add(row.Note);

                block.Children.Add(cardHeader);

                row.Pl1Slider = AddKnob(block, row.Mode, "Pl1", "长时 PL1", MinPl1, MaxPl1, false, 0, out row.Pl1Value);
                row.Pl2Slider = AddKnob(block, row.Mode, "Pl2", "短时 PL2", MinPl2, MaxPl2, false, 6, out row.Pl2Value);

                Border divider = new Border();
                divider.Height = 1;
                divider.Background = Theme.LineSubtle;
                divider.Margin = new Thickness(0, 8, 0, 8);
                block.Children.Add(divider);

                row.TgpSlider = AddKnob(block, row.Mode, "Tgp", "显卡 TGP", MinTgp, MaxTgp, true, 0, out row.TgpValue);
                row.DbSlider = AddKnob(block, row.Mode, "Db", "动态加速", MinDb, MaxDb, true, 6, out row.DbValue);

                Border modeCard = Theme.SubtleCard(block);
                modeCard.Padding = new Thickness(14, 12, 14, 12);
                Grid.SetRow(modeCard, (i / 2) * 2);
                Grid.SetColumn(modeCard, (i % 2) * 2);
                cardsGrid.Children.Add(modeCard);

                _rows.Add(row);
            }
            _rowsPanel.Children.Add(cardsGrid);
            RenderRows();
        }

        private Slider AddKnob(Panel target, string mode, string field, string label,
            int min, int max, bool gpu, double topMargin, out TextBlock value)
        {
            Grid line = new Grid();
            line.Margin = new Thickness(0, topMargin, 0, 0);
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });

            TextBlock name = new TextBlock();
            name.Text = label;
            name.FontSize = 12;
            name.Foreground = Theme.Muted;
            name.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(name, 0);
            line.Children.Add(name);

            Slider slider = new Slider();
            slider.Minimum = min;
            slider.Maximum = max;
            slider.SmallChange = 1;
            slider.LargeChange = 10;
            slider.TickFrequency = 5;
            slider.IsSnapToTickEnabled = false;
            slider.HorizontalAlignment = HorizontalAlignment.Stretch;
            slider.VerticalAlignment = VerticalAlignment.Center;
            slider.Margin = new Thickness(4, 0, 0, 0);
            Theme.Chrome(slider);
            string capturedMode = mode;
            bool capturedSecond = field == "Pl2" || field == "Db";
            bool capturedGpu = gpu;
            slider.ValueChanged += delegate(object sender, RoutedPropertyChangedEventArgs<double> e)
            {
                if (_syncing) return;
                int next = (int)Math.Round(e.NewValue);
                if (capturedGpu) SetGpuWall(capturedMode, capturedSecond, next);
                else SetWall(capturedMode, capturedSecond, next);
            };
            AutomationProperties.SetAutomationId(slider, "PowerWall." + mode + "." + field);
            Grid.SetColumn(slider, 1);
            line.Children.Add(slider);

            value = new TextBlock();
            value.FontFamily = Theme.MonoFont;
            value.FontSize = 12;
            value.Foreground = Theme.Ink;
            value.TextAlignment = TextAlignment.Right;
            value.VerticalAlignment = VerticalAlignment.Center;
            value.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(value, 2);
            line.Children.Add(value);

            target.Children.Add(line);
            return slider;
        }

        private void RenderRows()
        {
            _syncing = true;
            try
            {
                string activeProfile = _snapshot != null ? UiState.GetString(_snapshot, "profile") : "";
                for (int i = 0; i < _rows.Count; i++)
                {
                    WallRow row = _rows[i];
                    bool locked = RowLocked(i);
                    bool interactive = !locked && !_applying;
                    SetKnobEnabled(row.Pl1Slider, interactive);
                    SetKnobEnabled(row.Pl2Slider, interactive);
                    SetKnobEnabled(row.TgpSlider, interactive && !KnobLocked(row.Mode, false));
                    SetKnobEnabled(row.DbSlider, interactive && !KnobLocked(row.Mode, true));
                    row.Pl1Slider.Value = row.Pl1;
                    row.Pl2Slider.Value = row.Pl2;
                    row.TgpSlider.Value = row.Tgp;
                    row.DbSlider.Value = row.Db;
                    row.Pl1Value.Text = row.Pl1.ToString(CultureInfo.InvariantCulture) + " W";
                    row.Pl2Value.Text = row.Pl2.ToString(CultureInfo.InvariantCulture) + " W";
                    row.TgpValue.Text = UiState.TgpDisplay(row.Tgp);
                    row.DbValue.Text = UiState.DbDisplay(row.Db);

                    if (row.ActiveBadge != null)
                    {
                        bool isActive = (_benchmarkOn && row.Mode == "Benchmark")
                            || (!_benchmarkOn && activeProfile == row.Mode);
                        row.ActiveBadge.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
                    }
                    if (row.StagedBadge != null)
                    {
                        bool staged = row.ChangedCpu || row.ChangedGpu;
                        row.StagedBadge.Visibility = staged ? Visibility.Visible : Visibility.Collapsed;
                    }

                    string note;
                    if (!_wallsKnown || !_gpuWallsKnown)
                    {
                        note = "状态未知，暂不可改";
                    }
                    else if (_benchmarkOn && row.Mode != "Benchmark")
                    {
                        note = "狂暴开启时不可改";
                    }
                    else
                    {
                        note = "原厂 " + row.DefaultPl1.ToString(CultureInfo.InvariantCulture)
                            + "/" + row.DefaultPl2.ToString(CultureInfo.InvariantCulture) + "W · GPU "
                            + GpuPair(row.DefaultTgp, row.DefaultDb);
                        if (KnobLocked(row.Mode, true)) note += " · 显卡固定";
                        else if (KnobLocked(row.Mode, false)) note += " · TGP 固定";
                    }
                    row.Note.Text = note;
                }
            }
            finally
            {
                _syncing = false;
            }
        }

        // SliderMarkup fades the disabled slider itself, so only sibling label/value controls
        // fade here to avoid compounding the row opacity down to ~0.20.
        private static void SetKnobEnabled(Slider slider, bool enabled)
        {
            slider.IsEnabled = enabled;
            Panel line = VisualTreeHelper.GetParent(slider) as Panel;
            if (line == null) return;
            line.Opacity = 1.0;
            double opacity = enabled ? 1.0 : 0.45;
            foreach (UIElement child in line.Children)
            {
                if (child != slider) child.Opacity = opacity;
            }
        }

        private void UpdateStatus()
        {
            if (_applying)
            {
                _applyButton.IsEnabled = false;
                _resetButton.IsEnabled = false;
                _presetButton.IsEnabled = false;
                if (!string.IsNullOrEmpty(_progressText)) _status.Text = _progressText;
                return;
            }

            int pending = PendingChanges().Count;
            _applyButton.IsEnabled = !IsLocked && pending > 0;
            _resetButton.IsEnabled = !IsLocked;
            _presetButton.IsEnabled = PresetReady;
            if (!_connected)
            {
                _hasApplyResult = false;
                _status.Text = "控制服务未连接";
            }
            else if (!_wallsKnown || !_gpuWallsKnown)
            {
                _hasApplyResult = false;
                _status.Text = "功耗墙状态未知";
            }
            else if (_whisperOn)
            {
                _hasApplyResult = false;
                _status.Text = "Whisper 已开启，功耗墙由厂商接管";
            }
            else if (_benchmarkOn)
            {
                _hasApplyResult = false;
                _status.Text = pending > 0
                    ? "有 " + pending.ToString() + " 项未应用（狂暴开启，仅狂暴档可改）"
                    : "狂暴开启，仅狂暴档可改";
            }
            else if (pending > 0)
            {
                _hasApplyResult = false;
                _status.Text = "有 " + pending.ToString() + " 项未应用";
            }
            else if (!_hasApplyResult)
            {
                string problem = PresetProblem();
                _status.Text = problem != null && _presetError != "未配置推荐预设"
                    ? "推荐预设不可用：" + problem
                    : "调整后点击应用更改";
            }
        }

        private void Apply()
        {
            if (_applying || IsLocked) return;
            List<KeyValuePair<string, string>> changes = PendingChanges();
            if (changes.Count == 0) return;

            _applying = true;
            _hasApplyResult = false;
            _progressText = "正在应用…";
            _status.Text = _progressText;
            RenderRows();
            UpdateStatus();
            Action<List<KeyValuePair<string, string>>> handler = ApplyRequested;
            if (handler != null) handler(changes);
        }

        // Stages the factory pairs the same way a slider drag does; nothing reaches the hardware
        // until 应用更改, matching the display page's recover action.
        private void ResetToDefaults()
        {
            if (_applying || IsLocked) return;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (RowLocked(i)) continue;
                WallRow row = _rows[i];
                row.Pl1 = row.DefaultPl1;
                row.Pl2 = row.DefaultPl2;
                if (!KnobLocked(row.Mode, false)) row.Tgp = row.DefaultTgp;
                if (!KnobLocked(row.Mode, true)) row.Db = row.DefaultDb;
                NormalizeRow(row);
                UpdateChanged(row);
            }
            _hasApplyResult = false;
            RenderRows();
            UpdateStatus();
        }

        private void ClearStaged()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                WallRow row = _rows[i];
                row.Pl1 = row.LivePl1;
                row.Pl2 = row.LivePl2;
                row.Tgp = row.LiveTgp;
                row.Db = row.LiveDb;
                row.ChangedCpu = false;
                row.ChangedGpu = false;
            }
        }

        private static void UpdateChanged(WallRow row)
        {
            row.ChangedCpu = row.Pl1 != row.LivePl1 || row.Pl2 != row.LivePl2;
            row.ChangedGpu = row.Tgp != row.LiveTgp || row.Db != row.LiveDb;
        }

        // A GPU knob of 0 is the vendor's "disabled" encoding. The slider readout says 关闭 there,
        // but the factory line reports the plain wattage (base+offset) so it matches the summary.
        private static string GpuPair(int tgp, int db)
        {
            return UiState.TgpNumber(tgp) + "/" + db.ToString(CultureInfo.InvariantCulture) + " W";
        }

        private string PresetProblem()
        {
            if (!string.IsNullOrEmpty(_presetError)) return _presetError;
            if (_presetCpu.Count != Modes.Length || _presetGpu.Count != Modes.Length) return "未配置推荐预设";
            return null;
        }

        private static bool ParsePresetPairs(List<string> items, bool isCpu, Dictionary<string, int[]> target)
        {
            if (items == null) return false;
            for (int i = 0; i < items.Count; i++)
            {
                string value = items[i];
                if (string.IsNullOrEmpty(value)) return false;
                string canonical = isCpu
                    ? ControlSpec.CanonicalCpuPower(value)
                    : ControlSpec.CanonicalGpuPower(value);
                if (canonical == null) return false;
                string[] parts = canonical.Split('|');
                if (target.ContainsKey(parts[0])) return false;
                int a = int.Parse(parts[1], CultureInfo.InvariantCulture);
                int b = int.Parse(parts[2], CultureInfo.InvariantCulture);
                target[parts[0]] = new int[] { a, b };
            }
            return target.Count == Modes.Length;
        }

        private static void NormalizeRow(WallRow row)
        {
            if (row.Pl2 < row.Pl1) row.Pl2 = row.Pl1;
        }

        private static int Clamp(int value, int min, int max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        private static int Index(string mode)
        {
            for (int i = 0; i < Modes.Length; i++) if (Modes[i] == mode) return i;
            return -1;
        }

        private WallRow FindRow(string mode)
        {
            for (int i = 0; i < _rows.Count; i++) if (_rows[i].Mode == mode) return _rows[i];
            return null;
        }

        private static Dictionary<string, int[]> ParseWalls(Dictionary<string, object> snapshot, string field,
            string keyA, string keyB)
        {
            Dictionary<string, int[]> map = new Dictionary<string, int[]>();
            if (snapshot == null) return map;
            object value;
            if (!snapshot.TryGetValue(field, out value)) return map;
            IList list = value as IList;
            if (list == null) return map;
            for (int i = 0; i < list.Count; i++)
            {
                Dictionary<string, object> entry = list[i] as Dictionary<string, object>;
                if (entry == null) continue;
                string mode = Convert.ToString(entry.ContainsKey("mode") ? entry["mode"] : "", CultureInfo.InvariantCulture);
                if (mode.Length == 0) continue;
                map[mode] = new int[] { ReadInt(entry, keyA), ReadInt(entry, keyB) };
            }
            return map;
        }

        private static int ReadInt(Dictionary<string, object> map, string key)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return 0;
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        // Factory wall pairs for the home restore, read from the same snapshot defaults the page
        // stages. CPU walls first then GPU, matching the replay order; a mode absent from the
        // snapshot is skipped so an unknown blob never produces a write.
        internal static List<KeyValuePair<string, string>> DefaultWrites(Dictionary<string, object> snapshot)
        {
            List<KeyValuePair<string, string>> writes = new List<KeyValuePair<string, string>>();
            Dictionary<string, int[]> cpu = ParseWalls(snapshot, "cpuPowerDefaults", "pl1", "pl2");
            Dictionary<string, int[]> gpu = ParseWalls(snapshot, "gpuPowerDefaults", "tgp", "db");
            for (int i = 0; i < ControlSpec.PowerWallModes.Length; i++)
            {
                string mode = ControlSpec.PowerWallModes[i];
                int[] pair;
                if (cpu.TryGetValue(mode, out pair))
                    writes.Add(new KeyValuePair<string, string>("cpuPower",
                        mode + "|" + pair[0].ToString(CultureInfo.InvariantCulture)
                        + "|" + pair[1].ToString(CultureInfo.InvariantCulture)));
            }
            for (int i = 0; i < ControlSpec.PowerWallModes.Length; i++)
            {
                string mode = ControlSpec.PowerWallModes[i];
                int[] pair;
                if (gpu.TryGetValue(mode, out pair))
                    writes.Add(new KeyValuePair<string, string>("gpuPower",
                        mode + "|" + pair[0].ToString(CultureInfo.InvariantCulture)
                        + "|" + pair[1].ToString(CultureInfo.InvariantCulture)));
            }
            return writes;
        }

        private void RequestBack()
        {
            Action handler = BackRequested;
            if (handler != null) handler();
        }
    }
}