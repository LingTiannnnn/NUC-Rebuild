using System;
using Microsoft.Win32;

internal enum ThemeMode
{
    Auto,
    Light,
    Dark
}

internal struct RgbColor
{
    public readonly byte R;
    public readonly byte G;
    public readonly byte B;

    public RgbColor(byte r, byte g, byte b)
    {
        R = r;
        G = g;
        B = b;
    }

    public override bool Equals(object obj)
    {
        if (!(obj is RgbColor)) return false;
        RgbColor other = (RgbColor)obj;
        return R == other.R && G == other.G && B == other.B;
    }

    public override int GetHashCode()
    {
        return (R << 16) | (G << 8) | B;
    }

    public static bool operator ==(RgbColor a, RgbColor b)
    {
        return a.R == b.R && a.G == b.G && a.B == b.B;
    }

    public static bool operator !=(RgbColor a, RgbColor b)
    {
        return !(a == b);
    }
}

internal struct DarkSurfaceSet
{
    public readonly RgbColor Paper;
    public readonly RgbColor Card;
    public readonly RgbColor SurfaceSubtle;
    public readonly RgbColor Line;
    public readonly RgbColor LineSubtle;
    public readonly RgbColor BarFill;
    public readonly RgbColor BarHover;
    public readonly RgbColor BarPressed;
    public readonly RgbColor TileHover;
    public readonly RgbColor TilePressed;

    public DarkSurfaceSet(RgbColor paper, RgbColor card, RgbColor surfaceSubtle,
        RgbColor line, RgbColor lineSubtle,
        RgbColor barFill, RgbColor barHover, RgbColor barPressed,
        RgbColor tileHover, RgbColor tilePressed)
    {
        Paper = paper;
        Card = card;
        SurfaceSubtle = surfaceSubtle;
        Line = line;
        LineSubtle = lineSubtle;
        BarFill = barFill;
        BarHover = barHover;
        BarPressed = barPressed;
        TileHover = tileHover;
        TilePressed = tilePressed;
    }
}

internal struct AccentSet
{
    public readonly RgbColor Accent;
    public readonly RgbColor AccentInk;
    public readonly RgbColor Hover;
    public readonly RgbColor Pressed;
    public readonly RgbColor Header;
    public readonly RgbColor HeaderInk;
    public readonly RgbColor HeaderMuted;

    public AccentSet(RgbColor accent, RgbColor accentInk, RgbColor hover, RgbColor pressed,
        RgbColor header, RgbColor headerInk, RgbColor headerMuted)
    {
        Accent = accent;
        AccentInk = accentInk;
        Hover = hover;
        Pressed = pressed;
        Header = header;
        HeaderInk = headerInk;
        HeaderMuted = headerMuted;
    }
}

// Shared theme preferences, Windows theme/accent probes and contrast-safe palette derivation.
// Compiled into both NUCFix.Ui and NUCFix.Tray without WPF/WinForms dependencies.
internal static class ThemePrefs
{
    private const string RootKeyPath = @"Software\NUCFix";
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string DwmKeyPath = @"Software\Microsoft\Windows\DWM";
    private const string ExplorerAccentKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";

    private const string UiThemeModeValue = "UiThemeMode";
    private const string LegacyUiDarkValue = "UiDarkMode";
    private const string TrayThemeModeValue = "TrayThemeMode";
    private const string UiFollowAccentValue = "UiFollowAccent";
    private const string TrayFollowAccentValue = "TrayFollowAccent";

    private static readonly RgbColor DefaultAccent = new RgbColor(0x00, 0x78, 0xD4);
    private static readonly RgbColor LightInk = new RgbColor(0xFF, 0xFF, 0xFF);
    private static readonly RgbColor DarkHeaderInk = new RgbColor(0xF2, 0xF5, 0xFA);
    private static readonly RgbColor DarkTextInk = new RgbColor(0x18, 0x1C, 0x22);

    public static string ModeToString(ThemeMode mode)
    {
        switch (mode)
        {
            case ThemeMode.Light: return "light";
            case ThemeMode.Dark: return "dark";
            default: return "auto";
        }
    }

    public static bool TryParseMode(string raw, out ThemeMode mode)
    {
        mode = ThemeMode.Auto;
        if (string.IsNullOrEmpty(raw)) return false;
        string trimmed = raw.Trim();
        if (string.Equals(trimmed, "auto", StringComparison.OrdinalIgnoreCase))
        {
            mode = ThemeMode.Auto;
            return true;
        }
        if (string.Equals(trimmed, "light", StringComparison.OrdinalIgnoreCase))
        {
            mode = ThemeMode.Light;
            return true;
        }
        if (string.Equals(trimmed, "dark", StringComparison.OrdinalIgnoreCase))
        {
            mode = ThemeMode.Dark;
            return true;
        }
        return false;
    }

