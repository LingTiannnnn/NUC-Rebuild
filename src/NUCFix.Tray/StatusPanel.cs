using System;
using System.Drawing;
using System.Windows.Forms;

namespace NUCFix.Tray
{
    // Borderless popup above the notification area: two titled halves, four rows each. It is
    // filled after the probes return and closes the moment it loses focus.
    internal sealed class StatusPanel : Form
    {
        private static readonly string[] DeviceLabels =
            { "性能模式", "风扇调度", "被动散热", "充电上限" };
        private static readonly string[] BackendLabels =
            { "Uniwill Service", "Uniwill Console", "Core Service", "OSD Service" };
        private static readonly string[] ValueSamples =
        {
            "读取中…", "运行中", "已屏蔽", "未启用", "出错",
            "狂暴", "性能", "平衡", "省电", "满速", "标准", "静音",
            "开启", "关闭", "100%", "80%"
        };

        private const int RefHeaderHeight = 26;
        private const int RefRowHeight = 24;
        private const int RefGap = 0;
        private const int RefTextInset = 10;
        private const int RefLabelSlack = 6;
        private const int DeadlineMs = 2500;

        private readonly TrayPalette _palette;
        private readonly float _scale;
        private readonly Label[] _deviceValues = new Label[4];
        private readonly Label[] _backendValues = new Label[4];
        private readonly bool[] _deviceFilled = new bool[4];
        private readonly bool[] _backendFilled = new bool[4];
        private readonly Timer _deadline;
        private readonly Font _baseFont;
        private readonly Font _boldFont;
        private int _labelWidth;
        private int _headerHeight;
        private int _rowBlock;
        private int _gap;
        private volatile bool _closed;

        public StatusPanel(TrayPalette palette)
        {
            _palette = palette;
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero))
                _scale = screen.DpiX / 96f;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            ShowIcon = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = palette.Card;
            DoubleBuffered = true;

            Font baseFont = SystemFonts.MessageBoxFont;
            _baseFont = baseFont;
            _boldFont = new Font(baseFont, FontStyle.Bold);

            // Label text must stay on one line; the column and the card width come from the
            // measured glyphs, with the right inset equal to the left one.
            int textInset = S(RefTextInset);
            int measuredLabel = 0;
            foreach (string label in DeviceLabels)
                measuredLabel = Math.Max(measuredLabel, MeasureText(label, baseFont));
            foreach (string label in BackendLabels)
                measuredLabel = Math.Max(measuredLabel, MeasureText(label, baseFont));
            int measuredValue = 0;
            foreach (string sample in ValueSamples)
                measuredValue = Math.Max(measuredValue, MeasureText(sample, baseFont));

            _labelWidth = textInset + measuredLabel + S(RefLabelSlack);
            int valueWidth = textInset + measuredValue + textInset;
            int width = S(2) + _labelWidth + valueWidth;

            _headerHeight = S(RefHeaderHeight);
            _rowBlock = S(RefRowHeight) * 4;
            _gap = S(RefGap);
            ClientSize = new Size(width, _headerHeight * 2 + _rowBlock * 2 + _gap + S(2));

            int y = S(1);
            AddHeader("设备状态", y, width, _headerHeight);
            y += _headerHeight;
            AddRows(DeviceLabels, _deviceValues, y, width);
            y += _rowBlock + _gap;
            AddHeader("后端服务状态", y, width, _headerHeight);
            y += _headerHeight;
            AddRows(BackendLabels, _backendValues, y, width);

