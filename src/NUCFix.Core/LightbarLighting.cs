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

        // NSS client defaults: AC starts as rainbow white, DC as monocolor off. The timer
        // defaults are the same pair the vendor registry ships with.
        public const LightBarEffect DefaultAcEffect = LightBarEffect.Rainbow;
        public const int DefaultAcR = 100;
        public const int DefaultAcG = 100;
        public const int DefaultAcB = 100;
        public const LightBarEffect DefaultDcEffect = LightBarEffect.Monocolor;
        public const int DefaultDcR = 0;
        public const int DefaultDcG = 0;
        public const int DefaultDcB = 0;
        public const bool DefaultBreathing = false;
        public const int DefaultIdleAcSeconds = 0;
        public const int DefaultIdleDcSeconds = 30;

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

        // An all-zero color is the vendor's own "black" in its derived switch, but Rainbow
        // overrides a zero color, so only Monocolor plus zero levels is physically off.
        public static bool IsColorZero(string canonical)
        {
            return canonical == "0|0|0";
        }

        public static bool IsExtinguished(LightbarSetting setting)
        {
            return setting != null && setting.Effect == LightBarEffect.Monocolor
                && IsColorZero(FormatLevels(setting));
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
            return Create(LightBarEffect.Monocolor, r, g, b);
        }

        public static LightbarSetting Create(LightBarEffect effect, int r, int g, int b)
        {
            LightbarSetting setting = new LightbarSetting();
            setting.Effect = effect;
            setting.R_Brightness = r;
            setting.G_Brightness = g;
            setting.B_Brightness = b;
            return setting;
        }

        public static LightbarSetting WithColor(LightbarSetting setting, int r, int g, int b)
        {
            LightbarSetting copy = Copy(setting);
            copy.R_Brightness = r;
            copy.G_Brightness = g;
            copy.B_Brightness = b;
            return copy;
        }

        public static LightbarSetting WithEffect(LightbarSetting setting, LightBarEffect effect)
        {
            LightbarSetting copy = Copy(setting);
            copy.Effect = effect;
            return copy;
        }

        public static LightbarSetting DefaultAc()
        {
            return Create(DefaultAcEffect, DefaultAcR, DefaultAcG, DefaultAcB);
        }

        public static LightbarSetting DefaultDc()
        {
            return Create(DefaultDcEffect, DefaultDcR, DefaultDcG, DefaultDcB);
        }

        public static bool TryParseEffect(string text, out LightBarEffect effect)
        {
            effect = LightBarEffect.Monocolor;
            if (string.IsNullOrEmpty(text)) return false;
            if (string.Equals(text, "Monocolor", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(text, "Rainbow", StringComparison.OrdinalIgnoreCase))
            {
                effect = LightBarEffect.Rainbow;
                return true;
            }
            return false;
        }

        public static string FormatEffect(LightBarEffect effect)
        {
            return effect == LightBarEffect.Rainbow ? "Rainbow" : "Monocolor";
        }
    }
}