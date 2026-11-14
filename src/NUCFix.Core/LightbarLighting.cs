using System;
using System.Globalization;
using IntelSDK;

namespace NUCFix.Core
{
    // The vendor stores the lightbar profile in one static object and dereferences both sides
    // without a null guard, so a read that cannot produce two settings is not writable.
    internal sealed class LightbarProfileNotFoundException : Exception { }

    internal static class LightbarLighting
    {
        // The vendor's own client caps its sliders at 100 and the EC write doubles the level,
        // so a wider request truncates in hardware instead of getting brighter.
        public const int MaxLevel = 100;
        public const int MaxIdleSeconds = 18000;

        public static bool TryParseLevels(string text, out int r, out int g, out int b)
        {
            r = 0;
            g = 0;
            b = 0;
            if (string.IsNullOrEmpty(text)) return false;
            string[] parts = text.Split('|');
            if (parts.Length != 3) return false;

            int[] values = new int[3];
            for (int i = 0; i < 3; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i])) return false;
                if (values[i] < 0 || values[i] > MaxLevel) return false;
            }

            r = values[0];
            g = values[1];
            b = values[2];
            return true;
        }

        public static string FormatLevels(int r, int g, int b)
        {
            return r.ToString(CultureInfo.InvariantCulture) + "|"
                + g.ToString(CultureInfo.InvariantCulture) + "|"
                + b.ToString(CultureInfo.InvariantCulture);
        }

        public static string FormatLevels(LightbarSetting setting)
        {
            return FormatLevels(setting.R_Brightness, setting.G_Brightness, setting.B_Brightness);
        }

        // An all-zero setting is how the vendor's own client expresses "extinguished"; the
        // main endpoint has no separate lightbar power operation.
        public static bool IsExtinguished(string canonical)
        {
            return canonical == "0|0|0";
        }

        public static LightbarSetting Copy(LightbarSetting setting)
        {
            LightbarSetting copy = new LightbarSetting();
            copy.Effect = setting.Effect;
            copy.R_Brightness = setting.R_Brightness;
            copy.G_Brightness = setting.G_Brightness;
            copy.B_Brightness = setting.B_Brightness;
            return copy;
        }

        public static LightbarSetting Monocolor(int r, int g, int b)
        {
            LightbarSetting setting = new LightbarSetting();
            setting.Effect = LightBarEffect.Monocolor;
            setting.R_Brightness = r;
            setting.G_Brightness = g;
            setting.B_Brightness = b;
            return setting;
        }
    }
}