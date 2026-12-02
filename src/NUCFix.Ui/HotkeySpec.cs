using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace NUCFix.Ui
{
    // Mirrors src/NUCFix.Osd/Hotkeys.cs HotkeySpec: the renderer registers what this page writes,
    // so the two parsers must accept the same text. Kept separate because the UI assembly does
    // not compile the OSD sources, the same way ControlSpec mirrors Core's canonicalization.
    internal static class HotkeySpec
    {
        public const uint ModAlt = 0x1;
        public const uint ModControl = 0x2;
        public const uint ModShift = 0x4;
        public const uint ModWin = 0x8;

        public const string DefaultProfileNext = "Ctrl+Shift+Alt+K";
        public const string DefaultBenchmark = "Ctrl+Shift+Alt+L";

        // Staged form of a cleared binding. The registry stores an empty REG_SZ instead; staging
        // needs a non-empty value because "" already means "nothing staged". TryParse rejects it.
        public const string Off = "none";

        public static bool TryParse(string text, out uint modifiers, out uint key)
        {
            modifiers = 0;
            key = 0;
            if (string.IsNullOrEmpty(text)) return false;
            uint mods = 0;
            uint vk = 0;
            int keys = 0;
            foreach (string raw in text.Split('+'))
            {
                string part = raw.Trim();
                if (part.Length == 0) return false;
                if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)
                    || part.Equals("Control", StringComparison.OrdinalIgnoreCase))
                {
                    if ((mods & ModControl) != 0) return false;
                    mods |= ModControl;
                    continue;
                }
                if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                {
                    if ((mods & ModShift) != 0) return false;
                    mods |= ModShift;
                    continue;
                }
                if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                {
                    if ((mods & ModAlt) != 0) return false;
                    mods |= ModAlt;
                    continue;
                }
                if (part.Equals("Win", StringComparison.OrdinalIgnoreCase))
                {
                    if ((mods & ModWin) != 0) return false;
                    mods |= ModWin;
                    continue;
                }
                if (!TryKey(part, out vk)) return false;
                keys++;
            }
            if (keys != 1 || mods == 0) return false;
            modifiers = mods;
            key = vk;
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

        public static string Format(uint modifiers, uint key)
        {
            string text = "";
            if ((modifiers & ModControl) != 0) text += "Ctrl+";
            if ((modifiers & ModShift) != 0) text += "Shift+";
            if ((modifiers & ModAlt) != 0) text += "Alt+";
            if ((modifiers & ModWin) != 0) text += "Win+";
            return text + KeyName(key);
        }

        public static string KeyName(uint key)
        {
            if (key >= 'A' && key <= 'Z') return ((char)key).ToString();
            if (key >= '0' && key <= '9') return ((char)key).ToString();
            if (key >= 0x70 && key <= 0x87) return "F" + (key - 0x70 + 1).ToString(CultureInfo.InvariantCulture);
            switch (key)
            {
                case 0x20: return "Space";
                case 0x0D: return "Enter";
                case 0x09: return "Tab";
                case 0x1B: return "Escape";
                case 0x08: return "Backspace";
                case 0x2E: return "Delete";
                case 0x2D: return "Insert";
                case 0x24: return "Home";
                case 0x23: return "End";
                case 0x21: return "PageUp";
                case 0x22: return "PageDown";
                case 0x26: return "Up";
                case 0x28: return "Down";
                case 0x25: return "Left";
                case 0x27: return "Right";
                default: return "";
            }
        }

        public static string Normalize(string text)
        {
            uint modifiers, key;
            if (!TryParse(text, out modifiers, out key)) return null;
            return Format(modifiers, key);
        }

        public static bool ConflictsInternal(string a, string b)
        {
            string na = Normalize(a);
            string nb = Normalize(b);
            return na != null && na == nb;
        }

        // Combos the shell owns outright; RegisterHotKey refuses them, so say so before probing.
        public static bool IsReserved(uint modifiers, uint key)
        {
            if (modifiers == ModWin && (key == 'L' || key == 'D' || key == 'E' || key == 0x09)) return true;
            if (modifiers == (ModControl | ModAlt) && key == 0x2E) return true;
            if (modifiers == ModAlt && key == 0x09) return true;
            if (modifiers == (ModControl | ModShift) && key == 0x1B) return true;
            return false;
        }

        // A failed registration is only a conflict with someone else when it is not the binding
        // our own renderer already holds.
        public static string ClassifyConflict(bool registered, string candidate,
            string ownProfileNext, string ownBenchmark, bool osdRunning)
        {
            if (registered) return "none";
            string normalized = Normalize(candidate);
            if (normalized == null) return "invalid";
            if (osdRunning && (normalized == Normalize(ownProfileNext) || normalized == Normalize(ownBenchmark)))
                return "self";
            return "external";
        }

        public static bool TryProbeRegister(uint modifiers, uint key)
        {
            HwndSource source = null;
            try
            {
                HwndSourceParameters parameters = new HwndSourceParameters("NUCFixHotkeyProbe");
                parameters.ParentWindow = new IntPtr(-3);
                parameters.WindowStyle = 0;
                source = new HwndSource(parameters);
                if (!RegisterHotKey(source.Handle, 1, modifiers, key)) return false;
                UnregisterHotKey(source.Handle, 1);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (source != null)
                {
                    try { UnregisterHotKey(source.Handle, 1); } catch { }
                    source.Dispose();
                }
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}