using System;
using System.IO;
using System.Windows;

namespace NUCFix.Setup
{
    internal static class SetupSelfTest
    {
        private static int _failures;

        public static int Run()
        {
            _failures = 0;

            EmbeddedResources();
            ExtractAndCleanup();
            InstallClassification();
            StageProgressMapping();
            ArgumentBuilding();
            PathRelocationLogic();
            WindowVisualSmoke();

            Console.WriteLine(_failures == 0 ? "setup selftest: PASS" : "setup selftest: FAIL (" + _failures + ")");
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

        private static void EmbeddedResources()
        {
            string error;
            Check(PayloadExtractor.VerifyEmbeddedResources(out error),
                "payload: all 10 resources embedded" + (error.Length == 0 ? "" : " (" + error + ")"));
        }

        private static void ExtractAndCleanup()
        {
            string uninstDir = null;
            string fullDir = null;
            try
            {
                uninstDir = PayloadExtractor.ExtractToTemp(true);
                int uninstCount = Directory.GetFiles(uninstDir).Length;
                Check(uninstCount == 4 && File.Exists(Path.Combine(uninstDir, "NUCFix.Installer.exe")),
                    "payload: uninstall extraction writes 4 files");

                fullDir = PayloadExtractor.ExtractToTemp(false);
                int fullCount = Directory.GetFiles(fullDir).Length;
                Check(fullCount == 10 && File.Exists(Path.Combine(fullDir, "NUCFix.Ui.exe"))
                    && File.Exists(Path.Combine(fullDir, "uniwillservice-1.0.3.11.json")),
                    "payload: full extraction writes 10 files");
            }
            catch (Exception ex)
            {
                Check(false, "payload: extraction threw " + ex.Message);
            }
            finally
            {
                PayloadExtractor.TryDeleteDirectory(uninstDir);
                PayloadExtractor.TryDeleteDirectory(fullDir);
            }
            Check((uninstDir == null || !Directory.Exists(uninstDir))
                && (fullDir == null || !Directory.Exists(fullDir)),
                "payload: temp directories removed after extraction");
        }

        private static void InstallClassification()
        {
            Check(InstallDetector.Classify(false, "", false, false, false) == InstallStatusKind.NotInstalled,
                "detect: clean machine is NotInstalled");
            Check(InstallDetector.Classify(false, "", false, true, false) == InstallStatusKind.Orphaned,
                "detect: service without state is Orphaned");
            Check(InstallDetector.Classify(false, "", false, false, true) == InstallStatusKind.Orphaned,
                "detect: dir without state is Orphaned");
            Check(InstallDetector.Classify(true, "installed", false, true, true) == InstallStatusKind.Installed,
                "detect: complete state is Installed");
            Check(InstallDetector.Classify(true, "verified", false, true, true) == InstallStatusKind.Installed,
                "detect: verified state is Installed");
            Check(InstallDetector.Classify(true, "patched", false, false, false) == InstallStatusKind.PartialOrFailed,
                "detect: mid-install state is PartialOrFailed");
            Check(InstallDetector.Classify(true, "uninstalled-degraded", true, false, false) == InstallStatusKind.Degraded,
                "detect: degraded state is Degraded");
        }

        private static void StageProgressMapping()
        {
            string label;
            int pct;
            string[] installStages =
            {
                "preflight", "snapshot", "vendor-stopped", "patched", "files",
                "service", "startup", "vendor-started", "core-started", "verified", "installed"
            };
            int prev = 0;
            bool installOk = true;
            foreach (string stage in installStages)
            {
                if (!SetupRunner.MapStage(SetupAction.Install, stage, out label, out pct)
                    || string.IsNullOrEmpty(label) || pct <= prev || pct > 100)
                {
                    installOk = false;
                    break;
                }
                prev = pct;
            }
            Check(installOk, "progress: install stages advance monotonically to 100");

            string[] upgradeStages =
            {
                "upgrade-uninstall", "uninstall-stop", "uninstall-restore", "uninstall-cleanup",
                "uninstall-verify", "upgrade-install", "preflight", "snapshot", "patched",
                "files", "core-started", "verified", "installed"
            };
            prev = 0;
            bool upgradeOk = true;
            foreach (string stage in upgradeStages)
            {
                if (!SetupRunner.MapStage(SetupAction.Upgrade, stage, out label, out pct)
                    || string.IsNullOrEmpty(label) || pct <= prev || pct > 100)
                {
                    upgradeOk = false;
                    break;
                }
                prev = pct;
            }
            Check(upgradeOk, "progress: upgrade stages advance monotonically to 100");

            Check(SetupRunner.ExtractStageToken("2026-12-30 18:00:00.001 stage=patched") == "patched"
                && SetupRunner.ExtractStageToken("stage=uninstall-restore") == "uninstall-restore"
                && SetupRunner.ExtractStageToken("no stage token here") == "",
                "progress: stage token extraction handles timestamped lines");
        }

        private static void ArgumentBuilding()
        {
            string clearArgs = SetupRunner.BuildArguments(SetupAction.Upgrade, @"C:\temp\p\", @"C:\dl\NUCFix.Setup.exe", false);
            Check(clearArgs.IndexOf("--clear-config", StringComparison.Ordinal) >= 0
                && clearArgs.IndexOf("--uninstaller \"C:\\dl\\NUCFix.Setup.exe\"", StringComparison.Ordinal) >= 0
                && clearArgs.IndexOf("--no-start-ui", StringComparison.Ordinal) >= 0
                && clearArgs.IndexOf("\\\"", StringComparison.Ordinal) < 0,
                "args: upgrade clear-config trims trailing slashes and includes uninstaller");

            string keepArgs = SetupRunner.BuildArguments(SetupAction.Upgrade, @"C:\temp\p", @"C:\dl\NUCFix.Setup.exe", true);
            Check(keepArgs.IndexOf("--keep-config", StringComparison.Ordinal) >= 0,
                "args: upgrade keep-config passes flag");

            string uninstArgs = SetupRunner.BuildArguments(SetupAction.Uninstall, @"C:\temp\p", @"C:\dl\NUCFix.Setup.exe", false);
            Check(uninstArgs == "uninstall --payload \"C:\\temp\\p\"",
                "args: uninstall omits uninstaller and ui flags");
        }

        private static void PathRelocationLogic()
        {
            Check(Program.IsPathUnder(@"C:\Program Files\NUCFix\NUCFix.Uninstall.exe", @"C:\Program Files\NUCFix"),
                "path: detects executable inside install dir");
            Check(!Program.IsPathUnder(@"C:\Program Files\NUCFix2\NUCFix.Setup.exe", @"C:\Program Files\NUCFix"),
                "path: ignores sibling prefix dir");
            Check(Program.ShouldRelocate(@"C:\Program Files\NUCFix\NUCFix.Uninstall.exe", false),
                "path: relocates when launched from install dir");
            Check(!Program.ShouldRelocate(@"D:\Downloads\NUCFix.Setup.exe", false),
                "path: does not relocate normal setup run from Downloads");
            Check(Program.ShouldRelocate(Path.Combine(Path.GetTempPath(), "NUCFix-Uninstall-abc", "NUCFix.Uninstall.exe"), true) == false,
                "path: does not re-relocate uninstall already inside temp");
        }

        private static void WindowVisualSmoke()
        {
            try
            {
                Size size = new Size(540, 460);
                Rect rect = new Rect(0, 0, 540, 460);

                SetupTheme.Apply(false, false, new RgbColor(0x00, 0x78, 0xD4));
                DetectedInstallInfo installed = new DetectedInstallInfo();
                installed.Kind = InstallStatusKind.Installed;
                installed.Stage = "installed";
                installed.InstalledVersion = "0.3.0";
                installed.InstallDir = @"C:\Program Files\NUCFix";
                installed.HasDesiredConfig = true;
                installed.OldNssRunning = true;

                SetupWindow win = new SetupWindow(installed, false, @"D:\NUCFix.Setup.exe", null, false, null);
                win.Measure(size);
                win.Arrange(rect);
                Check(IsFinite(win.DesiredSize), "ui: light theme installed overview measures cleanly");

                SetupTheme.Apply(true, true, new RgbColor(0x00, 0x78, 0xD4));
                win.ShowOverviewForTest(installed, false);
                win.Measure(size);
                win.Arrange(rect);
                Check(IsFinite(win.DesiredSize), "ui: dark accent theme overview survives brush mutation");

                win.ShowProgressForTest("正在应用驱动服务补丁...", 44);
                win.Measure(size);
                win.Arrange(rect);
                Check(IsFinite(win.DesiredSize), "ui: progress view measures cleanly");

                win.ShowResultForTest(true, "安装完成", "已成功安装", SetupAction.Install, false);
                win.Measure(size);
                win.Arrange(rect);
                Check(IsFinite(win.DesiredSize), "ui: result view measures cleanly");

                DetectedInstallInfo fresh = new DetectedInstallInfo();
                fresh.Kind = InstallStatusKind.NotInstalled;
                fresh.InstallDir = @"C:\Program Files\NUCFix";
                SetupWindow uninstWin = new SetupWindow(installed, true, @"C:\temp\NUCFix.Uninstall.exe", null, false, null);
                uninstWin.ShowOverviewForTest(fresh, true);
                uninstWin.Measure(size);
                uninstWin.Arrange(rect);
                Check(IsFinite(uninstWin.DesiredSize), "ui: uninstall window measures cleanly");
            }
            catch (Exception ex)
            {
                Check(false, "ui: visual smoke threw " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static bool IsFinite(Size size)
        {
            return !double.IsNaN(size.Width) && !double.IsInfinity(size.Width)
                && !double.IsNaN(size.Height) && !double.IsInfinity(size.Height);
        }
    }
}