    public static ThemeMode ReadUiThemeMode()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RootKeyPath, false))
            {
                if (key == null) return ThemeMode.Auto;
                ThemeMode parsed;
                object rawMode = key.GetValue(UiThemeModeValue);
                if (rawMode is string && TryParseMode((string)rawMode, out parsed))
                    return parsed;

                object legacy = key.GetValue(LegacyUiDarkValue);
                if (legacy is int)
                    return (int)legacy != 0 ? ThemeMode.Dark : ThemeMode.Light;

                return ThemeMode.Auto;
            }
        }
        catch
        {
            return ThemeMode.Auto;
        }
    }

    public static void WriteUiThemeMode(ThemeMode mode)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RootKeyPath))
            {
                if (key == null) return;
                key.SetValue(UiThemeModeValue, ModeToString(mode), RegistryValueKind.String);
                if (mode == ThemeMode.Auto)
                    key.DeleteValue(LegacyUiDarkValue, false);
                else
                    key.SetValue(LegacyUiDarkValue, mode == ThemeMode.Dark ? 1 : 0, RegistryValueKind.DWord);
            }
        }
        catch
        {
        }
    }

    public static ThemeMode ReadTrayThemeMode()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RootKeyPath, false))
            {
                if (key == null) return ThemeMode.Auto;
                ThemeMode parsed;
                object rawMode = key.GetValue(TrayThemeModeValue);
                if (rawMode is string && TryParseMode((string)rawMode, out parsed))
                    return parsed;
                return ThemeMode.Auto;
            }
        }
        catch
        {
            return ThemeMode.Auto;
        }
    }

    public static void WriteTrayThemeMode(ThemeMode mode)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RootKeyPath))
            {
                if (key == null) return;
                key.SetValue(TrayThemeModeValue, ModeToString(mode), RegistryValueKind.String);
            }
        }
        catch
        {
        }
    }

    public static bool ReadUiFollowAccent()
    {
        return ReadBoolDword(UiFollowAccentValue, false);
    }

    public static void WriteUiFollowAccent(bool follow)
    {
        WriteBoolDword(UiFollowAccentValue, follow);
    }

    public static bool ReadTrayFollowAccent()
    {
        return ReadBoolDword(TrayFollowAccentValue, false);
    }

    public static void WriteTrayFollowAccent(bool follow)
    {
        WriteBoolDword(TrayFollowAccentValue, follow);
    }

    public static bool SystemAppsUseLight()
    {
        return ReadPersonalizeLight("AppsUseLightTheme");
    }

    public static bool SystemTaskbarUseLight()
    {
        return ReadPersonalizeLight("SystemUsesLightTheme");
    }

    public static bool ResolveUiDark(ThemeMode mode, bool appsUseLight)
    {
        if (mode == ThemeMode.Dark) return true;
        if (mode == ThemeMode.Light) return false;
        return !appsUseLight;
    }

    public static bool ResolveTrayLight(ThemeMode mode, bool taskbarUseLight)
    {
        if (mode == ThemeMode.Light) return true;
        if (mode == ThemeMode.Dark) return false;
        return taskbarUseLight;
    }

    public static RgbColor ReadWindowsAccentColor()
    {
        try
        {
            using (RegistryKey dwm = Registry.CurrentUser.OpenSubKey(DwmKeyPath, false))
            {
                if (dwm != null)
                {
                    object rawAccent = dwm.GetValue("AccentColor");
                    if (rawAccent is int)
                    {
                        uint abgr = unchecked((uint)(int)rawAccent);
                        if ((abgr & 0x00FFFFFFu) != 0 || (abgr >> 24) != 0)
                        {
                            return new RgbColor(
                                (byte)(abgr & 0xFF),
                                (byte)((abgr >> 8) & 0xFF),
                                (byte)((abgr >> 16) & 0xFF));
                        }
                    }

                    object rawColorization = dwm.GetValue("ColorizationColor");
                    if (rawColorization is int)
                    {
                        uint argb = unchecked((uint)(int)rawColorization);
                        if ((argb & 0x00FFFFFFu) != 0)
                        {
                            return new RgbColor(
                                (byte)((argb >> 16) & 0xFF),
                                (byte)((argb >> 8) & 0xFF),
                                (byte)(argb & 0xFF));
                        }
                    }
                }
            }
        }
        catch
        {
        }

        try
        {
            using (RegistryKey accent = Registry.CurrentUser.OpenSubKey(ExplorerAccentKeyPath, false))
            {
                if (accent != null)
                {
                    byte[] palette = accent.GetValue("AccentPalette") as byte[];
                    if (palette != null && palette.Length >= 15)
                        return new RgbColor(palette[12], palette[13], palette[14]);
                }
            }
        }
        catch
        {
        }

        return DefaultAccent;
    }

    public static double RelativeLuminance(RgbColor c)
    {
        return 0.2126 * LinearChannel(c.R)
             + 0.7152 * LinearChannel(c.G)
             + 0.0722 * LinearChannel(c.B);
    }

    public static double ContrastRatio(RgbColor a, RgbColor b)
    {
        double la = RelativeLuminance(a);
        double lb = RelativeLuminance(b);
        double high = Math.Max(la, lb);
        double low = Math.Min(la, lb);
        return (high + 0.05) / (low + 0.05);
    }

    public static RgbColor Blend(RgbColor baseColor, RgbColor tint, double ratio)
    {
        double t = Clamp01(ratio);
        double inv = 1.0 - t;
        byte r = ClampByte(baseColor.R * inv + tint.R * t);
        byte g = ClampByte(baseColor.G * inv + tint.G * t);
        byte b = ClampByte(baseColor.B * inv + tint.B * t);
        return new RgbColor(r, g, b);
    }

    public static RgbColor BestInkOn(RgbColor background)
    {
        double lightContrast = ContrastRatio(LightInk, background);
        double darkContrast = ContrastRatio(DarkTextInk, background);
        return lightContrast >= darkContrast ? LightInk : DarkTextInk;
    }

    public static DarkSurfaceSet DeriveDarkSurfaces(RgbColor raw)
    {
        double h, s, l;
        RgbToHsl(raw, out h, out s, out l);
        RgbColor tint = HslToRgb(h, Math.Min(s, 0.65), 0.45);

        return new DarkSurfaceSet(
            Blend(new RgbColor(0x16, 0x16, 0x18), tint, 0.08),
            Blend(new RgbColor(0x22, 0x22, 0x26), tint, 0.08),
            Blend(new RgbColor(0x1B, 0x1B, 0x1F), tint, 0.08),
            Blend(new RgbColor(0x38, 0x38, 0x40), tint, 0.14),
            Blend(new RgbColor(0x2C, 0x2C, 0x34), tint, 0.12),
            Blend(new RgbColor(0x2C, 0x2C, 0x32), tint, 0.10),
            Blend(new RgbColor(0x37, 0x37, 0x3F), tint, 0.11),
            Blend(new RgbColor(0x42, 0x42, 0x4C), tint, 0.12),
            Blend(new RgbColor(0x2A, 0x2A, 0x30), tint, 0.10),
            Blend(new RgbColor(0x33, 0x33, 0x3B), tint, 0.11));
    }

    public static AccentSet DeriveAccentSet(RgbColor raw, bool dark, RgbColor cardBg)
    {
        double h, s, l;
        RgbToHsl(raw, out h, out s, out l);

        // Keep Accent >= 4.5:1 against cardBg AND its chosen text ink >= 4.5:1 against Accent.
        // Light mode stays dark enough for white ink; dark mode lifts dark accents for dark ink.
        double accentL = l;
        RgbColor accent;
        if (dark)
        {
            accentL = Math.Max(l, 0.48);
            accent = HslToRgb(h, s, accentL);
            while (accentL < 0.84 && (ContrastRatio(accent, cardBg) < 4.5 || ContrastRatio(BestInkOn(accent), accent) < 4.5))
            {
                accentL = Math.Min(0.84, accentL + 0.02);
                accent = HslToRgb(h, s, accentL);
            }
        }
        else
        {
            accent = HslToRgb(h, s, accentL);
            while (accentL > 0.14 && (ContrastRatio(accent, cardBg) < 4.5 || ContrastRatio(BestInkOn(accent), accent) < 4.5))
            {
                accentL = Math.Max(0.14, accentL - 0.02);
                accent = HslToRgb(h, s, accentL);
            }
        }

        RgbColor accentInk = BestInkOn(accent);

        double hoverL;
        double pressedL;
        if (dark)
        {
            if (accentL <= 0.72)
            {
                hoverL = Math.Min(0.90, accentL + 0.07);
                pressedL = Math.Min(0.96, accentL + 0.14);
            }
            else
            {
                hoverL = Math.Max(0.20, accentL - 0.07);
                pressedL = Math.Max(0.14, accentL - 0.14);
            }
        }
        else
        {
            if (accentL >= 0.22)
            {
                hoverL = Math.Min(0.85, accentL + 0.07);
                pressedL = Math.Max(0.08, accentL - 0.07);
            }
            else
            {
                hoverL = Math.Min(0.85, accentL + 0.07);
                pressedL = Math.Min(0.90, accentL + 0.14);
            }
        }
        RgbColor hover = HslToRgb(h, s, hoverL);
        RgbColor pressed = HslToRgb(h, s, pressedL);
        if (hover == accent) hover = HslToRgb(h, s, Clamp(accentL + 0.08, 0.05, 0.95));
        if (pressed == accent || pressed == hover) pressed = HslToRgb(h, s, Clamp(accentL - 0.08, 0.05, 0.95));

        RgbColor headerInk = dark ? DarkHeaderInk : LightInk;
        double headerS = dark ? Math.Min(s, 0.65) : Math.Min(s, 0.72);
        double headerL = dark ? Clamp(l, 0.12, 0.22) : Clamp(l, 0.18, 0.34);
        double minHeaderContrast = dark ? 7.0 : 5.0;
        RgbColor header = HslToRgb(h, headerS, headerL);
        while (headerL > 0.08 && ContrastRatio(header, headerInk) < minHeaderContrast)
        {
            headerL = Math.Max(0.08, headerL - 0.02);
            header = HslToRgb(h, headerS, headerL);
        }
        RgbColor headerMuted = Blend(headerInk, header, 0.28);

        return new AccentSet(accent, accentInk, hover, pressed, header, headerInk, headerMuted);
    }

    public static void RgbToHsl(RgbColor c, out double h, out double s, out double l)
    {
        double r = c.R / 255.0;
        double g = c.G / 255.0;
        double b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) * 0.5;

        if (max == min)
        {
            h = 0.0;
            s = 0.0;
            return;
        }

        double d = max - min;
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == r)
            h = (g - b) / d + (g < b ? 6.0 : 0.0);
        else if (max == g)
            h = (b - r) / d + 2.0;
        else
            h = (r - g) / d + 4.0;
        h /= 6.0;
    }

    public static RgbColor HslToRgb(double h, double s, double l)
    {
        h = h - Math.Floor(h);
        s = Clamp01(s);
        l = Clamp01(l);
        if (s == 0.0)
        {
            byte gray = ClampByte(l * 255.0);
            return new RgbColor(gray, gray, gray);
        }

        double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        double p = 2.0 * l - q;
        byte r = ClampByte(HueToRgb(p, q, h + 1.0 / 3.0) * 255.0);
        byte g = ClampByte(HueToRgb(p, q, h) * 255.0);
        byte b = ClampByte(HueToRgb(p, q, h - 1.0 / 3.0) * 255.0);
        return new RgbColor(r, g, b);
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0.0) t += 1.0;
        if (t > 1.0) t -= 1.0;
        if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
        if (t < 0.5) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
        return p;
    }

    private static double LinearChannel(byte channel)
    {
        double s = channel / 255.0;
        return s <= 0.03928 ? (s / 12.92) : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static double Clamp01(double v)
    {
        return v < 0.0 ? 0.0 : (v > 1.0 ? 1.0 : v);
    }

    private static double Clamp(double v, double min, double max)
    {
        return v < min ? min : (v > max ? max : v);
    }

    private static byte ClampByte(double v)
    {
        int rounded = (int)Math.Round(v);
        if (rounded < 0) return 0;
        if (rounded > 255) return 255;
        return (byte)rounded;
    }

    private static bool ReadPersonalizeLight(string valueName)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, false))
            {
                if (key == null) return true;
                object raw = key.GetValue(valueName);
                if (!(raw is int)) return true;
                return (int)raw != 0;
            }
        }
        catch
        {
            return true;
        }
    }

    private static bool ReadBoolDword(string valueName, bool fallback)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RootKeyPath, false))
            {
                if (key == null) return fallback;
                object raw = key.GetValue(valueName);
                if (!(raw is int)) return fallback;
                return (int)raw != 0;
            }
        }
        catch
        {
            return fallback;
        }
    }

    private static void WriteBoolDword(string valueName, bool value)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RootKeyPath))
            {
                if (key == null) return;
                key.SetValue(valueName, value ? 1 : 0, RegistryValueKind.DWord);
            }
        }
        catch
        {
        }
    }
}
