namespace NUCFix.Tray
{
    internal static class TrayTheme
    {
        public static bool SystemUsesLight()
        {
            return ThemePrefs.SystemTaskbarUseLight();
        }

        public static bool ResolvePanelLight()
        {
            return ThemePrefs.ResolveTrayLight(ThemePrefs.ReadTrayThemeMode(), SystemUsesLight());
        }

        public static TrayPalette BuildCurrentPalette()
        {
            bool light = ResolvePanelLight();
            bool followAccent = ThemePrefs.ReadTrayFollowAccent();
            RgbColor accent = followAccent ? ThemePrefs.ReadWindowsAccentColor() : default(RgbColor);
            return TrayPalette.For(light, followAccent, accent);
        }

        public static string ResourceName(bool systemUsesLight)
        {
            // The tile is the inverse of the taskbar so the mark itself stands out.
            return systemUsesLight ? "NUCFix.Tray.logo-black" : "NUCFix.Tray.logo-white";
        }
    }
}
