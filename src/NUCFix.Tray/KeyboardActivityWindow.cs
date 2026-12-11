using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace NUCFix.Tray
{
    // Message-only window that receives keyboard raw input on the UI thread. Only events whose
    // device name matches a built-in keyboard pattern raise onActivity. The WndProc path never
    // blocks: decode + cached name lookup + a short lock inside the callback. All pipe I/O and
    // timer waits live elsewhere (the idle monitor's threadpool drainer and refresh).
    internal sealed class KeyboardActivityWindow : NativeWindow
    {
        private readonly Action _onActivity;
        private readonly Dictionary<IntPtr, string> _nameCache = new Dictionary<IntPtr, string>();
        private IntPtr _buffer;
        private int _headerSize;
        private bool _created;

        public KeyboardActivityWindow(Action onActivity)
        {
            _onActivity = onActivity;
        }

        public void Create()
        {
            _headerSize = RawInputNative.HeaderSize;
            _buffer = Marshal.AllocHGlobal(64);
            try
            {
                CreateParams cp = new CreateParams();
                cp.Parent = RawInputNative.HWND_MESSAGE;
                CreateHandle(cp);
                if (!RawInputNative.RegisterKeyboard(Handle))
                    throw new InvalidOperationException(
                        "RegisterRawInputDevices failed " + Marshal.GetLastWin32Error());
                _created = true;
            }
            catch
            {
                try { if (Handle != IntPtr.Zero) DestroyHandle(); } catch { }
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                throw;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == RawInputNative.WM_INPUT && _created)
            {
                IntPtr device = RawInputNative.KeyboardDevice(m.LParam, _buffer, _headerSize);
                if (device != IntPtr.Zero)
                {
                    string name;
                    if (!_nameCache.TryGetValue(device, out name))
                    {
                        name = RawInputNative.DeviceName(device);
                        _nameCache[device] = name;
                    }
                    if (_onActivity != null
                        && IdleMonitor.IsBuiltInKeyboard(name, IdleMonitor.BuiltInKeyboardPatterns))
                        _onActivity();
                }
            }
            base.WndProc(ref m);
        }

        // Must run on the creating (UI) thread. RIDEV_REMOVE uses a NULL target; a message-only
        // window can be destroyed without a running pump.
        public void Destroy()
        {
            if (_created)
            {
                _created = false;
                RawInputNative.UnregisterKeyboard();
                try { if (Handle != IntPtr.Zero) DestroyHandle(); } catch { }
            }
            if (_buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
            }
        }
    }
}