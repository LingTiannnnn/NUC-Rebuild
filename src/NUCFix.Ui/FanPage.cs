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
    internal sealed class FanPage : IWriteProgress
    {
        private sealed class FanRow
        {
            public string Index;
            public string Title;
            public int LiveAcCpu;
            public int LiveDcCpu;
            public int LiveAcFan;
            public int LiveDcFan;
            public int AcFan;
            public int DcFan;
            public bool Changed;
            public string RenderKey = "";
            public TextBlock Note;
            public WrapPanel AcFanOptions;
            public WrapPanel DcFanOptions;
        }

        private sealed class CurveTable
        {
            public int Mode;
            public string Type = "";
            public bool Ac;
            public int[] Up = new int[0];
            public int[] Down = new int[0];
            public int[] Duty = new int[0];
        }

        private TextBlock _title;
        private TextBlock _summary;
        private TextBlock _powerText;
        private TextBlock _rpmText;
        private StackPanel _body;
        private StackPanel _rowsPanel;
        private TextBlock _status;
        private Button _applyButton;
        private ScrollViewer _scroll;

        private readonly List<FanRow> _rows = new List<FanRow>();
        private List<CurveTable> _curves = new List<CurveTable>();
        private bool _curveKnown;
        private int _curveMode = 1;
        private string _curveType = "Cpu";
        private bool _curveAc = true;
        private WrapPanel _curveModeOptions;
        private WrapPanel _curveTypeOptions;
        private WrapPanel _curveSideOptions;
        private TextBlock _curveNote;
        private Grid _curveGrid;
        private string _curveRenderKey = "";

        private Dictionary<string, object> _snapshot;
        private bool _connected;
        private bool _benchmarkOn;
        private bool _profilesAvailable;
        private bool _applying;
        private string _progressText = "";

        public event Action<List<KeyValuePair<string, string>>> ApplyRequested;
        public event Action BackRequested;

        public FanPage()
        {
            BuildLayout();
        }

        public FrameworkElement Root { get; private set; }
        public Button ApplyButton { get { return _applyButton; } }
        public int RowCount { get { return _rows.Count; } }
        public bool IsLocked { get { return _benchmarkOn || !_connected || !_profilesAvailable; } }
        public string StatusText { get { return _status.Text; } }
        public string PowerText { get { return _powerText.Text; } }
        public string RpmText { get { return _rpmText.Text; } }
        public bool CurveKnown { get { return _curveKnown; } }
        public int CurveTableCount { get { return _curves.Count; } }
        public int CurveMode { get { return _curveMode; } }
        public string CurveType { get { return _curveType; } }
        public string CurveSide { get { return _curveAc ? "AC" : "DC"; } }
        public string CurveNote { get { return _curveNote.Text; } }
        public int StagedCount { get { return PendingChanges().Count; } }

        public string RowLabel(int index)
        {
            return _rows[index].Title;
        }

        public string RowIndex(int index)
        {
            return _rows[index].Index;
        }

        public string RowValues(int index)
        {
            FanRow row = _rows[index];
            return row.AcFan.ToString(CultureInfo.InvariantCulture) + "/" + row.DcFan.ToString(CultureInfo.InvariantCulture);
        }

        public bool RowChanged(int index)
        {
            return _rows[index].Changed;
        }

        public int CurveRowCount
        {
            get
            {
                CurveTable table = FindCurve(_curveMode, _curveType, _curveAc);
                return table == null ? 0 : table.Up.Length;
            }
        }

        public string CurveRowText(int index)
        {
            CurveTable table = FindCurve(_curveMode, _curveType, _curveAc);
            if (table == null || index < 0 || index >= table.Up.Length) return "";
            return Threshold(table.Up[index]) + " / " + Threshold(table.Down[index]) + " / "
                + table.Duty[index].ToString(CultureInfo.InvariantCulture);
        }

        public void Show(Dictionary<string, object> snapshot, bool connected, bool benchmarkOn)
        {
            _snapshot = snapshot;
            _connected = connected;
            _benchmarkOn = benchmarkOn;
            _applying = false;
            _progressText = "";
            _title.Text = "风扇";
            _summary.Text = "各档位在外接电源与电池下的风扇模式，以及厂商默认曲线（只读）。";
            BuildRows();
            RefreshCurves();
            UpdateStatus();
            _status.Text = "调整后点击应用更改";
            if (_scroll != null)
            {
                _scroll.Dispatcher.BeginInvoke(new Action(delegate { _scroll.ScrollToTop(); }),
                    System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        public void Update(Dictionary<string, object> snapshot, bool connected, bool benchmarkOn)
        {
            _snapshot = snapshot;
            _connected = connected;
            if (benchmarkOn && !_benchmarkOn) ClearStaged();
            _benchmarkOn = benchmarkOn;

            List<FanRow> parsed = ParseProfiles(snapshot);
            _profilesAvailable = parsed.Count > 0;
            if (parsed.Count != _rows.Count)
            {
                BuildRows();
            }
            else
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    FanRow row = _rows[i];
                    FanRow live = FindParsed(parsed, row.Index);
                    if (live == null) continue;
                    row.LiveAcCpu = live.LiveAcCpu;
                    row.LiveDcCpu = live.LiveDcCpu;
                    row.LiveAcFan = live.LiveAcFan;
                    row.LiveDcFan = live.LiveDcFan;
                    if (!row.Changed)
                    {
                        row.AcFan = row.LiveAcFan;
                        row.DcFan = row.LiveDcFan;
                    }
                    else
                    {
                        NormalizeRow(row);
                        UpdateChanged(row);
                    }
                }
                RenderRows();
            }
            RefreshCurves();
            UpdateStatus();
        }

        public bool SelectMode(string index, bool ac, int value)
        {
            if (IsLocked || _applying) return false;
            if (value < 1 || value > 3) return false;
            FanRow row = FindRow(index);
            if (row == null) return false;
            if (value == 3 && (ac ? row.LiveAcCpu : row.LiveDcCpu) == 1) return false;

            if (ac) row.AcFan = value; else row.DcFan = value;
            NormalizeRow(row);
            UpdateChanged(row);
            RenderRows();
            UpdateStatus();
            return true;
        }

        public bool SelectCurveMode(int value)
        {
            if (value < 1 || value > 3) return false;
            _curveMode = value;
            RenderCurve();
            return true;
        }

        public bool SelectCurveType(string value)
        {
            if (value != "Cpu" && value != "Gpu") return false;
            _curveType = value;
            RenderCurve();
            return true;
        }

        public bool SelectCurveSide(bool ac)
        {
            _curveAc = ac;
            RenderCurve();
            return true;
        }

        public List<KeyValuePair<string, string>> PendingChanges()
        {
            List<KeyValuePair<string, string>> changes = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < _rows.Count; i++)
            {
                FanRow row = _rows[i];
                if (!row.Changed) continue;
                // The fan page only owns the fan columns; the power columns are carried
                // through from live so applying here cannot rewrite the CPU modes.
                string value = row.Index + "|" + row.LiveAcCpu.ToString(CultureInfo.InvariantCulture)
                    + "|" + row.AcFan.ToString(CultureInfo.InvariantCulture)
                    + "|" + row.LiveDcCpu.ToString(CultureInfo.InvariantCulture)
                    + "|" + row.DcFan.ToString(CultureInfo.InvariantCulture);
                changes.Add(new KeyValuePair<string, string>("profileConfig", value));
            }
            return changes;
        }

        public void SetApplyingProgress(int index, int total, string itemLabel)
        {
            if (!_applying) return;
            _progressText = "正在应用 " + (index + 1).ToString(CultureInfo.InvariantCulture)
                + "/" + total.ToString(CultureInfo.InvariantCulture) + "：" + itemLabel + "…";
            _status.Text = _progressText;
        }

        public void ApplyCompleted(int confirmed, int failed, bool stopped, string reason)
        {
            _applying = false;
            _progressText = "";
            ClearStaged();
            RenderRows();
            string text = "已应用 " + confirmed.ToString(CultureInfo.InvariantCulture) + " 项";
            if (failed > 0) text += "，失败 " + failed.ToString(CultureInfo.InvariantCulture) + " 项";
            if (stopped && !string.IsNullOrEmpty(reason)) text += "；" + reason;
            _status.Text = text;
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
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            DockPanel header = new DockPanel();
            header.LastChildFill = false;
            _title = new TextBlock();
            _title.Text = "风扇";
            _title.FontSize = 20;
            _title.FontWeight = FontWeights.Bold;
            _title.Foreground = Theme.Ink;
            _title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_title, Dock.Left);
            header.Children.Add(_title);

            Border badge = Theme.Badge("已接管", Theme.Green, Theme.Green);
            DockPanel.SetDock(badge, Dock.Right);
            header.Children.Add(badge);
            Grid.SetRow(header, 0);
            cardGrid.Children.Add(header);

            _summary = new TextBlock();
            _summary.FontSize = 11;
            _summary.Foreground = Theme.Muted;
            _summary.TextWrapping = TextWrapping.Wrap;
            _summary.Margin = new Thickness(0, 10, 0, 10);
            Grid.SetRow(_summary, 1);
            cardGrid.Children.Add(_summary);

            Grid info = new Grid();
            info.Margin = new Thickness(0, 0, 0, 12);
            info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _powerText = new TextBlock();
            _powerText.FontSize = 11;
            _powerText.Foreground = Theme.Muted;
            _powerText.TextWrapping = TextWrapping.Wrap;
            _powerText.Text = "当前电源：未知";
            AutomationProperties.SetAutomationId(_powerText, "Fan.Power");
            Grid.SetColumn(_powerText, 0);
            info.Children.Add(_powerText);

            _rpmText = new TextBlock();
            _rpmText.FontSize = 11;
            _rpmText.Foreground = Theme.Ink;
            _rpmText.TextWrapping = TextWrapping.Wrap;
            _rpmText.Text = "风扇转速 —";
            AutomationProperties.SetAutomationId(_rpmText, "Fan.Rpm");
            Grid.SetColumn(_rpmText, 1);
            info.Children.Add(_rpmText);
            Grid.SetRow(info, 2);
            cardGrid.Children.Add(info);

            _body = new StackPanel();
            _curveNote = new TextBlock();
            _curveNote.FontSize = 10;
            _curveNote.Foreground = Theme.Muted;
            _curveNote.TextWrapping = TextWrapping.Wrap;
            _curveNote.Margin = new Thickness(0, 0, 0, 8);
            AutomationProperties.SetAutomationId(_curveNote, "Fan.Curve.Note");
            _scroll = new ScrollViewer();
            _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _scroll.Content = _body;
            Grid.SetRow(_scroll, 3);
            cardGrid.Children.Add(_scroll);

            card.Child = cardGrid;
            Grid.SetRow(card, 0);
            root.Children.Add(card);

            Grid footer = new Grid();
            footer.Margin = new Thickness(18, 10, 18, 14);
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Button back = Theme.OutlinedButton("返回控制台", delegate { RequestBack(); });
            AutomationProperties.SetAutomationId(back, "SettingsBack");
            Grid.SetColumn(back, 0);
            footer.Children.Add(back);

            _status = new TextBlock();
            _status.FontSize = 11;
            _status.Foreground = Theme.Muted;
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.Margin = new Thickness(12, 0, 12, 0);
            AutomationProperties.SetAutomationId(_status, "SettingsStatus");
            Grid.SetColumn(_status, 1);
            footer.Children.Add(_status);

            _applyButton = Theme.PrimaryButton("应用更改", delegate { Apply(); });
            _applyButton.MinWidth = 100;
            _applyButton.IsEnabled = false;
            AutomationProperties.SetAutomationId(_applyButton, "SettingsApply");
            Grid.SetColumn(_applyButton, 2);
            footer.Children.Add(_applyButton);

            Grid.SetRow(footer, 1);
            root.Children.Add(footer);

            Root = root;
        }

        private void BuildRows()
        {
            _body.Children.Clear();
            _rows.Clear();
            _rowsPanel = new StackPanel();

            _body.Children.Add(SectionTitle("风扇模式"));

            List<FanRow> parsed = ParseProfiles(_snapshot);
            _profilesAvailable = parsed.Count > 0;
            if (parsed.Count == 0)
            {
                TextBlock empty = new TextBlock();
                empty.Text = _connected ? "性能配置数据不可用" : "控制服务未连接";
                empty.FontSize = 12;
                empty.Foreground = Theme.Muted;
                empty.Margin = new Thickness(0, 6, 0, 10);
                _rowsPanel.Children.Add(empty);
            }
            else
            {
                AddHeaderRow();
                for (int i = 0; i < parsed.Count; i++)
                {
                    FanRow row = parsed[i];
                    BuildRowView(row);
                    _rows.Add(row);
                }
            }
            _body.Children.Add(_rowsPanel);

            _body.Children.Add(SectionTitle("厂商默认曲线（只读）"));
            BuildCurveSection();
            RenderRows();
            UpdateInfo();
        }

        private static TextBlock SectionTitle(string text)
        {
            TextBlock block = new TextBlock();
            block.Text = text;
            block.FontSize = 13;
            block.FontWeight = FontWeights.Bold;
            block.Foreground = Theme.Ink;
            block.Margin = new Thickness(0, 10, 0, 8);
            return block;
        }

        private void AddHeaderRow()
        {
            Grid header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddHeaderCell(header, 0, "档位", 0);
            AddHeaderCell(header, 1, "外接电源", 0);
            AddHeaderCell(header, 2, "电池", 24);

            Border border = new Border();
            border.BorderBrush = Theme.Line;
            border.BorderThickness = new Thickness(0, 0, 0, 1);
            border.Padding = new Thickness(0, 0, 0, 8);
            border.Child = header;
            _rowsPanel.Children.Add(border);
        }

        private static void AddHeaderCell(Grid grid, int column, string text, double left)
        {
            TextBlock block = new TextBlock();
            block.Text = text;
            block.FontSize = 11;
            block.FontWeight = FontWeights.Bold;
            block.Foreground = Theme.Ink;
            block.Margin = new Thickness(left, 0, 10, 0);
            Grid.SetColumn(block, column);
            grid.Children.Add(block);
        }

        private void BuildRowView(FanRow row)
        {
            Border block = new Border();
            block.BorderBrush = Theme.Line;
            block.BorderThickness = new Thickness(0, 0, 0, 1);
            block.Padding = new Thickness(0, 12, 0, 12);

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel label = new StackPanel();
            label.VerticalAlignment = VerticalAlignment.Center;
            TextBlock title = new TextBlock();
            title.Text = row.Title;
            title.FontSize = 14;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = Theme.Ink;
            label.Children.Add(title);

            row.Note = new TextBlock();
            row.Note.FontSize = 10;
            row.Note.Foreground = Theme.Muted;
            row.Note.Margin = new Thickness(0, 4, 0, 0);
            label.Children.Add(row.Note);
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            row.AcFanOptions = new WrapPanel();
            row.AcFanOptions.VerticalAlignment = VerticalAlignment.Center;
            row.AcFanOptions.Margin = new Thickness(0, 0, 24, 0);
            Grid.SetColumn(row.AcFanOptions, 1);
            grid.Children.Add(row.AcFanOptions);

            Border divider = new Border();
            divider.BorderBrush = Theme.Line;
            divider.BorderThickness = new Thickness(1, 0, 0, 0);
            divider.Padding = new Thickness(24, 0, 0, 0);
            row.DcFanOptions = new WrapPanel();
            row.DcFanOptions.VerticalAlignment = VerticalAlignment.Center;
            divider.Child = row.DcFanOptions;
            Grid.SetColumn(divider, 2);
            grid.Children.Add(divider);

            block.Child = grid;
            _rowsPanel.Children.Add(block);
        }

        private void BuildCurveSection()
        {
            Grid selectors = new Grid();
            selectors.Margin = new Thickness(0, 0, 0, 8);
            selectors.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            selectors.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            selectors.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _curveModeOptions = AddSelector(selectors, 0, "风扇模式");
            _curveTypeOptions = AddSelector(selectors, 1, "风扇");
            _curveSideOptions = AddSelector(selectors, 2, "电源侧");
            _body.Children.Add(selectors);

            _body.Children.Add(_curveNote);

            _curveGrid = new Grid();
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _body.Children.Add(_curveGrid);
            _curveRenderKey = "";
        }

        private static WrapPanel AddSelector(Grid grid, int column, string label)
        {
            StackPanel panel = new StackPanel();
            panel.Margin = new Thickness(0, 0, 12, 0);
            TextBlock text = new TextBlock();
            text.Text = label;
            text.FontSize = 10;
            text.Foreground = Theme.Muted;
            text.Margin = new Thickness(0, 0, 0, 4);
            panel.Children.Add(text);

            WrapPanel options = new WrapPanel();
            panel.Children.Add(options);
            Grid.SetColumn(panel, column);
            grid.Children.Add(panel);
            return options;
        }

        private void RenderRows()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                FanRow row = _rows[i];
                row.Note.Text = row.Changed ? "待应用" : "";
                string renderKey = (IsLocked ? "1" : "0") + (_applying ? "1" : "0") + "|"
                    + row.AcFan.ToString(CultureInfo.InvariantCulture) + "/" + row.DcFan.ToString(CultureInfo.InvariantCulture)
                    + "|" + row.LiveAcCpu.ToString(CultureInfo.InvariantCulture) + "/" + row.LiveDcCpu.ToString(CultureInfo.InvariantCulture);
                if (renderKey == row.RenderKey) continue;
                row.RenderKey = renderKey;
                RenderOptions(row.AcFanOptions, row, true);
                RenderOptions(row.DcFanOptions, row, false);
            }
        }

        private void RenderOptions(WrapPanel panel, FanRow row, bool ac)
        {
            panel.Children.Clear();
            int selected = ac ? row.AcFan : row.DcFan;
            int cpu = ac ? row.LiveAcCpu : row.LiveDcCpu;
            for (int value = 1; value <= 3; value++)
            {
                int captured = value;
                bool isAc = ac;
                string profileIndex = row.Index;
                Button option = value == selected
                    ? Theme.PrimaryButton(UiState.FanModeText(value), delegate { SelectMode(profileIndex, isAc, captured); })
                    : Theme.OutlinedButton(UiState.FanModeText(value), delegate { SelectMode(profileIndex, isAc, captured); });
                option.MinWidth = 62;
                option.MinHeight = 30;
                option.Padding = new Thickness(10, 3, 10, 3);
                option.Margin = new Thickness(0, 0, 6, 4);
                // The vendor rejects a quiet fan while the power mode is performance.
                option.IsEnabled = !IsLocked && !_applying && !(value == 3 && cpu == 1);
                AutomationProperties.SetAutomationId(option,
                    "Fan." + (ac ? "AcFan" : "DcFan") + "." + row.Index + "." + value.ToString(CultureInfo.InvariantCulture));
                panel.Children.Add(option);
            }
        }

        private void RefreshCurves()
        {
            _curves = ParseCurves(_snapshot);
            _curveKnown = _snapshot != null && UiState.GetBool(_snapshot, "fanCurveDefaultsKnown") && _curves.Count > 0;
            RenderCurve();
        }

        private void RenderCurve()
        {
            if (_curveModeOptions == null) return;
            string key = (_curveKnown ? "1" : "0") + "|" + _curveMode.ToString(CultureInfo.InvariantCulture)
                + "|" + _curveType + "|" + (_curveAc ? "AC" : "DC") + "|" + _curves.Count.ToString(CultureInfo.InvariantCulture);
            if (key == _curveRenderKey) return;
            _curveRenderKey = key;

            RenderSelector(_curveModeOptions, new string[] { "1", "2", "3" },
                _curveMode.ToString(CultureInfo.InvariantCulture), "Fan.Curve.Mode.",
                delegate(string value) { SelectCurveMode(int.Parse(value, CultureInfo.InvariantCulture)); },
                delegate(string value) { return UiState.FanModeText(int.Parse(value, CultureInfo.InvariantCulture)); });
            RenderSelector(_curveTypeOptions, new string[] { "Cpu", "Gpu" }, _curveType, "Fan.Curve.Type.",
                delegate(string value) { SelectCurveType(value); },
                delegate(string value) { return value == "Cpu" ? "CPU" : "GPU"; });
            RenderSelector(_curveSideOptions, new string[] { "AC", "DC" }, _curveAc ? "AC" : "DC", "Fan.Curve.Side.",
                delegate(string value) { SelectCurveSide(value == "AC"); },
                delegate(string value) { return value == "AC" ? "外接电源" : "电池"; });

            CurveTable table = FindCurve(_curveMode, _curveType, _curveAc);
            _curveGrid.Children.Clear();
            _curveGrid.RowDefinitions.Clear();

            if (!_curveKnown)
            {
                _curveNote.Text = "厂商默认曲线不可用。";
                return;
            }
            if (table == null)
            {
                _curveNote.Text = "该组合没有默认曲线数据。";
                return;
            }

            _curveNote.Text = "曲线编辑受厂商接口限制未接管。Duty 是 EC 原始值，不是百分比；255 表示无温度阈值。";
            AddCurveHeader();
            for (int i = 0; i < table.Up.Length; i++)
            {
                _curveGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int row = i + 1;
                AddCurveCell(row, 0, i.ToString(CultureInfo.InvariantCulture), Theme.Muted, "Fan.Curve.Row." + i.ToString(CultureInfo.InvariantCulture));
                AddCurveCell(row, 1, Threshold(table.Up[i]), Theme.Ink, null);
                AddCurveCell(row, 2, i < table.Down.Length ? Threshold(table.Down[i]) : "—", Theme.Ink, null);
                AddCurveCell(row, 3, i < table.Duty.Length ? table.Duty[i].ToString(CultureInfo.InvariantCulture) : "—", Theme.Ink, null);
            }
        }

        private void AddCurveHeader()
        {
            _curveGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddCurveCell(0, 0, "点", Theme.Muted, null);
            AddCurveCell(0, 1, "升温阈值 °C", Theme.Muted, null);
            AddCurveCell(0, 2, "降温阈值 °C", Theme.Muted, null);
            AddCurveCell(0, 3, "Duty", Theme.Muted, null);
        }

        private void AddCurveCell(int row, int column, string text, SolidColorBrush brush, string automationId)
        {
            TextBlock block = new TextBlock();
            block.Text = text;
            block.FontSize = 11;
            block.Foreground = brush;
            block.Margin = new Thickness(0, 3, 10, 3);
            if (automationId != null) AutomationProperties.SetAutomationId(block, automationId);
            Grid.SetRow(block, row);
            Grid.SetColumn(block, column);
            _curveGrid.Children.Add(block);
        }

        private static void RenderSelector(WrapPanel panel, string[] values, string selected, string idPrefix,
            Action<string> select, Func<string, string> label)
        {
            panel.Children.Clear();
            for (int i = 0; i < values.Length; i++)
            {
                string value = values[i];
                Button option = value == selected
                    ? Theme.PrimaryButton(label(value), delegate { select(value); })
                    : Theme.OutlinedButton(label(value), delegate { select(value); });
                option.MinWidth = 56;
                option.MinHeight = 28;
                option.Padding = new Thickness(8, 2, 8, 2);
                option.Margin = new Thickness(0, 0, 6, 4);
                AutomationProperties.SetAutomationId(option, idPrefix + value);
                panel.Children.Add(option);
            }
        }

        private static string Threshold(int value)
        {
            return value == 255 ? "—" : value.ToString(CultureInfo.InvariantCulture);
        }

        private void UpdateInfo()
        {
            bool powerKnown = _snapshot != null && UiState.GetBool(_snapshot, "powerKnown");
            bool pluggedIn = _snapshot != null && UiState.GetBool(_snapshot, "powerPluggedIn");
            _powerText.Text = !powerKnown ? "当前电源：未知"
                : pluggedIn ? "当前电源：外接电源" : "当前电源：电池";

            Dictionary<string, object> metrics = UiState.GetMap(_snapshot, "metrics");
            Dictionary<string, object> fan = UiState.GetMap(metrics, "Fan");
            Dictionary<string, string> fields = UiState.GetStringMap(fan, "fields");
            string cpu = fields != null && fields.ContainsKey("CpuFanSpeed") ? fields["CpuFanSpeed"] : "";
            string gpu = fields != null && fields.ContainsKey("GpuFanSpeed") ? fields["GpuFanSpeed"] : "";
            if (cpu.Length == 0 && gpu.Length == 0)
            {
                _rpmText.Text = "风扇转速 —";
                return;
            }
            string text = "CPU " + (cpu.Length > 0 ? cpu : "—");
            if (gpu.Length > 0) text += " / GPU " + gpu;
            _rpmText.Text = "风扇转速 " + text + " RPM · " + UiState.FormatAge(UiState.GetLong(fan, "ageMs"));
        }

        private void UpdateStatus()
        {
            UpdateInfo();
            if (_applying)
            {
                _applyButton.IsEnabled = false;
                if (!string.IsNullOrEmpty(_progressText)) _status.Text = _progressText;
                return;
            }

            int pending = PendingChanges().Count;
            _applyButton.IsEnabled = !IsLocked && pending > 0;
            if (!_connected)
            {
                _status.Text = "控制服务未连接";
            }
            else if (!_profilesAvailable)
            {
                _status.Text = "性能配置数据不可用";
            }
            else if (_benchmarkOn)
            {
                _status.Text = "狂暴模式已开启，无法调整风扇模式";
            }
            else if (pending > 0)
            {
                _status.Text = "有 " + pending.ToString(CultureInfo.InvariantCulture) + " 项未应用";
            }
            else if (string.IsNullOrEmpty(_status.Text) || _status.Text.StartsWith("有 ", StringComparison.Ordinal))
            {
                _status.Text = "调整后点击应用更改";
            }
        }

        private void Apply()
        {
            if (_applying || IsLocked) return;
            List<KeyValuePair<string, string>> changes = PendingChanges();
            if (changes.Count == 0) return;

            _applying = true;
            _progressText = "正在应用…";
            _status.Text = _progressText;
            _applyButton.IsEnabled = false;
            Action<List<KeyValuePair<string, string>>> handler = ApplyRequested;
            if (handler != null) handler(changes);
        }

        private void ClearStaged()
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                FanRow row = _rows[i];
                row.AcFan = row.LiveAcFan;
                row.DcFan = row.LiveDcFan;
                row.Changed = false;
                row.Note.Text = "";
                row.RenderKey = "";
            }
        }

        private void UpdateChanged(FanRow row)
        {
            row.Changed = row.AcFan != row.LiveAcFan || row.DcFan != row.LiveDcFan;
        }

        private static void NormalizeRow(FanRow row)
        {
            if (row.LiveAcCpu == 1 && row.AcFan == 3) row.AcFan = 1;
            if (row.LiveDcCpu == 1 && row.DcFan == 3) row.DcFan = 1;
        }

        private FanRow FindRow(string index)
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].Index == index) return _rows[i];
            }
            return null;
        }

        private static FanRow FindParsed(List<FanRow> rows, string index)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Index == index) return rows[i];
            }
            return null;
        }

        private CurveTable FindCurve(int mode, string type, bool ac)
        {
            if (!_curveKnown) return null;
            for (int i = 0; i < _curves.Count; i++)
            {
                CurveTable table = _curves[i];
                if (table.Mode == mode && table.Type == type && table.Ac == ac) return table;
            }
            return null;
        }

        private static List<FanRow> ParseProfiles(Dictionary<string, object> snapshot)
        {
            List<FanRow> rows = new List<FanRow>();
            if (snapshot == null) return rows;
            object profilesValue;
            if (!snapshot.TryGetValue("profiles", out profilesValue)) return rows;
            IList profiles = profilesValue as IList;
            if (profiles == null) return rows;

            for (int i = 0; i < profiles.Count; i++)
            {
                Dictionary<string, object> map = profiles[i] as Dictionary<string, object>;
                if (map == null) continue;
                string index = Convert.ToString(map.ContainsKey("index") ? map["index"] : "", CultureInfo.InvariantCulture);
                Dictionary<string, object> ac = map.ContainsKey("ac") ? map["ac"] as Dictionary<string, object> : null;
                Dictionary<string, object> dc = map.ContainsKey("dc") ? map["dc"] as Dictionary<string, object> : null;
                if (index.Length == 0 || ac == null || dc == null) continue;

                FanRow row = new FanRow();
                row.Index = index;
                row.Title = UiState.ProfileText(index);
                row.LiveAcCpu = ReadInt(ac, "cpuMode");
                row.LiveDcCpu = ReadInt(dc, "cpuMode");
                row.LiveAcFan = ReadInt(ac, "fanMode");
                row.LiveDcFan = ReadInt(dc, "fanMode");
                row.AcFan = row.LiveAcFan;
                row.DcFan = row.LiveDcFan;
                rows.Add(row);
            }
            return rows;
        }

        private static List<CurveTable> ParseCurves(Dictionary<string, object> snapshot)
        {
            List<CurveTable> tables = new List<CurveTable>();
            if (snapshot == null) return tables;
            object value;
            if (!snapshot.TryGetValue("fanCurveDefaults", out value)) return tables;
            IList list = value as IList;
            if (list == null) return tables;

            for (int i = 0; i < list.Count; i++)
            {
                Dictionary<string, object> map = list[i] as Dictionary<string, object>;
                if (map == null) continue;
                CurveTable table = new CurveTable();
                table.Mode = ReadInt(map, "mode");
                table.Type = Convert.ToString(map.ContainsKey("type") ? map["type"] : "", CultureInfo.InvariantCulture);
                table.Ac = ReadBool(map, "ac");
                table.Up = ReadIntArray(map, "up");
                table.Down = ReadIntArray(map, "down");
                table.Duty = ReadIntArray(map, "duty");
                tables.Add(table);
            }
            return tables;
        }

        private static int[] ReadIntArray(Dictionary<string, object> map, string key)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value)) return new int[0];
            IList list = value as IList;
            if (list == null) return new int[0];
            int[] result = new int[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                try { result[i] = Convert.ToInt32(list[i], CultureInfo.InvariantCulture); }
                catch { result[i] = 0; }
            }
            return result;
        }

        private static int ReadInt(Dictionary<string, object> map, string key)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return 0;
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        private static bool ReadBool(Dictionary<string, object> map, string key)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return false;
            try { return Convert.ToBoolean(value, CultureInfo.InvariantCulture); }
            catch { return false; }
        }

        private void RequestBack()
        {
            Action handler = BackRequested;
            if (handler != null) handler();
        }
    }
}