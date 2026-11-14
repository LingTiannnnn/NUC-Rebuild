using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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
            panel.Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x22, 0x26, 0x2E));
            panel.Padding = new Thickness(10, 0, 10, 0);
            panel.Child = _label;
            Content = panel;

            _hide = new DispatcherTimer();
            _hide.Interval = TimeSpan.FromMilliseconds(HideDelayMs);
            _hide.Tick += delegate { HidePanel(); };

            SourceInitialized += delegate
            {
                ApplyNonActivatingStyles();
                System.Windows.Interop.HwndSource source =
                    System.Windows.PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
                if (source != null) source.AddHook(WndProc);
            };
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WmPowerBroadcast = 0x0218;
            const int PbtApmPowerStatusChange = 0x000A;
            if (msg == WmPowerBroadcast && wParam.ToInt32() == PbtApmPowerStatusChange)
            {
                byte acLine;
                if (OsdPower.TryRead(out acLine))
                {
                    string text = OsdPower.Describe(acLine);
                    if (text != null)
                    {
                        Action<string> handler = PowerToast;
                        if (handler != null) handler(text);
                    }
                }
            }
            return IntPtr.Zero;
        }

        public string Label
        {
            get { return _label.Text; }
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

            _label.Text = text;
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

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    }
}