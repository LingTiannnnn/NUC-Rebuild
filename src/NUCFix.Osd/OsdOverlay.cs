using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NUCFix.Osd
{
    // A toast that must never take focus: the user is usually mid-game or mid-typing when a
    // hotkey fires. ShowActivated=false alone is not enough, so the extended window styles are
    // applied before the first show and the window is only ever hidden, never closed.
    internal sealed class OsdOverlay : Window
    {
        public const int HideDelayMs = 1500;
        public const int FadeMs = 200;
        public const double PanelWidth = 180;
        public const double PanelHeight = 38;
        public const double RowGap = 6;
        // Whole device pixels at the standard scalings (100/125/150/175%), so a settled history
        // row is not resampled onto a half pixel.
        public const double RowPitch = PanelHeight + RowGap;
        public const double HistoryOpacity = 0.3;
        public const int NonActivatingExStyles = 0x080000A0; // NOACTIVATE | TOOLWINDOW | TRANSPARENT

        private const int GwlExStyle = -20;
        private const double BottomMargin = 28;
        // Three rows: the current toast, the one it pushed up, and the travel of the row leaving.
        private const double WindowHeight = PanelHeight + RowPitch * 2;

        internal enum RowRole
        {
            Current,
            History,
            Retiring
        }

        internal struct RowView
        {
            public string Text;
            public RowRole Role;
            public int Slot;
            public double Opacity;
            public int DueMs;
        }

        // One toast on screen. DueMs is fixed when the toast is presented: a newer toast pushes
        // this row up but neither extends nor shortens its stay. GoneMs only counts once the row
        // is retiring.
        private sealed class Toast
        {
            public Border Panel;
            public TranslateTransform Move;
            public TextBlock Label;
            public RowRole Role;
            public int Slot;
            public double Opacity;
            public int DueMs;
            public int GoneMs;
        }

        private readonly Canvas _stack;
        private readonly List<Toast> _toasts = new List<Toast>(); // oldest first
        private readonly DispatcherTimer _sweep;
        private Border _warmupPanel;
        private DispatcherTimer _warmupTimer;
        private bool _warmed;
        private bool _shown;
        private byte _lastAcLine = OsdPower.UnknownAcLine;

        public OsdOverlay()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            IsHitTestVisible = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = PanelWidth;
            Height = WindowHeight;
            Visibility = Visibility.Hidden;
            Title = "NUCFix OSD";

            _stack = new Canvas();
            Content = _stack;

            _sweep = new DispatcherTimer();
            _sweep.Tick += delegate { ExpireDue(Environment.TickCount); };

            SourceInitialized += delegate
            {
                ApplyNonActivatingStyles();
                // EnsureHandle raises this before the visual tree is attached to the source, so
                // PresentationSource.FromVisual is still null here; look the source up by handle.
                System.Windows.Interop.HwndSource source = System.Windows.Interop.HwndSource.FromHwnd(
                    new System.Windows.Interop.WindowInteropHelper(this).Handle);
                if (source != null) source.AddHook(WndProc);
            };
        }

        internal static bool IsPowerBroadcastTrigger(int msg, IntPtr wParam)
        {
            const int WmPowerBroadcast = 0x0218;
            const int PbtApmPowerStatusChange = 0x000A;
            const int PbtApmResumeAutomatic = 0x0012;
            if (msg != WmPowerBroadcast) return false;
            long code = wParam.ToInt64();
            return code == PbtApmPowerStatusChange || code == PbtApmResumeAutomatic;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // A resume does not always come with a status change, so both are read the same way:
            // an AC side that moved during sleep toasts, an unchanged one does not.
            if (IsPowerBroadcastTrigger(msg, wParam))
            {
                byte acLine;
                if (OsdPower.TryRead(out acLine))
                {
                    string text = EvaluatePower(acLine);
                    if (text != null)
                    {
                        Action<string> handler = PowerToast;
                        if (handler != null) handler(text);
                    }
                }
            }
            return IntPtr.Zero;
        }

        // The first known reading only arms the baseline; later calls return a toast for a real
        // AC transition and null for a repeat, an unknown read, or no change.
        internal string EvaluatePower(byte acLine)
        {
            byte next;
            string text = OsdPower.Decide(_lastAcLine, acLine, out next);
            _lastAcLine = next;
            return text;
        }

        // Without an early baseline the first broadcast after login would be swallowed arming
        // the state, losing a real transition (the common case right after a login).
        public void ArmPowerBaseline()
        {
            byte acLine;
            if (!OsdPower.TryRead(out acLine)) return;
            byte next;
            OsdPower.Decide(_lastAcLine, acLine, out next);
            _lastAcLine = next;
        }

        // Read the runs that are actually on screen: TextBlock.Text is a dependency property
        // that lags behind programmatic Inline changes until layout runs.
        private static string TextOf(TextBlock label)
        {
            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            foreach (Inline inline in label.Inlines)
            {
                Run run = inline as Run;
                if (run != null) builder.Append(run.Text);
            }
            return builder.ToString();
        }

        public string Label
        {
            get { return _toasts.Count == 0 ? "" : TextOf(_toasts[_toasts.Count - 1].Label); }
        }

        public event Action<string> PowerToast;

        public bool PanelVisible
        {
            get { return Visibility == Visibility.Visible; }
        }

        // Rows counted from the bottom: 0 is the current toast, 1 the history row.
        internal int RowCount
        {
            get { return _toasts.Count; }
        }

        internal bool IsWarmed
        {
            get { return _warmed; }
        }

        internal bool WarmUpActive
        {
            get { return _warmupPanel != null; }
        }

        internal int ChildCount
        {
            get { return _stack.Children.Count; }
        }

        internal RowView Row(int index)
        {
            Toast toast = _toasts[_toasts.Count - 1 - index];
            RowView view = new RowView();
            view.Text = TextOf(toast.Label);
            view.Role = toast.Role;
            view.Slot = toast.Slot;
            view.Opacity = toast.Opacity;
            view.DueMs = toast.DueMs;
            return view;
        }

        // A row's text block, for checks on its coloured runs and on the panel that holds it.
        internal TextBlock RowLabel(int index)
        {
            return _toasts[_toasts.Count - 1 - index].Label;
        }

        public void Present(string text)
        {
            PresentAt(text, Environment.TickCount);
        }

        // nowMs is the caller's idea of the present, which lets the selftest lay toasts out on a
        // virtual timeline; the renderer always passes the tick count.
        // Warms the layered-window surface, font shaping/glyph cache, animation pipeline, and
        // stateless input/geometry helpers before the first real trigger. The panel is kept at
        // zero opacity and outside _toasts so it never flashes, steals focus, or disturbs rows.
        public void WarmUp()
        {
            if (_warmed) return;
            _warmed = true;
            WarmHelpers();
            if (_shown) return;

            TextBlock label;
            TranslateTransform move;
            Border panel = BuildToastPanel("Win 键已解锁", 0, out label, out move);
            Run boldSample = new Run(" 性能 0123456789%");
            boldSample.Foreground = BrushFor(OsdText.On);
            boldSample.FontWeight = FontWeights.Bold;
            label.Inlines.Add(boldSample);
            panel.IsHitTestVisible = false;
            _warmupPanel = panel;
            _stack.Children.Add(panel);

            Position();
            Show();
            _shown = true;
            UpdateLayout();

            move.BeginAnimation(TranslateTransform.YProperty,
                Fade(0, 0, EasingMode.EaseOut, 1));
            panel.BeginAnimation(UIElement.OpacityProperty,
                Fade(0, 0, EasingMode.EaseOut, 1));

            _warmupTimer = new DispatcherTimer();
            _warmupTimer.Interval = TimeSpan.FromMilliseconds(60);
            _warmupTimer.Tick += delegate { FinishWarmUp(); };
            _warmupTimer.Start();
        }

        internal void FinishWarmUp()
        {
            ClearWarmUpPanel();
            if (_toasts.Count == 0 && Visibility == Visibility.Visible)
                Visibility = Visibility.Hidden;
        }

        private void ClearWarmUpPanel()
        {
            if (_warmupTimer != null)
            {
                _warmupTimer.Stop();
                _warmupTimer = null;
            }
            if (_warmupPanel != null)
            {
                _warmupPanel.BeginAnimation(UIElement.OpacityProperty, null);
                TranslateTransform move = _warmupPanel.RenderTransform as TranslateTransform;
                if (move != null) move.BeginAnimation(TranslateTransform.YProperty, null);
                _stack.Children.Remove(_warmupPanel);
                _warmupPanel = null;
            }
        }

        private static void WarmHelpers()
        {
            OsdText.Segment("Win 键已解锁");
            OsdText.Segment("性能");
            OsdCodes.Describe("WindowsKeyLock", 1);
            OsdCodes.DescribeCaps(true);
            OsdCodes.DescribeNumPad(false);
            OsdKeyState.CapsOn();
            OsdKeyState.NumPadOn();
            FullscreenDetector.IsForegroundFullscreen();
        }

        internal void PresentAt(string text, int nowMs)
        {
            if (string.IsNullOrEmpty(text)) return;
            ClearWarmUpPanel();

            // Every row on screen steps up one slot: the current toast becomes the history row,
            // the history row leaves, and a row that is already fading keeps its own fade.
            foreach (Toast toast in _toasts)
            {
                toast.Slot++;
                MoveTo(toast);
                if (toast.Role == RowRole.Current)
                {
                    toast.Role = RowRole.History;
                    FadeTo(toast, HistoryOpacity, EasingMode.EaseOut);
                }
                else if (toast.Role == RowRole.History)
                {
                    Retire(toast, EasingMode.EaseOut, nowMs);
                }
            }

            Toast fresh = AddToast(text);
            fresh.DueMs = nowMs + HideDelayMs;
            FadeTo(fresh, 1, EasingMode.EaseOut);

            Position();
            if (!_shown)
            {
                Show();
                _shown = true;
            }
            else
            {
                Visibility = Visibility.Visible;
            }
            ArmSweep();
        }

        // The one clock behind the stack: a row starts fading when its own due time passes and is
        // dropped FadeMs later, whatever newer rows are doing. Tick-count differences stay right
        // across the counter's wrap. Pure in nowMs so the selftest can walk it without waiting.
        internal int ExpireDue(int nowMs)
        {
            foreach (Toast toast in _toasts)
            {
                if (toast.Role != RowRole.Retiring && nowMs - toast.DueMs >= 0)
                    Retire(toast, EasingMode.EaseIn, nowMs);
            }
            for (int i = _toasts.Count - 1; i >= 0; i--)
            {
                if (_toasts[i].Role != RowRole.Retiring || nowMs - _toasts[i].GoneMs < 0) continue;
                Remove(_toasts[i]);
                _toasts.RemoveAt(i);
            }
            if (_toasts.Count == 0) HidePanel();
            else ArmSweep();
            return _toasts.Count;
        }

        // Drops the whole stack at once, fades included: a Core that stopped must not leave rows
        // waiting for the rest of an animation.
        public void HidePanel()
        {
            ClearWarmUpPanel();
            _sweep.Stop();
            foreach (Toast toast in _toasts) Remove(toast);
            _toasts.Clear();
            Visibility = Visibility.Hidden;
        }

        private Toast AddToast(string text)
        {
            TextBlock label;
            TranslateTransform move;
            Border panel = BuildToastPanel(text, 0, out label, out move);

            // The bottom slot is where the single-row toast always sat, and a row only ever moves
            // up from there. Opacity starts at 0 so nothing is drawn before the fade-in begins.
            Toast toast = new Toast();
            toast.Label = label;
            toast.GoneMs = int.MaxValue;
            toast.Panel = panel;
            toast.Move = move;
            _stack.Children.Add(panel);
            _toasts.Add(toast);
            return toast;
        }

        private static Border BuildToastPanel(string text, double opacity, out TextBlock label, out TranslateTransform move)
        {
            label = new TextBlock();
            label.FontFamily = new FontFamily("Microsoft YaHei UI");
            label.FontSize = 17;
            label.FontWeight = FontWeights.SemiBold;
            label.Foreground = Brushes.White;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            foreach (OsdSeg segment in OsdText.Segment(text))
            {
                Run run = new Run(segment.Text);
                run.Foreground = BrushFor(segment.Color);
                run.FontWeight = segment.Bold ? FontWeights.Bold : FontWeights.SemiBold;
                label.Inlines.Add(run);
            }

            Border panel = new Border();
            // A Canvas does not stretch its children, so the panel carries the single-row toast's
            // size itself; without it the box shrinks to the text plus padding.
            panel.Width = PanelWidth;
            panel.Height = PanelHeight;
            panel.Background = new SolidColorBrush(Color.FromArgb(0xCE, 0x22, 0x26, 0x2E));
            panel.Padding = new Thickness(10, 0, 10, 0);
            panel.Child = label;
            panel.Opacity = opacity;
            move = new TranslateTransform();
            panel.RenderTransform = move;
            Canvas.SetLeft(panel, 0);
            Canvas.SetTop(panel, WindowHeight - PanelHeight);
            return panel;
        }

        // Every change on screen takes FadeMs. Each animation starts from the value on screen
        // right now, so a row retargeted while it is still moving (a third toast inside the
        // 200ms) carries on instead of jumping.
        private static DoubleAnimation Fade(double from, double to, EasingMode ease)
        {
            return Fade(from, to, ease, FadeMs);
        }

        private static DoubleAnimation Fade(double from, double to, EasingMode ease, int durationMs)
        {
            DoubleAnimation animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durationMs));
            animation.EasingFunction = new CubicEase { EasingMode = ease };
            return animation;
        }

        private static void MoveTo(Toast toast)
        {
            toast.Move.BeginAnimation(TranslateTransform.YProperty,
                Fade(toast.Move.Y, -toast.Slot * RowPitch, EasingMode.EaseOut));
        }

        private static void FadeTo(Toast toast, double opacity, EasingMode ease)
        {
            toast.Panel.BeginAnimation(UIElement.OpacityProperty,
                Fade(toast.Panel.Opacity, opacity, ease));
            toast.Opacity = opacity;
        }

        // A retiring row is never retargeted: its fade keeps its own clock and it is dropped
        // FadeMs after it started.
        private static void Retire(Toast toast, EasingMode ease, int nowMs)
        {
            toast.Role = RowRole.Retiring;
            toast.GoneMs = nowMs + FadeMs;
            FadeTo(toast, 0, ease);
        }

        // One timer for the stack, always aimed at the nearest due or removal time. It is aimed
        // rather than restarted at a fixed delay: that is what keeps each row's countdown its own.
        private void ArmSweep()
        {
            _sweep.Stop();
            int nowMs = Environment.TickCount;
            int wait = int.MaxValue;
            foreach (Toast toast in _toasts)
            {
                int until = (toast.Role == RowRole.Retiring ? toast.GoneMs : toast.DueMs) - nowMs;
                if (until < wait) wait = until;
            }
            if (wait == int.MaxValue) return;
            _sweep.Interval = TimeSpan.FromMilliseconds(Math.Max(1, wait));
            _sweep.Start();
        }

        private void Remove(Toast toast)
        {
            // Releasing the held end values stops the clocks; a panel is never reused.
            toast.Panel.BeginAnimation(UIElement.OpacityProperty, null);
            toast.Move.BeginAnimation(TranslateTransform.YProperty, null);
            _stack.Children.Remove(toast.Panel);
        }

        private void Position()
        {
            Rect work = SystemParameters.WorkArea;
            Left = work.Left + (work.Width - PanelWidth) / 2;
            Top = work.Bottom - WindowHeight - BottomMargin;
        }

        private void ApplyNonActivatingStyles()
        {
            IntPtr handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            int current = GetWindowLong(handle, GwlExStyle);
            SetWindowLong(handle, GwlExStyle, current | NonActivatingExStyles);
        }

        private static Brush BrushFor(string color)
        {
            SolidColorBrush brush = new SolidColorBrush(ParseColor(color));
            brush.Freeze();
            return brush;
        }

        private static Color ParseColor(string hex)
        {
            byte r, g, b;
            if (hex != null && hex.Length == 7 && hex[0] == '#'
                && byte.TryParse(hex.Substring(1, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out r)
                && byte.TryParse(hex.Substring(3, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out g)
                && byte.TryParse(hex.Substring(5, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out b))
            {
                return Color.FromRgb(r, g, b);
            }
            return Colors.White;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    }
}
