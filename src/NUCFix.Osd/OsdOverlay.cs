using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace NUCFix.Osd
{
    // A toast that must never take focus: the user is usually mid-game or mid-typing when a
    // hotkey fires. ShowActivated=false alone is not enough, so the extended window styles are
    // applied before the first show and the window is only ever hidden, never closed.
    internal sealed class OsdOverlay : Window
    {
        public const int HideDelayMs = 1500;
        public const int NonActivatingExStyles = 0x080000A0; // NOACTIVATE | TOOLWINDOW | TRANSPARENT

        private const int GwlExStyle = -20;
        public const double PanelWidth = 180;
        public const double PanelHeight = 38;
        private const double BottomMargin = 28;

        private readonly TextBlock _label;
        private readonly DispatcherTimer _hide;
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
            Height = PanelHeight;
            Visibility = Visibility.Hidden;
            Title = "NUCFix OSD";

            _label = new TextBlock();
            _label.FontFamily = new FontFamily("Microsoft YaHei UI");
            _label.FontSize = 17;
            _label.FontWeight = FontWeights.SemiBold;
            _label.Foreground = Brushes.White;
            _label.HorizontalAlignment = HorizontalAlignment.Center;
            _label.VerticalAlignment = VerticalAlignment.Center;
            _label.TextTrimming = TextTrimming.CharacterEllipsis;

            Border panel = new Border();
            panel.Background = new SolidColorBrush(Color.FromArgb(0xCE, 0x22, 0x26, 0x2E));
            panel.Padding = new Thickness(10, 0, 10, 0);
            panel.Child = _label;
            Content = panel;

            _hide = new DispatcherTimer();
            _hide.Interval = TimeSpan.FromMilliseconds(HideDelayMs);
            _hide.Tick += delegate { HidePanel(); };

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

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WmPowerBroadcast = 0x0218;
            const int PbtApmPowerStatusChange = 0x000A;
            const int PbtApmResumeAutomatic = 0x0012;
            int code = wParam.ToInt32();
            // A resume does not always come with a status change, so both are read the same way:
            // an AC side that moved during sleep toasts, an unchanged one does not.
            if (msg == WmPowerBroadcast
                && (code == PbtApmPowerStatusChange || code == PbtApmResumeAutomatic))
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
        public string Label
        {
            get
            {
                System.Text.StringBuilder builder = new System.Text.StringBuilder();
                foreach (Inline inline in _label.Inlines)
                {
                    Run run = inline as Run;
                    if (run != null) builder.Append(run.Text);
                }
                return builder.ToString();
            }
        }

        public event Action<string> PowerToast;

        public bool PanelVisible
        {
            get { return Visibility == Visibility.Visible; }
        }

        public void Present(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (PanelVisible) HidePanel();

            _label.Inlines.Clear();
            foreach (OsdSeg segment in OsdText.Segment(text))
            {
                Run run = new Run(segment.Text);
                run.Foreground = BrushFor(segment.Color);
                run.FontWeight = segment.Bold ? FontWeights.Bold : FontWeights.SemiBold;
                _label.Inlines.Add(run);
            }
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

            _hide.Stop();
            _hide.Start();
        }

        public void HidePanel()
        {
            _hide.Stop();
            Visibility = Visibility.Hidden;
        }

        private void Position()
        {
            Rect work = SystemParameters.WorkArea;
            Left = work.Left + (work.Width - PanelWidth) / 2;
            Top = work.Bottom - PanelHeight - BottomMargin;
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