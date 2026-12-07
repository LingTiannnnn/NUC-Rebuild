using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace NUCFix.Tray
{
    internal sealed class TrayHost : IDisposable
    {
        private readonly Stream _stream;
        private readonly Icon _icon;
        private readonly NotifyIcon _notify;

        public TrayHost(bool systemUsesLight)
        {
            string name = TrayTheme.ResourceName(systemUsesLight);
            _stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (_stream == null) throw new InvalidOperationException("missing tray resource " + name);

            _icon = new Icon(_stream, SystemInformation.SmallIconSize);
            _notify = new NotifyIcon();
            _notify.Icon = _icon;
            _notify.Text = "NUC控制服务";
        }

        public void Show()
        {
            _notify.Visible = true;
        }

        public void Dispose()
        {
            _notify.Visible = false;
            _notify.Dispose();
            _icon.Dispose();
            _stream.Dispose();
        }
    }
}
