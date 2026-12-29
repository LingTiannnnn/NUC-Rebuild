using System;
using System.Globalization;

namespace NUCFix.Osd
{
    // The vendor reports a raw status whose meaning differs per type: WindowsKeyLock carries
    // the enable flag (0 = blocked), FnLock is inverted. CapsLock and NumPad are rendered from
    // the OS key state because their vendor status measured unreliable. Types without a measured
    // or unambiguous IL source are ignored rather than drawn wrong.
    internal static class OsdCodes
    {
        public static bool TryDescribe(string type, int status, out string text)
        {
            text = null;
            if (type == null) return false;

            switch (type)
            {
                case "WindowsKeyLock":
                    // Measured on the device: lock write reports 0, unlock reports 1.
                    if (status == 0) { text = "Win 键已锁定"; return true; }
                    if (status == 1) { text = "Win 键已解锁"; return true; }
                    return false;
                case "FnLock":
                    text = status == 0 ? "Fn 键已锁定" : "Fn 键已解锁";
                    return true;
                case "CapsLock":
                    return false;
                case "NumPad":
                    return false;
                case "MicrophoneMute":
                    if (status == 0) { text = "麦克风静音 开"; return true; }
                    if (status == 1) { text = "麦克风静音 关"; return true; }
                    return false;
                case "RGBKeyboardBrightness":
                    if (status == 0) { text = "键盘亮度 0%"; return true; }
                    if (status == 1) { text = "键盘亮度 50%"; return true; }
                    if (status == 2) { text = "键盘亮度 100%"; return true; }
                    return false;
                case "TouchpadOn":
                    text = status != 0 ? "触控板 开" : "触控板 关";
                    return true;
                case "DisableTouchpadToggle":
                    // status is the disable flag of the double-tap toggle key, not the body.
                    text = status != 0 ? "触控板切换键 关" : "触控板切换键 开";
                    return true;
                case "AirplaneMode":
                    text = status != 0 ? "飞行模式 开" : "飞行模式 关";
                    return true;
                case "BenchmarkMode":
                    // Core synthesizes this: the vendor toggles benchmark through a separate EC
                    // code and never reports it via OsdNotification. Off normally replays the
                    // remembered profile as a PerformanceMode frame instead; this wording is the
                    // fallback when that profile is unknown.
                    if (status == 1) { text = "狂暴模式"; return true; }
                    if (status == 0) { text = "狂暴模式 关"; return true; }
                    return false;
                case "PerformanceMode":
                    // Osd_Event reports SwitchNextProfileIndex(), so status is a ProfileIndex.
                    if (status == 1) { text = "性能"; return true; }
                    if (status == 2) { text = "平衡"; return true; }
                    if (status == 3) { text = "省电"; return true; }
                    return false;
                default:
                    return false;
            }
        }

        public static string DescribeCaps(bool on)
        {
            return on ? "大写锁定 开" : "大写锁定 关";
        }

        public static string DescribeNumPad(bool on)
        {
            return on ? "数字键盘 开" : "数字键盘 关";
        }

        // A hotkey is system-wide and consumes the press, so an intent that never reached Core
        // needs a visible answer. Core is the only writer, so nothing else can report this.
        public static string DescribeCoreLost()
        {
            return "控制服务已断开";
        }

        public static string Describe(string type, int status)
        {
            string text;
            return TryDescribe(type, status, out text) ? text : "";
        }

        public static int ParseStatus(object raw)
        {
            if (raw == null) return 0;
            try
            {
                return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            }
            catch
            {
                return 0;
            }
        }
    }
}