using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace NUCFix.Osd
{
    internal static class OsdSelfTest
    {
        private static int _failures;

        public static int Run()
        {
            _failures = 0;

            CodeMapping();
            IgnoredTypes();
            FrameDecisions();
            HotkeyParsing();
            HotkeyRetry();
            HotkeyLogging();
            TimingConstants();
            TextSegments();
            FullscreenGeometry();
            OverlayBehaviour();
            WarmUpBehaviour();
            RowStack();
            PowerBaseline();
            PipeRead();

            Console.WriteLine(_failures == 0 ? "osd selftest: PASS" : "osd selftest: FAIL (" + _failures + ")");
            return _failures == 0 ? 0 : 1;
        }

        private static void Check(bool condition, string name)
        {
            if (condition)
            {
                Console.WriteLine("PASS " + name);
            }
            else
            {
                _failures++;
                Console.WriteLine("FAIL " + name);
            }
        }

        private static void CodeMapping()
        {
            Check(OsdCodes.Describe("WindowsKeyLock", 0) == "Win 键已锁定"
                && OsdCodes.Describe("WindowsKeyLock", 1) == "Win 键已解锁",
                "osd codes: WindowsKeyLock status is the enable flag (measured)");
            string winKey;
            Check(!OsdCodes.TryDescribe("WindowsKeyLock", 2, out winKey)
                && !OsdCodes.TryDescribe("WindowsKeyLock", -1, out winKey),
                "osd codes: an out-of-range win-key status is ignored");
            Check(OsdCodes.Describe("FnLock", 0) == "Fn 键已锁定"
                && OsdCodes.Describe("FnLock", 1) == "Fn 键已解锁",
                "osd codes: FnLock is inverted");
            string caps;
            Check(!OsdCodes.TryDescribe("CapsLock", 0, out caps)
                && !OsdCodes.TryDescribe("CapsLock", 1, out caps),
                "osd codes: CapsLock no longer trusts the vendor status");
            Check(OsdCodes.DescribeCaps(true) == "大写锁定 开"
                && OsdCodes.DescribeCaps(false) == "大写锁定 关",
                "osd codes: caps text comes from the OS key state");
            string numpad;
            Check(!OsdCodes.TryDescribe("NumPad", 0, out numpad)
                && !OsdCodes.TryDescribe("NumPad", 1, out numpad),
                "osd codes: NumPad does not trust the vendor status either");
            Check(OsdCodes.DescribeNumPad(true) == "数字键盘 开"
                && OsdCodes.DescribeNumPad(false) == "数字键盘 关",
                "osd codes: numpad text comes from the OS NumLock state");
            Check(OsdCodes.Describe("MicrophoneMute", 0) == "麦克风静音 开"
                && OsdCodes.Describe("MicrophoneMute", 1) == "麦克风静音 关",
                "osd codes: microphone mute status0 means muted (measured)");
            Check(OsdPower.Describe(1) == "电源已连接"
                && OsdPower.Describe(0) == "电源已断开"
                && OsdPower.Describe(255) == null,
                "osd power: adapter toast text follows the AC line status");
            byte nextAc;
            Check(OsdPower.Decide(OsdPower.UnknownAcLine, 1, out nextAc) == null && nextAc == 1,
                "osd power: the first AC reading arms silently");
            Check(OsdPower.Decide(1, 1, out nextAc) == null && nextAc == 1,
                "osd power: an unchanged AC line does not toast");
            Check(OsdPower.Decide(1, 0, out nextAc) == "电源已断开" && nextAc == 0,
                "osd power: unplug toasts once");
            Check(OsdPower.Decide(0, 1, out nextAc) == "电源已连接" && nextAc == 1,
                "osd power: plug toasts once");
            Check(OsdPower.Decide(1, OsdPower.UnknownAcLine, out nextAc) == null && nextAc == 1,
                "osd power: unknown status keeps the last known AC line");
            Check(OsdCodes.DescribeCoreLost() == "控制服务已断开",
                "osd codes: a hotkey intent that never reached core has a wording");
            Check(OsdCodes.Describe("RGBKeyboardBrightness", 0) == "键盘亮度 0%"
                && OsdCodes.Describe("RGBKeyboardBrightness", 1) == "键盘亮度 50%"
                && OsdCodes.Describe("RGBKeyboardBrightness", 2) == "键盘亮度 100%",
                "osd codes: keyboard brightness is a three-level percent");
            Check(OsdCodes.Describe("TouchpadOn", 1) == "触控板 开"
                && OsdCodes.Describe("TouchpadOn", 0) == "触控板 关"
                && OsdCodes.Describe("DisableTouchpadToggle", 1) == "触控板切换键 关"
                && OsdCodes.Describe("DisableTouchpadToggle", 0) == "触控板切换键 开",
                "osd codes: touchpad body same-direction, toggle-key disable inverted");
            Check(OsdCodes.Describe("AirplaneMode", 1) == "飞行模式 开"
                && OsdCodes.Describe("AirplaneMode", 0) == "飞行模式 关",
                "osd codes: airplane mode is same-direction");
            Check(OsdCodes.Describe("PerformanceMode", 1) == "性能"
                && OsdCodes.Describe("PerformanceMode", 2) == "平衡"
                && OsdCodes.Describe("PerformanceMode", 3) == "省电",
                "osd codes: performance status is a ProfileIndex");
            Check(OsdCodes.Describe("BenchmarkMode", 1) == "狂暴模式"
                && OsdCodes.Describe("BenchmarkMode", 0) == "狂暴模式 关",
                "osd codes: benchmark wording covers the synthesized core frame");
            string benchmark;
            Check(!OsdCodes.TryDescribe("BenchmarkMode", 2, out benchmark),
                "osd codes: an out-of-range benchmark status is ignored");
        }

        private static void IgnoredTypes()
        {
            string[] pending = { "PowerAdapter" };
            bool allIgnored = true;
            foreach (string type in pending)
            {
                string text;
                if (OsdCodes.TryDescribe(type, 1, out text)) allIgnored = false;
                if (OsdCodes.TryDescribe(type, 0, out text)) allIgnored = false;
            }
            Check(allIgnored, "osd codes: types without a measured polarity are not drawn");

            string unused;
            Check(!OsdCodes.TryDescribe("PerformanceMode", 0, out unused)
                && !OsdCodes.TryDescribe("PerformanceMode", 4, out unused),
                "osd codes: an out-of-range profile index is ignored");
            Check(!OsdCodes.TryDescribe(null, 1, out unused)
                && !OsdCodes.TryDescribe("", 1, out unused)
                && !OsdCodes.TryDescribe("SomethingNew", 1, out unused),
                "osd codes: an unknown type is ignored");
            Check(OsdCodes.ParseStatus(null) == 0 && OsdCodes.ParseStatus("x") == 0
                && OsdCodes.ParseStatus(7) == 7,
                "osd codes: a malformed status degrades to zero");
        }

        private static void FrameDecisions()
        {
            Check(Program.DecideFrame(Frame(true, true), false) == OsdFrameAction.Render,
                "osd frame: a settled enabled frame renders");
            Check(Program.DecideFrame(Frame(true, false), false) == OsdFrameAction.Stop,
                "osd frame: a settled disabled frame stops the renderer");
            Check(Program.DecideFrame(Frame(false, false), false) == OsdFrameAction.Ignore,
                "osd frame: an unknown flag never stops the renderer");
            Check(Program.DecideFrame(Frame(false, true), false) == OsdFrameAction.Ignore,
                "osd frame: an unknown flag is ignored even when enabled is set");

            Dictionary<string, object> legacy = new Dictionary<string, object>();
            legacy["enabled"] = false;
            Check(Program.DecideFrame(legacy, false) == OsdFrameAction.Ignore,
                "osd frame: a frame without known degrades to unknown, not to off");
            Check(Program.DecideFrame(null, false) == OsdFrameAction.Ignore,
                "osd frame: a null frame is ignored");

            Check(Program.DecideFrame(Frame(true, false), true) == OsdFrameAction.Ignore,
                "osd frame: toasts off with hotkeys on keeps the process alive without rendering");
            Check(Program.DecideFrame(Frame(true, true), true) == OsdFrameAction.Render,
                "osd frame: hotkeys on does not suppress rendering");
            Check(Program.DecideFrame(Frame(false, false), true) == OsdFrameAction.Ignore,
                "osd frame: an unknown flag still never stops the renderer with hotkeys on");

            Check(Program.RenderFlag(Frame(true, true), false) && !Program.RenderFlag(Frame(true, false), true),
                "osd render flag: a settled flag decides whether toasts may be drawn");
            Check(Program.RenderFlag(Frame(false, true), true) && !Program.RenderFlag(Frame(false, false), false),
                "osd render flag: an unknown flag keeps the last settled value");
            Check(Program.RenderFlag(null, true) && !Program.RenderFlag(null, false),
                "osd render flag: a null frame keeps the last settled value");
        }

        private static void HotkeyParsing()
        {
            HotkeyBinding binding;
            Check(HotkeySpec.TryParse("Ctrl+Shift+Alt+K", out binding)
                && binding.Modifiers == (HotkeySpec.ModControl | HotkeySpec.ModShift | HotkeySpec.ModAlt)
                && binding.Key == 'K',
                "osd hotkey: the default profile binding parses to modifiers plus a virtual key");
            Check(HotkeySpec.TryParse("ctrl+shift+alt+l", out binding) && binding.Key == 'L',
                "osd hotkey: modifier names are case insensitive");
            Check(HotkeySpec.TryParse("Win+F5", out binding)
                && binding.Modifiers == HotkeySpec.ModWin && binding.Key == 0x74,
                "osd hotkey: function keys map to the F1-F24 virtual key range");
            Check(HotkeySpec.TryParse("Alt+Space", out binding) && binding.Key == 0x20,
                "osd hotkey: named keys map to their virtual key");

            Check(!HotkeySpec.TryParse("K", out binding),
                "osd hotkey: a bare key without a modifier is refused");
            Check(!HotkeySpec.TryParse("Ctrl+K+L", out binding),
                "osd hotkey: two main keys are refused");
            Check(!HotkeySpec.TryParse("Ctrl+Ctrl+K", out binding),
                "osd hotkey: a repeated modifier is refused");
            Check(!HotkeySpec.TryParse("Ctrl+", out binding) && !HotkeySpec.TryParse("", out binding)
                && !HotkeySpec.TryParse(null, out binding) && !HotkeySpec.TryParse("Ctrl+F25", out binding)
                && !HotkeySpec.TryParse("Ctrl+Nope", out binding),
                "osd hotkey: malformed or unknown bindings are refused");

            Check(HotkeyHost.TryBinding("", HotkeySpec.DefaultProfileNext, out binding)
                && binding.Key == 0 && binding.Modifiers == 0
                && HotkeyHost.TryBinding(null, HotkeySpec.DefaultBenchmark, out binding)
                && binding.Key == 0,
                "osd hotkey: an explicitly cleared binding stays unregistered");
            Check(HotkeyHost.TryBinding("nonsense", HotkeySpec.DefaultProfileNext, out binding)
                && binding.Key == 'K' && binding.Modifiers != 0,
                "osd hotkey: an invalid binding still falls back to the default");
            Check(HotkeyPrefs.PrefText(null, HotkeySpec.DefaultProfileNext) == HotkeySpec.DefaultProfileNext
                && HotkeyPrefs.PrefText("", HotkeySpec.DefaultProfileNext) == ""
                && HotkeyPrefs.PrefText("Ctrl+Shift+Alt+J", HotkeySpec.DefaultProfileNext) == "Ctrl+Shift+Alt+J",
                "osd hotkey: only a missing preference falls back to the default");

            Check(HotkeySpec.TryParse(HotkeySpec.DefaultProfileNext, out binding)
                && HotkeySpec.TryParse(HotkeySpec.DefaultBenchmark, out binding),
                "osd hotkey: both shipped defaults parse");
        }

        private static void HotkeyRetry()
        {
            Check(HotkeyHost.TickAction(false, true, true, true) == "apply",
                "osd hotkey: the first tick applies the bindings");
            Check(HotkeyHost.TickAction(true, false, true, true) == "apply",
                "osd hotkey: a changed binding re-applies");
            Check(HotkeyHost.TickAction(true, true, true, true) == "",
                "osd hotkey: two held keys need no work");
            Check(HotkeyHost.TickAction(true, true, false, true) == "retry"
                && HotkeyHost.TickAction(true, true, true, false) == "retry"
                && HotkeyHost.TickAction(true, true, false, false) == "retry",
                "osd hotkey: a failed registration is retried without re-applying the held one");
        }

        private static void HotkeyLogging()
        {
            string expectedLogDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"NUCFix\logs");
            string expectedSharedDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"NUCFix\logs");
            Check(string.Equals(HotkeyHost.LogDirectory, expectedLogDir, StringComparison.OrdinalIgnoreCase),
                "osd hotkey log: hotkey log directory points to LocalAppData\\NUCFix\\logs");
            Check(string.Equals(LogStore.DirectoryPath, expectedSharedDir, StringComparison.OrdinalIgnoreCase),
                "osd hotkey log: unified log directory remains ProgramData\\NUCFix\\logs");
            Check(HotkeyHost.LogMaxBytes == 256L * 1024 && HotkeyHost.LogBackups == 3,
                "osd hotkey log: rotation cap is 256 KB with 3 backups");

            bool hadFailure = false;
            string lastLog = null;
            Check(HotkeyHost.DecideLogLine(
                HotkeySpec.DefaultProfileNext, true, 0,
                HotkeySpec.DefaultBenchmark, true, 0,
                true, 0, ref hadFailure, ref lastLog) == null && !hadFailure,
                "osd hotkey log: healthy startup writes nothing");

            string fail1 = HotkeyHost.DecideLogLine(
                HotkeySpec.DefaultProfileNext, false, 1409,
                HotkeySpec.DefaultBenchmark, true, 0,
                true, 0, ref hadFailure, ref lastLog);
            Check(fail1 != null && fail1.Contains("ok=False err=1409") && hadFailure,
                "osd hotkey log: registration failure records the Win32 error code");

            Check(HotkeyHost.DecideLogLine(
                HotkeySpec.DefaultProfileNext, false, 1409,
                HotkeySpec.DefaultBenchmark, true, 0,
                true, 0, ref hadFailure, ref lastLog) == null,
                "osd hotkey log: identical failure across 1s retries is deduplicated");

            string fail2 = HotkeyHost.DecideLogLine(
                HotkeySpec.DefaultProfileNext, false, 1409,
                HotkeySpec.DefaultBenchmark, false, 1409,
                true, 0, ref hadFailure, ref lastLog);
            Check(fail2 != null && fail2.Contains("benchmark=" + HotkeySpec.DefaultBenchmark + " ok=False err=1409"),
                "osd hotkey log: a changed failure state writes a new entry");

            string recovered = HotkeyHost.DecideLogLine(
                HotkeySpec.DefaultProfileNext, true, 0,
                HotkeySpec.DefaultBenchmark, true, 0,
                true, 0, ref hadFailure, ref lastLog);
            Check(recovered != null && recovered.StartsWith("recovered ", StringComparison.Ordinal)
                && !hadFailure && lastLog == null,
                "osd hotkey log: full recovery after a failure emits one closing entry");

            Check(HotkeyHost.DecideLogLine(
                HotkeySpec.DefaultProfileNext, true, 0,
                HotkeySpec.DefaultBenchmark, true, 0,
                true, 0, ref hadFailure, ref lastLog) == null,
                "osd hotkey log: subsequent healthy ticks after recovery write nothing");

            string refail = HotkeyHost.DecideLogLine(
                "", false, 5,
                HotkeySpec.DefaultBenchmark, false, 1409,
                false, 87, ref hadFailure, ref lastLog);
            Check(refail != null && refail.Contains("profileNext=(off)") && refail.Contains("raw=False err=87"),
                "osd hotkey log: re-failure after recovery logs again and formats cleared slots");

            string dir = Path.Combine(Path.GetTempPath(), "NUCFix.Osd.LogTest." + Guid.NewGuid().ToString("N"));
            try
            {
                for (int i = 0; i < 12; i++)
                {
                    HotkeyHost.WriteLog(dir, "msg-" + i.ToString("D2"), 90, HotkeyHost.LogBackups);
                }

                string active = Path.Combine(dir, HotkeyHost.LogFileName);
                string bak1 = active + ".bak1";
                string bak2 = active + ".bak2";
                string bak3 = active + ".bak3";
                string bak4 = active + ".bak4";
                Check(File.Exists(active) && File.Exists(bak1) && File.Exists(bak2)
                    && File.Exists(bak3) && !File.Exists(bak4),
                    "osd hotkey log: size rotation keeps active plus three backups");

                byte[] raw = File.ReadAllBytes(active);
                Check(!(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF),
                    "osd hotkey log: files are written as UTF-8 without BOM");

                string[] activeLines = File.ReadAllLines(active, Encoding.UTF8);
                Check(activeLines.Length > 0
                    && activeLines[0].Length > 23
                    && activeLines[0][4] == '-' && activeLines[0][7] == '-' && activeLines[0][10] == ' ',
                    "osd hotkey log: timestamps use yyyy-MM-dd HH:mm:ss.fff");

                string activeText = File.ReadAllText(active, Encoding.UTF8);
                string bak1Text = File.ReadAllText(bak1, Encoding.UTF8);
                string bak2Text = File.ReadAllText(bak2, Encoding.UTF8);
                string bak3Text = File.ReadAllText(bak3, Encoding.UTF8);
                Check(activeText.Contains("msg-11")
                    && !bak1Text.Contains("msg-11")
                    && bak1Text.Contains("msg-09")
                    && bak2Text.Contains("msg-07")
                    && bak3Text.Contains("msg-05")
                    && !bak3Text.Contains("msg-00"),
                    "osd hotkey log: newest entries stay active while older generations shift and evict");
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        private static Dictionary<string, object> Frame(bool known, bool enabled)
        {
            Dictionary<string, object> frame = new Dictionary<string, object>();
            frame["known"] = known;
            frame["enabled"] = enabled;
            return frame;
        }

        private static void TimingConstants()
        {
            Check(OsdOverlay.HideDelayMs == 1500, "osd overlay: auto-hide delay is 1.5s");
            Check(OsdOverlay.PanelWidth == 180 && OsdOverlay.PanelHeight == 38,
                "osd overlay: panel is half size while the font stays 17");
            Check(OsdOverlay.FadeMs == 200 && OsdOverlay.HistoryOpacity == 0.3,
                "osd overlay: fade-in, row move and fade-out take 200ms; the history row keeps 30%");
            Check(OsdOverlay.RowPitch == 44
                && OsdOverlay.RowPitch * 1.25 == Math.Floor(OsdOverlay.RowPitch * 1.25)
                && OsdOverlay.RowPitch * 1.5 == Math.Floor(OsdOverlay.RowPitch * 1.5)
                && OsdOverlay.RowPitch * 1.75 == Math.Floor(OsdOverlay.RowPitch * 1.75),
                "osd overlay: the row pitch is whole device pixels at the standard scalings");
            Check(OsdOverlay.NonActivatingExStyles == 0x080000A0,
                "osd overlay: extended styles are NOACTIVATE|TOOLWINDOW|TRANSPARENT");
            Check(OsdClient.RetryDelaysMs.Length == 5
                && OsdClient.RetryDelaysMs[0] == 1000
                && OsdClient.RetryDelaysMs[4] == 10000,
                "osd client: reconnect backoff matches the console UI");
        }

        private static void TextSegments()
        {
            Check(Whole("性能", OsdText.On) && Whole("平衡", OsdText.Plain) && Whole("省电", OsdText.Eco),
                "osd text: the three profiles are one bold segment in their own colour");

            Check(Split("Win 键已锁定", "Win 键", "已锁定", OsdText.Off)
                && Split("Win 键已解锁", "Win 键", "已解锁", OsdText.On)
                && Split("Fn 键已锁定", "Fn 键", "已锁定", OsdText.Off)
                && Split("Fn 键已解锁", "Fn 键", "已解锁", OsdText.On),
                "osd text: lock toasts colour only the state word");
            Check(Split("触控板 开", "触控板 ", "开", OsdText.On)
                && Split("触控板 关", "触控板 ", "关", OsdText.Off)
                && Split("触控板切换键 开", "触控板切换键 ", "开", OsdText.On)
                && Split("触控板切换键 关", "触控板切换键 ", "关", OsdText.Off)
                && Split("飞行模式 开", "飞行模式 ", "开", OsdText.On)
                && Split("飞行模式 关", "飞行模式 ", "关", OsdText.Off)
                && Split("麦克风静音 开", "麦克风静音 ", "开", OsdText.On)
                && Split("麦克风静音 关", "麦克风静音 ", "关", OsdText.Off)
                && Split("大写锁定 开", "大写锁定 ", "开", OsdText.On)
                && Split("大写锁定 关", "大写锁定 ", "关", OsdText.Off)
                && Split("数字键盘 开", "数字键盘 ", "开", OsdText.On)
                && Split("数字键盘 关", "数字键盘 ", "关", OsdText.Off),
                "osd text: on/off toasts colour only the trailing state word");
            Check(Split("电源已连接", "电源", "已连接", OsdText.On)
                && Split("电源已断开", "电源", "已断开", OsdText.Off),
                "osd text: adapter toasts follow the same on/off colours");
            Check(Split("控制服务已断开", "控制服务", "已断开", OsdText.Off),
                "osd text: the core-lost feedback colours only the state word");

            Check(Plain("键盘亮度 0%") && Plain("键盘亮度 50%") && Plain("键盘亮度 100%"),
                "osd text: brightness levels carry no state word and stay white");
            Check(Whole("狂暴模式", OsdText.Off),
                "osd text: the benchmark wording is one bold red segment");
            Check(Split("狂暴模式 关", "狂暴模式 ", "关", OsdText.Off),
                "osd text: the benchmark-off fallback colours only the state word");
            Check(Plain(" something new "), "osd text: an unknown wording stays one white segment");
            Check(OsdText.Segment("").Length == 0 && OsdText.Segment(null).Length == 0,
                "osd text: an empty wording produces no segment");

            string[] all = { "性能", "平衡", "省电", "Win 键已锁定", "Win 键已解锁",
                "Fn 键已锁定", "Fn 键已解锁", "触控板 开", "触控板 关",
                "触控板切换键 开", "触控板切换键 关", "飞行模式 开", "飞行模式 关",
                "麦克风静音 开", "麦克风静音 关", "大写锁定 开", "大写锁定 关",
                "数字键盘 开", "数字键盘 关",
                "电源已连接", "电源已断开", "键盘亮度 0%", "键盘亮度 50%", "键盘亮度 100%",
                "狂暴模式", "狂暴模式 关", "控制服务已断开" };
            bool roundTrip = true;
            foreach (string text in all)
                if (OsdText.Join(OsdText.Segment(text)) != text) roundTrip = false;
            Check(roundTrip, "osd text: joining the segments reproduces the wording exactly");

            OsdSeg[] locked = OsdText.Segment("Win 键已锁定");
            Check(locked.Length == 2 && locked[1].Text == "已锁定",
                "osd text: the longest state suffix wins over a shorter one");
        }

        private static bool KeepsPanelSize(OsdOverlay overlay, int index)
        {
            Border panel = (Border)overlay.RowLabel(index).Parent;
            return panel.Width == OsdOverlay.PanelWidth && panel.Height == OsdOverlay.PanelHeight;
        }

        private static bool Whole(string text, string color)
        {
            OsdSeg[] segments = OsdText.Segment(text);
            return segments.Length == 1 && segments[0].Text == text
                && segments[0].Color == color && segments[0].Bold;
        }

        private static bool Plain(string text)
        {
            OsdSeg[] segments = OsdText.Segment(text);
            return segments.Length == 1 && segments[0].Text == text
                && segments[0].Color == OsdText.Plain && !segments[0].Bold;
        }

        private static bool Split(string text, string head, string word, string color)
        {
            OsdSeg[] segments = OsdText.Segment(text);
            return segments.Length == 2
                && segments[0].Text == head && segments[0].Color == OsdText.Plain && !segments[0].Bold
                && segments[1].Text == word && segments[1].Color == color && !segments[1].Bold;
        }

        private static void FullscreenGeometry()
        {
            FullscreenDetector.Rect monitor = new FullscreenDetector.Rect();
            monitor.Left = 0; monitor.Top = 0; monitor.Right = 1920; monitor.Bottom = 1080;
            FullscreenDetector.Rect exact = monitor;
            FullscreenDetector.Rect bigger = monitor;
            bigger.Left = -4; bigger.Bottom = 1084;
            FullscreenDetector.Rect smaller = monitor;
            smaller.Right = 1919;
            FullscreenDetector.Rect offset = monitor;
            offset.Left = 1; offset.Right = 1921;
            Check(FullscreenDetector.CoversMonitor(exact, monitor)
                && FullscreenDetector.CoversMonitor(bigger, monitor),
                "osd fullscreen: a window covering the monitor counts as fullscreen");
            Check(!FullscreenDetector.CoversMonitor(smaller, monitor)
                && !FullscreenDetector.CoversMonitor(offset, monitor),
                "osd fullscreen: a windowed or offset rect does not count");
            Check(FullscreenDetector.Suppresses(exact, monitor)
                && !FullscreenDetector.Suppresses(smaller, monitor),
                "osd fullscreen: suppression follows coverage of the toast monitor");
            FullscreenDetector.Rect maximized = monitor;
            maximized.Left = -7; maximized.Top = -7; maximized.Right = 1543; maximized.Bottom = 841;
            Check(!FullscreenDetector.Suppresses(maximized, monitor),
                "osd fullscreen: a maximized window stops above the taskbar and does not count");
            Check(!FullscreenDetector.ParseShowFlag(null)
                && !FullscreenDetector.ParseShowFlag(0)
                && FullscreenDetector.ParseShowFlag(1)
                && !FullscreenDetector.ParseShowFlag("1"),
                "osd fullscreen: a missing or non-dword show flag means suppress");
        }

        private static void OverlayBehaviour()
        {
            Exception error = null;
            Thread worker = new Thread(delegate()
            {
                try
                {
                    OsdOverlay overlay = new OsdOverlay();
                    Check(!overlay.ShowActivated && !overlay.Focusable && !overlay.IsHitTestVisible,
                        "osd overlay: never activates, never takes focus or clicks");
                    Check(overlay.Topmost && !overlay.ShowInTaskbar
                        && overlay.WindowStyle == WindowStyle.None && overlay.AllowsTransparency,
                        "osd overlay: topmost borderless toast outside the taskbar");
                    Check(!overlay.PanelVisible, "osd overlay: starts hidden");

                    overlay.Present("Fn 键已锁定");
                    Check(overlay.Label == "Fn 键已锁定",
                        "osd overlay: presenting sets the label");
                    Check(overlay.PanelVisible,
                        "osd overlay: presenting shows the panel");
                    overlay.Present("大写锁定 开");
                    Check(overlay.Label == "大写锁定 开" && overlay.PanelVisible,
                        "osd overlay: a new code becomes the current row");
                    Check(overlay.Label == OsdText.Join(OsdText.Segment("大写锁定 开")),
                        "osd overlay: the label reads back the joined inlines");

                    TextBlock label = overlay.RowLabel(0);
                    Run head = (Run)label.Inlines.FirstInline;
                    Check(label.Inlines.Count == 2
                        && ((SolidColorBrush)head.Foreground).Color == Colors.White,
                        "osd overlay: a state toast keeps a white prefix run");
                    overlay.Present("省电");
                    label = overlay.RowLabel(0);
                    Run eco = (Run)label.Inlines.FirstInline;
                    Check(overlay.Label == "省电" && label.Inlines.Count == 1
                        && eco.FontWeight == FontWeights.Bold
                        && ((SolidColorBrush)eco.Foreground).Color == Color.FromRgb(0x00, 0xB2, 0x60),
                        "osd overlay: a profile toast is one bold coloured run");
                    overlay.Present("");
                    Check(overlay.Label == "省电",
                        "osd overlay: an empty label does not clear the toast");
                    overlay.HidePanel();
                    Check(!overlay.PanelVisible, "osd overlay: hiding keeps the window reusable");
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            Check(worker.Join(15000), "osd overlay: window checks complete");
            Check(error == null, "osd overlay: window checks run without a window handle"
                + (error == null ? "" : " (" + error.GetType().Name + ")"));
        }

        private static void WarmUpBehaviour()
        {
            Exception error = null;
            Thread worker = new Thread(delegate()
            {
                try
                {
                    OsdOverlay overlay = new OsdOverlay();
                    Program.ArmOverlay(overlay);
                    overlay.WarmUp();
                    Check(overlay.IsWarmed && overlay.WarmUpActive && overlay.RowCount == 0 && overlay.Label == "",
                        "osd warmup: warms outside the toast queue without setting a label");
                    Check(!overlay.ShowActivated && !overlay.Focusable && !overlay.IsHitTestVisible,
                        "osd warmup: never activates or steals focus");
                    IntPtr handle = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
                    int exStyle = GetWindowLong(handle, -20);
                    Check((exStyle & OsdOverlay.NonActivatingExStyles) == OsdOverlay.NonActivatingExStyles,
                        "osd warmup: preserves non-activating extended styles");
                    overlay.FinishWarmUp();
                    Check(!overlay.WarmUpActive && !overlay.PanelVisible && overlay.ChildCount == 0,
                        "osd warmup: finishing removes the panel and hides when idle");

                    OsdOverlay racing = new OsdOverlay();
                    Program.ArmOverlay(racing);
                    racing.WarmUp();
                    racing.Present("性能");
                    Check(!racing.WarmUpActive && racing.ChildCount == 1 && racing.RowCount == 1
                        && racing.Label == "性能" && racing.PanelVisible,
                        "osd warmup: a real toast replaces the warmup panel immediately");
                    racing.FinishWarmUp();
                    Check(racing.PanelVisible && racing.RowCount == 1,
                        "osd warmup: finishing does not hide a live toast");
                    racing.HidePanel();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            Check(worker.Join(15000), "osd warmup: checks complete");
            Check(error == null, "osd warmup: completes without error"
                + (error == null ? "" : " (" + error.GetType().Name + ")"));
        }

        // The stack on a virtual timeline: toasts are presented at chosen ticks and ExpireDue is
        // walked by hand, so no check here waits on a real timer.
        private static void RowStack()
        {
            Exception error = null;
            Thread worker = new Thread(delegate()
            {
                try
                {
                    OsdOverlay overlay = new OsdOverlay();
                    Rect work = SystemParameters.WorkArea;

                    overlay.PresentAt("大写锁定 开", 0);
                    Check(overlay.RowCount == 1 && overlay.Row(0).Text == "大写锁定 开"
                        && overlay.Row(0).Role == OsdOverlay.RowRole.Current
                        && overlay.Row(0).Slot == 0 && overlay.Row(0).Opacity == 1
                        && overlay.Row(0).DueMs == OsdOverlay.HideDelayMs,
                        "osd rows: a lone toast is the current row at the bottom slot");
                    // WPF lands the window on whole device pixels, so the reported top and height
                    // can sit up to one pixel from what was asked for, half of that sideways.
                    double pixel = 1 / VisualTreeHelper.GetDpi(overlay).DpiScaleY;
                    Check(overlay.PanelVisible
                        && Math.Abs(overlay.Top + overlay.Height - (work.Bottom - 28)) <= pixel + 0.001
                        && Math.Abs(overlay.Left + overlay.Width / 2 - (work.Left + work.Width / 2)) <= pixel / 2 + 0.001,
                        "osd rows: the taller window keeps the toast's bottom edge and centre");

                    overlay.PresentAt("大写锁定 关", 400);
                    Check(overlay.RowCount == 2 && overlay.Label == "大写锁定 关"
                        && overlay.Row(0).Text == "大写锁定 关" && overlay.Row(0).Slot == 0
                        && overlay.Row(0).Role == OsdOverlay.RowRole.Current && overlay.Row(0).Opacity == 1,
                        "osd rows: a new toast is presented in the bottom slot");
                    Check(overlay.Row(1).Text == "大写锁定 开" && overlay.Row(1).Slot == 1
                        && overlay.Row(1).Role == OsdOverlay.RowRole.History
                        && overlay.Row(1).Opacity == OsdOverlay.HistoryOpacity,
                        "osd rows: the previous toast steps up one slot and keeps 30% opacity");
                    Check(overlay.Row(1).DueMs == OsdOverlay.HideDelayMs
                        && overlay.Row(0).DueMs == 400 + OsdOverlay.HideDelayMs,
                        "osd rows: each row keeps the due time it was presented with");
                    Check(KeepsPanelSize(overlay, 0) && KeepsPanelSize(overlay, 1),
                        "osd rows: every row keeps the single-row toast's 180x38 box");

                    overlay.ExpireDue(OsdOverlay.HideDelayMs - 1);
                    Check(overlay.Row(1).Role == OsdOverlay.RowRole.History,
                        "osd rows: a row waits for its own due time");

                    overlay.PresentAt("数字键盘 开", 800);
                    Check(overlay.RowCount == 3 && overlay.Label == "数字键盘 开"
                        && overlay.Row(0).Role == OsdOverlay.RowRole.Current
                        && overlay.Row(1).Text == "大写锁定 关"
                        && overlay.Row(1).Role == OsdOverlay.RowRole.History && overlay.Row(1).Slot == 1,
                        "osd rows: a third toast steps the second one up to history");
                    Check(overlay.Row(2).Text == "大写锁定 开" && overlay.Row(2).Slot == 2
                        && overlay.Row(2).Role == OsdOverlay.RowRole.Retiring && overlay.Row(2).Opacity == 0
                        && overlay.Row(2).DueMs == OsdOverlay.HideDelayMs,
                        "osd rows: the old history row moves out one more slot and fades to nothing");

                    overlay.ExpireDue(800 + OsdOverlay.FadeMs);
                    Check(overlay.RowCount == 2 && overlay.PanelVisible && overlay.Label == "数字键盘 开"
                        && overlay.Row(1).Text == "大写锁定 关"
                        && overlay.Row(1).Role == OsdOverlay.RowRole.History,
                        "osd rows: the pushed-out row is dropped 200ms later without touching the rest");

                    overlay.ExpireDue(400 + OsdOverlay.HideDelayMs);
                    Check(overlay.RowCount == 2
                        && overlay.Row(1).Role == OsdOverlay.RowRole.Retiring
                        && overlay.Row(0).Text == "数字键盘 开"
                        && overlay.Row(0).Role == OsdOverlay.RowRole.Current && overlay.Row(0).Opacity == 1,
                        "osd rows: a history row fades on its own due time while the current row stays");

                    overlay.PresentAt("数字键盘 关", 400 + OsdOverlay.HideDelayMs + 100);
                    Check(overlay.RowCount == 3 && overlay.Label == "数字键盘 关"
                        && overlay.Row(1).Text == "数字键盘 开" && overlay.Row(1).Slot == 1
                        && overlay.Row(1).Role == OsdOverlay.RowRole.History
                        && overlay.Row(1).DueMs == 800 + OsdOverlay.HideDelayMs
                        && overlay.Row(2).Text == "大写锁定 关" && overlay.Row(2).Slot == 2
                        && overlay.Row(2).Role == OsdOverlay.RowRole.Retiring,
                        "osd rows: a fading row is pushed up too and keeps fading");

                    overlay.ExpireDue(400 + OsdOverlay.HideDelayMs + 100 + OsdOverlay.FadeMs);
                    Check(overlay.RowCount == 2 && overlay.Row(1).Text == "数字键盘 开"
                        && overlay.Row(0).Text == "数字键盘 关",
                        "osd rows: a pushed fading row is still dropped on its own schedule");

                    overlay.ExpireDue(800 + OsdOverlay.HideDelayMs);
                    Check(overlay.RowCount == 2
                        && overlay.Row(1).Role == OsdOverlay.RowRole.Retiring
                        && overlay.Row(0).Role == OsdOverlay.RowRole.Current && overlay.Row(0).Opacity == 1
                        && overlay.PanelVisible,
                        "osd rows: a row that expires in the history slot leaves the current row alone");
                    overlay.ExpireDue(800 + OsdOverlay.HideDelayMs + OsdOverlay.FadeMs);
                    Check(overlay.RowCount == 1 && overlay.Label == "数字键盘 关" && overlay.PanelVisible,
                        "osd rows: the window stays up while a row remains");

                    overlay.ExpireDue(400 + OsdOverlay.HideDelayMs + 100 + OsdOverlay.HideDelayMs);
                    overlay.ExpireDue(400 + OsdOverlay.HideDelayMs + 100 + OsdOverlay.HideDelayMs
                        + OsdOverlay.FadeMs);
                    Check(overlay.RowCount == 0 && !overlay.PanelVisible,
                        "osd rows: the window hides itself once the last row is gone");

                    overlay.PresentAt("性能", 9000);
                    Check(overlay.PanelVisible && overlay.RowCount == 1 && overlay.Label == "性能",
                        "osd rows: a later toast shows the window again");
                    overlay.HidePanel();
                    Check(overlay.RowCount == 0 && !overlay.PanelVisible,
                        "osd rows: hiding drops every row at once");
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            Check(worker.Join(15000), "osd rows: stack checks complete");
            Check(error == null, "osd rows: stack checks run without a window handle"
                + (error == null ? "" : " (" + error.GetType().Name + ")"));
        }

        // The overlay must own its window before a power broadcast can reach it. This drives the
        // same startup arming the renderer uses, then proves the first real AC transition after
        // that baseline toasts once and the same side again does not.
        private static void PowerBaseline()
        {
            bool handleCreated = false;
            bool panelHidden = true;
            bool windowHidden = false;
            bool transition = true;
            bool hookToasts = true;
            bool stylesKept = false;
            Exception error = null;

            Thread worker = new Thread(delegate()
            {
                try
                {
                    OsdOverlay overlay = new OsdOverlay();
                    Program.ArmOverlay(overlay);

                    IntPtr handle = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
                    handleCreated = handle != IntPtr.Zero;
                    panelHidden = !overlay.PanelVisible;
                    windowHidden = handleCreated && !IsWindowVisible(handle);

                    byte acLine;
                    // A machine that reports no AC line (255) cannot express a transition, so the
                    // transition check only runs on a settled plug/battery reading.
                    if (OsdPower.TryRead(out acLine) && (acLine == 0 || acLine == 1))
                    {
                        byte opposite = (byte)(acLine == 1 ? 0 : 1);
                        string first = overlay.EvaluatePower(opposite);
                        string second = overlay.EvaluatePower(opposite);
                        transition = first == OsdPower.Describe(opposite) && second == null;
                    }

                    // Prove the broadcast hook is really installed: park the baseline on the
                    // opposite side, deliver a real power-status broadcast to the HWND, and
                    // require the toast to come back through PowerToast (not by calling
                    // EvaluatePower directly, which would pass even with no hook at all).
                    if (handleCreated && OsdPower.TryRead(out acLine) && (acLine == 0 || acLine == 1))
                    {
                        overlay.EvaluatePower((byte)(acLine == 1 ? 0 : 1));
                        string broadcast = null;
                        overlay.PowerToast += delegate(string text) { broadcast = text; };
                        SendMessage(handle, WmPowerBroadcast, (IntPtr)PbtApmPowerStatusChange, IntPtr.Zero);
                        hookToasts = broadcast == OsdPower.Describe(acLine);
                    }

                    overlay.Present("电源已连接");
                    IntPtr shown = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
                    stylesKept = shown != IntPtr.Zero
                        && (GetWindowLong(shown, GwlExStyle) & OsdOverlay.NonActivatingExStyles)
                            == OsdOverlay.NonActivatingExStyles;
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            Check(worker.Join(15000), "osd power: baseline checks complete");
            Check(error == null, "osd power: baseline checks run without a window handle"
                + (error == null ? "" : " (" + error.GetType().Name + ")"));
            Check(handleCreated, "osd power: startup arming creates the hidden window");
            Check(panelHidden, "osd power: startup arming leaves the panel hidden");
            Check(windowHidden, "osd power: the armed window is not natively visible");
            Check(transition, "osd power: the first real AC transition after startup toasts once");
            Check(hookToasts, "osd power: a real power broadcast reaches the hook and toasts");
            Check(stylesKept, "osd power: presenting keeps the non-activating extended styles");
            IntPtr bigWParam = IntPtr.Size == 8 ? new IntPtr(0x00007FFF00000001L) : new IntPtr(1);
            Check(OsdOverlay.IsPowerBroadcastTrigger(WmPowerBroadcast, new IntPtr(PbtApmPowerStatusChange))
                && OsdOverlay.IsPowerBroadcastTrigger(WmPowerBroadcast, new IntPtr(0x0012))
                && !OsdOverlay.IsPowerBroadcastTrigger(WmPowerBroadcast, new IntPtr(0x0004))
                && !OsdOverlay.IsPowerBroadcastTrigger(0x0010, bigWParam)
                && !OsdOverlay.IsPowerBroadcastTrigger(WmPowerBroadcast, bigWParam),
                "osd power: power broadcast filter handles 64-bit wParam without overflow");
        }

        private const int GwlExStyle = -20;
        private const int WmPowerBroadcast = 0x0218;
        private const int PbtApmPowerStatusChange = 0x000A;

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private static void PipeRead()
        {
            string name = "NUCFix.Osd.SelfTest." + Process.GetCurrentProcess().Id;
            using (NamedPipeServerStream server = new NamedPipeServerStream(
                name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
            {
                OsdClient client = new OsdClient(name);
                List<Dictionary<string, object>> frames = new List<Dictionary<string, object>>();
                ManualResetEvent received = new ManualResetEvent(false);
                int count = 0;

                client.Frame += delegate(Dictionary<string, object> frame)
                {
                    lock (frames) { frames.Add(frame); }
                    if (Interlocked.Increment(ref count) == 2) received.Set();
                };

                client.Start();
                server.WaitForConnection();
                Push(server, "{\"event\":\"osd\",\"seq\":1,\"type\":\"FnLock\",\"status\":0,\"enabled\":true}\n");
                Push(server, "{\"event\":\"osd\",\"seq\":2,\"type\":\"CapsLock\",\"status\":0,\"enabled\":true}\n");

                Check(received.WaitOne(5000), "osd client: reads line-delimited frames");

                Dictionary<string, object> first = null;
                Dictionary<string, object> second = null;
                lock (frames)
                {
                    if (frames.Count > 0) first = frames[0];
                    if (frames.Count > 1) second = frames[1];
                }
                Check(first != null && (string)first["type"] == "FnLock" && (bool)first["enabled"],
                    "osd client: keeps the vendor type and the enable flag");
                Check(second != null && Convert.ToInt64(second["seq"]) == 2
                    && (string)second["type"] == "CapsLock",
                    "osd client: a second frame in the same read is not lost");

                Check(client.SendIntent("profileNext"),
                    "osd client: a hotkey intent sends over the same duplex session (" + client.SendError + ")");
                byte[] intentBuffer = new byte[256];
                IAsyncResult intentRead = server.BeginRead(intentBuffer, 0, intentBuffer.Length, null, null);
                Check(intentRead.AsyncWaitHandle.WaitOne(3000),
                    "osd client: the intent reaches the core side of the pipe");
                int intentCount = server.EndRead(intentRead);
                Check(Encoding.UTF8.GetString(intentBuffer, 0, intentCount).Trim()
                    == "{\"event\":\"intent\",\"item\":\"profileNext\"}",
                    "osd client: the intent payload is the shape core parses");
                Check(!client.SendIntent("profile") && !client.SendIntent(""),
                    "osd client: an item that is not a hotkey command is refused locally");

                Stopwatch timer = Stopwatch.StartNew();
                client.Stop();
                timer.Stop();
                Check(timer.ElapsedMilliseconds < 2000, "osd client: stop unblocks the reader");
            }
        }

        private static void Push(NamedPipeServerStream server, string line)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            IAsyncResult async = server.BeginWrite(bytes, 0, bytes.Length, null, null);
            if (!async.AsyncWaitHandle.WaitOne(3000)) throw new TimeoutException("osd selftest push");
            server.EndWrite(async);
        }
    }
}