            _deadline = new Timer();
            _deadline.Interval = DeadlineMs;
            _deadline.Tick += OnDeadline;
            Deactivate += delegate { Close(); };
        }

        public void PostDevice(TrayDeviceState state)
        {
            Post(delegate { ApplyDevice(state); });
        }

        public void PostBackend(int index, TrayRow row)
        {
            Post(delegate
            {
                if (index < 0 || index >= _backendValues.Length) return;
                SetRow(_backendValues, _backendFilled, index, row);
            });
        }

        public void PlaceNearCursor()
        {
            Point cursor = Cursor.Position;
            Rectangle work = Screen.FromPoint(cursor).WorkingArea;
            int x = cursor.X - Width / 2;
            int y = cursor.Y - Height - S(12);
            if (y < work.Top + S(4)) y = cursor.Y + S(12);
            x = Math.Max(work.Left + S(4), Math.Min(x, work.Right - Width - S(4)));
            y = Math.Max(work.Top + S(4), Math.Min(y, work.Bottom - Height - S(4)));
            Location = new Point(x, y);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            UiActivation.EnsureForeground(Handle);
            _deadline.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _closed = true;
            _deadline.Stop();
            _deadline.Dispose();
            _boldFont.Dispose();
            base.OnFormClosed(e);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW: keep it out of Alt+Tab
                parameters.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return parameters;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen border = new Pen(_palette.Line, S(1)))
            {
                Rectangle outline = new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
                e.Graphics.DrawRectangle(border, outline);
            }
        }

        private void AddHeader(string text, int y, int width, int height)
        {
            Label label = new Label();
            label.AutoSize = false;
            label.Text = text;
            label.BackColor = _palette.Header;
            label.ForeColor = _palette.HeaderInk;
            label.Font = _boldFont;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.Padding = new Padding(S(RefTextInset), 0, 0, 0);
            label.Bounds = new Rectangle(S(1), y, width - S(2), height);
            Controls.Add(label);
        }

        private void AddRows(string[] labels, Label[] values, int y, int width)
        {
            int rowHeight = S(RefRowHeight);
            int labelWidth = _labelWidth;
            for (int i = 0; i < labels.Length; i++)
            {
                Label name = MakeRowLabel(labels[i], _palette.Muted);
                name.Bounds = new Rectangle(S(1), y + i * rowHeight, labelWidth, rowHeight);

                Label value = MakeRowLabel("读取中…", _palette.Muted);
                value.Bounds = new Rectangle(S(1) + labelWidth, y + i * rowHeight,
                    width - labelWidth - S(2), rowHeight);
                values[i] = value;
            }
        }

        private Label MakeRowLabel(string text, Color color)
        {
            Label label = new Label();
            label.AutoSize = false;
            label.Text = text;
            label.BackColor = _palette.Card;
            label.ForeColor = color;
            label.Font = _baseFont;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.AutoEllipsis = true;
            label.UseCompatibleTextRendering = false;
            label.Padding = new Padding(S(RefTextInset), 0, 0, 0);
            Controls.Add(label);
            return label;
        }

        private void ApplyDevice(TrayDeviceState state)
        {
            if (state == null) state = TrayDeviceState.Unknown;
            SetRow(_deviceValues, _deviceFilled, 0, state.Profile);
            SetRow(_deviceValues, _deviceFilled, 1, state.Fan);
            SetRow(_deviceValues, _deviceFilled, 2, state.Passive);
            SetRow(_deviceValues, _deviceFilled, 3, state.Charge);
        }

        private void SetRow(Label[] values, bool[] filled, int index, TrayRow row)
        {
            if (index < 0 || index >= values.Length || values[index] == null) return;
            values[index].Text = row.Text;
            values[index].ForeColor = _palette.For(row.Role);
            filled[index] = true;
        }

        private void OnDeadline(object sender, EventArgs e)
        {
            _deadline.Stop();
            for (int i = 0; i < _deviceValues.Length; i++)
            {
                if (!_deviceFilled[i]) SetRow(_deviceValues, _deviceFilled, i, TrayRow.Unknown);
                if (!_backendFilled[i]) SetRow(_backendValues, _backendFilled, i, TrayRow.Unknown);
            }
        }

        private void Post(Action action)
        {
            if (_closed || IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke(action);
                else action();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private int S(int value)
        {
            return (int)Math.Round(value * _scale);
        }

        private static int MeasureText(string text, Font font)
        {
            Size size = TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            return size.Width;
        }
    }
}
