using System.Drawing;

namespace NUCFix.Tray
{
    internal enum TrayRole
    {
        Normal,
        Good,
        Alert,
        Muted,
        Accent,
        Plain,
        Eco,
        Off
    }

    // Mirrors the UI palette roles plus the OSD mode colours. The OSD values assume a dark
    // panel, so the light theme uses darkened hues of the same family.
    internal sealed class TrayPalette
    {
        public readonly bool Light;
        public readonly Color Card;
        public readonly Color Ink;
        public readonly Color Muted;
        public readonly Color Line;
        public readonly Color Header;
        public readonly Color HeaderInk;
        public readonly Color Good;
        public readonly Color Alert;
        public readonly Color Accent;
        public readonly Color Plain;
        public readonly Color Eco;
        public readonly Color Off;

        private TrayPalette(bool light, Color card, Color ink, Color muted, Color line,
            Color header, Color headerInk, Color good, Color alert, Color accent, Color plain,
            Color eco, Color off)
        {
            Light = light;
            Card = card;
            Ink = ink;
            Muted = muted;
            Line = line;
            Header = header;
            HeaderInk = headerInk;
            Good = good;
            Alert = alert;
            Accent = accent;
            Plain = plain;
            Eco = eco;
            Off = off;
        }

        public static TrayPalette For(bool light)
        {
            if (light)
            {
                return new TrayPalette(true,
                    Rgb(0xFF, 0xFF, 0xFF), Rgb(0x22, 0x26, 0x2E), Rgb(0x6B, 0x72, 0x80),
                    Rgb(0xE2, 0xE5, 0xEA), Rgb(0x22, 0x26, 0x2E), Rgb(0xFF, 0xFF, 0xFF),
                    Rgb(0x2E, 0x7D, 0x32), Rgb(0xE7, 0x48, 0x56), Rgb(0x1F, 0x7A, 0x99),
                    Rgb(0x22, 0x26, 0x2E), Rgb(0x2E, 0x7D, 0x32), Rgb(0xE7, 0x48, 0x56));
            }

            return new TrayPalette(false,
                Rgb(0x20, 0x2B, 0x38), Rgb(0xE6, 0xEA, 0xF2), Rgb(0xA3, 0xAD, 0xBE),
                Rgb(0x35, 0x42, 0x5A), Rgb(0x10, 0x16, 0x1E), Rgb(0xF2, 0xF5, 0xFA),
                Rgb(0x57, 0xC4, 0x6A), Rgb(0xE7, 0x48, 0x56), Rgb(0x6A, 0xC7, 0xE5),
                Rgb(0xFF, 0xFF, 0xFF), Rgb(0x00, 0xB2, 0x60), Rgb(0xE7, 0x48, 0x56));
        }

        public Color For(TrayRole role)
        {
            switch (role)
            {
                case TrayRole.Good: return Good;
                case TrayRole.Alert: return Alert;
                case TrayRole.Muted: return Muted;
                case TrayRole.Accent: return Accent;
                case TrayRole.Plain: return Plain;
                case TrayRole.Eco: return Eco;
                case TrayRole.Off: return Off;
                default: return Ink;
            }
        }

        private static Color Rgb(byte r, byte g, byte b)
        {
            return Color.FromArgb(r, g, b);
        }
    }
}
