using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NUCFix.Ui
{
    // Temperature-to-duty plot for one fan mode table. Points carry two handles: the filled disc
    // moves the up threshold, the hollow disc moves the down threshold; both share the row duty,
    // so dragging vertically edits duty. The page owns the clamping and hands the result back.
    internal sealed class FanCurveChart : FrameworkElement
    {
        public const int MinTemp = 40;
        public const int MaxTemp = 100;
        public const int MinDuty = 0;
        public const int MaxDuty = 200;
        public const int RowCount = 16;

        private const double LeftMargin = 36;
        private const double RightMargin = 14;
        private const double TopMargin = 12;
        private const double BottomMargin = 22;
        private const double HitRadius = 9;

        private readonly int[] _up = new int[RowCount];
        private readonly int[] _down = new int[RowCount];
        private readonly int[] _duty = new int[RowCount];
        private readonly int[] _baseUp = new int[RowCount];
        private readonly int[] _baseDown = new int[RowCount];
        private readonly int[] _baseDuty = new int[RowCount];
        private int _validRows;
        private int _firstRow;
        private int _selected = -1;
        private int _dragRow = -1;
        private bool _dragDown;
        private bool _enabled = true;

        public event Action<int> PointSelected;
        public event Action<int, bool, int, int> PointDragged;

        public FanCurveChart()
        {
            // OnRender rebuilds pens from the Theme brushes, but a brush color change does not
            // invalidate the element on its own.
            Theme.Changed += delegate { InvalidateVisual(); };
        }

        public void SetCurve(int[] up, int[] down, int[] duty,
            int[] baseUp, int[] baseDown, int[] baseDuty, int validRows, int firstRow, int selected)
        {
            Copy(up, _up);
            Copy(down, _down);
            Copy(duty, _duty);
            Copy(baseUp, _baseUp);
            Copy(baseDown, _baseDown);
            Copy(baseDuty, _baseDuty);
            _validRows = Math.Max(0, Math.Min(RowCount, validRows));
            _firstRow = Math.Max(0, Math.Min(_validRows, firstRow));
            _selected = selected;
            InvalidateVisual();
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            InvalidateVisual();
        }

        public void SetSelected(int row)
        {
            _selected = row;
            InvalidateVisual();
        }

        public static double XForTemp(int temp, double width)
        {
            if (temp < MinTemp) temp = MinTemp;
            if (temp > MaxTemp) temp = MaxTemp;
            double span = width - LeftMargin - RightMargin;
            if (span < 1) span = 1;
            return LeftMargin + span * (temp - MinTemp) / (MaxTemp - MinTemp);
        }

        public static int TempForX(double x, double width)
        {
            double span = width - LeftMargin - RightMargin;
            if (span < 1) span = 1;
            double value = MinTemp + (x - LeftMargin) * (MaxTemp - MinTemp) / span;
            int temp = (int)Math.Round(value);
            if (temp < MinTemp) temp = MinTemp;
            if (temp > MaxTemp) temp = MaxTemp;
            return temp;
        }

        public static double YForDuty(int duty, double height)
        {
            if (duty < MinDuty) duty = MinDuty;
            if (duty > MaxDuty) duty = MaxDuty;
            double span = height - TopMargin - BottomMargin;
            if (span < 1) span = 1;
            return TopMargin + span * (MaxDuty - duty) / (MaxDuty - MinDuty);
        }

        public static int DutyForY(double y, double height)
        {
            double span = height - TopMargin - BottomMargin;
            if (span < 1) span = 1;
            double value = MaxDuty - (y - TopMargin) * (MaxDuty - MinDuty) / span;
            int duty = (int)Math.Round(value);
            if (duty < MinDuty) duty = MinDuty;
            if (duty > MaxDuty) duty = MaxDuty;
            return duty;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double width = ActualWidth;
            double height = ActualHeight;
            if (width < 80 || height < 60) return;

            if (!_enabled) dc.PushOpacity(0.45);

            Pen grid = new Pen(Theme.Line, 1);
            Pen axis = new Pen(Theme.Muted, 1);
            Pen baseline = new Pen(Theme.Line, 1);
            baseline.DashStyle = DashStyles.Dash;
            Pen curve = new Pen(Theme.Ink, 1.6);

            for (int duty = MinDuty; duty <= MaxDuty; duty += 50)
            {
                double y = YForDuty(duty, height);
                dc.DrawLine(grid, new Point(LeftMargin, y), new Point(width - RightMargin, y));
                DrawText(dc, UiState.DutyPercentText(duty),
                    new Point(2, y - 6), Theme.Muted, 9);
            }

            for (int temp = MinTemp; temp <= MaxTemp; temp += 10)
            {
                double x = XForTemp(temp, width);
                dc.DrawLine(grid, new Point(x, TopMargin), new Point(x, height - BottomMargin));
                if ((temp - MinTemp) % 20 == 0)
                {
                    DrawText(dc, temp.ToString(CultureInfo.InvariantCulture) + "°",
                        new Point(x - 8, height - BottomMargin + 3), Theme.Muted, 9);
                }
            }

            Point origin = new Point(LeftMargin, height - BottomMargin);
            dc.DrawLine(axis, origin, new Point(width - RightMargin, origin.Y));
            dc.DrawLine(axis, origin, new Point(LeftMargin, TopMargin));

            DrawSeries(dc, baseline, _baseUp, _baseDuty);
            DrawSeries(dc, curve, _up, _duty);

            for (int row = _firstRow; row < _validRows; row++)
            {
                double upX = XForTemp(_up[row], width);
                double downX = XForTemp(_down[row], width);
                double y = YForDuty(_duty[row], height);
                bool selected = row == _selected;
                double radius = selected ? 5.5 : 4;

                dc.DrawEllipse(Theme.Green, new Pen(Theme.White, selected ? 2 : 1),
                    new Point(upX, y), radius, radius);
                dc.DrawEllipse(Theme.White, new Pen(Theme.Amber, selected ? 2.2 : 1.6),
                    new Point(downX, y), radius, radius);

                if (selected)
                {
                    DrawText(dc, "#" + row.ToString(CultureInfo.InvariantCulture) + " "
                        + _up[row].ToString(CultureInfo.InvariantCulture) + "°C/"
                        + UiState.DutyPercentText(_duty[row]),
                        new Point(upX + 7, y - 16), Theme.Ink, 10);
                }
            }

            if (!_enabled) dc.Pop();
        }

        private void DrawSeries(DrawingContext dc, Pen pen, int[] temps, int[] duty)
        {
            int count = _firstRow;
            while (count < RowCount && temps[count] <= MaxTemp) count++;
            if (count - _firstRow < 2) return;
            for (int i = _firstRow + 1; i < count; i++)
            {
                dc.DrawLine(pen,
                    new Point(XForTemp(temps[i - 1], ActualWidth), YForDuty(duty[i - 1], ActualHeight)),
                    new Point(XForTemp(temps[i], ActualWidth), YForDuty(duty[i], ActualHeight)));
            }
        }

        private void DrawText(DrawingContext dc, string text, Point origin, Brush brush, double size)
        {
            // The overload without a pixels-per-dip is obsolete; the scale comes from this
            // visual's place in the tree.
            FormattedText formatted = new FormattedText(text, CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface(Theme.UiFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(formatted, origin);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!_enabled) return;

            Point position = e.GetPosition(this);
            bool down;
            int row = HitRow(position, out down);
            if (row < 0) return;

            _dragRow = row;
            _dragDown = down;
            _selected = row;
            CaptureMouse();
            e.Handled = true;
            InvalidateVisual();

            Action<int> handler = PointSelected;
            if (handler != null) handler(row);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragRow < 0 || !_enabled) return;

            Point position = e.GetPosition(this);
            int temp = TempForX(position.X, ActualWidth);
            int duty = DutyForY(position.Y, ActualHeight);

            Action<int, bool, int, int> handler = PointDragged;
            if (handler != null) handler(_dragRow, _dragDown, temp, duty);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_dragRow < 0) return;
            _dragRow = -1;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        private int HitRow(Point position, out bool down)
        {
            down = false;
            int bestRow = -1;
            double best = HitRadius;
            for (int row = _firstRow; row < _validRows; row++)
            {
                Point up = new Point(XForTemp(_up[row], ActualWidth), YForDuty(_duty[row], ActualHeight));
                double distance = (position - up).Length;
                if (distance <= best)
                {
                    best = distance;
                    bestRow = row;
                    down = false;
                }

                Point downPoint = new Point(XForTemp(_down[row], ActualWidth), YForDuty(_duty[row], ActualHeight));
                distance = (position - downPoint).Length;
                if (distance < best)
                {
                    best = distance;
                    bestRow = row;
                    down = true;
                }
            }
            return bestRow;
        }

        private static void Copy(int[] source, int[] target)
        {
            Array.Clear(target, 0, target.Length);
            if (source == null) return;
            Array.Copy(source, target, Math.Min(source.Length, target.Length));
        }
    }
}
