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
            public bool Custom;
            public int[] Up = new int[0];
            public int[] Down = new int[0];
            public int[] Duty = new int[0];
        }

        private sealed class CurveEdit
        {
            public int Mode;
            public string Type = "";
            public int[] Up = new int[16];
            public int[] Down = new int[16];
            public int[] Duty = new int[16];
            public int[] LiveUp = new int[16];
            public int[] LiveDown = new int[16];
            public int[] LiveDuty = new int[16];
            public int[] BaseUp = new int[16];
            public int[] BaseDown = new int[16];
            public int[] BaseDuty = new int[16];
            public int ValidRows;
            public bool Changed;
        }

        private TextBlock _title;
        private TextBlock _powerText;
        private TextBlock _rpmText;
        private StackPanel _body;
        private StackPanel _rowsPanel;
        private TextBlock _status;
        private Button _applyButton;
        private ScrollViewer _scroll;

        private readonly List<FanRow> _rows = new List<FanRow>();
        private List<CurveTable> _curves = new List<CurveTable>();
        private bool _curveDefaultsKnown;
        private List<CurveTable> _effective = new List<CurveTable>();
        private List<CurveTable> _baseline = new List<CurveTable>();
        private bool _fanCurveKnown;
        private List<CurveEdit> _edits = new List<CurveEdit>();
        private int _curveMode = 1;
        private string _curveType = "Cpu";
        private int _selectedCurveRow = -1;
        private WrapPanel _curveModeOptions;
        private WrapPanel _curveTypeOptions;
        private TextBlock _curveNote;
        private FanCurveChart _chart;
        private Grid _curveGrid;
        private TextBlock _curvePointLabel;
        private TextBlock _curveUpValue;
        private TextBlock _curveDownValue;
        private TextBlock _curveDutyValue;
        private Button _curveUpInc;
        private Button _curveUpDec;
        private Button _curveDownInc;
        private Button _curveDownDec;
        private Button _curveDutyInc;
        private Button _curveDutyDec;
        private Button _curvePreset;
        private Button _curveRestore;
        private List<CurveTable> _presetTables = new List<CurveTable>();
        private string _presetError = "未配置推荐预设";

        private Dictionary<string, object> _snapshot;
        private bool _connected;
        private bool _benchmarkOn;
        private bool _whisperOn;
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
        public bool CurveKnown { get { return _curveDefaultsKnown; } }
        public bool FanCurveKnown { get { return _fanCurveKnown; } }
        public bool CurveLocked { get { return _whisperOn || _benchmarkOn || !_connected || !_fanCurveKnown || !_curveDefaultsKnown; } }
        public int CurveTableCount { get { return _curves.Count; } }
        public int CurveMode { get { return _curveMode; } }
        public string CurveType { get { return _curveType; } }
        public string CurveNote { get { return _curveNote.Text; } }
        public int SelectedCurveRow { get { return _selectedCurveRow; } }
        public bool CurvePresetReady { get { return !CurveLocked && !_applying && PresetProblem() == null; } }
        public string CurvePresetNote { get { return PresetProblem() ?? ""; } }
        public int CurveStagedCount { get { int count = 0; foreach (CurveEdit edit in _edits) if (edit.Changed) count++; return count; } }
        public bool CurveCustom
        {
            get
            {
                CurveEdit edit = CurrentEdit();
                if (edit == null) return false;
                for (int i = 0; i < _effective.Count; i++)
                {
                    CurveTable table = _effective[i];
                    if (table.Mode == edit.Mode && table.Type == edit.Type) return table.Custom;
                }
                return false;
            }
        }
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
                CurveEdit edit = CurrentEdit();
                return edit == null ? 0 : LastVisibleRow(edit);
            }
        }

        public string CurveRowText(int index)
        {
            CurveEdit edit = CurrentEdit();
            if (edit == null || index < 0 || index >= 16) return "";
            return Threshold(edit.Up[index]) + " / " + Threshold(edit.Down[index]) + " / "
                + UiState.DutyPercentText(edit.Duty[index]);
        }

        public string CurveFieldText(string field)
        {
            CurveEdit edit = CurrentEdit();
            if (edit == null || _selectedCurveRow < 0 || _selectedCurveRow >= 16) return "";
            if (field == "up") return Threshold(edit.Up[_selectedCurveRow]);
            if (field == "down") return Threshold(edit.Down[_selectedCurveRow]);
            return UiState.DutyPercentText(edit.Duty[_selectedCurveRow]);
        }

        public void Show(Dictionary<string, object> snapshot, bool connected, bool benchmarkOn, bool whisperOn)
        {
            _snapshot = snapshot;
            _connected = connected;
            _benchmarkOn = benchmarkOn;
            _whisperOn = whisperOn;
            _applying = false;
            _progressText = "";
            _title.Text = "风扇";
            BuildRows();
            RefreshCurves(true);
            UpdateStatus();
            _status.Text = "调整后点击应用更改";
            if (_scroll != null)
            {
                _scroll.Dispatcher.BeginInvoke(new Action(delegate { _scroll.ScrollToTop(); }),
                    System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        public void Update(Dictionary<string, object> snapshot, bool connected, bool benchmarkOn, bool whisperOn)
        {
            _snapshot = snapshot;
            _connected = connected;
            if ((benchmarkOn && !_benchmarkOn) || (whisperOn && !_whisperOn)) ClearStaged();
            _benchmarkOn = benchmarkOn;
            _whisperOn = whisperOn;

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
            RefreshCurves(false);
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
            _selectedCurveRow = FirstValidRow(CurrentEdit());
            RenderCurve();
            return true;
        }

        public bool SelectCurveType(string value)
        {
            if (value != "Cpu" && value != "Gpu") return false;
            _curveType = value;
            _selectedCurveRow = FirstValidRow(CurrentEdit());
            RenderCurve();
            return true;
        }

        public bool SelectCurveRow(int row)
        {
            CurveEdit edit = CurrentEdit();
            if (edit == null || row < 1 || row >= edit.ValidRows) return false;
            _selectedCurveRow = row;
            RenderCurve();
            return true;
        }

        // field: "up" | "down" | "duty"; every write re-clamps against the neighbours and the
        // factory baseline before it is staged.
        public bool NudgeCurve(string field, int delta)
        {
            CurveEdit edit = CurrentEdit();
            int row = _selectedCurveRow;
            if (CurveLocked || _applying || edit == null || row < 0 || row >= edit.ValidRows) return false;
            if (field == "up") ApplyPoint(edit, row, false, edit.Up[row] + delta, edit.Duty[row]);
            else if (field == "down") ApplyPoint(edit, row, true, edit.Down[row] + delta, edit.Duty[row]);
            else if (field == "duty") ApplyPoint(edit, row, false, edit.Up[row], edit.Duty[row] + delta);
            else return false;
            RenderCurve();
            UpdateStatus();
            return true;
        }

        public bool DragCurve(int row, bool downHandle, int temp, int duty)
        {
            CurveEdit edit = CurrentEdit();
            if (CurveLocked || _applying || edit == null || row < 0 || row >= edit.ValidRows) return false;
            ApplyPoint(edit, row, downHandle, temp, duty);
            _selectedCurveRow = row;
            RenderCurve();
            UpdateStatus();
            return true;
        }

        public bool RestoreCurveTable()
        {
            CurveEdit edit = CurrentEdit();
            if (CurveLocked || _applying || edit == null) return false;
            Array.Copy(edit.BaseUp, edit.Up, 16);
            Array.Copy(edit.BaseDown, edit.Down, 16);
            Array.Copy(edit.BaseDuty, edit.Duty, 16);
            MarkCurveChanged(edit);
            // A table whose mask is still set must produce a write even when its rows already
            // match the baseline, otherwise the restore could never clear the custom flag.
            CurveTable live = FindTable(_effective, edit.Mode, edit.Type);
            if (live != null && live.Custom) edit.Changed = true;
            RenderCurve();
            UpdateStatus();
            return true;
        }

        public void SetRecommendedPreset(List<string> curves, string error)
        {
            List<CurveTable> parsed = new List<CurveTable>();
            string nextError = error ?? "";
            if (nextError.Length == 0 && curves != null)
            {
                bool hasCpu = false;
                bool hasGpu = false;
                for (int i = 0; i < curves.Count; i++)
                {
                    CurveTable table = ParsePresetTable(curves[i]);
                    if (table == null || (table.Type == "Cpu" && hasCpu) || (table.Type == "Gpu" && hasGpu))
                    {
                        parsed.Clear();
                        nextError = "推荐预设曲线格式无效";
                        break;
                    }
                    if (table.Type == "Cpu") hasCpu = true;
                    else if (table.Type == "Gpu") hasGpu = true;
                    parsed.Add(table);
                }
                if (nextError.Length == 0 && (!hasCpu || !hasGpu || parsed.Count != 2))
                {
                    parsed.Clear();
                    nextError = "未配置推荐预设";
                }
            }
            if (nextError.Length == 0 && parsed.Count != 2) nextError = "未配置推荐预设";

            _presetTables = parsed;
            _presetError = nextError;
            RenderCurve();
            if (_status != null) UpdateStatus();
        }

        public bool ApplyRecommendedPreset()
        {
            if (CurveLocked || _applying || PresetProblem() != null) return false;
            CurveEdit cpuEdit = FindEdit(1, "Cpu");
            CurveEdit gpuEdit = FindEdit(1, "Gpu");
            CurveTable cpuTable = FindTable(_presetTables, 1, "Cpu");
            CurveTable gpuTable = FindTable(_presetTables, 1, "Gpu");
            if (cpuEdit == null || gpuEdit == null || cpuTable == null || gpuTable == null) return false;

            ApplyPresetTable(cpuEdit, cpuTable);
            ApplyPresetTable(gpuEdit, gpuTable);

            _curveMode = 1;
            CurveEdit current = CurrentEdit();
            if (current == null || _selectedCurveRow < 1 || _selectedCurveRow >= current.ValidRows)
                _selectedCurveRow = FirstValidRow(current);

            RenderCurve();
            UpdateStatus();
            if (!cpuEdit.Changed && !gpuEdit.Changed && PendingChanges().Count == 0)
                _status.Text = "已是推荐预设";
            return true;
        }

        public List<KeyValuePair<string, string>> PendingChanges()
        {
            List<KeyValuePair<string, string>> changes = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < _edits.Count; i++)
            {
                CurveEdit edit = _edits[i];
                if (!edit.Changed) continue;
                changes.Add(new KeyValuePair<string, string>("fanCurve", FormatCurve(edit)));
            }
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
            Grid.SetRow(header, 0);
            cardGrid.Children.Add(header);

            Grid info = new Grid();
            info.Margin = new Thickness(0, 10, 0, 12);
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
            _rpmText.Foreground = Theme.Muted;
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
            Theme.Chrome(_scroll);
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

            _body.Children.Add(SectionTitle("曲线编辑"));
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
            _curveModeOptions = AddSelector(selectors, 0, "目标档位");
            _curveTypeOptions = AddSelector(selectors, 1, "目标风扇");
            _body.Children.Add(selectors);

            _body.Children.Add(_curveNote);

            Grid pair = new Grid();
            pair.Margin = new Thickness(0, 0, 0, 10);
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _chart = new FanCurveChart();
            _chart.Height = 240;
            _chart.Margin = new Thickness(0, 0, 16, 0);
            _chart.PointSelected += delegate(int row) { _selectedCurveRow = row; RenderCurve(); };
            _chart.PointDragged += delegate(int row, bool down, int temp, int duty) { DragCurve(row, down, temp, duty); };
            Grid.SetColumn(_chart, 0);
            pair.Children.Add(_chart);

            _curveGrid = new Grid();
            _curveGrid.VerticalAlignment = VerticalAlignment.Top;
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_curveGrid, 1);
            pair.Children.Add(_curveGrid);

            _body.Children.Add(pair);
            _body.Children.Add(BuildCurveEditor());
        }

        private Grid BuildCurveEditor()
        {
            Grid grid = new Grid();
            grid.Margin = new Thickness(0, 0, 0, 2);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _curvePointLabel = new TextBlock();
            _curvePointLabel.FontSize = 11;
            _curvePointLabel.Foreground = Theme.Muted;
            _curvePointLabel.VerticalAlignment = VerticalAlignment.Center;
            _curvePointLabel.Text = "—";
            AutomationProperties.SetAutomationId(_curvePointLabel, "Fan.Curve.Point");
            Grid.SetColumn(_curvePointLabel, 0);
            grid.Children.Add(_curvePointLabel);

            _curveUpDec = AddCurveStepper(grid, 1, "升温阈值", "Fan.Curve.Up", "up", out _curveUpValue);
            _curveDownDec = AddCurveStepper(grid, 2, "降温阈值", "Fan.Curve.Down", "down", out _curveDownValue);
            _curveDutyDec = AddCurveStepper(grid, 3, "风扇转速", "Fan.Curve.Duty", "duty", out _curveDutyValue);

            _curvePreset = Theme.OutlinedButton("应用推荐预设", delegate { ApplyRecommendedPreset(); });
            _curvePreset.MinWidth = 110;
            _curvePreset.MinHeight = 28;
            _curvePreset.Padding = new Thickness(10, 2, 10, 2);
            _curvePreset.Margin = new Thickness(0, 0, 8, 0);
            AutomationProperties.SetAutomationId(_curvePreset, "Fan.Curve.Preset");
            Grid.SetColumn(_curvePreset, 4);
            grid.Children.Add(_curvePreset);

            _curveRestore = Theme.OutlinedButton("恢复该表默认", delegate { RestoreCurveTable(); });
            _curveRestore.MinWidth = 110;
            _curveRestore.MinHeight = 28;
            _curveRestore.Padding = new Thickness(10, 2, 10, 2);
            AutomationProperties.SetAutomationId(_curveRestore, "Fan.Curve.Restore");
            Grid.SetColumn(_curveRestore, 5);
            grid.Children.Add(_curveRestore);
            return grid;
        }

        private Button AddCurveStepper(Grid grid, int column, string title, string idPrefix, string field,
            out TextBlock value)
        {
            StackPanel panel = new StackPanel();
            panel.Margin = new Thickness(0, 0, 12, 0);
            TextBlock label = new TextBlock();
            label.Text = title;
            label.FontSize = 10;
            label.Foreground = Theme.Muted;
            label.Margin = new Thickness(0, 0, 0, 3);
            panel.Children.Add(label);

            WrapPanel row = new WrapPanel();
            panel.Children.Add(row);

            string captured = field;
            Button dec = Theme.BarButton("−", delegate { NudgeCurve(captured, -1); });
            dec.MinWidth = 26;
            dec.MinHeight = 26;
            dec.Padding = new Thickness(0);
            AutomationProperties.SetAutomationId(dec, idPrefix + ".Dec");
            row.Children.Add(dec);

            value = new TextBlock();
            value.FontSize = 11;
            value.FontFamily = Theme.MonoFont;
            value.Foreground = Theme.Ink;
            value.MinWidth = 36;
            value.TextAlignment = TextAlignment.Center;
            value.VerticalAlignment = VerticalAlignment.Center;
            value.Text = "—";
            AutomationProperties.SetAutomationId(value, idPrefix + ".Value");
            row.Children.Add(value);

            Button inc = Theme.BarButton("+", delegate { NudgeCurve(captured, 1); });
            inc.MinWidth = 26;
            inc.MinHeight = 26;
            inc.Padding = new Thickness(0);
            AutomationProperties.SetAutomationId(inc, idPrefix + ".Inc");
            row.Children.Add(inc);

            Grid.SetColumn(panel, column);
            grid.Children.Add(panel);
            if (column == 1) _curveUpInc = inc;
            else if (column == 2) _curveDownInc = inc;
            else _curveDutyInc = inc;
            return dec;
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

        private void RefreshCurves(bool resetStaged)
        {
            _curves = ParseCurves(_snapshot);
            _curveDefaultsKnown = _snapshot != null && UiState.GetBool(_snapshot, "fanCurveDefaultsKnown")
                && _curves.Count > 0;
            _effective = ParseCurveList(_snapshot, "fanCurve");
            _baseline = ParseCurveList(_snapshot, "fanCurveBaseline");
            _fanCurveKnown = _snapshot != null && UiState.GetBool(_snapshot, "fanCurveKnown")
                && _effective.Count == 6 && _baseline.Count == 6;
            RebuildEdits(resetStaged || !_fanCurveKnown);
            CurveEdit current = CurrentEdit();
            if (current == null || _selectedCurveRow < 1 || _selectedCurveRow >= current.ValidRows)
                _selectedCurveRow = FirstValidRow(current);
            RenderCurve();
        }

        private void RebuildEdits(bool reset)
        {
            List<CurveEdit> rebuilt = new List<CurveEdit>();
            for (int mode = 1; mode <= 3; mode++)
            {
                for (int t = 0; t < 2; t++)
                {
                    string type = t == 0 ? "Cpu" : "Gpu";
                    CurveTable live = FindTable(_effective, mode, type);
                    CurveTable baseTable = FindTable(_baseline, mode, type);
                    CurveEdit edit = reset ? null : FindEdit(mode, type);
                    if (edit == null)
                    {
                        edit = new CurveEdit();
                        edit.Mode = mode;
                        edit.Type = type;
                    }
                    edit.BaseUp = new int[16];
                    edit.BaseDown = new int[16];
                    edit.BaseDuty = new int[16];
                    edit.LiveUp = new int[16];
                    edit.LiveDown = new int[16];
                    edit.LiveDuty = new int[16];
                    if (live != null)
                    {
                        CopyRows(live.Up, edit.LiveUp);
                        CopyRows(live.Down, edit.LiveDown);
                        CopyRows(live.Duty, edit.LiveDuty);
                    }
                    if (baseTable != null)
                    {
                        CopyRows(baseTable.Up, edit.BaseUp);
                        CopyRows(baseTable.Down, edit.BaseDown);
                        CopyRows(baseTable.Duty, edit.BaseDuty);
                        int valid = 0;
                        while (valid < 16 && baseTable.Up[valid] != 255) valid++;
                        edit.ValidRows = valid;
                    }
                    else
                    {
                        edit.ValidRows = 0;
                    }

                    if (reset || !edit.Changed)
                    {
                        Array.Copy(edit.LiveUp, edit.Up, 16);
                        Array.Copy(edit.LiveDown, edit.Down, 16);
                        Array.Copy(edit.LiveDuty, edit.Duty, 16);
                        edit.Changed = false;
                    }
                    rebuilt.Add(edit);
                }
            }
            _edits = rebuilt;
        }

        private void RenderCurve()
        {
            if (_curveModeOptions == null || _chart == null) return;

            RenderSelector(_curveModeOptions, new string[] { "1", "2", "3" },
                _curveMode.ToString(CultureInfo.InvariantCulture), "Fan.Curve.Mode.",
                delegate(string value) { SelectCurveMode(int.Parse(value, CultureInfo.InvariantCulture)); },
                delegate(string value) { return UiState.FanModeText(int.Parse(value, CultureInfo.InvariantCulture)); });
            RenderSelector(_curveTypeOptions, new string[] { "Cpu", "Gpu" }, _curveType, "Fan.Curve.Type.",
                delegate(string value) { SelectCurveType(value); },
                delegate(string value) { return value == "Cpu" ? "CPU" : "GPU"; });

            CurveEdit edit = CurrentEdit();
            if (!_curveDefaultsKnown)
            {
                _curveNote.Text = "厂商默认曲线不可用。";
                SetCurveUnavailable();
                return;
            }
            if (!_fanCurveKnown || edit == null)
            {
                _curveNote.Text = "自定义曲线状态不可用。";
                SetCurveUnavailable();
                return;
            }

            string note = CurveLocked
                ? (_whisperOn ? "Whisper 已开启，风扇曲线由厂商接管。"
                    : _benchmarkOn ? "狂暴模式已开启，无法调整风扇曲线。"
                    : "控制服务未连接。")
                : "拖拽圆点编辑：实心=升温阈值，空心=降温阈值，纵向=该点风扇转速。"
                    + "AC/DC 共用同一张表；阈值只能提前，风扇转速不低于前一点、且不低于原厂下限。";
            if (!CurveLocked)
            {
                string presetProblem = PresetProblem();
                if (presetProblem != null) note += " 推荐预设不可用：" + presetProblem + "。";
            }
            _curveNote.Text = note;

            _chart.SetEnabled(!CurveLocked && !_applying);
            _chart.SetCurve(edit.Up, edit.Down, edit.Duty,
                edit.BaseUp, edit.BaseDown, edit.BaseDuty, edit.ValidRows, 1, _selectedCurveRow);
            RenderCurveTable(edit);
            RenderCurveEditors(edit);
        }

        private void SetCurveUnavailable()
        {
            _chart.SetEnabled(false);
            _chart.SetCurve(new int[16], new int[16], new int[16],
                new int[16], new int[16], new int[16], 0, 0, -1);
            _curveGrid.Children.Clear();
            _curveGrid.RowDefinitions.Clear();
            _curvePointLabel.Text = "—";
            _curveUpValue.Text = "—";
            _curveDownValue.Text = "—";
            _curveDutyValue.Text = "—";
            SetCurveButtonsEnabled(false, false, false);
        }

        private void SetCurveButtonsEnabled(bool pointEnabled, bool restoreEnabled, bool presetEnabled)
        {
            _curveUpInc.IsEnabled = pointEnabled;
            _curveUpDec.IsEnabled = pointEnabled;
            _curveDownInc.IsEnabled = pointEnabled;
            _curveDownDec.IsEnabled = pointEnabled;
            _curveDutyInc.IsEnabled = pointEnabled;
            _curveDutyDec.IsEnabled = pointEnabled;
            _curveRestore.IsEnabled = restoreEnabled;
            _curvePreset.IsEnabled = presetEnabled;
        }

        private void RenderCurveTable(CurveEdit edit)
        {
            _curveGrid.Children.Clear();
            _curveGrid.RowDefinitions.Clear();
            AddCurveHeader();
            int last = LastVisibleRow(edit);
            for (int i = 1; i <= last; i++)
            {
                _curveGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                AddCurveRowLine(i);

                int captured = i;
                Button select = Theme.BarButton(i.ToString(CultureInfo.InvariantCulture),
                    delegate { SelectCurveRow(captured); });
                select.MinWidth = 34;
                select.MinHeight = 22;
                select.Padding = new Thickness(0);
                select.FontSize = 11;
                select.IsEnabled = i < edit.ValidRows && !CurveLocked;
                if (i == _selectedCurveRow) select.Background = Theme.BarHover;
                AutomationProperties.SetAutomationId(select, "Fan.Curve.Row." + i.ToString(CultureInfo.InvariantCulture));
                Grid.SetRow(select, i);
                Grid.SetColumn(select, 0);
                _curveGrid.Children.Add(select);

                AddCurveCell(i, 1, Threshold(edit.Up[i]), Theme.Ink, null);
                AddCurveCell(i, 2, Threshold(edit.Down[i]), Theme.Ink, null);
                AddCurveCell(i, 3, UiState.DutyPercentText(edit.Duty[i]), Theme.Ink, null);
            }
        }

        private void AddCurveRowLine(int row)
        {
            Border line = new Border();
            line.BorderBrush = Theme.Line;
            line.BorderThickness = new Thickness(0, 0, 0, 1);
            Grid.SetRow(line, row);
            Grid.SetColumnSpan(line, 4);
            _curveGrid.Children.Add(line);
        }

        private void RenderCurveEditors(CurveEdit edit)
        {
            bool valid = _selectedCurveRow >= 0 && _selectedCurveRow < edit.ValidRows;
            bool enabled = valid && !CurveLocked && !_applying;
            _curvePointLabel.Text = valid
                ? "第 " + _selectedCurveRow.ToString(CultureInfo.InvariantCulture) + " 点"
                : "—";
            _curveUpValue.Text = valid ? Threshold(edit.Up[_selectedCurveRow]) : "—";
            _curveDownValue.Text = valid ? Threshold(edit.Down[_selectedCurveRow]) : "—";
            _curveDutyValue.Text = valid
                ? UiState.DutyPercentText(edit.Duty[_selectedCurveRow]) : "—";
            SetCurveButtonsEnabled(enabled, !CurveLocked && !_applying, CurvePresetReady);
        }

        private string PresetProblem()
        {
            if (!string.IsNullOrEmpty(_presetError)) return _presetError;
            if (_presetTables.Count != 2) return "未配置推荐预设";
            if (!_fanCurveKnown || !_curveDefaultsKnown) return "自定义曲线状态不可用";

            for (int i = 0; i < _presetTables.Count; i++)
            {
                CurveTable table = _presetTables[i];
                CurveEdit edit = FindEdit(1, table.Type);
                if (!IsPresetCompatible(edit, table)) return "与本机原厂安全下限冲突";
            }
            return null;
        }

        private static bool IsPresetCompatible(CurveEdit edit, CurveTable table)
        {
            if (edit == null || table == null || edit.ValidRows <= 1) return false;
            if (table.Up.Length != 16 || table.Down.Length != 16 || table.Duty.Length != 16) return false;

            CurveEdit check = new CurveEdit();
            check.ValidRows = edit.ValidRows;
            Array.Copy(edit.BaseUp, check.BaseUp, 16);
            Array.Copy(edit.BaseDown, check.BaseDown, 16);
            Array.Copy(edit.BaseDuty, check.BaseDuty, 16);
            Array.Copy(table.Up, check.Up, 16);
            Array.Copy(table.Down, check.Down, 16);
            Array.Copy(table.Duty, check.Duty, 16);

            if (check.Up[0] > check.Up[1] || check.Up[0] > check.BaseUp[0]
                || check.Down[0] != check.BaseDown[0] || check.Duty[0] != check.BaseDuty[0])
            {
                return false;
            }

            for (int r = 1; r < check.ValidRows; r++)
            {
                if (ClampUp(check, r, check.Up[r]) != check.Up[r]
                    || ClampDown(check, r, check.Down[r]) != check.Down[r]
                    || ClampDuty(check, r, check.Duty[r]) != check.Duty[r])
                {
                    return false;
                }
            }

            for (int r = check.ValidRows; r < 16; r++)
            {
                if (check.Up[r] != check.BaseUp[r]
                    || check.Down[r] != check.BaseDown[r]
                    || check.Duty[r] != check.BaseDuty[r])
                {
                    return false;
                }
            }
            return true;
        }

        private static void ApplyPresetTable(CurveEdit edit, CurveTable table)
        {
            Array.Copy(table.Up, edit.Up, 16);
            Array.Copy(table.Down, edit.Down, 16);
            Array.Copy(table.Duty, edit.Duty, 16);
            MarkCurveChanged(edit);
        }

        private static CurveTable ParsePresetTable(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string[] parts = value.Split('|');
            if (parts.Length != 3 || parts[0] != "Performance") return null;
            if (parts[1] != "Cpu" && parts[1] != "Gpu") return null;
            string[] rows = parts[2].Split(';');
            if (rows.Length != 16) return null;

            CurveTable table = new CurveTable();
            table.Mode = 1;
            table.Type = parts[1];
            table.Up = new int[16];
            table.Down = new int[16];
            table.Duty = new int[16];
            for (int i = 0; i < 16; i++)
            {
                string[] cells = rows[i].Split('/');
                if (cells.Length != 3) return null;
                int up, down, duty;
                if (!int.TryParse(cells[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out up)
                    || !int.TryParse(cells[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out down)
                    || !int.TryParse(cells[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out duty))
                {
                    return null;
                }
                table.Up[i] = up;
                table.Down[i] = down;
                table.Duty[i] = duty;
            }
            return table;
        }

        private CurveEdit CurrentEdit()
        {
            return FindEdit(_curveMode, _curveType);
        }

        private CurveEdit FindEdit(int mode, string type)
        {
            for (int i = 0; i < _edits.Count; i++)
            {
                CurveEdit edit = _edits[i];
                if (edit.Mode == mode && edit.Type == type) return edit;
            }
            return null;
        }

        private static CurveTable FindTable(List<CurveTable> tables, int mode, string type)
        {
            for (int i = 0; i < tables.Count; i++)
            {
                CurveTable table = tables[i];
                if (table.Mode == mode && table.Type == type) return table;
            }
            return null;
        }

        // Row 0 is the vendor's zero-duty boundary row and stays hidden, so selection starts at 1.
        private static int FirstValidRow(CurveEdit edit)
        {
            return edit != null && edit.ValidRows > 1 ? 1 : -1;
        }

        // Rows 1..lastVisible are the user-facing curve table; the trailing all-sentinel rows
        // are padding that the vendor table requires but nothing on screen edits.
        private static int LastVisibleRow(CurveEdit edit)
        {
            for (int i = 15; i >= 1; i--)
            {
                if (edit.Up[i] != 255 || edit.Down[i] != 255) return i;
            }
            return 0;
        }

        private void ApplyPoint(CurveEdit edit, int row, bool downHandle, int temp, int duty)
        {
            edit.Duty[row] = ClampDuty(edit, row, duty);
            if (downHandle)
            {
                edit.Down[row] = ClampDown(edit, row, temp);
            }
            else
            {
                edit.Up[row] = ClampUp(edit, row, temp);
                if (row == 1 && edit.Up[0] > edit.Up[1]) edit.Up[0] = edit.Up[1];
            }
            MarkCurveChanged(edit);
        }

        private static int ClampUp(CurveEdit edit, int row, int value)
        {
            int low = 40;
            int high = edit.BaseUp[row];
            // Row 0 is hidden, so the first visible point is not held back by it; ApplyPoint
            // drags the boundary row along to keep the vendor table ordered for Core.
            if (row > 1 && edit.BaseUp[row - 1] != 255 && edit.Up[row - 1] > low) low = edit.Up[row - 1];
            for (int i = row + 1; i < edit.ValidRows; i++)
            {
                if (edit.Up[i] < high) { high = Math.Max(edit.Up[i], low); break; }
            }
            if (value < low) value = low;
            if (value > high) value = high;
            return value;
        }

        private static int ClampDown(CurveEdit edit, int row, int value)
        {
            int low = 0;
            int high = edit.BaseDown[row];
            if (row > 0 && edit.BaseDown[row - 1] != 255 && edit.Down[row - 1] > low) low = edit.Down[row - 1];
            for (int i = row + 1; i < edit.ValidRows; i++)
            {
                if (edit.Down[i] < high) { high = Math.Max(edit.Down[i], low); break; }
            }
            if (value < low) value = low;
            if (value > high) value = high;
            return value;
        }

        // The screen-side curve rule: duty never drops below the previous point and never rises
        // above the next one. The factory tables themselves contain equal neighbours, so equality
        // is allowed; Core keeps its own floor rules and is not changed.
        private static int ClampDuty(CurveEdit edit, int row, int value)
        {
            int floor = (edit.BaseDuty[row] * 4 + 4) / 5;
            if (edit.BaseUp[row] != 255 && edit.BaseUp[row] >= 80) floor = edit.BaseDuty[row];
            if (row > 0 && edit.Duty[row - 1] > floor) floor = edit.Duty[row - 1];
            if (value < floor) value = floor;
            if (row + 1 < edit.ValidRows && value > edit.Duty[row + 1]) value = edit.Duty[row + 1];
            if (value > FanCurveChart.MaxDuty) value = FanCurveChart.MaxDuty;
            return value;
        }

        private static void MarkCurveChanged(CurveEdit edit)
        {
            bool changed = false;
            for (int i = 0; i < 16 && !changed; i++)
            {
                changed = edit.Up[i] != edit.LiveUp[i]
                    || edit.Down[i] != edit.LiveDown[i]
                    || edit.Duty[i] != edit.LiveDuty[i];
            }
            edit.Changed = changed;
        }

        private static string FormatCurve(CurveEdit edit)
        {
            return FormatTable(edit.Mode, edit.Type, edit.Up, edit.Down, edit.Duty);
        }

        private static string FormatTable(int mode, string type, int[] up, int[] down, int[] duty)
        {
            string[] rows = new string[16];
            for (int i = 0; i < 16; i++)
            {
                rows[i] = up[i].ToString(CultureInfo.InvariantCulture) + "/"
                    + down[i].ToString(CultureInfo.InvariantCulture) + "/"
                    + duty[i].ToString(CultureInfo.InvariantCulture);
            }
            return ModeName(mode) + "|" + type + "|" + string.Join(";", rows);
        }

        // Factory baseline curves for the home restore: every mode/fan table written back to the
        // frozen baseline, which Core treats as non-custom and drops from the desired state.
        internal static List<KeyValuePair<string, string>> BaselineWrites(Dictionary<string, object> snapshot)
        {
            List<KeyValuePair<string, string>> writes = new List<KeyValuePair<string, string>>();
            List<CurveTable> baseline = ParseCurveList(snapshot, "fanCurveBaseline");
            for (int mode = 1; mode <= 3; mode++)
            {
                for (int t = 0; t < 2; t++)
                {
                    string type = t == 0 ? "Cpu" : "Gpu";
                    CurveTable table = null;
                    for (int i = 0; i < baseline.Count; i++)
                    {
                        if (baseline[i].Mode == mode && baseline[i].Type == type) { table = baseline[i]; break; }
                    }
                    if (table == null || table.Up.Length < 16 || table.Down.Length < 16 || table.Duty.Length < 16) continue;
                    writes.Add(new KeyValuePair<string, string>("fanCurve",
                        FormatTable(mode, type, table.Up, table.Down, table.Duty)));
                }
            }
            return writes;
        }

        private static string ModeName(int mode)
        {
            if (mode == 2) return "Standard";
            if (mode == 3) return "Quiet";
            return "Performance";
        }

        private static void CopyRows(int[] source, int[] target)
        {
            Array.Clear(target, 0, target.Length);
            if (source == null) return;
            Array.Copy(source, target, Math.Min(source.Length, target.Length));
        }

        private void AddCurveHeader()
        {
            _curveGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddCurveCell(0, 0, "点", Theme.Muted, null);
            AddCurveCell(0, 1, "升温阈值 °C", Theme.Muted, null);
            AddCurveCell(0, 2, "降温阈值 °C", Theme.Muted, null);
            AddCurveCell(0, 3, "风扇转速", Theme.Muted, null);
            AddCurveRowLine(0);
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
            else if (_whisperOn)
            {
                _status.Text = "Whisper 已开启，无法调整风扇曲线";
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
            for (int i = 0; i < _edits.Count; i++)
            {
                CurveEdit edit = _edits[i];
                Array.Copy(edit.LiveUp, edit.Up, 16);
                Array.Copy(edit.LiveDown, edit.Down, 16);
                Array.Copy(edit.LiveDuty, edit.Duty, 16);
                edit.Changed = false;
            }
            RenderRows();
            RenderCurve();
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
            return ParseCurveList(snapshot, "fanCurveDefaults");
        }

        private static List<CurveTable> ParseCurveList(Dictionary<string, object> snapshot, string key)
        {
            List<CurveTable> tables = new List<CurveTable>();
            if (snapshot == null) return tables;
            object value;
            if (!snapshot.TryGetValue(key, out value)) return tables;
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
                table.Custom = ReadBool(map, "custom");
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