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
        private TextBlock _profileSummaryText;
        private Button _profileConfigButton;
        private TextBlock _status;
        private Button _applyButton;
        private ScrollViewer _scroll;

        private List<CurveTable> _curves = new List<CurveTable>();
        private bool _curveDefaultsKnown;
        private List<CurveTable> _effective = new List<CurveTable>();
        private List<CurveTable> _baseline = new List<CurveTable>();
        private bool _fanCurveKnown;
        private List<CurveEdit> _edits = new List<CurveEdit>();
        private int _curveMode = 1;
        private string _curveType = "Cpu";
        private int _selectedCurveRow = -1;
        private StackPanel _curveModeOptions;
        private StackPanel _curveTypeOptions;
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
        private ConfirmPrompt _presetConfirm;

        private Dictionary<string, object> _snapshot;
        private bool _connected;
        private bool _benchmarkOn;
        private bool _whisperOn;
        private bool _applying;
        private bool _hasApplyResult;
        private string _progressText = "";

        public event Action<List<KeyValuePair<string, string>>> ApplyRequested;
        public event Action BackRequested;
        public event Action ProfileConfigRequested;

        public FanPage()
        {
            BuildLayout();
        }

        public FrameworkElement Root { get; private set; }
        public Button ApplyButton { get { return _applyButton; } }
        public bool IsLocked { get { return CurveLocked; } }
        public string StatusText { get { return _status.Text; } }
        public string PowerText { get { return _powerText.Text; } }
        public string RpmText { get { return _rpmText.Text; } }
        public string ProfileSummaryText { get { return _profileSummaryText != null ? _profileSummaryText.Text : ""; } }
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
            _hasApplyResult = false;
            _progressText = "";
            _title.Text = "风扇";
            UpdateInfo();
            UpdateProfileSummary();
            RefreshCurves(true);
            _status.Text = "";
            UpdateStatus();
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
            UpdateInfo();
            UpdateProfileSummary();
            RefreshCurves(false);
            UpdateStatus();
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
            _hasApplyResult = false;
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
            _hasApplyResult = false;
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
            _hasApplyResult = false;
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
            _hasApplyResult = false;
            RenderCurve();
            if (_status != null) UpdateStatus();
        }

        public void SetPresetConfirm(ConfirmPrompt confirm)
        {
            _presetConfirm = confirm;
        }

        public bool ApplyRecommendedPreset()
        {
            if (CurveLocked || _applying || PresetProblem() != null) return false;
            CurveEdit cpuEdit = FindEdit(1, "Cpu");
            CurveEdit gpuEdit = FindEdit(1, "Gpu");
            CurveTable cpuTable = FindTable(_presetTables, 1, "Cpu");
            CurveTable gpuTable = FindTable(_presetTables, 1, "Gpu");
            if (cpuEdit == null || gpuEdit == null || cpuTable == null || gpuTable == null) return false;

            if ((cpuEdit.Changed || gpuEdit.Changed) && _presetConfirm != null)
            {
                string body = "性能档 CPU 或 GPU 风扇曲线已有未应用的手动修改。\n套用推荐预设将覆盖这些修改（仅暂存，仍需点击「应用更改」提交）。";
                if (!_presetConfirm("覆盖未应用的修改", body, "覆盖并套用", "取消"))
                    return false;
            }

            ApplyPresetTable(cpuEdit, cpuTable);
            ApplyPresetTable(gpuEdit, gpuTable);

            _curveMode = 1;
            CurveEdit current = CurrentEdit();
            if (current == null || _selectedCurveRow < 1 || _selectedCurveRow >= current.ValidRows)
                _selectedCurveRow = FirstValidRow(current);

            _hasApplyResult = false;
            RenderCurve();
            UpdateStatus();
            if (!cpuEdit.Changed && !gpuEdit.Changed && PendingChanges().Count == 0)
            {
                _status.Text = "已是推荐预设";
                _hasApplyResult = true;
            }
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
            UpdateProfileSummary();
            string text = "已应用 " + confirmed.ToString(CultureInfo.InvariantCulture) + " 项";
            if (failed > 0) text += "，失败 " + failed.ToString(CultureInfo.InvariantCulture) + " 项";
            if (stopped && !string.IsNullOrEmpty(reason)) text += "；" + reason;
            _status.Text = text;
            _hasApplyResult = true;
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
            header.Margin = new Thickness(0, 0, 0, 10);
            _title = new TextBlock();
            _title.Text = "风扇";
            _title.FontSize = 18;
            _title.FontWeight = FontWeights.Bold;
            _title.Foreground = Theme.Ink;
            _title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_title, Dock.Left);
            header.Children.Add(_title);

            StackPanel headerMeta = new StackPanel();
            headerMeta.Orientation = Orientation.Horizontal;
            headerMeta.VerticalAlignment = VerticalAlignment.Center;

            _powerText = new TextBlock();
            _powerText.FontSize = 11;
            _powerText.Foreground = Theme.Muted;
            _powerText.VerticalAlignment = VerticalAlignment.Center;
            _powerText.Text = "当前电源：未知";
            AutomationProperties.SetAutomationId(_powerText, "Fan.Power");
            headerMeta.Children.Add(_powerText);

            TextBlock dot = new TextBlock();
            dot.Text = "  ·  ";
            dot.FontSize = 11;
            dot.Foreground = Theme.Muted;
            dot.VerticalAlignment = VerticalAlignment.Center;
            headerMeta.Children.Add(dot);

            _rpmText = new TextBlock();
            _rpmText.FontSize = 11;
            _rpmText.Foreground = Theme.Muted;
            _rpmText.VerticalAlignment = VerticalAlignment.Center;
            _rpmText.Text = "风扇转速 —";
            AutomationProperties.SetAutomationId(_rpmText, "Fan.Rpm");
            headerMeta.Children.Add(_rpmText);

            DockPanel.SetDock(headerMeta, Dock.Right);
            header.Children.Add(headerMeta);

            Grid.SetRow(header, 0);
            cardGrid.Children.Add(header);

            _body = new StackPanel();
            _curveNote = new TextBlock();
            _curveNote.FontSize = 11;
            _curveNote.Foreground = Theme.Muted;
            _curveNote.TextWrapping = TextWrapping.Wrap;
            _curveNote.Margin = new Thickness(0, 0, 0, 8);
            AutomationProperties.SetAutomationId(_curveNote, "Fan.Curve.Note");
            BuildProfileSummaryBar();
            BuildCurveSection();

            _scroll = new ScrollViewer();
            _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _scroll.Margin = new Thickness(0, 2, 0, 0);
            Theme.Chrome(_scroll);
            _scroll.Content = _body;
            Grid.SetRow(_scroll, 1);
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

        private void BuildProfileSummaryBar()
        {
            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _profileSummaryText = new TextBlock();
            _profileSummaryText.FontSize = 11;
            _profileSummaryText.Foreground = Theme.Muted;
            _profileSummaryText.TextWrapping = TextWrapping.Wrap;
            _profileSummaryText.VerticalAlignment = VerticalAlignment.Center;
            _profileSummaryText.Text = "档位风扇策略：—";
            AutomationProperties.SetAutomationId(_profileSummaryText, "Fan.ProfileSummary");
            Grid.SetColumn(_profileSummaryText, 0);
            grid.Children.Add(_profileSummaryText);

            _profileConfigButton = Theme.BarButton("修改档位策略 ›", delegate { RequestProfileConfig(); });
            _profileConfigButton.MinWidth = 108;
            _profileConfigButton.MinHeight = 26;
            _profileConfigButton.Padding = new Thickness(10, 2, 10, 2);
            _profileConfigButton.Margin = new Thickness(12, 0, 0, 0);
            _profileConfigButton.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(_profileConfigButton, "Fan.ProfileConfig");
            Grid.SetColumn(_profileConfigButton, 1);
            grid.Children.Add(_profileConfigButton);

            Border bar = Theme.SubtleCard(grid);
            bar.Padding = new Thickness(12, 6, 12, 6);
            bar.Margin = new Thickness(0, 0, 0, 8);
            _body.Children.Add(bar);
        }

        private void BuildCurveSection()
        {
            DockPanel toolbar = new DockPanel();
            toolbar.LastChildFill = false;
            toolbar.Margin = new Thickness(0, 0, 0, 6);

            StackPanel leftControls = new StackPanel();
            leftControls.Orientation = Orientation.Horizontal;
            leftControls.VerticalAlignment = VerticalAlignment.Center;
            _curveModeOptions = AddInlineSelector(leftControls, "档位", 0);
            _curveTypeOptions = AddInlineSelector(leftControls, "风扇", 12);
            DockPanel.SetDock(leftControls, Dock.Left);
            toolbar.Children.Add(leftControls);

            StackPanel rightActions = new StackPanel();
            rightActions.Orientation = Orientation.Horizontal;
            rightActions.VerticalAlignment = VerticalAlignment.Center;

            _curvePreset = Theme.OutlinedButton("性能档推荐预设", delegate { ApplyRecommendedPreset(); });
            _curvePreset.MinWidth = 96;
            _curvePreset.MinHeight = 28;
            _curvePreset.Padding = new Thickness(10, 2, 10, 2);
            _curvePreset.Margin = new Thickness(0, 0, 6, 0);
            AutomationProperties.SetAutomationId(_curvePreset, "Fan.Curve.Preset");
            rightActions.Children.Add(_curvePreset);

            _curveRestore = Theme.OutlinedButton("恢复该表默认", delegate { RestoreCurveTable(); });
            _curveRestore.MinWidth = 96;
            _curveRestore.MinHeight = 28;
            _curveRestore.Padding = new Thickness(10, 2, 10, 2);
            AutomationProperties.SetAutomationId(_curveRestore, "Fan.Curve.Restore");
            rightActions.Children.Add(_curveRestore);

            DockPanel.SetDock(rightActions, Dock.Right);
            toolbar.Children.Add(rightActions);

            _body.Children.Add(toolbar);
            _body.Children.Add(_curveNote);

            Grid pair = new Grid();
            pair.Margin = new Thickness(0, 0, 0, 8);
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
            pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _chart = new FanCurveChart();
            _chart.Height = 260;
            _chart.Margin = new Thickness(0, 0, 14, 0);
            _chart.PointSelected += delegate(int row) { _selectedCurveRow = row; RenderCurve(); };
            _chart.PointDragged += delegate(int row, bool down, int temp, int duty) { DragCurve(row, down, temp, duty); };
            Grid.SetColumn(_chart, 0);
            pair.Children.Add(_chart);

            _curveGrid = new Grid();
            _curveGrid.VerticalAlignment = VerticalAlignment.Top;
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _curveGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_curveGrid, 1);
            pair.Children.Add(_curveGrid);

            _body.Children.Add(pair);
            _body.Children.Add(BuildCurveEditor());
        }

        private Border BuildCurveEditor()
        {
            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _curvePointLabel = new TextBlock();
            _curvePointLabel.FontSize = 12;
            _curvePointLabel.FontWeight = FontWeights.SemiBold;
            _curvePointLabel.Foreground = Theme.Ink;
            _curvePointLabel.MinWidth = 56;
            _curvePointLabel.VerticalAlignment = VerticalAlignment.Center;
            _curvePointLabel.Margin = new Thickness(0, 0, 12, 0);
            _curvePointLabel.Text = "—";
            AutomationProperties.SetAutomationId(_curvePointLabel, "Fan.Curve.Point");
            Grid.SetColumn(_curvePointLabel, 0);
            grid.Children.Add(_curvePointLabel);

            _curveUpDec = AddCurveStepper(grid, 1, "升温阈值", "Fan.Curve.Up", "up", out _curveUpValue);
            _curveDownDec = AddCurveStepper(grid, 2, "降温阈值", "Fan.Curve.Down", "down", out _curveDownValue);
            _curveDutyDec = AddCurveStepper(grid, 3, "风扇转速", "Fan.Curve.Duty", "duty", out _curveDutyValue);

            Border editorCard = Theme.SubtleCard(grid);
            editorCard.Padding = new Thickness(12, 6, 12, 6);
            editorCard.Margin = new Thickness(0);
            return editorCard;
        }

        private Button AddCurveStepper(Grid grid, int column, string title, string idPrefix, string field,
            out TextBlock value)
        {
            StackPanel panel = new StackPanel();
            panel.Orientation = Orientation.Horizontal;
            panel.VerticalAlignment = VerticalAlignment.Center;
            panel.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Margin = new Thickness(4, 0, 4, 0);

            TextBlock label = new TextBlock();
            label.Text = title;
            label.FontSize = 11;
            label.Foreground = Theme.Muted;
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 6, 0);
            panel.Children.Add(label);

            string captured = field;
            Button dec = Theme.OutlinedButton("−", delegate { NudgeCurve(captured, -1); });
            dec.MinWidth = 26;
            dec.MinHeight = 26;
            dec.Padding = new Thickness(0);
            AutomationProperties.SetAutomationId(dec, idPrefix + ".Dec");
            panel.Children.Add(dec);

            value = new TextBlock();
            value.FontSize = 12;
            value.FontFamily = Theme.MonoFont;
            value.Foreground = Theme.Ink;
            value.MinWidth = 40;
            value.TextAlignment = TextAlignment.Center;
            value.VerticalAlignment = VerticalAlignment.Center;
            value.Text = "—";
            AutomationProperties.SetAutomationId(value, idPrefix + ".Value");
            panel.Children.Add(value);

            Button inc = Theme.OutlinedButton("+", delegate { NudgeCurve(captured, 1); });
            inc.MinWidth = 26;
            inc.MinHeight = 26;
            inc.Padding = new Thickness(0);
            AutomationProperties.SetAutomationId(inc, idPrefix + ".Inc");
            panel.Children.Add(inc);

            Grid.SetColumn(panel, column);
            grid.Children.Add(panel);
            if (column == 1) _curveUpInc = inc;
            else if (column == 2) _curveDownInc = inc;
            else _curveDutyInc = inc;
            return dec;
        }

        private static StackPanel AddInlineSelector(StackPanel parent, string label, double leftMargin)
        {
            TextBlock text = new TextBlock();
            text.Text = label;
            text.FontSize = 11;
            text.Foreground = Theme.Muted;
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Margin = new Thickness(leftMargin, 0, 6, 0);
            parent.Children.Add(text);

            StackPanel options = new StackPanel();
            options.Orientation = Orientation.Horizontal;
            options.VerticalAlignment = VerticalAlignment.Center;
            parent.Children.Add(options);
            return options;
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
                delegate(string value)
                {
                    int mode = int.Parse(value, CultureInfo.InvariantCulture);
                    return UiState.FanModeText(mode) + (ModeHasChanges(mode) ? " ·" : "");
                });
            RenderSelector(_curveTypeOptions, new string[] { "Cpu", "Gpu" }, _curveType, "Fan.Curve.Type.",
                delegate(string value) { SelectCurveType(value); },
                delegate(string value)
                {
                    return (value == "Cpu" ? "CPU" : "GPU") + (TableHasChanges(_curveMode, value) ? " ·" : "");
                });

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
                : "拖拽圆点或点选行编辑，纵向调节转速。AC/DC 共用同表，阈值仅可提前，转速不低于前点与原厂下限。";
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
                bool isSelected = i == _selectedCurveRow;
                bool editableRow = i < edit.ValidRows;
                if (isSelected)
                {
                    Border highlight = new Border();
                    highlight.Background = Theme.SurfaceSubtle;
                    Grid.SetRow(highlight, i);
                    Grid.SetColumnSpan(highlight, 4);
                    _curveGrid.Children.Add(highlight);
                }
                AddCurveRowLine(i, false);

                int captured = i;
                Button select = Theme.OutlinedButton(i.ToString(CultureInfo.InvariantCulture),
                    delegate { SelectCurveRow(captured); });
                select.MinWidth = 30;
                select.MinHeight = 22;
                select.Padding = new Thickness(0);
                select.Margin = new Thickness(2, 2, 0, 2);
                select.FontSize = 11;
                select.IsEnabled = editableRow && !CurveLocked;
                Theme.SetOptionSelected(select, isSelected);
                AutomationProperties.SetAutomationId(select, "Fan.Curve.Row." + i.ToString(CultureInfo.InvariantCulture));
                Grid.SetRow(select, i);
                Grid.SetColumn(select, 0);
                _curveGrid.Children.Add(select);

                SolidColorBrush valueBrush = editableRow ? Theme.Ink : Theme.Muted;
                AddCurveCell(i, 1, Threshold(edit.Up[i]), valueBrush, true, null);
                AddCurveCell(i, 2, Threshold(edit.Down[i]), valueBrush, true, null);
                AddCurveCell(i, 3, UiState.DutyPercentText(edit.Duty[i]), valueBrush, true, null);
            }
        }

        private void AddCurveRowLine(int row, bool header)
        {
            Border line = new Border();
            line.BorderBrush = header ? Theme.Line : Theme.LineSubtle;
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

        private bool ModeHasChanges(int mode)
        {
            return TableHasChanges(mode, "Cpu") || TableHasChanges(mode, "Gpu");
        }

        private bool TableHasChanges(int mode, string type)
        {
            CurveEdit edit = FindEdit(mode, type);
            return edit != null && edit.Changed;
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
                int oldUp = edit.Up[row];
                edit.Up[row] = ClampUp(edit, row, temp);
                // Keep the hidden boundary row monotonic while letting row 1 pull it back up
                // toward LiveUp[0] without touching it on duty-only edits or post-restore edits.
                if (row == 1)
                {
                    if (edit.Up[0] > edit.Up[1]) edit.Up[0] = edit.Up[1];
                    else if (edit.Up[1] > oldUp && edit.Up[0] < edit.LiveUp[0])
                        edit.Up[0] = Math.Min(edit.LiveUp[0], edit.Up[1]);
                }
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
            AddCurveCell(0, 0, "点", Theme.Muted, false, null);
            AddCurveCell(0, 1, "升温 °C", Theme.Muted, false, null);
            AddCurveCell(0, 2, "降温 °C", Theme.Muted, false, null);
            AddCurveCell(0, 3, "转速", Theme.Muted, false, null);
            AddCurveRowLine(0, true);
        }

        private void AddCurveCell(int row, int column, string text, SolidColorBrush brush, bool numeric, string automationId)
        {
            TextBlock block = new TextBlock();
            block.Text = text;
            block.FontSize = 11;
            block.Foreground = brush;
            block.VerticalAlignment = VerticalAlignment.Center;
            if (numeric)
            {
                block.FontFamily = Theme.MonoFont;
                block.TextAlignment = TextAlignment.Right;
                block.Margin = new Thickness(0, 2, 8, 2);
            }
            else
            {
                block.TextAlignment = column == 0 ? TextAlignment.Center : TextAlignment.Right;
                block.Margin = column == 0 ? new Thickness(2, 2, 0, 4) : new Thickness(0, 2, 8, 4);
            }
            if (automationId != null) AutomationProperties.SetAutomationId(block, automationId);
            Grid.SetRow(block, row);
            Grid.SetColumn(block, column);
            _curveGrid.Children.Add(block);
        }

        private static void RenderSelector(StackPanel panel, string[] values, string selected, string idPrefix,
            Action<string> select, Func<string, string> label)
        {
            panel.Children.Clear();
            for (int i = 0; i < values.Length; i++)
            {
                string value = values[i];
                Button option = Theme.OptionButton(label(value), delegate { select(value); });
                option.MinWidth = 52;
                option.MinHeight = 28;
                option.Padding = new Thickness(10, 2, 10, 2);
                option.Margin = new Thickness(0, 0, i == values.Length - 1 ? 0 : 6, 0);
                Theme.SetOptionSelected(option, value == selected);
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

        private void UpdateProfileSummary()
        {
            if (_profileSummaryText == null || _profileConfigButton == null) return;
            _profileConfigButton.IsEnabled = _connected && !_applying;

            object profilesValue;
            IList profiles = _snapshot != null && _snapshot.TryGetValue("profiles", out profilesValue)
                ? profilesValue as IList
                : null;
            if (profiles == null || profiles.Count == 0)
            {
                _profileSummaryText.Text = _connected ? "档位风扇策略：暂不可用" : "档位风扇策略：控制服务未连接";
                return;
            }

            bool powerKnown = _snapshot != null && UiState.GetBool(_snapshot, "powerKnown");
            bool pluggedIn = _snapshot != null && UiState.GetBool(_snapshot, "powerPluggedIn");
            List<string> parts = new List<string>();
            for (int i = 0; i < profiles.Count; i++)
            {
                Dictionary<string, object> map = profiles[i] as Dictionary<string, object>;
                if (map == null) continue;
                string index = Convert.ToString(map.ContainsKey("index") ? map["index"] : "", CultureInfo.InvariantCulture);
                Dictionary<string, object> ac = map.ContainsKey("ac") ? map["ac"] as Dictionary<string, object> : null;
                Dictionary<string, object> dc = map.ContainsKey("dc") ? map["dc"] as Dictionary<string, object> : null;
                if (index.Length == 0 || ac == null || dc == null) continue;
                int acFan = ReadInt(ac, "fanMode");
                int dcFan = ReadInt(dc, "fanMode");
                if (powerKnown)
                {
                    int activeFan = pluggedIn ? acFan : dcFan;
                    parts.Add(UiState.ProfileText(index) + "：" + UiState.FanModeText(activeFan));
                }
                else
                {
                    parts.Add(UiState.ProfileText(index) + "：" + UiState.FanModeText(acFan) + "/" + UiState.FanModeText(dcFan));
                }
            }

            if (parts.Count == 0)
            {
                _profileSummaryText.Text = _connected ? "档位风扇策略：暂不可用" : "档位风扇策略：控制服务未连接";
                return;
            }

            if (powerKnown)
            {
                _profileSummaryText.Text = "档位风扇策略（" + (pluggedIn ? "外接电源" : "电池") + "）："
                    + string.Join(" · ", parts.ToArray());
            }
            else
            {
                _profileSummaryText.Text = "档位风扇策略（外接/电池）："
                    + string.Join(" · ", parts.ToArray());
            }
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
            _applyButton.IsEnabled = !CurveLocked && pending > 0;
            if (!_connected)
            {
                _hasApplyResult = false;
                _status.Text = "控制服务未连接";
            }
            else if (_benchmarkOn || _whisperOn || !_curveDefaultsKnown || !_fanCurveKnown)
            {
                _hasApplyResult = false;
                _status.Text = "当前不可调整风扇曲线";
            }
            else if (pending > 0)
            {
                _hasApplyResult = false;
                _status.Text = "有 " + pending.ToString(CultureInfo.InvariantCulture) + " 项未应用";
            }
            else if (!_hasApplyResult)
            {
                _status.Text = "调整后点击应用更改";
            }
        }

        private void Apply()
        {
            if (_applying || CurveLocked) return;
            List<KeyValuePair<string, string>> changes = PendingChanges();
            if (changes.Count == 0) return;

            _applying = true;
            _hasApplyResult = false;
            _progressText = "正在应用…";
            _status.Text = _progressText;
            _applyButton.IsEnabled = false;
            UpdateProfileSummary();
            Action<List<KeyValuePair<string, string>>> handler = ApplyRequested;
            if (handler != null) handler(changes);
        }

        private void ClearStaged()
        {
            for (int i = 0; i < _edits.Count; i++)
            {
                CurveEdit edit = _edits[i];
                Array.Copy(edit.LiveUp, edit.Up, 16);
                Array.Copy(edit.LiveDown, edit.Down, 16);
                Array.Copy(edit.LiveDuty, edit.Duty, 16);
                edit.Changed = false;
            }
            RenderCurve();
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

        private void RequestProfileConfig()
        {
            Action handler = ProfileConfigRequested;
            if (handler != null) handler();
        }
    }
}