using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Interop;

namespace NUCFix.Osd
{
    internal struct HotkeyBinding
    {
        public uint Modifiers;
        public uint Key;
    }

    // Binding text is a product surface, so parsing is a pure function the selftest can drive
    // without a window handle. At least one modifier is required: a bare letter would steal
    // ordinary typing.
    internal static class HotkeySpec
    {
        public const uint ModAlt = 0x1;
        public const uint ModControl = 0x2;
        public const uint ModShift = 0x4;
        public const uint ModWin = 0x8;

        public const string DefaultProfileNext = "Ctrl+Shift+Alt+K";
        public const string DefaultBenchmark = "Ctrl+Shift+Alt+L";

        public static bool TryParse(string text, out HotkeyBinding binding)
        {
            binding = new HotkeyBinding();
            if (string.IsNullOrEmpty(text)) return false;
            string[] parts = text.Split('+');
            uint modifiers = 0;
            uint key = 0;
            int keys = 0;
            foreach (string raw in parts)
            {
                string part = raw.Trim();
                if (part.Length == 0) return false;
                if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)
                    || part.Equals("Control", StringComparison.OrdinalIgnoreCase))
                {
                    if ((modifiers & ModControl) != 0) return false;
                    modifiers |= ModControl;
                    continue;
                }
                if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                {
                    if ((modifiers & ModShift) != 0) return false;
                    modifiers |= ModShift;
                    continue;
                }
                if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                {
                    if ((modifiers & ModAlt) != 0) return false;
                    modifiers |= ModAlt;
                    continue;
                }
                if (part.Equals("Win", StringComparison.OrdinalIgnoreCase))
                {
                    if ((modifiers & ModWin) != 0) return false;
                    modifiers |= ModWin;
                    continue;
                }
                uint vk;
                if (!TryKey(part, out vk)) return false;
                key = vk;
                keys++;
            }
            if (keys != 1 || modifiers == 0) return false;
            binding.Modifiers = modifiers;
            binding.Key = key;
            return true;
        }

        private static bool TryKey(string part, out uint vk)
        {
            vk = 0;
            if (part.Length == 1)
            {
                char c = char.ToUpperInvariant(part[0]);
                if (c >= 'A' && c <= 'Z') { vk = c; return true; }
                if (c >= '0' && c <= '9') { vk = c; return true; }
                return false;
            }
            if (part.Length >= 2 && (part[0] == 'F' || part[0] == 'f'))
            {
                int n;
                if (int.TryParse(part.Substring(1), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out n) && n >= 1 && n <= 24)
                {
                    vk = (uint)(0x70 + n - 1);
                    return true;
                }
                return false;
            }
            switch (part.ToLowerInvariant())
            {
                case "space": vk = 0x20; return true;
                case "enter": vk = 0x0D; return true;
                case "tab": vk = 0x09; return true;
                case "escape": vk = 0x1B; return true;
                case "backspace": vk = 0x08; return true;
                case "delete": vk = 0x2E; return true;
                case "insert": vk = 0x2D; return true;
                case "home": vk = 0x24; return true;
                case "end": vk = 0x23; return true;
                case "pageup": vk = 0x21; return true;
                case "pagedown": vk = 0x22; return true;
                case "up": vk = 0x26; return true;
                case "down": vk = 0x28; return true;
                case "left": vk = 0x25; return true;
                case "right": vk = 0x27; return true;
                default: return false;
            }
        }
    }

    // A message-only window carries the hotkeys: it never appears, never takes focus and is not
    // the toast window, so registering or losing a hotkey cannot disturb the overlay.
    internal sealed class Hotkeys : IDisposable
    {
        private const int WmHotkey = 0x0312;
        private const int WmInput = 0x00FF;
        private const int ProfileNextId = 1;
        private const int BenchmarkId = 2;
        private const int VkCapital = 0x14;
        private const int VkNumLock = 0x90;
        private const uint RidInput = 0x10000003;
        private const uint RidevInputSink = 0x00000100;
        private const uint RidevRemove = 0x00000001;
        private const uint RimTypeKeyboard = 1;
        private static readonly IntPtr HwndMessage = new IntPtr(-3);

        [StructLayout(LayoutKind.Sequential)]
        private struct RawInputDevice
        {
            public ushort UsagePage;
            public ushort Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawInputHeader
        {
            public uint Type;
            public uint Size;
            public IntPtr Device;
            public IntPtr WParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawKeyboard
        {
            public ushort MakeCode;
            public ushort Flags;
            public ushort Reserved;
            public ushort VKey;
            public uint Message;
            public uint ExtraInformation;
        }

        private HwndSource _source;
        private HotkeyBinding _profileNext;
        private HotkeyBinding _benchmark;
        private bool _profileNextRegistered;
        private bool _benchmarkRegistered;
        private int _profileNextError;
        private int _benchmarkError;
        private IntPtr _rawBuffer;
        private int _rawHeaderSize;
        private bool _rawRegistered;
        private int _rawError;

        public event Action<string> Pressed;

        // Raised on a raw CapsLock or NumLock key-down. The OSD renders these from the local
        // system key state because the vendor's status is unreliable and its callback adds ~200ms.
        public event Action<string> LocalToggle;

        // "Registered" means held or intentionally cleared; Tick uses it to decide retries.
        public bool ProfileNextRegistered { get { return _profileNextRegistered; } }
        public bool BenchmarkRegistered { get { return _benchmarkRegistered; } }
        public bool RawInputRegistered { get { return _rawRegistered; } }
        public int ProfileNextError { get { return _profileNextError; } }
        public int BenchmarkError { get { return _benchmarkError; } }
        public int RawInputError { get { return _rawError; } }

        public void Apply(HotkeyBinding profileNext, HotkeyBinding benchmark)
        {
            EnsureWindow();
            if (_source == null) return;
            _profileNext = profileNext;
            _benchmark = benchmark;
            _profileNextRegistered = Register(ProfileNextId, profileNext, out _profileNextError);
            _benchmarkRegistered = Register(BenchmarkId, benchmark, out _benchmarkError);
        }

        // Re-registering a binding that already holds its key would unregister it first, so a
        // retry that touched both would open a dropped-press window on the working key every
        // second. Only the failed one is retried.
        public void RetryFailed()
        {
            EnsureWindow();
            if (_source == null) return;
            if (!_profileNextRegistered) _profileNextRegistered = Register(ProfileNextId, _profileNext, out _profileNextError);
            if (!_benchmarkRegistered) _benchmarkRegistered = Register(BenchmarkId, _benchmark, out _benchmarkError);
        }

        private void EnsureWindow()
        {
            if (_source != null) return;
            HwndSourceParameters parameters = new HwndSourceParameters("NUCFixHotkeys");
            parameters.ParentWindow = HwndMessage;
            parameters.WindowStyle = 0;
            _source = new HwndSource(parameters);
            _source.AddHook(WndProc);
            RegisterRaw();
        }

        // Local CapsLock/NumLock detection must outlive the hotkey preference, so the window is
        // kept alive even when the bindings are disabled; only the hotkeys are unregistered.
        public void EnsureStarted()
        {
            EnsureWindow();
        }

        public void UnregisterAll()
        {
            if (_source == null) return;
            UnregisterHotKey(_source.Handle, ProfileNextId);
            UnregisterHotKey(_source.Handle, BenchmarkId);
            _profileNextRegistered = false;
            _benchmarkRegistered = false;
            _profileNextError = 0;
            _benchmarkError = 0;
        }

        private void RegisterRaw()
        {
            _rawHeaderSize = Marshal.SizeOf(typeof(RawInputHeader));
            if (_rawBuffer == IntPtr.Zero) _rawBuffer = Marshal.AllocHGlobal(64);
            RawInputDevice[] devices = new RawInputDevice[1];
            devices[0].UsagePage = 1;
            devices[0].Usage = 6;
            devices[0].Flags = RidevInputSink;
            devices[0].Target = _source.Handle;
            _rawRegistered = RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf(typeof(RawInputDevice)));
            _rawError = _rawRegistered ? 0 : Marshal.GetLastWin32Error();
        }

        // Raw Input only timestamps the key-down; the text is read from the OS toggle when the
        // renderer handles the event, where the thread's key-state copy is already fresh.
        private void HandleRawInput(IntPtr lParam)
        {
            if (_rawBuffer == IntPtr.Zero) return;
            uint size = 64;
            uint copied = GetRawInputData(lParam, RidInput, _rawBuffer, ref size, (uint)_rawHeaderSize);
            if (copied == 0 || copied == unchecked((uint)-1)) return;
            RawInputHeader header = (RawInputHeader)Marshal.PtrToStructure(_rawBuffer, typeof(RawInputHeader));
            if (header.Type != RimTypeKeyboard) return;
            RawKeyboard kb = (RawKeyboard)Marshal.PtrToStructure(
                new IntPtr(_rawBuffer.ToInt64() + _rawHeaderSize), typeof(RawKeyboard));
            if ((kb.Flags & 1) != 0) return; // key break
            string type = kb.VKey == VkCapital ? "CapsLock"
                : kb.VKey == VkNumLock ? "NumPad" : null;
            if (type == null) return;
            Action<string> handler = LocalToggle;
            if (handler == null) return;
            try { handler(type); }
            catch { }
        }

        private bool Register(int id, HotkeyBinding binding, out int error)
        {
            error = 0;
            UnregisterHotKey(_source.Handle, id);
            // A cleared binding holds nothing; report it as satisfied so Tick retries neither it
            // nor its sibling.
            if (binding.Key == 0) return true;
            bool ok = RegisterHotKey(_source.Handle, id, binding.Modifiers, binding.Key);
            if (!ok) error = Marshal.GetLastWin32Error();
            return ok;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmInput)
            {
                HandleRawInput(lParam);
                return IntPtr.Zero;
            }
            if (msg == WmHotkey)
            {
                long id = wParam.ToInt64();
                string item = id == ProfileNextId ? "profileNext"
                    : id == BenchmarkId ? "benchmarkToggle" : null;
                if (item != null)
                {
                    handled = true;
                    Action<string> handler = Pressed;
                    if (handler != null) handler(item);
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_rawRegistered)
            {
                RawInputDevice[] remove = new RawInputDevice[1];
                remove[0].UsagePage = 1;
                remove[0].Usage = 6;
                remove[0].Flags = RidevRemove;
                remove[0].Target = IntPtr.Zero;
                RegisterRawInputDevices(remove, 1, (uint)Marshal.SizeOf(typeof(RawInputDevice)));
                _rawRegistered = false;
            }
            if (_rawBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_rawBuffer);
                _rawBuffer = IntPtr.Zero;
            }
            if (_source == null) return;
            UnregisterHotKey(_source.Handle, ProfileNextId);
            UnregisterHotKey(_source.Handle, BenchmarkId);
            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
            _profileNextRegistered = false;
            _benchmarkRegistered = false;
            _profileNextError = 0;
            _benchmarkError = 0;
            _rawError = 0;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint cbSize);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);
    }

    // Bindings are a UI-local preference in the same hive as the fullscreen toast flag, so they
    // never enter Core's write queue. The renderer polls them: a change re-registers in place.
    internal static class HotkeyPrefs
    {
        public static void Read(out bool enabled, out string profileNext, out string benchmark)
        {
            enabled = true;
            profileNext = HotkeySpec.DefaultProfileNext;
            benchmark = HotkeySpec.DefaultBenchmark;
            Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NUCFix");
            if (key == null) return;
            using (key)
            {
                object flag = key.GetValue("HotkeyEnabled");
                if (flag is int) enabled = (int)flag != 0;
                profileNext = PrefText(key.GetValue("HotkeyProfileNext"), profileNext);
                benchmark = PrefText(key.GetValue("HotkeyBenchmark"), benchmark);
            }
        }

        // Present-but-empty means the user cleared the binding; only a missing value falls back.
        internal static string PrefText(object raw, string fallback)
        {
            string text = raw as string;
            return text == null ? fallback : text;
        }
    }

    internal sealed class HotkeyHost
    {
        internal const long LogMaxBytes = 256L * 1024;
        internal const int LogBackups = LogStore.DefaultBackups;
        internal const string LogFileName = "hotkeys.log";

        internal static string LogDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"NUCFix\logs");
            }
        }

        private static readonly Mutex SharedLog = LogStore.TryCreateMutex(
            @"Global\NUCFix.Hotkeys.log", @"Local\NUCFix.Hotkeys.log");

        private readonly Hotkeys _hotkeys = new Hotkeys();
        private string _appliedProfile;
        private string _appliedBenchmark;
        private string _lastLog;
        private bool _hadFailure;
        private bool _registered;

        public bool Enabled { get; private set; }

        public HotkeyHost()
        {
            Enabled = true;
        }

        public event Action<string> Pressed
        {
            add { _hotkeys.Pressed += value; }
            remove { _hotkeys.Pressed -= value; }
        }

        public event Action<string> LocalToggle
        {
            add { _hotkeys.LocalToggle += value; }
            remove { _hotkeys.LocalToggle -= value; }
        }

        // _registered means "these texts have been applied", not "both keys are held": a combo
        // occupied by another program at logon must be retried, and the poll is the only retry.
        internal static string TickAction(bool applied, bool sameTexts, bool profileOk, bool benchmarkOk)
        {
            if (!applied || !sameTexts) return "apply";
            return profileOk && benchmarkOk ? "" : "retry";
        }

        // Empty text is an explicit clear: the slot stays unregistered. Invalid text still falls
        // back to the shipped default, so a corrupted value cannot silently free the slot.
        internal static bool TryBinding(string text, string fallback, out HotkeyBinding binding)
        {
            if (string.IsNullOrEmpty(text))
            {
                binding = new HotkeyBinding();
                return true;
            }
            if (HotkeySpec.TryParse(text, out binding)) return true;
            return HotkeySpec.TryParse(fallback, out binding);
        }

        public void Tick()
        {
            bool enabled;
            string profileText, benchmarkText;
            HotkeyPrefs.Read(out enabled, out profileText, out benchmarkText);
            Enabled = enabled;

            // The window also carries local CapsLock/NumLock detection, so it is created even
            // when the hotkey preference is off; disabling only drops the hotkey registrations.
            _hotkeys.EnsureStarted();

            if (!enabled)
            {
                if (_registered) { _hotkeys.UnregisterAll(); _registered = false; }
                _appliedProfile = null;
                _appliedBenchmark = null;
                _lastLog = null;
                _hadFailure = false;
                return;
            }

            bool sameTexts = profileText == _appliedProfile && benchmarkText == _appliedBenchmark;
            string action = TickAction(_registered, sameTexts,
                _hotkeys.ProfileNextRegistered, _hotkeys.BenchmarkRegistered);
            if (action.Length == 0) return;

            if (action == "retry")
            {
                _hotkeys.RetryFailed();
            }
            else
            {
                HotkeyBinding profileNext, benchmark;
                TryBinding(profileText, HotkeySpec.DefaultProfileNext, out profileNext);
                TryBinding(benchmarkText, HotkeySpec.DefaultBenchmark, out benchmark);
                _hotkeys.Apply(profileNext, benchmark);
                _appliedProfile = profileText;
                _appliedBenchmark = benchmarkText;
            }
            _registered = true;
            string entry = DecideLogLine(
                profileText, _hotkeys.ProfileNextRegistered, _hotkeys.ProfileNextError,
                benchmarkText, _hotkeys.BenchmarkRegistered, _hotkeys.BenchmarkError,
                _hotkeys.RawInputRegistered, _hotkeys.RawInputError,
                ref _hadFailure, ref _lastLog);
            if (entry != null) WriteLog(LogDirectory, entry, LogMaxBytes, LogBackups);
        }

        // Healthy startups write nothing to disk: hotkeys.log records registration failures
        // (deduplicated while unchanged across 1s retries) and the matching recovery once
        // all registrations succeed again.
        internal static string DecideLogLine(
            string profileText, bool profileOk, int profileErr,
            string benchmarkText, bool benchmarkOk, int benchmarkErr,
            bool rawOk, int rawErr,
            ref bool hadFailure, ref string lastLog)
        {
            string profileSlot = string.IsNullOrEmpty(profileText) ? "(off)" : profileText;
            string benchmarkSlot = string.IsNullOrEmpty(benchmarkText) ? "(off)" : benchmarkText;
            if (profileOk && benchmarkOk && rawOk)
            {
                if (!hadFailure) return null;
                hadFailure = false;
                lastLog = null;
                return "recovered profileNext=" + profileSlot + " ok=True | benchmark="
                    + benchmarkSlot + " ok=True | raw=True";
            }

            hadFailure = true;
            string line = "profileNext=" + profileSlot + " ok=" + profileOk
                + (profileOk ? "" : " err=" + profileErr)
                + " | benchmark=" + benchmarkSlot + " ok=" + benchmarkOk
                + (benchmarkOk ? "" : " err=" + benchmarkErr)
                + " | raw=" + rawOk
                + (rawOk ? "" : " err=" + rawErr);
            if (line == lastLog) return null;
            lastLog = line;
            return line;
        }

        // Registration failures are otherwise invisible: the process has no window and the
        // user only notices that one of the two keys does nothing.
        internal static void WriteLog(string directory, string text, long maxBytes, int maxBackups)
        {
            try
            {
                string line = LogStore.FormatTimestamp(DateTime.Now) + " " + text;
                LogStore.AppendLine(directory, LogFileName, line, maxBytes, maxBackups, SharedLog);
            }
            catch
            {
            }
        }

        public void Stop()
        {
            _hotkeys.Dispose();
            _registered = false;
        }
    }
}