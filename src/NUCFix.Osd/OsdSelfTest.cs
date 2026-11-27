using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Windows;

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
            TimingConstants();
            FullscreenGeometry();
            OverlayBehaviour();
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
            Check(OsdCodes.Describe("MicrophoneMute", 0) == "麦克风静音 开"
                && OsdCodes.Describe("MicrophoneMute", 1) == "麦克风静音 关",
                "osd codes: microphone mute status0 means muted (measured)");
            Check(OsdPower.Describe(1) == "电源已连接"
                && OsdPower.Describe(0) == "电源已断开"
                && OsdPower.Describe(255) == null,
                "osd power: adapter toast text follows the AC line status");
            Check(OsdCodes.Describe("RGBKeyboardBrightness", 0) == "键盘亮度 0%"
                && OsdCodes.Describe("RGBKeyboardBrightness", 1) == "键盘亮度 50%"
                && OsdCodes.Describe("RGBKeyboardBrightness", 2) == "键盘亮度 100%",
                "osd codes: keyboard brightness is a three-level percent");
            Check(OsdCodes.Describe("TouchpadOn", 1) == "触摸板 开"
                && OsdCodes.Describe("TouchpadOn", 0) == "触摸板 关"
                && OsdCodes.Describe("DisableTouchpadToggle", 1) == "触摸板 开",
                "osd codes: touchpad types are same-direction");
            Check(OsdCodes.Describe("AirplaneMode", 1) == "飞行模式 开"
                && OsdCodes.Describe("AirplaneMode", 0) == "飞行模式 关",
                "osd codes: airplane mode is same-direction");
            Check(OsdCodes.Describe("PerformanceMode", 1) == "高性能"
                && OsdCodes.Describe("PerformanceMode", 2) == "均衡"
                && OsdCodes.Describe("PerformanceMode", 3) == "省电",
                "osd codes: performance status is a ProfileIndex");
        }

        private static void IgnoredTypes()
        {
            string[] pending = { "NumPad", "PowerAdapter" };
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
            Check(Program.DecideFrame(Frame(true, true)) == OsdFrameAction.Render,
                "osd frame: a settled enabled frame renders");
            Check(Program.DecideFrame(Frame(true, false)) == OsdFrameAction.Stop,
                "osd frame: a settled disabled frame stops the renderer");
            Check(Program.DecideFrame(Frame(false, false)) == OsdFrameAction.Ignore,
                "osd frame: an unknown flag never stops the renderer");
            Check(Program.DecideFrame(Frame(false, true)) == OsdFrameAction.Ignore,
                "osd frame: an unknown flag is ignored even when enabled is set");

            Dictionary<string, object> legacy = new Dictionary<string, object>();
            legacy["enabled"] = false;
            Check(Program.DecideFrame(legacy) == OsdFrameAction.Ignore,
                "osd frame: a frame without known degrades to unknown, not to off");
            Check(Program.DecideFrame(null) == OsdFrameAction.Ignore,
                "osd frame: a null frame is ignored");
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
            Check(OsdOverlay.NonActivatingExStyles == 0x080000A0,
                "osd overlay: extended styles are NOACTIVATE|TOOLWINDOW|TRANSPARENT");
            Check(OsdClient.RetryDelaysMs.Length == 5
                && OsdClient.RetryDelaysMs[0] == 1000
                && OsdClient.RetryDelaysMs[4] == 10000,
                "osd client: reconnect backoff matches the console UI");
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
                    Check(overlay.PanelVisible && overlay.Label == "Fn 键已锁定",
                        "osd overlay: presenting shows the label");
                    overlay.Present("大写锁定 开");
                    Check(overlay.Label == "大写锁定 开" && overlay.PanelVisible,
                        "osd overlay: a new code replaces the label");
                    overlay.Present("");
                    Check(overlay.Label == "大写锁定 开",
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

        private static void PipeRead()
        {
            string name = "NUCFix.Osd.SelfTest." + Process.GetCurrentProcess().Id;
            using (NamedPipeServerStream server = new NamedPipeServerStream(
                name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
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