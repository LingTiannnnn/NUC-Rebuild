using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace NUCFix.Tray
{
    internal static class TraySelfTest
    {
        private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64 };

        public static int Run()
        {
            List<string> lines = new List<string>();
            int failures = 0;

            CheckMapping(lines, ref failures);
            CheckIcon(lines, ref failures, "NUCFix.Tray.logo-black");
            CheckIcon(lines, ref failures, "NUCFix.Tray.logo-white");
            CheckDebounce(lines, ref failures);
            CheckOptions(lines, ref failures);
            CheckPalette(lines, ref failures);
            CheckTextMapping(lines, ref failures);
            CheckSnapshot(lines, ref failures);
            CheckIdle(lines, ref failures);
            CheckPathResolution(lines, ref failures);

            bool light = TrayTheme.SystemUsesLight();
            lines.Add("theme: systemUsesLight=" + light + " resource=" + TrayTheme.ResourceName(light));

            string text = string.Join(Environment.NewLine, lines.ToArray());
            try
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "nucfix-tray-selftest.txt"), text);
            }
            catch
            {
            }
            Console.WriteLine(text);
            return failures == 0 ? 0 : 1;
        }

        private static void CheckMapping(List<string> lines, ref int failures)
        {
            bool ok = TrayTheme.ResourceName(true) == "NUCFix.Tray.logo-black"
                && TrayTheme.ResourceName(false) == "NUCFix.Tray.logo-white";
            Record(lines, ref failures, ok, "mapping: light taskbar -> black tile, dark -> white tile");
        }

        private static void CheckIcon(List<string> lines, ref int failures, string name)
        {
            foreach (int size in Sizes)
            {
                Stream stream = null;
                try
                {
                    stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
                    if (stream == null)
                    {
                        Record(lines, ref failures, false, name + " " + size + "px: resource missing");
                        continue;
                    }

                    bool ok;
                    using (Icon icon = new Icon(stream, new Size(size, size)))
                    {
                        ok = icon.Width == size && icon.Height == size;
                        using (Bitmap bitmap = icon.ToBitmap())
                            ok = ok && bitmap.Width == size && bitmap.Height == size;
                    }
                    Record(lines, ref failures, ok, name + " " + size + "px: load");
                }
                catch (Exception ex)
                {
                    Record(lines, ref failures, false, name + " " + size + "px: " + ex.GetType().Name);
                }
                finally
                {
                    if (stream != null) stream.Dispose();
                }
            }
        }

        private static void CheckDebounce(List<string> lines, ref int failures)
        {
            bool ok = !TrayHost.DebounceAllows(0) && !TrayHost.DebounceAllows(4999)
                && TrayHost.DebounceAllows(5000) && TrayHost.DebounceAllows(6000)
                && TrayHost.ElapsedMs(int.MinValue, int.MaxValue - 5000) == 5001
                && TrayHost.ElapsedMs(int.MinValue, int.MaxValue - 299) == 300;
            Record(lines, ref failures, ok,
                "debounce: only one left click lands per five seconds, including across the tick-count wrap");
        }

        private static void CheckOptions(List<string> lines, ref int failures)
        {
            TrayOptions parsed = TrayOptions.Parse(new[] { "--tray-pipe", "Custom.Name-1" });
            bool ok = parsed.TrayPipeName == "Custom.Name-1";
            parsed = TrayOptions.Parse(new[] { "--tray-pipe", "bad name" });
            ok = ok && parsed.TrayPipeName == "";
            parsed = TrayOptions.Parse(new string[0]);
            ok = ok && parsed.TrayPipeName == "NUCFix.Status.Watch.v1";
            parsed = TrayOptions.Parse(new[] { "--status-pipe", "Old.Name" });
            ok = ok && parsed.TrayPipeName == "NUCFix.Status.Watch.v1";
            ok = ok && TrayOptions.IsSafePipeName("NUCFix.Status.Watch.v1");
            ok = ok && !TrayOptions.IsSafePipeName("");
            ok = ok && !TrayOptions.IsSafePipeName("a\"b");
            ok = ok && !TrayOptions.IsSafePipeName(new string('a', 201));
            Record(lines, ref failures, ok, "options: tray pipe names are validated before use");
        }

        private static void CheckPalette(List<string> lines, ref int failures)
        {
            TrayPalette dark = TrayPalette.For(false);
            bool ok = dark.Accent.ToArgb() == Color.FromArgb(0x6A, 0xC7, 0xE5).ToArgb()
                && dark.Plain.ToArgb() == Color.FromArgb(0xFF, 0xFF, 0xFF).ToArgb()
                && dark.Eco.ToArgb() == Color.FromArgb(0x00, 0xB2, 0x60).ToArgb()
                && dark.Off.ToArgb() == Color.FromArgb(0xE7, 0x48, 0x56).ToArgb()
                && dark.Good.ToArgb() == Color.FromArgb(0x57, 0xC4, 0x6A).ToArgb()
                && dark.Alert.ToArgb() == Color.FromArgb(0xE7, 0x48, 0x56).ToArgb()
                && dark.Muted.ToArgb() == Color.FromArgb(0xA3, 0xAD, 0xBE).ToArgb();
            Record(lines, ref failures, ok, "palette: dark theme uses the osd mode colours");

            TrayPalette light = TrayPalette.For(true);
            ok = light.Accent.ToArgb() == Color.FromArgb(0x1F, 0x7A, 0x99).ToArgb()
                && light.Plain.ToArgb() == Color.FromArgb(0x22, 0x26, 0x2E).ToArgb()
                && light.Eco.ToArgb() == Color.FromArgb(0x2E, 0x7D, 0x32).ToArgb()
                && light.Off.ToArgb() == Color.FromArgb(0xE7, 0x48, 0x56).ToArgb()
                && light.Good.ToArgb() == Color.FromArgb(0x2E, 0x7D, 0x32).ToArgb()
                && light.Muted.ToArgb() == Color.FromArgb(0x6B, 0x72, 0x80).ToArgb();
            Record(lines, ref failures, ok, "palette: light theme darkens the same hues");

            TrayPalette crimsonDark = TrayPalette.For(false, true, new RgbColor(0x62, 0x13, 0x15));
            TrayPalette yellowLight = TrayPalette.For(true, true, new RgbColor(0xFF, 0xB9, 0x00));
            bool accentOk = crimsonDark.Header.ToArgb() != dark.Header.ToArgb()
                && yellowLight.Header.ToArgb() != light.Header.ToArgb()
                && ThemePrefs.ContrastRatio(
                    new RgbColor(crimsonDark.Header.R, crimsonDark.Header.G, crimsonDark.Header.B),
                    new RgbColor(crimsonDark.HeaderInk.R, crimsonDark.HeaderInk.G, crimsonDark.HeaderInk.B)) >= 5.0
                && ThemePrefs.ContrastRatio(
                    new RgbColor(yellowLight.Header.R, yellowLight.Header.G, yellowLight.Header.B),
                    new RgbColor(yellowLight.HeaderInk.R, yellowLight.HeaderInk.G, yellowLight.HeaderInk.B)) >= 5.0
                && crimsonDark.Good.ToArgb() == dark.Good.ToArgb()
                && crimsonDark.Alert.ToArgb() == dark.Alert.ToArgb()
                && crimsonDark.Accent.ToArgb() == dark.Accent.ToArgb()
                && crimsonDark.Eco.ToArgb() == dark.Eco.ToArgb()
                && crimsonDark.Off.ToArgb() == dark.Off.ToArgb()
                && yellowLight.Good.ToArgb() == light.Good.ToArgb()
                && yellowLight.Alert.ToArgb() == light.Alert.ToArgb()
                && yellowLight.Accent.ToArgb() == light.Accent.ToArgb()
                && ThemePrefs.ResolveTrayLight(ThemeMode.Auto, true)
                && !ThemePrefs.ResolveTrayLight(ThemeMode.Auto, false)
                && ThemePrefs.ResolveTrayLight(ThemeMode.Light, false)
                && !ThemePrefs.ResolveTrayLight(ThemeMode.Dark, true);
            Record(lines, ref failures, accentOk,
                "palette: windows accent colors header/border while keeping semantic status hues intact");
        }

        private static void CheckTextMapping(List<string> lines, ref int failures)
        {
            bool ok = TrayStatusText.Profile("Performance", false, true).Text == "性能"
                && TrayStatusText.Profile("Balanced", false, true).Text == "平衡"
                && TrayStatusText.Profile("BatterySaver", false, true).Text == "省电"
                && TrayStatusText.Profile("Balanced", true, true).Text == "狂暴"
                && TrayStatusText.Profile("Balanced", false, false).Text == "—"
                && TrayStatusText.Profile("Unknown", false, true).Text == "—";
            Record(lines, ref failures, ok, "text: performance modes and the benchmark override");

            ok = TrayStatusText.Fan(false, true, true, 1).Text == "性能"
                && TrayStatusText.Fan(false, true, true, 2).Text == "标准"
                && TrayStatusText.Fan(false, true, true, 3).Text == "静音"
                && TrayStatusText.Fan(true, true, true, 1).Text == "满速"
                && TrayStatusText.Fan(false, true, true, 0).Text == "—"
                && TrayStatusText.Fan(false, true, false, 1).Text == "—"
                && TrayStatusText.Fan(false, false, true, 1).Text == "—";
            Record(lines, ref failures, ok, "text: fan modes, full speed only while benchmarking");

            ok = TrayStatusText.Passive(true, true).Text == "开启"
                && TrayStatusText.Passive(true, false).Text == "关闭"
                && TrayStatusText.Passive(false, true).Text == "—";
            Record(lines, ref failures, ok, "text: passive cooling keeps unknown unknown");

            ok = TrayStatusText.Charge("AcMode", -1).Text == "100%"
                && TrayStatusText.Charge("BestBattery", -1).Text == "65%"
                && TrayStatusText.Charge("Custom", 80).Text == "80%"
                && TrayStatusText.Charge("Custom", 49).Text == "—"
                && TrayStatusText.Charge("Custom", 101).Text == "—"
                && TrayStatusText.Charge("Unknown", 80).Text == "—";
            Record(lines, ref failures, ok, "text: the charge limit maps presets and rejects stray values");

            ok = TrayStatusText.Service(true).Text == "运行中"
                && TrayStatusText.Service(false).Text == "出错"
                && TrayStatusText.Console(true, true).Text == "运行中"
                && TrayStatusText.Console(false, false).Text == "已屏蔽"
                && TrayStatusText.Console(true, false).Text == "出错"
                && TrayStatusText.Console(false, true).Text == "出错"
                && TrayStatusText.Osd(true, false).Text == "运行中"
                && TrayStatusText.Osd(false, false).Text == "未启用"
                && TrayStatusText.Osd(false, true).Text == "出错";
            Record(lines, ref failures, ok, "text: backend words follow the agreed states");
        }

        private static void CheckSnapshot(List<string> lines, ref int failures)
        {
            const string benchmark =
                "{\"ok\":true,\"snapshot\":{\"connected\":true,\"everConnected\":true,"
                + "\"benchmarkMode\":true,\"benchmarkModeKnown\":true,"
                + "\"passiveCooling\":false,\"passiveCoolingKnown\":true,"
                + "\"powerKnown\":true,\"powerPluggedIn\":true,\"profile\":\"Performance\","
                + "\"batteryMode\":\"Custom\",\"batteryCharge\":80,"
                + "\"profiles\":[{\"index\":\"Performance\",\"ac\":{\"fanMode\":2},\"dc\":{\"fanMode\":3}}]}}";
            TrayDeviceState state = StatusSnapshot.Parse(benchmark);
            bool ok = state.Answered && state.Profile.Text == "狂暴" && state.Fan.Text == "满速"
                && state.Passive.Text == "关闭" && state.Charge.Text == "80%";
            Record(lines, ref failures, ok, "snapshot: the benchmark locks the fan at full speed");

            const string normal =
                "{\"ok\":true,\"snapshot\":{\"connected\":true,\"everConnected\":true,"
                + "\"benchmarkMode\":false,\"benchmarkModeKnown\":true,"
                + "\"passiveCooling\":true,\"passiveCoolingKnown\":true,"
                + "\"powerKnown\":true,\"powerPluggedIn\":false,\"profile\":\"Performance\","
                + "\"batteryMode\":\"AcMode\",\"batteryCharge\":-1,"
                + "\"profiles\":[{\"index\":\"Performance\",\"ac\":{\"fanMode\":1},\"dc\":{\"fanMode\":3}}]}}";
            state = StatusSnapshot.Parse(normal);
            ok = state.Answered && state.Profile.Text == "性能" && state.Fan.Text == "静音"
                && state.Passive.Text == "开启" && state.Charge.Text == "100%";
            Record(lines, ref failures, ok, "snapshot: the battery side picks the dc fan mode");

            state = StatusSnapshot.Parse(normal.Replace("\"powerKnown\":true", "\"powerKnown\":false"));
            ok = state.Fan.Text == "—";
            Record(lines, ref failures, ok, "snapshot: an unknown power side hides the fan mode");

            state = StatusSnapshot.Parse(normal.Replace("\"profiles\":[{\"index\":\"Performance\",\"ac\":{\"fanMode\":1},\"dc\":{\"fanMode\":3}}]", "\"profiles\":[]"));
            ok = state.Profile.Text == "性能" && state.Fan.Text == "—";
            Record(lines, ref failures, ok, "snapshot: a missing profile row hides the fan mode");

            state = StatusSnapshot.Parse(
                "{\"ok\":true,\"snapshot\":{\"connected\":false,\"everConnected\":false}}");
            ok = state.Answered && state.Profile.Text == "—" && state.Fan.Text == "—";
            Record(lines, ref failures, ok,
                "snapshot: an answering core with no device side keeps the rows unknown");

            state = StatusSnapshot.Parse("{broken");
            ok = !state.Answered && state.Profile.Text == "—";
            Record(lines, ref failures, ok, "snapshot: broken json yields no device rows");

            const string keyboard =
                "{\"ok\":true,\"snapshot\":{\"connected\":true,\"everConnected\":true,"
                + "\"powerKnown\":true,\"powerPluggedIn\":true,"
                + "\"keyboardLedsEnabled\":false,\"keyboardLedsEnabledKnown\":true,"
                + "\"keyboardIdleTimerKnown\":true,\"keyboardIdleTimerAc\":5,\"keyboardIdleTimerDc\":30}}";
            state = StatusSnapshot.Parse(keyboard);
            ok = state.Answered && state.PowerKnown && state.PluggedIn
                && state.KeyboardKnown && !state.KeyboardOn
                && state.IdleAc == 5 && state.IdleDc == 30;
            Record(lines, ref failures, ok, "snapshot: keyboard idle inputs are parsed");

            const string config =
                "{\"ok\":true,\"event\":\"config\",\"keyboardLedsEnabled\":true,"
                + "\"keyboardLedsEnabledKnown\":true,\"keyboardIdleTimerKnown\":true,"
                + "\"keyboardIdleTimerAc\":0,\"keyboardIdleTimerDc\":30,\"keyboardLightSeq\":7}";
            TrayIdleConfig idleConfig = StatusSnapshot.ParseConfig(config);
            ok = idleConfig != null && idleConfig.Keyboard.Known && idleConfig.Keyboard.On
                && idleConfig.Keyboard.TimersKnown && idleConfig.Keyboard.IdleAc == 0
                && idleConfig.Keyboard.IdleDc == 30 && idleConfig.Keyboard.LightSeq == 7;
            Record(lines, ref failures, ok, "config: the watch push carries the switch, both timers and the light counter");

            idleConfig = StatusSnapshot.ParseConfig(
                "{\"ok\":true,\"event\":\"config\",\"keyboardLedsEnabled\":true,"
                + "\"keyboardLedsEnabledKnown\":true,\"keyboardIdleTimerKnown\":false}");
            ok = idleConfig != null && idleConfig.Keyboard.Known && idleConfig.Keyboard.On
                && !idleConfig.Keyboard.TimersKnown && idleConfig.Keyboard.IdleAc == -1
                && idleConfig.Keyboard.IdleDc == -1 && idleConfig.Keyboard.LightSeq == -1
                && !idleConfig.Lightbar.Known && !idleConfig.Lightbar.TimersKnown
                && idleConfig.Lightbar.IdleAc == -1 && !idleConfig.TakeoverKnown;
            Record(lines, ref failures, ok, "config: unknown fields stay unread instead of a guess");

            ok = StatusSnapshot.ParseConfig("{broken") == null
                && StatusSnapshot.ParseConfig("") == null;
            Record(lines, ref failures, ok, "config: broken frames are rejected");

            TrayIdleConfig both = StatusSnapshot.ParseConfig(
                "{\"ok\":true,\"event\":\"config\",\"keyboardLedsEnabled\":true,"
                + "\"keyboardLedsEnabledKnown\":true,\"keyboardIdleTimerKnown\":true,"
                + "\"keyboardIdleTimerAc\":0,\"keyboardIdleTimerDc\":30,\"keyboardLightSeq\":7,"
                + "\"lightbarSwitchEnabled\":true,\"lightbarProfileKnown\":true,"
                + "\"lightbarIdleTimerKnown\":true,\"lightbarIdleTimerAc\":5,"
                + "\"lightbarIdleTimerDc\":30,\"lightbarLightSeq\":9,"
                + "\"vendorConsoleEnabled\":false,\"vendorConsoleKnown\":true}");
            ok = both != null && both.Lightbar.Known && both.Lightbar.On
                && both.Lightbar.TimersKnown && both.Lightbar.IdleAc == 5
                && both.Lightbar.IdleDc == 30 && both.Lightbar.LightSeq == 9
                && both.TakeoverKnown && both.Takeover;
            Record(lines, ref failures, ok,
                "config: the lightbar channel and the takeover decision are parsed");
        }

        private static void CheckIdle(List<string> lines, ref int failures)
        {
            long freq = System.Diagnostics.Stopwatch.Frequency;
            long now = freq * 100;

            bool ok = IdleMonitor.ActiveThresholdSeconds(true, 5, 30) == 5
                && IdleMonitor.ActiveThresholdSeconds(false, 5, 30) == 30;
            Record(lines, ref failures, ok, "idle: the active side picks the AC or DC timer");

            ok = IdleMonitor.ActiveThresholdSeconds(true, -1, 30) == -1
                && IdleMonitor.ActiveThresholdSeconds(false, 5, -1) == -1;
            Record(lines, ref failures, ok, "idle: an unread timer on either side stays unknown");

            ok = IdleMonitor.ShouldArmTimer(true, true, 5)
                && !IdleMonitor.ShouldArmTimer(false, true, 5)
                && !IdleMonitor.ShouldArmTimer(true, false, 5)
                && !IdleMonitor.ShouldArmTimer(true, true, 0);
            Record(lines, ref failures, ok, "idle: only a known, on, positive timer arms");

            ok = IdleMonitor.ShouldTakeOver(true, false) && !IdleMonitor.ShouldTakeOver(true, true)
                && !IdleMonitor.ShouldTakeOver(false, false) && !IdleMonitor.ShouldTakeOver(false, true);
            Record(lines, ref failures, ok,
                "idle: the self clock takes over only when the vendor console is known blocked");

            ok = IdleMonitor.ShouldDim(true, true, 5, false)
                && !IdleMonitor.ShouldDim(true, true, 5, true)
                && !IdleMonitor.ShouldDim(true, false, 5, false)
                && !IdleMonitor.ShouldDim(false, true, 5, false)
                && !IdleMonitor.ShouldDim(true, true, 0, false);
            Record(lines, ref failures, ok,
                "idle: dim once at the threshold, never twice or when off/unknown/no-timeout");

            ok = IdleMonitor.ShouldRestore(true) && !IdleMonitor.ShouldRestore(false);
            Record(lines, ref failures, ok, "idle: only a cut the monitor owns is restored");

            ok = IdleMonitor.DeadlineReached(now, now)
                && IdleMonitor.DeadlineReached(now + 1, now)
                && !IdleMonitor.DeadlineReached(now - 1, now)
                && !IdleMonitor.DeadlineReached(now, long.MaxValue);
            Record(lines, ref failures, ok,
                "idle: the deadline fires at or after its timestamp, never when disarmed");

            ok = IdleMonitor.RemainingMs(now - 4 * freq, now, 5) == 1000
                && IdleMonitor.RemainingMs(now - 5 * freq, now, 5) == 0
                && IdleMonitor.RemainingMs(now - 6 * freq, now, 5) == 0
                && IdleMonitor.RemainingMs(now, now, 5) == 5000;
            Record(lines, ref failures, ok,
                "idle: remaining time counts down and clamps at zero when overdue");

            string[] patterns = IdleMonitor.BuiltInKeyboardPatterns;
            ok = IdleMonitor.IsBuiltInKeyboard(
                    @"\\?\ACPI#MSFT0001#4&1513ce6c&0#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", patterns)
                && !IdleMonitor.IsBuiltInKeyboard(
                    @"\\?\HID#VID_EB33&PID_0001&MI_02&Col04#8&c8f6314&0&0003#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}", patterns)
                && !IdleMonitor.IsBuiltInKeyboard(
                    @"\\?\HID#VID_249A&PID_5C2F&MI_00#8&ea88a07&0&0000#{378de44c-56ef-11d1-bc8c-00a0c91405dd}", patterns);
            Record(lines, ref failures, ok,
                "idle: the built-in keyboard matches, the external keyboard and mouse do not");

            ok = !IdleMonitor.IsBuiltInKeyboard(null, patterns)
                && !IdleMonitor.IsBuiltInKeyboard("", patterns)
                && !IdleMonitor.IsBuiltInKeyboard("MSFT0001", new string[0])
                && !IdleMonitor.IsBuiltInKeyboard("MSFT0001", null);
            Record(lines, ref failures, ok, "idle: empty names or patterns never match");

            ok = IdleMonitor.IsBuiltInKeyboard("msft0001", patterns);
            Record(lines, ref failures, ok, "idle: the device match is case-insensitive");

            ok = IdleMonitor.PowerSideChanged(true, true, false, true)
                && IdleMonitor.PowerSideChanged(true, true, true, false)
                && !IdleMonitor.PowerSideChanged(true, true, true, true)
                && !IdleMonitor.PowerSideChanged(true, true, false, false)
                && !IdleMonitor.PowerSideChanged(false, true, false, true)
                && !IdleMonitor.PowerSideChanged(true, false, false, true);
            Record(lines, ref failures, ok,
                "idle: an AC/DC switch is detected only between two known states");

            ok = IdleMonitor.ShouldRestoreOnConfig(true, true, 0, 5000)
                && IdleMonitor.ShouldRestoreOnConfig(true, true, 0, 0)
                && IdleMonitor.ShouldRestoreOnConfig(true, true, 30, 5000)
                && !IdleMonitor.ShouldRestoreOnConfig(true, true, 30, 0)
                && !IdleMonitor.ShouldRestoreOnConfig(false, true, 0, 5000)
                && !IdleMonitor.ShouldRestoreOnConfig(true, false, 0, 5000);
            Record(lines, ref failures, ok,
                "idle: a config push releases an owned cut when the timer is gone or now exceeds the idle");

            ok = IdleMonitor.ConfigTouched(true, false, 0, 0, true, true, 0, 0);
            Record(lines, ref failures, ok,
                "idle: a known switch change restarts the clock");

            ok = IdleMonitor.ConfigTouched(true, true, 0, 0, true, true, 5, 0)
                && IdleMonitor.ConfigTouched(true, true, 5, 30, true, true, 5, 60);
            Record(lines, ref failures, ok,
                "idle: a known tier change on either side restarts the clock");

            ok = !IdleMonitor.ConfigTouched(true, true, 5, 30, true, true, 5, 30)
                && !IdleMonitor.ConfigTouched(false, false, -1, -1, true, true, 5, 30)
                && !IdleMonitor.ConfigTouched(true, true, 5, 30, false, false, 5, 30);
            Record(lines, ref failures, ok,
                "idle: an unchanged frame or one filling in an unknown value keeps the clock");

            ok = !IdleMonitor.LightApplied(-1, 4)
                && !IdleMonitor.LightApplied(0, -1)
                && !IdleMonitor.LightApplied(4, 4)
                && IdleMonitor.LightApplied(4, 5)
                && IdleMonitor.LightApplied(5, 4);
            Record(lines, ref failures, ok,
                "idle: only a changed, previously known light counter invalidates an owned cut");
        }

        private static void CheckPathResolution(List<string> lines, ref int failures)
        {
            string direct = UiActivation.ResolveUiPath(@"C:\app",
                delegate(string path) { return path == @"C:\app\NUCFix.Ui.exe"; });
            Record(lines, ref failures, direct == @"C:\app\NUCFix.Ui.exe",
                "path: the installed layout resolves next to the tray");

            string dev = UiActivation.ResolveUiPath(@"C:\repo\src\NUCFix.Core\bin",
                delegate(string path)
                {
                    return path.EndsWith(@"NUCFix.Ui\bin\NUCFix.Ui.exe",
                        StringComparison.OrdinalIgnoreCase);
                });
            Record(lines, ref failures,
                dev.EndsWith(@"NUCFix.Ui\bin\NUCFix.Ui.exe", StringComparison.OrdinalIgnoreCase),
                "path: the dev layout falls back to the sibling project");
        }

        private static void Record(List<string> lines, ref int failures, bool ok, string what)
        {
            if (!ok) failures++;
            lines.Add((ok ? "pass: " : "fail: ") + what);
        }
    }
}
