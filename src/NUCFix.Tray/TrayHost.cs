using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace NUCFix.Tray
{
    internal sealed class TrayHost : IDisposable
    {
        private const int LeftDebounceMs = 5000;
        private const int PanelSuppressMs = 300;

        private readonly Stream _stream;
        private readonly Icon _icon;
        private readonly NotifyIcon _notify;
        private readonly TrayOptions _options;
        private readonly TrayPalette _palette;
        private readonly string _uiPath;
        private readonly int _sessionId;

        private StatusPanel _panel;
        private IdleMonitor _idleMonitor;
        private int _lastLeftTicks;
        private int _suppressTicks;
        private bool _disposed;

        public TrayHost(bool systemUsesLight, TrayOptions options, TrayPalette palette)
        {
            string name = TrayTheme.ResourceName(systemUsesLight);
            _stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (_stream == null) throw new InvalidOperationException("missing tray resource " + name);

            _options = options;
            _palette = palette;
            _uiPath = UiActivation.ResolveUiPath(AppDomain.CurrentDomain.BaseDirectory);
            _sessionId = Process.GetCurrentProcess().SessionId;

            _icon = new Icon(_stream, SystemInformation.SmallIconSize);
            _notify = new NotifyIcon();
            _notify.Icon = _icon;
            _notify.Text = "NUC控制服务";
            _notify.MouseClick += OnMouseClick;
        }

        public void Show()
        {
            _idleMonitor = new IdleMonitor(_options.StatusPipeName);
            _idleMonitor.Start();
            _notify.Visible = true;
        }

        internal static bool DebounceAllows(long elapsedMs)
        {
            return elapsedMs >= LeftDebounceMs;
        }

        // TickCount is signed and wraps; the unchecked 32-bit difference stays correct for
        // intervals under 24.8 days, unlike widening both sides to long.
        internal static int ElapsedMs(int now, int last)
        {
            return unchecked(now - last);
        }

        private void OnMouseClick(object sender, MouseEventArgs e)
        {
            if (_disposed) return;
            if (e.Button == MouseButtons.Left) HandleLeftClick();
            else if (e.Button == MouseButtons.Right) HandleRightClick();
        }

        private void HandleLeftClick()
        {
            ClosePanel();

            int now = Environment.TickCount;
            if (_lastLeftTicks != 0 && !DebounceAllows(ElapsedMs(now, _lastLeftTicks))) return;
            _lastLeftTicks = now;

            bool launched;
            string error;
            if (!UiActivation.FocusOrLaunch(_uiPath, _sessionId, out launched, out error))
            {
                _notify.ShowBalloonTip(3000, "NUC控制服务",
                    "无法打开控制台：" + (error ?? "未知原因"), ToolTipIcon.Warning);
            }
        }

        private void HandleRightClick()
        {
            int now = Environment.TickCount;
            if (_suppressTicks != 0 && ElapsedMs(now, _suppressTicks) < PanelSuppressMs) return;

            if (_panel != null && !_panel.IsDisposed)
            {
                ClosePanel();
                return;
            }
            OpenPanel();
        }

        private void OpenPanel()
        {
            StatusPanel panel = new StatusPanel(_palette);
            panel.FormClosed += OnPanelClosed;
            _panel = panel;
            panel.PlaceNearCursor();
            panel.Show();

            Thread worker = new Thread(delegate() { Probe(panel); });
            worker.IsBackground = true;
            worker.Name = "nucfix-tray-probe";
            worker.Start();
        }

        // The panel asks through the idle monitor's persistent status session, so opening it
        // reuses the watch connection instead of dialling the single-client pipe again.
        private void Probe(StatusPanel panel)
        {
            IdleMonitor monitor = _idleMonitor;
            TrayDeviceState device = null;
            if (monitor != null)
            {
                try
                {
                    device = monitor.RequestStatus(2500);
                }
                catch
                {
                    device = null;
                }
            }
            panel.PostDevice(device != null ? device : TrayDeviceState.Unknown);

            TrayBackendState backend;
            try
            {
                backend = BackendProbe.Probe(device != null && device.Answered);
            }
            catch
            {
                backend = new TrayBackendState();
                backend.Service = TrayRow.Unknown;
                backend.Console = TrayRow.Unknown;
                backend.Core = TrayRow.Unknown;
                backend.Osd = TrayRow.Unknown;
            }

            panel.PostBackend(0, backend.Service);
            panel.PostBackend(1, backend.Console);
            panel.PostBackend(2, backend.Core);
            panel.PostBackend(3, backend.Osd);
        }

        private void OnPanelClosed(object sender, FormClosedEventArgs e)
        {
            _panel = null;
            _suppressTicks = Environment.TickCount;
        }

        private void ClosePanel()
        {
            StatusPanel panel = _panel;
            if (panel == null || panel.IsDisposed) return;
            _panel = null;
            try { panel.Close(); } catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            _disposed = true;
            if (_idleMonitor != null) { _idleMonitor.Dispose(); _idleMonitor = null; }
            ClosePanel();
            _notify.Visible = false;
            _notify.Dispose();
            _icon.Dispose();
            _stream.Dispose();
        }
    }
}
