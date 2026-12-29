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

        private const double LeftMargin = 40;
        private const double RightMargin = 14;
        private const double TopMargin = 24;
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
        private readonly Action _themeChanged;
        private bool _themeSubscribed;

        public event Action<int> PointSelected;
        public event Action<int, bool, int, int> PointDragged;

        public FanCurveChart()
        {
            // OnRender rebuilds pens from the Theme brushes, but a brush color change does not
            // invalidate the element on its own. Subscribe only while loaded so the static
            // Theme.Changed event never pins a closed window in resident mode.
            _themeChanged = delegate { InvalidateVisual(); };
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!_themeSubscribed)
            {
                Theme.Changed += _themeChanged;
                _themeSubscribed = true;
            }
            InvalidateVisual();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            if (_themeSubscribed)
            {
                Theme.Changed -= _themeChanged;
                _themeSubscribed = false;
            }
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
            if (!enabled)
            {
                _dragRow = -1;
                if (IsMouseCaptured) ReleaseMouseCapture();
            }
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

            Pen grid = new Pen(Theme.LineSubtle, 1);
            Pen frame = new Pen(Theme.Line, 1);
            Pen axis = new Pen(Theme.Muted, 1);
            Pen baseline = new Pen(Theme.Muted, 1);
            baseline.DashStyle = DashStyles.Dash;
            Pen link = new Pen(Theme.Muted, 1);
            link.DashStyle = DashStyles.Dot;
            Pen curve = new Pen(Theme.Accent, 1.8);

            Rect plotRect = new Rect(LeftMargin, TopMargin,
                Math.Max(1, width - LeftMargin - RightMargin),
                Math.Max(1, height - TopMargin - BottomMargin));
            dc.DrawRectangle(Theme.SurfaceSubtle, frame, plotRect);

            DrawLegend(dc, width);

            for (int duty = MinDuty; duty <= MaxDuty; duty += 50)
            {
                double y = YForDuty(duty, height);
                if (duty > MinDuty && duty < MaxDuty)
                    dc.DrawLine(grid, new Point(LeftMargin, y), new Point(width - RightMargin, y));
                FormattedText yLabel = MakeText(UiState.DutyPercentText(duty), Theme.Muted, 10);
                dc.DrawText(yLabel, new Point(Math.Max(0, LeftMargin - yLabel.Width - 6), y - yLabel.Height / 2));
            }

            for (int temp = MinTemp; temp <= MaxTemp; temp += 10)
            {
                double x = XForTemp(temp, width);
                if (temp > MinTemp && temp < MaxTemp)
                    dc.DrawLine(grid, new Point(x, TopMargin), new Point(x, height - BottomMargin));
                if ((temp - MinTemp) % 20 == 0)
                {
                    FormattedText xLabel = MakeText(temp.ToString(CultureInfo.InvariantCulture) + "°", Theme.Muted, 10);
                    dc.DrawText(xLabel, new Point(x - xLabel.Width / 2, height - BottomMargin + 3));
                }
            }

            Point origin = new Point(LeftMargin, height - BottomMargin);
            dc.DrawLine(axis, origin, new Point(width - RightMargin, origin.Y));
            dc.DrawLine(axis, origin, new Point(LeftMargin, TopMargin));

            dc.PushOpacity(0.55);
            DrawSeries(dc, baseline, _baseUp, _baseDuty);
            dc.Pop();
            DrawSeries(dc, curve, _up, _duty);

            for (int row = _firstRow; row < _validRows; row++)
            {
                double upX = XForTemp(_up[row], width);
                double downX = XForTemp(_down[row], width);
                double y = YForDuty(_duty[row], height);
                bool selected = row == _selected;
                double radius = selected ? 5.5 : 4;

                if (Math.Abs(upX - downX) > 2)
                {
                    dc.PushOpacity(selected ? 0.85 : 0.45);
                    dc.DrawLine(link, new Point(downX, y), new Point(upX, y));
                    dc.Pop();
                }

                dc.DrawEllipse(Theme.Green, new Pen(Theme.White, selected ? 2 : 1),
                    new Point(upX, y), radius, radius);
                dc.DrawEllipse(Theme.White, new Pen(Theme.Amber, selected ? 2.2 : 1.6),
                    new Point(downX, y), radius, radius);
            }

            if (_selected >= _firstRow && _selected < _validRows)
            {
                DrawSelectedLabel(dc, _selected, width, height);
            }

            if (!_enabled) dc.Pop();
        }

        private void DrawLegend(DrawingContext dc, double width)
        {
            double y = 10;
            double x = LeftMargin;

            dc.DrawEllipse(Theme.Green, new Pen(Theme.White, 1), new Point(x + 4, y), 3.5, 3.5);
            FormattedText upText = MakeText("升温", Theme.Muted, 10);
            dc.DrawText(upText, new Point(x + 11, y - upText.Height / 2));
            x += 11 + upText.Width + 12;

            dc.DrawEllipse(Theme.White, new Pen(Theme.Amber, 1.5), new Point(x + 4, y), 3.5, 3.5);
            FormattedText downText = MakeText("降温", Theme.Muted, 10);
            dc.DrawText(downText, new Point(x + 11, y - downText.Height / 2));
            x += 11 + downText.Width + 12;

            Pen basePen = new Pen(Theme.Muted, 1.2);
            basePen.DashStyle = DashStyles.Dash;
            dc.PushOpacity(0.65);
            dc.DrawLine(basePen, new Point(x, y), new Point(x + 14, y));
            dc.Pop();
            FormattedText baseText = MakeText("原厂", Theme.Muted, 10);
            dc.DrawText(baseText, new Point(x + 18, y - baseText.Height / 2));
            x += 18 + baseText.Width + 12;

            if (x + 42 <= width - RightMargin)
            {
                Pen curPen = new Pen(Theme.Accent, 1.8);
                dc.DrawLine(curPen, new Point(x, y), new Point(x + 14, y));
                FormattedText curText = MakeText("当前", Theme.Muted, 10);
                dc.DrawText(curText, new Point(x + 18, y - curText.Height / 2));
            }
        }

        private void DrawSelectedLabel(DrawingContext dc, int row, double width, double height)
        {
            string text = "#" + row.ToString(CultureInfo.InvariantCulture) + " "
                + _up[row].ToString(CultureInfo.InvariantCulture) + "°C/"
                + UiState.DutyPercentText(_duty[row]);
            FormattedText formatted = MakeText(text, Theme.Ink, 10);
            double padX = 3;
            double padY = 1;
            double boxW = formatted.Width + padX * 2;
            double boxH = formatted.Height + padY * 2;
            double upX = XForTemp(_up[row], width);
            double y = YForDuty(_duty[row], height);

            Point[] candidates = new Point[]
            {
                new Point(upX + 8, y + 6),
                new Point(upX - boxW - 8, y - boxH - 4),
                new Point(upX - boxW / 2, y - boxH - 9),
                new Point(upX + 8, y - boxH - 4),
                new Point(upX - boxW - 8, y + 6),
                new Point(upX - boxW / 2, y + 9)
            };

            double minX = LeftMargin + 2;
            double maxX = Math.Max(minX, width - RightMargin - boxW - 2);
            double minY = TopMargin + 2;
            double maxY = Math.Max(minY, height - BottomMargin - boxH - 2);

            Rect bestRect = new Rect(Clamp(candidates[0].X, minX, maxX), Clamp(candidates[0].Y, minY, maxY), boxW, boxH);
            double bestScore = double.MaxValue;
            for (int i = 0; i < candidates.Length; i++)
            {
                double x = Clamp(candidates[i].X, minX, maxX);
                double top = Clamp(candidates[i].Y, minY, maxY);
                Rect rect = new Rect(x, top, boxW, boxH);
                // Prefer unobstructed spots; add a tiny order bias so stable candidates win ties.
                double score = LabelCollisionScore(rect, width, height) + i * 0.01;
                if (x != candidates[i].X || top != candidates[i].Y) score += 2.0;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestRect = rect;
                }
            }

            dc.DrawRectangle(Theme.White, null, bestRect);
            dc.DrawText(formatted, new Point(bestRect.Left + padX, bestRect.Top + padY));
        }

        private double LabelCollisionScore(Rect rect, double width, double height)
        {
            double score = 0;
            const double dotPad = 7;
            for (int row = _firstRow; row < _validRows; row++)
            {
                double py = YForDuty(_duty[row], height);
                if (PointHitsRect(XForTemp(_up[row], width), py, rect, dotPad)) score += 100;
                if (PointHitsRect(XForTemp(_down[row], width), py, rect, dotPad)) score += 60;
            }
            int count = _firstRow;
            while (count < RowCount && _up[count] <= MaxTemp) count++;
            for (int i = _firstRow + 1; i < count; i++)
            {
                Point a = new Point(XForTemp(_up[i - 1], width), YForDuty(_duty[i - 1], height));
                Point b = new Point(XForTemp(_up[i], width), YForDuty(_duty[i], height));
                if (SegmentHitsRect(a, b, rect)) score += 20;
            }
            return score;
        }

        private static bool PointHitsRect(double px, double py, Rect rect, double pad)
        {
            return px >= rect.Left - pad && px <= rect.Right + pad
                && py >= rect.Top - pad && py <= rect.Bottom + pad;
        }

        private static bool SegmentHitsRect(Point a, Point b, Rect rect)
        {
            for (int s = 0; s <= 6; s++)
            {
                double t = s / 6.0;
                double x = a.X + (b.X - a.X) * t;
                double y = a.Y + (b.Y - a.Y) * t;
                if (PointHitsRect(x, y, rect, 2)) return true;
            }
            return false;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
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

        private FormattedText MakeText(string text, Brush brush, double size)
        {
            // The overload without a pixels-per-dip is obsolete; the scale comes from this
            // visual's place in the tree.
            return new FormattedText(text, CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface(Theme.UiFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        private void DrawText(DrawingContext dc, string text, Point origin, Brush brush, double size)
        {
            dc.DrawText(MakeText(text, brush, size), origin);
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
            if (!CaptureMouse()) _dragRow = -1;
            e.Handled = true;
            InvalidateVisual();

            Action<int> handler = PointSelected;
            if (handler != null) handler(row);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            _dragRow = -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragRow < 0 || !_enabled) return;
            if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed)
            {
                _dragRow = -1;
                if (IsMouseCaptured) ReleaseMouseCapture();
                return;
            }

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
