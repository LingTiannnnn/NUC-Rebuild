using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using IntelSDK;

namespace NUCFix.Core
{
    // Deterministic, hardware-free checks for the parts the pipe acceptance run cannot reach:
    // queue collapsing, shutdown draining, and snapshot shape.
    internal static class SelfTest
    {
        private static int _failures;

        public static int Run()
        {
            _failures = 0;

            CoalesceKeepsLatestBody();
            PickedItemIsNotReplaced();
            CloseFailsAbandonedWork();
            RefreshOutcomeCoalesces();
            RefreshErrorType();
            ControlCatalog();
            WriteConfirmation();
            DesiredStateLifecycle();
            DesiredStateStoreRoundtrip();
            DesiredStateStoreRejectsBadFiles();
            DesiredStateStoreMigratesV1();
            DesiredStateStoreSurvivesWriteFailure();
            ReplayItemMapping();
            ReplayOrderAndStableWindow();
            ReplayRetriesAreBounded();
            ReplayInterruptionAndDisconnect();
            ReplayManualWriteAndSkip();
            ReplayKeyboardLightingGating();
            PowerResumeReconcile();
            NullKeyWritesDoNotCoalesce();
            SnapshotLifecycle();
            KeyLockStateCache();
            DisplayModeStateCache();
            KeyboardLightingStateCache();
            FanCurveStateCache();
            FanCurveParsing();
            FanCurveRules();
            RefreshBudget();
            LightbarStateCache();
            OsdEventCache();
            OsdPushPipe();
            StatusFrameResponds();
            StatusPipeNameGuard();
            StatusPushPipe();
            TrayCommandLine();
            SessionWatchdog();
            LogRotation();
            ConsoleComponentKnowledge();
            PerformanceProfileRefresh();
            EngineLifecycle();
            WorkerGuard();

            Console.WriteLine(_failures == 0 ? "selftest: PASS" : "selftest: FAIL (" + _failures + ")");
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

        private static void CoalesceKeepsLatestBody()
        {
            WorkQueue queue = new WorkQueue();
            WorkItem first = queue.Enqueue("k", delegate { return "old"; });
            WorkItem second = queue.Enqueue("k", delegate { return "new"; });

            Check(ReferenceEquals(first, second), "coalesce: same key collapses into one item");

            WorkItem taken = queue.Take(0);
            Check(taken != null && ReferenceEquals(taken, first), "coalesce: item queued exactly once");
            Check(taken != null && (string)taken.Body() == "new", "coalesce: latest body wins");

            queue.Complete(taken, "new", null);
            Check((string)first.Completion.Task.Result == "new", "coalesce: collapsed callers complete");
            Check(queue.Take(0) == null, "coalesce: nothing left behind");
        }

        private static void PickedItemIsNotReplaced()
        {
            WorkQueue queue = new WorkQueue();
            WorkItem first = queue.Enqueue("k", delegate { return "first"; });
            WorkItem taken = queue.Take(0);
            Check(ReferenceEquals(first, taken), "picked: queued item is the taken one");

            WorkItem second = queue.Enqueue("k", delegate { return "second"; });
            Check(!ReferenceEquals(first, second), "picked: in-flight item is not reused");

            WorkItem next = queue.Take(0);
            Check(next != null && ReferenceEquals(next, second), "picked: newer request is queued");
            Check(next != null && (string)next.Body() == "second", "picked: newer body preserved");

            queue.Complete(taken, "first", null);
            queue.Complete(next, "second", null);
            Check((string)first.Completion.Task.Result == "first", "picked: original result intact");
        }

        private static void CloseFailsAbandonedWork()
        {
            WorkQueue queue = new WorkQueue();
            WorkItem item = queue.Enqueue("k", delegate { return "x"; });
            queue.Close(new ObjectDisposedException("selftest"));

            Check(item.Completion.Task.IsFaulted, "close: abandoned item faults");
            Check(queue.Take(0) == null, "close: queue drained");

            WorkItem late = queue.Enqueue("k", delegate { return "y"; });
            Check(late.Completion.Task.IsFaulted, "close: post-close enqueue fails immediately");
        }

        private static void RefreshOutcomeCoalesces()
        {
            WorkQueue queue = new WorkQueue();
            RefreshOutcome first = new RefreshOutcome { Snapshot = new Dictionary<string, object>(), Read = false };
            RefreshOutcome second = new RefreshOutcome { Snapshot = new Dictionary<string, object>(), Read = true };

            WorkItem a = queue.Enqueue("refresh", delegate { return first; });
            WorkItem b = queue.Enqueue("refresh", delegate { return second; });
            Check(ReferenceEquals(a, b), "refresh: coalesced request shares one item");

            WorkItem taken = queue.Take(0);
            RefreshOutcome outcome = taken == null ? null : taken.Body() as RefreshOutcome;
            Check(outcome != null && outcome.Read,
                "refresh: coalesced outcome carries the actual read flag");
        }

        private static void RefreshErrorType()
        {
            Exception inner = new TimeoutException("selftest");
            Exception unwrapped = Engine.UnwrapAggregate(new AggregateException(inner));
            Check(ReferenceEquals(inner, unwrapped), "refresh: aggregate unwrap keeps the inner type");
        }

        private static void PerformanceProfileRefresh()
        {
            Check(Engine.ShouldRefreshProfiles("PerformanceMode", 1, 0)
                && Engine.ShouldRefreshProfiles("PerformanceMode", 5, 4),
                "engine: a new performance-mode OSD event triggers a profile re-read");
            Check(!Engine.ShouldRefreshProfiles("PerformanceMode", 4, 4)
                && !Engine.ShouldRefreshProfiles("FnLock", 5, 4)
                && !Engine.ShouldRefreshProfiles("", 0, 0),
                "engine: repeated or unrelated OSD events do not re-read profiles");
            Check(Engine.ShouldSkipProfilesRead("core") && !Engine.ShouldSkipProfilesRead("vendor"),
                "engine: a core-origin performance frame skips the profile re-read");
            Check(Engine.ShouldExitBenchmark("PerformanceMode", true)
                && !Engine.ShouldExitBenchmark("PerformanceMode", false)
                && !Engine.ShouldExitBenchmark("FnLock", true),
                "engine: the first performance-key event under benchmark exits benchmark");
            Check(Engine.ShouldRestoreKeyboardPower("RGBKeyboardBrightness", 1, 0, true, false),
                "engine: a new brightness event with the keyboard off restores the power switch");
            Check(!Engine.ShouldRestoreKeyboardPower("RGBKeyboardBrightness", 1, 1, true, false)
                && !Engine.ShouldRestoreKeyboardPower("RGBKeyboardBrightness", 1, 0, true, true)
                && !Engine.ShouldRestoreKeyboardPower("RGBKeyboardBrightness", 1, 0, false, false)
                && !Engine.ShouldRestoreKeyboardPower("PerformanceMode", 1, 0, true, false),
                "engine: repeated, already-on, unknown, or unrelated events do not restore power");

            Check(Engine.ShouldRestoreForLostOwner(true, false, 2000, 2000)
                && !Engine.ShouldRestoreForLostOwner(true, false, 1999, 2000)
                && !Engine.ShouldRestoreForLostOwner(true, true, 60000, 2000)
                && !Engine.ShouldRestoreForLostOwner(false, false, 60000, 2000),
                "engine: a cut is restored only after the tray has been absent past the grace");
            Check(Engine.ShouldRetryIdleRestore(true, true, 1000, 1000)
                && !Engine.ShouldRetryIdleRestore(true, true, 999, 1000)
                && !Engine.ShouldRetryIdleRestore(true, false, 60000, 1000)
                && !Engine.ShouldRetryIdleRestore(false, true, 60000, 1000),
                "engine: a deferred restore retries only while connected and past the interval");

            byte[] report = KeyboardHidBrightness.BuildReport(0);
            Check(report.Length == 9 && report[0] == 0 && report[1] == 0x09
                && report[2] == 0x02 && report[3] == 0
                && report[4] == 0 && report[5] == 0 && report[6] == 0
                && report[7] == 0 && report[8] == 0,
                "idle: the HID brightness report mirrors the vendor 0x09 frame");
            report = KeyboardHidBrightness.BuildReport(73);
            Check(report[3] == 73, "idle: the HID report carries the requested level");

            Check(KeyboardHidBrightness.ActiveLevel(100, 0, true) == 100
                && KeyboardHidBrightness.ActiveLevel(100, 30, false) == 30
                && KeyboardHidBrightness.ActiveLevel(150, 30, true) == 100
                && KeyboardHidBrightness.ActiveLevel(-1, 30, true) == -1,
                "idle: the active side and level follow the profile and power line");
        }

        private static void ConsoleComponentKnowledge()
        {
            Check(ConsoleComponent.EnabledName == "UniwillConsole.exe" &&
                ConsoleComponent.BlockedName == "1UniwillConsole.bak",
                "console: the managed rename pair names are fixed");
            Check(ConsoleComponent.IsRenamePair(ConsoleComponent.BlockedPath) &&
                ConsoleComponent.IsRenamePair(ConsoleComponent.EnabledPath),
                "console: both pair names are recognized, whichever one T0 captured");
            Check(ConsoleComponent.CounterpartPath(ConsoleComponent.BlockedPath) == ConsoleComponent.EnabledPath &&
                ConsoleComponent.CounterpartPath(ConsoleComponent.EnabledPath) == ConsoleComponent.BlockedPath,
                "console: the counterpart resolves in both directions");
            Check(!ConsoleComponent.IsRenamePair(
                System.IO.Path.Combine(ConsoleComponent.InstallDirectory, "other.bak")),
                "console: an unrelated .bak in the same directory is not a pair");
            Check(!ConsoleComponent.IsRenamePair(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), ConsoleComponent.BlockedName)),
                "console: the same file name outside the vendor directory is not a pair");
            Check(!ConsoleComponent.IsRenamePair(null) && !ConsoleComponent.IsRenamePair(""),
                "console: an empty manifest path is not a pair");
            Check(!ConsoleComponent.IsOriginal(
                System.IO.Path.Combine(ConsoleComponent.InstallDirectory, "nucfix-selftest-missing.exe")),
                "console: a missing file is never the vendor original");

            string temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "NUCFix.SelfTest." + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                System.IO.File.WriteAllBytes(temp, new byte[] { 1, 2, 3, 4 });
                Check(!ConsoleComponent.IsOriginal(temp), "console: the hash guard rejects foreign bytes");
            }
            finally
            {
                try { System.IO.File.Delete(temp); }
                catch { }
            }

            bool present = ConsoleComponent.EnabledPresent;
            bool blocked = ConsoleComponent.BlockedPresent;
            bool enabled;
            bool known = ConsoleComponent.TryReadEnabled(out enabled);
            Check(known == (present != blocked), "console: exactly one name in place is a known state");
            Check(!known || enabled == present, "console: the known state reports the name that is in place");

            StateCache consoleCache = new StateCache();
            UniwillClient consoleClient = new UniwillClient("ws://127.0.0.1:1/UniwillService", consoleCache, null);
            bool readEnabled;
            bool readKnown = consoleClient.TryReadVendorConsole(out readEnabled);
            Dictionary<string, object> consoleSnapshot = consoleCache.Build();
            object snapshotEnabled;
            object snapshotKnown;
            consoleSnapshot.TryGetValue("vendorConsoleEnabled", out snapshotEnabled);
            consoleSnapshot.TryGetValue("vendorConsoleKnown", out snapshotKnown);
            Check(readKnown == known && (!known || readEnabled == enabled) &&
                Convert.ToBoolean(snapshotKnown, CultureInfo.InvariantCulture) == known &&
                (!known || Convert.ToBoolean(snapshotEnabled, CultureInfo.InvariantCulture) == enabled),
                "console: the readback refreshes the cache without a connection or a refresh request");
        }

        private static void ControlCatalog()
        {
            string canonical;
            string error;

            Check(PerformanceControls.KnownItems.Length == 38, "catalog: thirty-eight control items");

            string commandCanonical;
            string commandError;
            Check(PerformanceControls.TryCanonicalize("profileNext", true, out commandCanonical, out commandError)
                && commandCanonical == "true"
                && PerformanceControls.TryCanonicalize("benchmarkToggle", "true", out commandCanonical, out commandError)
                && commandCanonical == "true",
                "command: both hotkey items accept a trigger value");
            Check(!PerformanceControls.TryCanonicalize("profileNext", "false", out commandCanonical, out commandError)
                && !PerformanceControls.TryCanonicalize("profileNext", "yes", out commandCanonical, out commandError)
                && !PerformanceControls.TryCanonicalize("benchmarkToggle", 1, out commandCanonical, out commandError),
                "command: a non-trigger value is refused");
            Check(PerformanceControls.IsCommandItem("profileNext")
                && PerformanceControls.IsCommandItem("benchmarkToggle")
                && !PerformanceControls.IsCommandItem("profile"),
                "command: only the two hotkey items are commands");
            string commandKey;
            Check(!ReplayItems.TryKeyFor("profileNext", "true", out commandKey)
                && !ReplayItems.TryKeyFor("benchmarkToggle", "true", out commandKey),
                "command: hotkey commands are transient and never enter the state file or replay");
            Check(OsdPipeServer.ParseIntent("{\"event\":\"intent\",\"item\":\"profileNext\"}") == "profileNext"
                && OsdPipeServer.ParseIntent("{\"event\":\"intent\",\"item\":\"benchmarkToggle\"}") == "benchmarkToggle",
                "osd intent: both hotkey commands parse off the renderer pipe");
            Check(OsdPipeServer.ParseIntent("{\"event\":\"intent\",\"item\":\"profile\"}") == null
                && OsdPipeServer.ParseIntent("{\"event\":\"osd\",\"item\":\"profileNext\"}") == null
                && OsdPipeServer.ParseIntent("not json") == null
                && OsdPipeServer.ParseIntent("") == null
                && OsdPipeServer.ParseIntent(null) == null,
                "osd intent: a non-intent frame or an unknown item is refused");
            Check(PerformanceControls.IsKnownItem("vendorConsole") && PerformanceControls.IsBoolItem("vendorConsole"),
                "catalog: vendorConsole is a known bool item");
            string consoleCanonical;
            string consoleError;
            Check(PerformanceControls.TryCanonicalize("vendorConsole", true, out consoleCanonical, out consoleError)
                && consoleCanonical == "true", "catalog: vendorConsole canonical true");
            Check(PerformanceControls.TryCanonicalize("vendorConsole", "false", out consoleCanonical, out consoleError)
                && consoleCanonical == "false", "catalog: vendorConsole canonical false");
            Check(!PerformanceControls.TryCanonicalize("vendorConsole", "C:\\any\\path.exe",
                out consoleCanonical, out consoleError), "catalog: vendorConsole rejects a path argument");
            string consoleKey;
            Check(!ReplayItems.TryKeyFor("vendorConsole", "true", out consoleKey)
                && !ReplayItems.IsReplayableKey("vendorConsole"),
                "catalog: vendorConsole stays out of the replay set");
            string colorCanonical;
            string colorError;
            Check(PerformanceControls.TryCanonicalize("displayModeConfig",
                "Reading|40|50|60|5000|128|128|128", out colorCanonical, out colorError)
                && colorCanonical == "Reading|40|50|60|5000|128|128|128",
                "catalog: displayModeConfig canonical round trip");
            Check(!PerformanceControls.TryCanonicalize("displayModeConfig",
                "Reading|40|50|60|5050|128|128|128", out colorCanonical, out colorError),
                "catalog: displayModeConfig rejects an off-step color temperature");
            Check(!PerformanceControls.TryCanonicalize("displayModeConfig",
                "Reading|101|50|60|5000|128|128|128", out colorCanonical, out colorError),
                "catalog: displayModeConfig rejects an out-of-range brightness");
            Check(!PerformanceControls.TryCanonicalize("displayModeConfig",
                "Reading|40|50|60|5000|256|128|128", out colorCanonical, out colorError),
                "catalog: displayModeConfig rejects an out-of-range channel");
            Check(!PerformanceControls.TryCanonicalize("displayModeConfig",
                "NoSuchMode|40|50|60|5000|128|128|128", out colorCanonical, out colorError),
                "catalog: displayModeConfig rejects an unknown mode");
            Check(!PerformanceControls.TryCanonicalize("displayModeConfig",
                "Reading|40|50|60|5000|128|128", out colorCanonical, out colorError),
                "catalog: displayModeConfig rejects a short tuple");
            string colorKey;
            Check(ReplayItems.TryKeyFor("displayModeConfig", "Reading|40|50|60|5000|128|128|128", out colorKey)
                && colorKey == "displayModeConfig.Reading"
                && ReplayItems.IsReplayableKey(colorKey)
                && ReplayItems.BaseItem(colorKey) == "displayModeConfig",
                "catalog: displayModeConfig replays per mode");
            Check(ReplayItems.IsReplayableKey("displayModeManagement")
                && !ReplayItems.IsReplayableKey("displayModeConfig.NoSuchMode"),
                "catalog: management replays, unknown mode keys do not");
            string recoverKey;
            Check(PerformanceControls.TryCanonicalize("displayModeRecover", "Custom", out colorCanonical, out colorError)
                && colorCanonical == "Custom"
                && !PerformanceControls.TryCanonicalize("displayModeRecover", "custom", out colorCanonical, out colorError)
                && !ReplayItems.TryKeyFor("displayModeRecover", "Custom", out recoverKey),
                "catalog: displayModeRecover is a transient exact-name item");
            Check(PerformanceControls.IsBoolItem("displayModeManagement"),
                "catalog: displayModeManagement is a bool item");
            Check(PerformanceControls.IsKnownItem("keyOsd") && PerformanceControls.IsBoolItem("keyOsd"),
                "catalog: keyOsd is a known bool item");
            string osdCanonical;
            string osdError;
            Check(PerformanceControls.TryCanonicalize("keyOsd", true, out osdCanonical, out osdError)
                && osdCanonical == "true", "catalog: keyOsd canonical true");
            Check(PerformanceControls.TryCanonicalize("keyOsd", "false", out osdCanonical, out osdError)
                && osdCanonical == "false", "catalog: keyOsd canonical false");
            Check(!PerformanceControls.TryCanonicalize("keyOsd", "1", out osdCanonical, out osdError),
                "catalog: keyOsd rejects numeric strings");
            Check(PerformanceControls.IsKnownItem("keyTouchpadLock") && PerformanceControls.IsBoolItem("keyTouchpadLock"),
                "catalog: keyTouchpadLock is a known bool item");
            string touchpadCanonical;
            string touchpadError;
            Check(PerformanceControls.TryCanonicalize("keyTouchpadLock", true, out touchpadCanonical, out touchpadError)
                && touchpadCanonical == "true", "catalog: keyTouchpadLock canonical true");
            Check(PerformanceControls.TryCanonicalize("keyTouchpadLock", "false", out touchpadCanonical, out touchpadError)
                && touchpadCanonical == "false", "catalog: keyTouchpadLock canonical false");
            Check(!PerformanceControls.TryCanonicalize("keyTouchpadLock", "1", out touchpadCanonical, out touchpadError),
                "catalog: keyTouchpadLock rejects numeric strings");
            string touchpadKey;
            Check(ReplayItems.IsReplayableKey("keyTouchpadLock")
                && ReplayItems.TryKeyFor("keyTouchpadLock", "true", out touchpadKey) && touchpadKey == "keyTouchpadLock"
                && ReplayItems.IsReplayableValue("keyTouchpadLock", "true")
                && !ReplayItems.IsReplayableValue("keyTouchpadLock", "1"),
                "catalog: keyTouchpadLock maps to its own replay key and validates canonical bool");
            Check(ReplayItems.IsReplayableKey("keyOsd")
                && ReplayItems.Order[23] == "keyTouchpadLock" && ReplayItems.Order[24] == "keyOsd",
                "catalog: keyOsd replays right after keyTouchpadLock");
            string osdKey;
            Check(ReplayItems.TryKeyFor("keyOsd", "true", out osdKey) && osdKey == "keyOsd",
                "catalog: keyOsd maps to its own replay key");
            Check(ReplayItems.IsReplayableValue("keyOsd", "true") && !ReplayItems.IsReplayableValue("keyOsd", "1"),
                "catalog: keyOsd replay value validation");
            Dictionary<string, object> osdCatalog = CapabilityCatalog.Build();
            List<object> osdGroups = (List<object>)osdCatalog["groups"];
            int osdItemCount = 0;
            int osdTakenOver = 0;
            bool osdShortcutsHasNumPad = false;
            bool osdBatteryHasRate = false;
            foreach (object groupObj in osdGroups)
            {
                Dictionary<string, object> group = (Dictionary<string, object>)groupObj;
                foreach (object itemObj in (List<object>)group["items"])
                {
                    Dictionary<string, object> item = (Dictionary<string, object>)itemObj;
                    osdItemCount++;
                    if ((bool)item["takenOver"]) osdTakenOver++;
                    string id = (string)item["id"];
                    if (id == "keyNumPad") osdShortcutsHasNumPad = true;
                    if (id == "batteryChargeRate") osdBatteryHasRate = true;
                }
            }
            Check(osdItemCount == 24 && osdTakenOver == 21, "catalog: 24 items / 21 taken over");
            Check(!osdShortcutsHasNumPad && !osdBatteryHasRate,
                "catalog: neither keyNumPad nor batteryChargeRate is a vendor write item");
            Check(CapabilityCatalog.TakenOverItems.Length == 21, "catalog: taken-over list has 21 entries");

            Check(PerformanceControls.TryCanonicalize("profile", "Performance", out canonical, out error)
                && canonical == "Performance", "catalog: profile Performance canonical");
            Check(PerformanceControls.TryCanonicalize("profile", "Balanced", out canonical, out error)
                && canonical == "Balanced", "catalog: profile Balanced canonical");
            Check(PerformanceControls.TryCanonicalize("profile", "BatterySaver", out canonical, out error)
                && canonical == "BatterySaver", "catalog: profile BatterySaver canonical");
            Check(PerformanceControls.TryCanonicalize("whisperMode", "Quieter", out canonical, out error)
                && canonical == "Quieter", "catalog: whisper mode canonical");
            Check(PerformanceControls.TryCanonicalize("batteryMode", "BestBattery", out canonical, out error)
                && canonical == "BestBattery", "catalog: battery mode canonical");
            for (int i = 0; i < PerformanceControls.DisplayModeNames.Length; i++)
            {
                string modeName = PerformanceControls.DisplayModeNames[i];
                Check(PerformanceControls.TryCanonicalize("displayMode", modeName, out canonical, out error)
                    && canonical == modeName, "catalog: display mode canonical " + modeName);
            }
            Check(!PerformanceControls.TryCanonicalize("displayMode", "video", out canonical, out error)
                && error == "invalid value: video", "catalog: display mode case is exact");
            Check(!PerformanceControls.TryCanonicalize("displayMode", "2", out canonical, out error)
                && error == "invalid value: 2", "catalog: display mode rejects numeric strings");
            Check(!PerformanceControls.TryCanonicalize("displayMode", "Cinema", out canonical, out error)
                && error == "invalid value: Cinema", "catalog: display mode rejects unknown names");
            Check(PerformanceControls.TryCanonicalize("whisperFps", "45", out canonical, out error)
                && canonical == "45", "catalog: whisper fps canonical");
            Check(PerformanceControls.TryCanonicalize("whisperFps", 60.0, out canonical, out error)
                && canonical == "60", "catalog: whisper fps accepts JSON number");
            Check(!PerformanceControls.TryCanonicalize("whisperFps", "50", out canonical, out error),
                "catalog: whisper fps rejects non-step value");
            Check(PerformanceControls.TryCanonicalize("batteryChargeLimit", 80, out canonical, out error)
                && canonical == "80", "catalog: battery charge limit canonical");
            Check(!PerformanceControls.TryCanonicalize("batteryChargeLimit", "85", out canonical, out error),
                "catalog: battery charge limit rejects non-step value");
            Check(!PerformanceControls.TryCanonicalize("batteryChargeLimit", "101", out canonical, out error),
                "catalog: battery charge limit rejects out of range");
            Check(PerformanceControls.TryCanonicalize("profileConfig", "Balanced|2|2|2|2", out canonical, out error)
                && canonical == "Balanced|2|2|2|2", "catalog: profile config canonical");
            Check(!PerformanceControls.TryCanonicalize("profileConfig", "Balanced|1|3|2|1", out canonical, out error),
                "catalog: profile config rejects quiet fan with performance power");
            Check(!PerformanceControls.TryCanonicalize("profileConfig", "Balanced|0|1|2|1", out canonical, out error),
                "catalog: profile config rejects out of range mode");
            Check(!PerformanceControls.TryCanonicalize("profileConfig", "Balanced|2|2|2", out canonical, out error),
                "catalog: profile config rejects malformed value");
            Check(PerformanceControls.TryCanonicalize("benchmarkMode", true, out canonical, out error)
                && canonical == "true", "catalog: bool json true canonical");
            Check(PerformanceControls.TryCanonicalize("passiveCooling", "False", out canonical, out error)
                && canonical == "false", "catalog: bool string false canonical");
            Check(PerformanceControls.TryCanonicalize("keyWinLock", true, out canonical, out error)
                && canonical == "true", "catalog: key win lock json true canonical");
            Check(PerformanceControls.TryCanonicalize("keyWinLock", "false", out canonical, out error)
                && canonical == "false", "catalog: key win lock string false canonical");
            Check(PerformanceControls.TryCanonicalize("keyFnLock", false, out canonical, out error)
                && canonical == "false", "catalog: key fn lock json false canonical");
            Check(PerformanceControls.TryCanonicalize("keyFnLock", "True", out canonical, out error)
                && canonical == "true", "catalog: key fn lock string true canonical");
            Check(!PerformanceControls.TryCanonicalize("keyWinLock", "maybe", out canonical, out error)
                && error == "invalid value: maybe", "catalog: key win lock rejects non-boolean text");
            Check(!PerformanceControls.TryCanonicalize("keyFnLock", "maybe", out canonical, out error)
                && error == "invalid value: maybe", "catalog: key fn lock rejects non-boolean text");
            Check(PerformanceControls.ApplyGapMs("keyWinLock") == 1000
                && PerformanceControls.ApplyGapMs("keyFnLock") == 1000
                && PerformanceControls.ApplyGapMs("keyTouchpadLock") == 1000
                && PerformanceControls.ApplyGapMs("displayMode") == 0
                && PerformanceControls.ApplyGapMs("profile") == 0
                && PerformanceControls.ApplyGapMs("keyboardLedsEnabled") == 0,
                "catalog: key locks hold a one second apply gap");

            Check(PerformanceControls.TryCanonicalize("keyboardLedsEnabled", true, out canonical, out error)
                && canonical == "true", "catalog: keyboard switch json true canonical");
            Check(PerformanceControls.TryCanonicalize("keyboardLedsEnabled", "False", out canonical, out error)
                && canonical == "false", "catalog: keyboard switch string false canonical");
            Check(PerformanceControls.TryCanonicalize("keyboardColor", "#00ff00", out canonical, out error)
                && canonical == "00FF00", "catalog: keyboard color accepts a hash and lower case");
            Check(PerformanceControls.TryCanonicalize("keyboardColor", "A1b2C3", out canonical, out error)
                && canonical == "A1B2C3", "catalog: keyboard color canonicalizes to upper case");
            Check(!PerformanceControls.TryCanonicalize("keyboardColor", "00FF0", out canonical, out error)
                && error == "invalid value: 00FF0", "catalog: keyboard color rejects a short value");
            Check(!PerformanceControls.TryCanonicalize("keyboardColor", "GG0000", out canonical, out error)
                && error == "invalid value: GG0000", "catalog: keyboard color rejects non-hex text");
            Check(PerformanceControls.TryCanonicalize("keyboardBrightnessAc", 55, out canonical, out error)
                && canonical == "55", "catalog: keyboard AC brightness canonical");
            Check(PerformanceControls.TryCanonicalize("keyboardBrightnessDc", "0", out canonical, out error)
                && canonical == "0", "catalog: keyboard DC brightness accepts zero");
            Check(!PerformanceControls.TryCanonicalize("keyboardBrightnessAc", "101", out canonical, out error)
                && error == "invalid value: 101", "catalog: keyboard brightness rejects above 100");
            Check(!PerformanceControls.TryCanonicalize("keyboardBrightnessDc", "-1", out canonical, out error)
                && error == "invalid value: -1", "catalog: keyboard brightness rejects negatives");
            Check(PerformanceControls.TryCanonicalize("keyboardColor", "FFA500", out canonical, out error)
                && canonical == "FFA500", "catalog: a warm color keeps the user request");
            Check(PerformanceControls.TryCanonicalize("keyboardColor", "FFFF00", out canonical, out error)
                && canonical == "FFFF00", "catalog: an out-of-gamut warm color is not projected");
            RGB red = new RGB { R = 0xFF, G = 0x00, B = 0x00 };
            RGB limit = new RGB { R = 0xFF, G = 178, B = 0x00 };
            RGB over = new RGB { R = 0xFF, G = 179, B = 0x00 };
            RGB yellow = new RGB { R = 0xFF, G = 0xFF, B = 0x00 };
            RGB green = new RGB { R = 0x00, G = 0xFF, B = 0x00 };
            Check(KeyboardLighting.FormatColor(KeyboardLighting.ProjectColor(red)) == "FF0000"
                && KeyboardLighting.FormatColor(KeyboardLighting.ProjectColor(limit)) == "FF7C00"
                && KeyboardLighting.FormatColor(KeyboardLighting.ProjectColor(over)) == "FF7D00"
                && KeyboardLighting.FormatColor(KeyboardLighting.ProjectColor(yellow)) == "FFB200"
                && KeyboardLighting.FormatColor(KeyboardLighting.ProjectColor(green)) == "00FF00",
                "catalog: warm projection uses the vendor scale at its boundaries");
            Check(KeyboardLighting.IsWarmColor(new RGB { R = 230, G = 100, B = 19 }) == false
                && KeyboardLighting.IsWarmColor(new RGB { R = 231, G = 100, B = 19 }) == true
                && KeyboardLighting.IsWarmColor(new RGB { R = 231, G = 100, B = 20 }) == false,
                "catalog: warm color condition is R>230 and B<20");
            Check(PerformanceControls.MatchesReadback("keyboardColor", "FFA500", "FF7300")
                && PerformanceControls.MatchesReadback("keyboardColor", "FFA500", "FFA500")
                && !PerformanceControls.MatchesReadback("keyboardColor", "FFA500", "FF5000")
                && PerformanceControls.MatchesReadback("profile", "Balanced", "Balanced")
                && !PerformanceControls.MatchesReadback("profile", "Balanced", "Performance"),
                "catalog: readback matching accepts the vendor projection");
            Check(PerformanceControls.ShouldSkipApply("keyboardColor", "FFA500", "FF7300")
                && PerformanceControls.ShouldSkipApply("keyboardColor", "FFA500", "FFA500")
                && !PerformanceControls.ShouldSkipApply("keyboardColor", "FFA500", "FF0000")
                && !PerformanceControls.ShouldSkipApply("profile", "Balanced", "Balanced"),
                "catalog: only an already-satisfied color write is skipped");
            Check(PerformanceControls.TryCanonicalize("keyboardIdleTimerAc", 300, out canonical, out error)
                && canonical == "300", "catalog: keyboard AC idle timer canonical");
            Check(PerformanceControls.TryCanonicalize("keyboardIdleTimerDc", "0", out canonical, out error)
                && canonical == "0", "catalog: keyboard DC idle timer accepts off");
            Check(PerformanceControls.TryCanonicalize("keyboardIdleTimerAc", "86400", out canonical, out error)
                && canonical == "86400", "catalog: keyboard idle timer accepts one day");
            Check(!PerformanceControls.TryCanonicalize("keyboardIdleTimerAc", "86401", out canonical, out error)
                && error == "invalid value: 86401", "catalog: keyboard idle timer rejects above one day");
            Check(!PerformanceControls.TryCanonicalize("keyboardIdleTimerDc", "-1", out canonical, out error)
                && error == "invalid value: -1", "catalog: keyboard idle timer rejects negatives");
            Check(!PerformanceControls.TryCanonicalize("keyboardIdleTimerDc", "abc", out canonical, out error)
                && error == "invalid value: abc", "catalog: keyboard idle timer rejects text");

            Check(!PerformanceControls.TryCanonicalize("profile", "performance", out canonical, out error)
                && error == "invalid value: performance", "catalog: enum case is exact");
            Check(!PerformanceControls.TryCanonicalize("profile", "1", out canonical, out error),
                "catalog: enum rejects numeric strings");
            Check(!PerformanceControls.TryCanonicalize("benchmarkMode", "maybe", out canonical, out error),
                "catalog: bool rejects non-boolean text");
            Check(!PerformanceControls.TryCanonicalize("profile", null, out canonical, out error),
                "catalog: null value rejected");
            Check(!PerformanceControls.TryCanonicalize("fanTable", "x", out canonical, out error)
                && error.StartsWith("unknown item:", StringComparison.Ordinal),
                "catalog: unknown item rejected");
            Check(PerformanceControls.ShortValue(new string('x', 80)).Length == 40,
                "catalog: diagnostics truncate long values");

            Check(PerformanceControls.PassiveDisabled("true") == false,
                "catalog: passive enabled means disable=false");
            Check(PerformanceControls.PassiveDisabled("false") == true,
                "catalog: passive disabled means disable=true");

            string lbCanonical;
            string lbError;
            Check(PerformanceControls.TryCanonicalize("lightbarColorAc", "100|0|50", out lbCanonical, out lbError)
                && lbCanonical == "100|0|50",
                "catalog: lightbar color canonical");
            Check(PerformanceControls.TryCanonicalize("lightbarColorDc", "00|5|000", out lbCanonical, out lbError)
                && lbCanonical == "0|5|0",
                "catalog: lightbar color strips leading zeros");
            Check(!PerformanceControls.TryCanonicalize("lightbarColorAc", "101|0|0", out lbCanonical, out lbError)
                && !PerformanceControls.TryCanonicalize("lightbarColorAc", "-1|0|0", out lbCanonical, out lbError)
                && !PerformanceControls.TryCanonicalize("lightbarColorAc", "1|0", out lbCanonical, out lbError)
                && !PerformanceControls.TryCanonicalize("lightbarColorAc", "1|0|0|0", out lbCanonical, out lbError)
                && !PerformanceControls.TryCanonicalize("lightbarColorAc", "a|0|0", out lbCanonical, out lbError)
                && !PerformanceControls.TryCanonicalize("lightbarColorAc", "", out lbCanonical, out lbError),
                "catalog: lightbar color rejects out of range and malformed levels");
            Check(PerformanceControls.TryCanonicalize("lightbarBreathing", "True", out lbCanonical, out lbError)
                && lbCanonical == "true",
                "catalog: lightbar breathing is a bool item");
            Check(PerformanceControls.TryCanonicalize("lightbarEffectAc", "Rainbow", out lbCanonical, out lbError)
                && lbCanonical == "Rainbow"
                && PerformanceControls.TryCanonicalize("lightbarEffectDc", "monocolor", out lbCanonical, out lbError)
                && lbCanonical == "Monocolor"
                && !PerformanceControls.TryCanonicalize("lightbarEffectAc", "Breathing", out lbCanonical, out lbError),
                "catalog: lightbar effect accepts only the two vendor effects");
            Check(PerformanceControls.IsBoolItem("lightbarEnabled")
                && PerformanceControls.TryCanonicalize("lightbarEnabled", true, out lbCanonical, out lbError)
                && lbCanonical == "true"
                && PerformanceControls.TryCanonicalize("lightbarEnabled", "false", out lbCanonical, out lbError)
                && lbCanonical == "false",
                "catalog: the lightbar master switch is a bool item");
            Check(PerformanceControls.IsTriggerItem("lightbarResetAc")
                && PerformanceControls.TryCanonicalize("lightbarResetAc", true, out lbCanonical, out lbError)
                && lbCanonical == "true"
                && !PerformanceControls.TryCanonicalize("lightbarResetDc", false, out lbCanonical, out lbError),
                "catalog: side resets accept only a true trigger");
            string lbKey;
            Check(!ReplayItems.TryKeyFor("lightbarEnabled", "true", out lbKey)
                && !ReplayItems.TryKeyFor("lightbarResetAc", "true", out lbKey)
                && !ReplayItems.TryKeyFor("lightbarResetDc", "true", out lbKey),
                "catalog: master switch and side resets stay transient");
            Check(PerformanceControls.TryCanonicalize("lightbarIdleTimerAc", "18000", out lbCanonical, out lbError)
                && lbCanonical == "18000"
                && PerformanceControls.TryCanonicalize("lightbarIdleTimerDc", "0", out lbCanonical, out lbError)
                && lbCanonical == "0",
                "catalog: lightbar idle timer accepts the vendor five hour ceiling");
            Check(!PerformanceControls.TryCanonicalize("lightbarIdleTimerAc", "18001", out lbCanonical, out lbError)
                && !PerformanceControls.TryCanonicalize("lightbarIdleTimerDc", "-1", out lbCanonical, out lbError),
                "catalog: lightbar idle timer rejects beyond the vendor ceiling");
            Check(PerformanceControls.ApplyGapMs("lightbarColorAc") == 0
                && PerformanceControls.ApplyGapMs("lightbarBreathing") == 0
                && PerformanceControls.ApplyGapMs("lightbarIdleTimerAc") == 0,
                "catalog: lightbar writes need no debounce gap");
            Check(PerformanceControls.MatchesReadback("lightbarColorAc", "100|0|0", "100|0|0")
                && !PerformanceControls.MatchesReadback("lightbarColorAc", "100|0|0", "99|0|0")
                && !PerformanceControls.ShouldSkipApply("lightbarColorAc", "100|0|0", "100|0|0"),
                "catalog: lightbar readback is exact and never skipped");

            Dictionary<string, object> catalog = CapabilityCatalog.Build();
            List<object> groups = catalog["groups"] as List<object>;
            Check(groups != null && groups.Count == 6, "catalog: six capability groups are exposed");

            int itemCount = 0;
            List<string> takenOver = new List<string>();
            if (groups != null)
            {
                foreach (object groupValue in groups)
                {
                    Dictionary<string, object> group = groupValue as Dictionary<string, object>;
                    if (group == null) continue;
                    List<object> items = group["items"] as List<object>;
                    if (items == null) continue;
                    foreach (object itemValue in items)
                    {
                        Dictionary<string, object> item = itemValue as Dictionary<string, object>;
                        if (item == null) continue;
                        itemCount++;
                        if ((bool)item["takenOver"]) takenOver.Add((string)item["id"]);
                    }
                }
            }
            Check(itemCount == 24, "catalog: twenty-four entries are exposed");
            Check(takenOver.Count == 21, "catalog: twenty-one entries are taken over");
            Check(string.Join(",", takenOver.ToArray()) == string.Join(",", CapabilityCatalog.TakenOverItems),
                "catalog: taken-over entries match the declared directory");
            Check(takenOver.Contains("fanPower"), "catalog: fan group is taken over");
            Check(!PerformanceControls.IsKnownItem("fanPower"),
                "catalog: fanPower is a directory umbrella, not a write item");
            Check(takenOver.Contains("lightbarSingleColor"), "catalog: lightbar single color is taken over");
            Check(takenOver.Contains("lightbarMultiColor") && !takenOver.Contains("chassisLed"),
                "catalog: lightbar multi color is taken over and chassis led stays pending");
            Check(!PerformanceControls.IsKnownItem("lightbarEnabledAc"),
                "catalog: the lightbar switch row is not a write item");
            Check(PerformanceControls.IsKnownItem("profileConfig"),
                "catalog: fan mode is written through profileConfig");

            Dictionary<string, object> snapshot = new StateCache().Build();
            Dictionary<string, object> snapshotCatalog = snapshot["catalog"] as Dictionary<string, object>;
            Check(snapshotCatalog != null && snapshotCatalog["groups"] is List<object>,
                "snapshot: capability catalog is exposed");
            Check(snapshot["profiles"] is List<Dictionary<string, object>>,
                "snapshot: profile table is exposed");

            StateCache profileCache = new StateCache();
            PerformanceProfile profile = new PerformanceProfile();
            profile.Index = ProfileIndex.Balanced;
            profile.Ac = new PerformanceMode();
            profile.Ac.CpuMode = 2;
            profile.Ac.DGpuMode = 2;
            profile.Ac.FanMode = 2;
            profile.Dc = new PerformanceMode();
            profile.Dc.CpuMode = 3;
            profile.Dc.DGpuMode = 3;
            profile.Dc.FanMode = 1;
            profileCache.SetProfiles(new List<PerformanceProfile> { profile });
            List<Dictionary<string, object>> profiles =
                profileCache.Build()["profiles"] as List<Dictionary<string, object>>;
            Dictionary<string, object> ac = profiles == null || profiles.Count == 0
                ? null
                : profiles[0]["ac"] as Dictionary<string, object>;
            Dictionary<string, object> dc = profiles == null || profiles.Count == 0
                ? null
                : profiles[0]["dc"] as Dictionary<string, object>;
            Check(profiles != null && profiles.Count == 1
                && (string)profiles[0]["index"] == "Balanced"
                && ac != null && (int)ac["cpuMode"] == 2 && (int)ac["fanMode"] == 2
                && dc != null && (int)dc["cpuMode"] == 3 && (int)dc["fanMode"] == 1,
                "snapshot: profile ac/dc modes are copied");
        }

        private static void WriteConfirmation()
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(2);

            Check(WriteRunner.Run("profile", "Balanced", NoOp, Reads("Balanced"), 1, 100, deadline).Confirmed,
                "confirm: first matching read confirms");
            Check(WriteRunner.Run("profile", "Balanced", NoOp,
                Reads("Performance", "Performance", "Balanced"), 1, 100, deadline).Confirmed,
                "confirm: retries until the value matches");

            WriteResult mismatch = WriteRunner.Run("profile", "Balanced", NoOp, Reads("Performance"), 1, 100, deadline);
            Check(!mismatch.Confirmed && mismatch.Error == "readback mismatch" && mismatch.Observed == "Performance",
                "confirm: mismatch reports the observed value");

            WriteResult timeout = WriteRunner.Run("profile", "Balanced", NoOp, Reads(""), 1, 100, deadline);
            Check(!timeout.Confirmed && timeout.Error == "readback timeout",
                "confirm: empty reads time out");

            WriteResult readError = WriteRunner.Run("profile", "Balanced", NoOp, Throws(), 1, 100, deadline);
            Check(!readError.Confirmed && readError.Error == "InvalidOperationException",
                "confirm: reader exception keeps its type");

            bool applied = false;
            WriteResult applyError = WriteRunner.Run("profile", "Balanced",
                delegate { applied = true; throw new TimeoutException("selftest"); },
                Reads("Balanced"), 1, 100, deadline);
            Check(applied && applyError.Error == "TimeoutException" && applyError.Observed == "",
                "confirm: setter exception stops before readback");

            bool abandonApplied = false;
            WriteResult abandoned = WriteRunner.Run("profile", "Balanced",
                delegate { abandonApplied = true; }, Reads("Balanced"), 1, 100,
                DateTime.UtcNow.AddSeconds(-1));
            Check(!abandonApplied && abandoned.Error == "write abandoned",
                "confirm: expired deadline abandons before hardware");

            Func<string, string, bool> colorMatch = delegate(string requested, string observed)
            {
                return PerformanceControls.MatchesReadback("keyboardColor", requested, observed);
            };
            WriteResult projected = WriteRunner.Run("keyboardColor", "FFA500", NoOp,
                Reads("FF7300"), 1, 100, deadline, 0, null, colorMatch);
            Check(projected.Confirmed && projected.Observed == "FF7300",
                "confirm: a warm color confirms against the vendor projection");
            WriteResult colorMismatch = WriteRunner.Run("keyboardColor", "FFA500", NoOp,
                Reads("FF5000"), 1, 100, deadline, 0, null, colorMatch);
            Check(!colorMismatch.Confirmed && colorMismatch.Error == "readback mismatch",
                "confirm: a wrong warm color is still a mismatch");
        }

        private static void DesiredStateLifecycle()
        {
            StateCache cache = new StateCache();
            Dictionary<string, object> initial = cache.Build();

            Dictionary<string, string> desired = initial["desired"] as Dictionary<string, string>;
            Check(desired != null && desired.Count == 0, "desired: starts empty");

            Dictionary<string, object> lastWrite = initial["lastWrite"] as Dictionary<string, object>;
            Check(lastWrite != null && (string)lastWrite["item"] == "" && (string)lastWrite["atUtc"] == ""
                && !(bool)lastWrite["confirmed"], "lastWrite: starts empty");

            WriteResult confirmed = new WriteResult();
            confirmed.Item = "profile";
            confirmed.Requested = "Balanced";
            confirmed.Observed = "Balanced";
            confirmed.Confirmed = true;
            Engine.ApplyWriteOutcome(cache, confirmed);

            Dictionary<string, object> after = cache.Build();
            desired = after["desired"] as Dictionary<string, string>;
            lastWrite = after["lastWrite"] as Dictionary<string, object>;
            Check(desired != null && desired.ContainsKey("profile") && desired["profile"] == "Balanced",
                "desired: confirmed write updates its item");
            Check(lastWrite != null && (string)lastWrite["item"] == "profile"
                && (string)lastWrite["observed"] == "Balanced" && (bool)lastWrite["confirmed"]
                && (string)lastWrite["atUtc"] != "", "lastWrite: confirmed attempt recorded");

            WriteResult mismatch = new WriteResult();
            mismatch.Item = "whisperMode";
            mismatch.Requested = "Quiet";
            mismatch.Observed = "Balanced";
            mismatch.Error = "readback mismatch";
            Engine.ApplyWriteOutcome(cache, mismatch);

            after = cache.Build();
            desired = after["desired"] as Dictionary<string, string>;
            lastWrite = after["lastWrite"] as Dictionary<string, object>;
            Check(desired != null && desired.Count == 1 && desired["profile"] == "Balanced",
                "desired: failed write does not overwrite state");
            Check(lastWrite != null && (string)lastWrite["item"] == "whisperMode"
                && !(bool)lastWrite["confirmed"] && (string)lastWrite["error"] == "readback mismatch",
                "lastWrite: failed attempt recorded");

            cache.SetConnected(false, 0);
            after = cache.Build();
            desired = after["desired"] as Dictionary<string, string>;
            Check(desired != null && desired["profile"] == "Balanced",
                "desired: disconnect preserves confirmed state");

            desired["profile"] = "BatterySaver";
            after = cache.Build();
            desired = after["desired"] as Dictionary<string, string>;
            Check(desired["profile"] == "Balanced", "desired: snapshot exposes a copy");

            StateCache colorCache = new StateCache();
            WriteResult color = new WriteResult();
            color.Item = "keyboardColor";
            color.Requested = "FFA500";
            color.Observed = "FF7300";
            color.Confirmed = true;
            Engine.ApplyWriteOutcome(colorCache, color);
            Dictionary<string, object> colorSnap = colorCache.Build();
            Dictionary<string, string> colorDesired = colorSnap["desired"] as Dictionary<string, string>;
            Dictionary<string, object> colorLast = colorSnap["lastWrite"] as Dictionary<string, object>;
            Check(colorDesired != null && colorDesired["keyboardColor"] == "FFA500"
                && colorLast != null && (string)colorLast["observed"] == "FF7300",
                "desired: a warm color keeps the request while lastWrite keeps the vendor value");
        }

        private static void DesiredStateStoreRoundtrip()
        {
            string directory = NewTempDirectory("state");
            string path = Path.Combine(directory, "desired.json");
            DesiredStateStore store = new DesiredStateStore(path, new Logger(false));

            try
            {
                string error;
                DesiredState missing = store.Load(out error);
                Check(error.Length == 0 && missing.Items.Count == 0,
                    "state: a missing file is an empty state");

                DesiredState saved = ReplayState(
                    "profile", "Balanced",
                    "profileConfig.Balanced", "Balanced|2|1|2|1",
                    "passiveCooling", "true",
                    "whisperMode", "Quiet",
                    "whisperFps", "45",
                    "keyWinLock", "true",
                    "displayMode", "Video",
                    "keyboardLedsEnabled", "false",
                    "keyboardColor", "00FF00",
                    "keyboardBrightnessAc", "40",
                    "keyboardBrightnessDc", "60",
                    "keyboardIdleTimerAc", "300",
                    "keyboardIdleTimerDc", "60");
                saved.Items["fanTable"] = "x";
                saved.Memory["lightbarLastColorAc"] = "100|0|0";
                saved.Memory["lightbarLastEffectAc"] = "Rainbow";
                saved.Memory["lightbarMasterColorAc"] = "100|100|100";
                saved.Memory["lightbarMasterColorDc"] = "0|0|0";
                saved.Memory["lightbarMasterEffectAc"] = "Rainbow";
                saved.Memory["lightbarMasterEffectDc"] = "Monocolor";
                saved.Memory["lightbarMasterBreathing"] = "false";
                saved.Memory["lightbarUnknownKey"] = "x";
                Check(store.Save(saved, out error), "state: save succeeds");
                Check(!File.Exists(path + ".tmp"), "state: save leaves no temp file");

                DesiredState loaded = store.Load(out error);
                Check(error.Length == 0 && loaded.Items.Count == 13
                    && loaded.Items["profile"] == "Balanced"
                    && loaded.Items["profileConfig.Balanced"] == "Balanced|2|1|2|1"
                    && loaded.Items["whisperFps"] == "45"
                    && loaded.Items["keyWinLock"] == "true"
                    && loaded.Items["displayMode"] == "Video"
                    && loaded.Items["keyboardLedsEnabled"] == "false"
                    && loaded.Items["keyboardColor"] == "00FF00"
                    && loaded.Items["keyboardBrightnessAc"] == "40"
                    && loaded.Items["keyboardBrightnessDc"] == "60"
                    && loaded.Items["keyboardIdleTimerAc"] == "300"
                    && loaded.Items["keyboardIdleTimerDc"] == "60"
                    && !loaded.Items.ContainsKey("fanTable"),
                    "state: roundtrip keeps only replayable items");
                Check(loaded.Memory.Count == 7
                    && loaded.Memory["lightbarLastColorAc"] == "100|0|0"
                    && loaded.Memory["lightbarLastEffectAc"] == "Rainbow"
                    && loaded.Memory["lightbarMasterEffectAc"] == "Rainbow"
                    && !loaded.Memory.ContainsKey("lightbarUnknownKey"),
                    "state: lightbar memory roundtrips and unknown memory keys are dropped");

                DesiredState replacement = ReplayState("profile", "BatterySaver");
                Check(store.Save(replacement, out error), "state: replace succeeds");
                loaded = store.Load(out error);
                Check(error.Length == 0 && loaded.Items.Count == 1 && loaded.Items["profile"] == "BatterySaver"
                    && loaded.Memory.Count == 0
                    && !File.Exists(path + ".tmp"),
                    "state: replace exposes only the latest state and memory");
            }
            finally
            {
                try { Directory.Delete(directory, true); } catch { }
            }
        }

        private static void DesiredStateStoreRejectsBadFiles()
        {
            string directory = NewTempDirectory("state-bad");
            string path = Path.Combine(directory, "desired.json");
            DesiredStateStore store = new DesiredStateStore(path, new Logger(false));

            try
            {
                string error;
                File.WriteAllText(path, "{not json");
                DesiredState state = store.Load(out error);
                Check(state.Items.Count == 0 && error.Length != 0,
                    "state: corrupt json becomes an empty state");

                File.WriteAllText(path, "{\"version\":5,\"items\":[]}");
                state = store.Load(out error);
                Check(state.Items.Count == 0 && error.IndexOf("version", StringComparison.Ordinal) >= 0,
                    "state: an unknown version becomes an empty state");

                File.WriteAllText(path,
                    "{\"version\":1,\"items\":[{\"key\":\"fanTable\",\"value\":\"x\"}]}");
                state = store.Load(out error);
                Check(state.Items.Count == 0 && error.Length != 0,
                    "state: a non-replayable item invalidates the file");

                File.WriteAllText(path,
                    "{\"version\":1,\"items\":[{\"key\":\"profileConfig.Balanced\",\"value\":\"Performance|1|1|1|1\"}]}");
                state = store.Load(out error);
                Check(state.Items.Count == 0 && error.Length != 0,
                    "state: a configuration keyed by another profile invalidates the file");
            }
            finally
            {
                try { Directory.Delete(directory, true); } catch { }
            }
        }

        private static void DesiredStateStoreMigratesV1()
        {
            string directory = NewTempDirectory("state-v1");
            string path = Path.Combine(directory, "desired.json");
            DesiredStateStore store = new DesiredStateStore(path, new Logger(false));

            try
            {
                string error;
                File.WriteAllText(path,
                    "{\"version\":1,\"items\":[{\"key\":\"profile\",\"value\":\"Balanced\"},"
                    + "{\"key\":\"keyboardColor\",\"value\":\"FFA500\"},"
                    + "{\"key\":\"keyboardIdleTimerAc\",\"value\":\"300\"}]}");
                DesiredState migrated = store.Load(out error);
                Check(error.Length == 0 && migrated.Items.Count == 2
                    && migrated.Items["profile"] == "Balanced"
                    && migrated.Items["keyboardIdleTimerAc"] == "300"
                    && !migrated.Items.ContainsKey("keyboardColor"),
                    "state: v1 drops a warm keyboard color and keeps other items");

                File.WriteAllText(path,
                    "{\"version\":1,\"items\":[{\"key\":\"profile\",\"value\":\"Balanced\"},"
                    + "{\"key\":\"keyboardColor\",\"value\":\"00FF00\"}]}");
                DesiredState cool = store.Load(out error);
                Check(error.Length == 0 && cool.Items.Count == 2
                    && cool.Items["keyboardColor"] == "00FF00",
                    "state: v1 keeps a cool keyboard color");

                File.WriteAllText(path,
                    "{\"version\":1,\"items\":[{\"key\":\"lightbarColorAc\",\"value\":\"100|0|0\"},"
                    + "{\"key\":\"lightbarColorDc\",\"value\":\"0|0|0\"}]}");
                DesiredState lightbar = store.Load(out error);
                Check(error.Length == 0 && lightbar.Items.Count == 4
                    && lightbar.Items["lightbarEffectAc"] == "Monocolor"
                    && lightbar.Items["lightbarEffectDc"] == "Monocolor",
                    "state: v1 lightbar colors gain an explicit Monocolor effect");

                Check(store.Save(cool, out error) && File.ReadAllText(path).IndexOf("\"version\":4", StringComparison.Ordinal) >= 0,
                    "state: a migrated state saves as version 4");
            }
            finally
            {
                try { Directory.Delete(directory, true); } catch { }
            }
        }

        private static void DesiredStateStoreSurvivesWriteFailure()
        {
            string directory = NewTempDirectory("state-share");
            string path = Path.Combine(directory, "desired.json");
            DesiredStateStore store = new DesiredStateStore(path, new Logger(false));

            try
            {
                string error;
                Check(store.Save(ReplayState("profile", "Balanced"), out error),
                    "state: the initial save succeeds");

                bool saved;
                using (FileStream hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    saved = store.Save(ReplayState("profile", "BatterySaver"), out error);
                }
                Check(!saved, "state: a save fails while the target is held for read");
                Check(File.Exists(path) && File.Exists(path + ".tmp"),
                    "state: a failed save keeps the target and its temp");

                DesiredState loaded = store.Load(out error);
                Check(error.Length == 0 && loaded.Items.Count == 1 && loaded.Items["profile"] == "Balanced",
                    "state: a failed save leaves the previous state readable");

                // The window the replace fallback opens: the target is gone, the temp is written.
                File.Delete(path);
                loaded = store.Load(out error);
                Check(error.Length == 0 && loaded.Items.Count == 1 && loaded.Items["profile"] == "BatterySaver",
                    "state: a missing target falls back to the temp file");

                Check(store.Save(ReplayState("profile", "Performance"), out error)
                    && File.Exists(path) && !File.Exists(path + ".tmp"),
                    "state: the next save consumes the temp and restores the target");
            }
            finally
            {
                try { Directory.Delete(directory, true); } catch { }
            }
        }

        private static void ReplayItemMapping()
        {
            string key;
            Check(ReplayItems.TryKeyFor("profileConfig", "Balanced|2|2|2|2", out key)
                && key == "profileConfig.Balanced", "replay: a configuration maps to its profile key");
            Check(ReplayItems.TryKeyFor("profile", "Performance", out key) && key == "profile",
                "replay: the active profile is replayable");
            Check(!ReplayItems.TryKeyFor("benchmarkMode", "true", out key),
                "replay: benchmark mode is transient");
            Check(!ReplayItems.TryKeyFor("batteryMode", "AcMode", out key)
                && !ReplayItems.TryKeyFor("batteryChargeLimit", "80", out key),
                "replay: battery items stay with the vendor service");
            Check(ReplayItems.TryKeyFor("keyWinLock", "true", out key) && key == "keyWinLock"
                && ReplayItems.TryKeyFor("keyFnLock", "false", out key) && key == "keyFnLock",
                "replay: key locks map to their own keys");
            Check(ReplayItems.IsReplayableKey("keyWinLock") && ReplayItems.IsReplayableKey("keyFnLock")
                && ReplayItems.IsReplayableValue("keyWinLock", "true")
                && ReplayItems.IsReplayableValue("keyFnLock", "false"),
                "replay: key lock values are boolean");
            Check(!ReplayItems.IsReplayableValue("keyWinLock", "maybe")
                && !ReplayItems.IsReplayableValue("keyFnLock", "1")
                && !ReplayItems.IsReplayableValue("keyWinLock", "True"),
                "replay: invalid key lock values are rejected");
            Check(ReplayItems.TryKeyFor("displayMode", "Video", out key) && key == "displayMode",
                "replay: the display mode maps to its own key");
            Check(ReplayItems.TryKeyFor("keyboardLedsEnabled", "true", out key) && key == "keyboardLedsEnabled"
                && ReplayItems.TryKeyFor("keyboardColor", "00FF00", out key) && key == "keyboardColor"
                && ReplayItems.TryKeyFor("keyboardBrightnessAc", "40", out key) && key == "keyboardBrightnessAc"
                && ReplayItems.TryKeyFor("keyboardBrightnessDc", "60", out key) && key == "keyboardBrightnessDc"
                && ReplayItems.TryKeyFor("keyboardIdleTimerAc", "300", out key) && key == "keyboardIdleTimerAc"
                && ReplayItems.TryKeyFor("keyboardIdleTimerDc", "0", out key) && key == "keyboardIdleTimerDc",
                "replay: keyboard lighting and idle timers map to their own keys");
            Check(ReplayItems.IsReplayableValue("keyboardLedsEnabled", "false")
                && ReplayItems.IsReplayableValue("keyboardColor", "00FF00")
                && ReplayItems.IsReplayableValue("keyboardBrightnessAc", "40")
                && ReplayItems.IsReplayableValue("keyboardBrightnessDc", "60")
                && ReplayItems.IsReplayableValue("keyboardIdleTimerAc", "300")
                && ReplayItems.IsReplayableValue("keyboardIdleTimerDc", "0")
                && !ReplayItems.IsReplayableValue("keyboardLedsEnabled", "maybe")
                && !ReplayItems.IsReplayableValue("keyboardColor", "00ff00")
                && !ReplayItems.IsReplayableValue("keyboardBrightnessAc", "101")
                && !ReplayItems.IsReplayableValue("keyboardIdleTimerAc", "86401"),
                "replay: keyboard lighting and idle timer values must be canonical");
            Check(ReplayItems.IsReplayableValue("lightbarColorAc", "0|0|0")
                && ReplayItems.IsReplayableValue("lightbarColorDc", "100|100|100")
                && ReplayItems.IsReplayableValue("lightbarEffectAc", "Rainbow")
                && ReplayItems.IsReplayableValue("lightbarEffectDc", "Monocolor")
                && ReplayItems.IsReplayableValue("lightbarBreathing", "false")
                && ReplayItems.IsReplayableValue("lightbarIdleTimerAc", "0")
                && ReplayItems.IsReplayableValue("lightbarIdleTimerDc", "18000"),
                "replay: lightbar values are replayable including the extinguished color");
            Check(!ReplayItems.IsReplayableValue("lightbarColorAc", "101|0|0")
                && !ReplayItems.IsReplayableValue("lightbarEffectAc", "Breathing")
                && !ReplayItems.IsReplayableValue("lightbarIdleTimerAc", "18001")
                && !ReplayItems.IsReplayableValue("lightbarLastColorAc", "100|0|0")
                && !ReplayItems.IsReplayableValue("lightbarMasterColorAc", "100|0|0"),
                "replay: lightbar rejects non canonical values and the non replayable memory keys");
            Check(ReplayItems.TryKeyFor("lightbarColorAc", "1|2|3", out key) && key == "lightbarColorAc"
                && ReplayItems.TryKeyFor("lightbarEffectAc", "Rainbow", out key) && key == "lightbarEffectAc"
                && ReplayItems.TryKeyFor("lightbarEffectDc", "Monocolor", out key) && key == "lightbarEffectDc",
                "replay: lightbar writes map to their own key");
            Check(ReplayItems.Order.Length == 45, "replay: the fixed order holds forty-five items");
            Check(ReplayItems.IsReplayableValue("displayMode", "Standard")
                && ReplayItems.IsReplayableValue("displayMode", "Gaming")
                && ReplayItems.IsReplayableValue("displayMode", "Video")
                && ReplayItems.IsReplayableValue("displayMode", "Reading")
                && ReplayItems.IsReplayableValue("displayMode", "Custom"),
                "replay: every display mode name is replayable");
            Check(!ReplayItems.IsReplayableValue("displayMode", "video")
                && !ReplayItems.IsReplayableValue("displayMode", "2")
                && !ReplayItems.IsReplayableValue("displayMode", "Cinema"),
                "replay: invalid display mode values are rejected");
            Check(!ReplayItems.TryKeyFor("fanTable", "x", out key),
                "replay: unknown items are rejected");
            Check(ReplayItems.TryKeyFor("fanCurve", FanCurveText("Performance", true), out key)
                && key == "fanCurve.Performance.Cpu",
                "replay: a fan curve maps to its mode and type key");
            Check(ReplayItems.IsReplayableValue("fanCurve.Quiet.Gpu", FanCurveText("Quiet", false))
                && !ReplayItems.IsReplayableValue("fanCurve.Quiet.Gpu", FanCurveText("Quiet", true))
                && !ReplayItems.IsReplayableValue("fanCurve.Turbo.Cpu", FanCurveText("Performance", true)),
                "replay: a fan curve value must match its key and a known mode");
            Check(!ReplayItems.IsReplayableValue("profileConfig.Balanced", "Performance|1|1|1|1"),
                "replay: a configuration value must match its profile key");
            Check(ReplayItems.BaseItem("profileConfig.Performance") == "profileConfig",
                "replay: configuration keys use the profileConfig control");

            string wallCanonical;
            string wallError;
            Check(PerformanceControls.TryCanonicalize("cpuPower", "Performance|70|95", out wallCanonical, out wallError)
                && wallCanonical == "Performance|70|95", "wall: canonical composite");
            Check(!PerformanceControls.TryCanonicalize("cpuPower", "Performance|70|65", out wallCanonical, out wallError),
                "wall: PL2 below PL1 is rejected");
            Check(!PerformanceControls.TryCanonicalize("cpuPower", "Performance|101|110", out wallCanonical, out wallError),
                "wall: PL1 above the vendor maximum is rejected");
            Check(!PerformanceControls.TryCanonicalize("cpuPower", "Performance|14|60", out wallCanonical, out wallError),
                "wall: PL1 below the vendor minimum is rejected");
            Check(!PerformanceControls.TryCanonicalize("cpuPower", "Performance|70|111", out wallCanonical, out wallError),
                "wall: PL2 above the vendor maximum is rejected");
            Check(!PerformanceControls.TryCanonicalize("cpuPower", "Quiet|30|60", out wallCanonical, out wallError),
                "wall: Whisper is not a taken-over mode");
            Check(!PerformanceControls.TryCanonicalize("cpuPower", "Performance|70|95|1", out wallCanonical, out wallError),
                "wall: a four field value is rejected");
            Check(PerformanceControls.TryCanonicalize("cpuPower", "Benchmark|100|110", out wallCanonical, out wallError)
                && wallCanonical == "Benchmark|100|110", "wall: the benchmark pair is accepted at the vendor maximum");

            Check(ReplayItems.BaseItem("cpuPower.Benchmark") == "cpuPower",
                "replay: wall keys use the cpuPower control");
            Check(ReplayItems.IsReplayableKey("cpuPower.Performance")
                && ReplayItems.IsReplayableKey("cpuPower.Balanced")
                && ReplayItems.IsReplayableKey("cpuPower.BatterySaver")
                && ReplayItems.IsReplayableKey("cpuPower.Benchmark")
                && !ReplayItems.IsReplayableKey("cpuPower.Quiet"),
                "replay: exactly the four wall modes are replayable");
            Check(ReplayItems.Order[0] == "cpuPower.Performance"
                && ReplayItems.Order[3] == "cpuPower.Benchmark"
                && ReplayItems.Order[8] == "fanCurve.Performance.Cpu"
                && ReplayItems.Order[14] == "profileConfig.Performance",
                "replay: walls and fan curves precede profileConfig so the blobs are in place before any apply");
            string wallKey;
            Check(ReplayItems.TryKeyFor("cpuPower", "Balanced|50|70", out wallKey) && wallKey == "cpuPower.Balanced",
                "replay: a wall write maps to its mode key");
            Check(ReplayItems.IsReplayableValue("cpuPower.Balanced", "Balanced|50|70")
                && !ReplayItems.IsReplayableValue("cpuPower.Balanced", "Performance|50|70")
                && !ReplayItems.IsReplayableValue("cpuPower.Balanced", "Balanced|70|50"),
                "replay: a wall value must match its key and keep PL2 at or above PL1");

            Check(PerformanceControls.TryCanonicalize("gpuPower", "Performance|30|15", out wallCanonical, out wallError)
                && wallCanonical == "Performance|30|15", "gpu wall: canonical composite");
            Check(PerformanceControls.TryCanonicalize("gpuPower", "BatterySaver|0|0", out wallCanonical, out wallError)
                && wallCanonical == "BatterySaver|0|0", "gpu wall: zero means disabled and is accepted");
            Check(!PerformanceControls.TryCanonicalize("gpuPower", "Performance|46|20", out wallCanonical, out wallError),
                "gpu wall: TGP above the vendor maximum is rejected");
            Check(!PerformanceControls.TryCanonicalize("gpuPower", "Performance|25|21", out wallCanonical, out wallError),
                "gpu wall: Dynamic Boost above the vendor maximum is rejected");
            Check(!PerformanceControls.TryCanonicalize("gpuPower", "Performance|-1|10", out wallCanonical, out wallError),
                "gpu wall: a negative offset is rejected");
            Check(!PerformanceControls.TryCanonicalize("gpuPower", "Quiet|25|20", out wallCanonical, out wallError),
                "gpu wall: Whisper is not a taken-over mode");
            Check(!PerformanceControls.TryCanonicalize("gpuPower", "Performance|25|20|1", out wallCanonical, out wallError),
                "gpu wall: a four field value is rejected");
            Check(PerformanceControls.TryCanonicalize("gpuPower", "Benchmark|45|20", out wallCanonical, out wallError)
                && wallCanonical == "Benchmark|45|20", "gpu wall: the benchmark pair is accepted at the vendor maximum");

            Check(ReplayItems.BaseItem("gpuPower.Benchmark") == "gpuPower",
                "replay: gpu wall keys use the gpuPower control");
            Check(ReplayItems.IsReplayableKey("gpuPower.Performance")
                && ReplayItems.IsReplayableKey("gpuPower.Balanced")
                && ReplayItems.IsReplayableKey("gpuPower.BatterySaver")
                && ReplayItems.IsReplayableKey("gpuPower.Benchmark")
                && !ReplayItems.IsReplayableKey("gpuPower.Quiet"),
                "replay: exactly the four gpu wall modes are replayable");
            Check(ReplayItems.Order[4] == "gpuPower.Performance"
                && ReplayItems.Order[7] == "gpuPower.Benchmark",
                "replay: gpu walls sit with the cpu walls ahead of profileConfig");
            Check(ReplayItems.TryKeyFor("gpuPower", "Balanced|20|10", out wallKey) && wallKey == "gpuPower.Balanced",
                "replay: a gpu wall write maps to its mode key");
            Check(ReplayItems.IsReplayableValue("gpuPower.Balanced", "Balanced|20|10")
                && !ReplayItems.IsReplayableValue("gpuPower.Balanced", "Performance|20|10")
                && !ReplayItems.IsReplayableValue("gpuPower.Balanced", "Balanced|20|21"),
                "replay: a gpu wall value must match its key and stay in range");
        }

        private static void ReplayOrderAndStableWindow()
        {
            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DesiredState saved = ReplayState(
                "cpuPower.Performance", "Performance|70|95",
                "cpuPower.Balanced", "Balanced|50|70",
                "cpuPower.BatterySaver", "BatterySaver|35|65",
                "cpuPower.Benchmark", "Benchmark|95|105",
                "gpuPower.Performance", "Performance|30|15",
                "gpuPower.Balanced", "Balanced|20|10",
                "gpuPower.BatterySaver", "BatterySaver|0|0",
                "gpuPower.Benchmark", "Benchmark|40|20",
                "fanCurve.Performance.Cpu", FanCurveText("Performance", true),
                "fanCurve.Performance.Gpu", FanCurveText("Performance", false),
                "fanCurve.Standard.Cpu", FanCurveText("Standard", true),
                "fanCurve.Standard.Gpu", FanCurveText("Standard", false),
                "fanCurve.Quiet.Cpu", FanCurveText("Quiet", true),
                "fanCurve.Quiet.Gpu", FanCurveText("Quiet", false),
                "profileConfig.Performance", "Performance|1|1|1|1",
                "profileConfig.Balanced", "Balanced|2|2|2|2",
                "profileConfig.BatterySaver", "BatterySaver|3|3|3|3",
                "profile", "Balanced",
                "passiveCooling", "true",
                "whisperMode", "Quiet",
                "whisperFps", "45",
                "keyWinLock", "true",
                "keyFnLock", "false",
                "keyTouchpadLock", "false",
                "keyOsd", "true",
                "displayMode", "Video",
                "displayModeManagement", "true",
                "displayModeConfig.Standard", "Standard|50|50|50|6500|128|128|128",
                "displayModeConfig.Gaming", "Gaming|50|50|60|6500|100|90|110",
                "displayModeConfig.Video", "Video|50|50|50|6500|111|120|115",
                "displayModeConfig.Reading", "Reading|50|50|50|5000|128|128|128",
                "displayModeConfig.Custom", "Custom|50|50|50|6500|128|128|128",
                "keyboardLedsEnabled", "true",
                "keyboardColor", "00FF00",
                "keyboardBrightnessAc", "40",
                "keyboardBrightnessDc", "60",
                "keyboardIdleTimerAc", "300",
                "keyboardIdleTimerDc", "60",
                "lightbarColorAc", "100|0|0",
                "lightbarColorDc", "0|0|100",
                "lightbarEffectAc", "Rainbow",
                "lightbarEffectDc", "Monocolor",
                "lightbarBreathing", "false",
                "lightbarIdleTimerAc", "0",
                "lightbarIdleTimerDc", "30");
            ReplayController replay = new ReplayController(saved, "", delegate { return now; }, null);

            Dictionary<string, object> status = replay.Status();
            Check((string)status["state"] == "waiting" && Convert.ToInt32(status["total"]) == 45,
                "replay: a saved state waits for the stable window");

            Check(replay.Tick(now, true, false, false) == null
                && (string)replay.Status()["state"] == "waiting",
                "replay: no work before the stable window");
            Check(replay.Tick(now, true, true, true) == null
                && (string)replay.Status()["error"] == "old console is running",
                "replay: an open old console blocks work");

            for (int i = 0; i < ReplayItems.Order.Length; i++)
            {
                ReplayItem item = replay.Tick(now, true, true, false);
                Check(item != null && item.Key == ReplayItems.Order[i],
                    "replay: fixed order " + ReplayItems.Order[i]);
                if (item != null) replay.Complete(item, true, "");
            }

            status = replay.Status();
            Check((string)status["state"] == "complete"
                && Convert.ToInt32(status["done"]) == 45
                && Convert.ToInt32(status["failed"]) == 0
                && Convert.ToInt32(status["attempts"]) == 45
                && (string)status["error"] == ""
                && (string)status["startedUtc"] != ""
                && (string)status["finishedUtc"] != "",
                "replay: a confirmed round completes");

            Check(replay.Tick(now.AddHours(1), true, true, false) == null
                && Convert.ToInt32(replay.Status()["attempts"]) == 45,
                "replay: a process runs one round");
        }

        private static void ReplayRetriesAreBounded()
        {
            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            ReplayController replay = new ReplayController(
                ReplayState("profile", "Balanced"), "", delegate { return now; }, null);

            ReplayItem item = replay.Tick(now, true, true, false);
            replay.Complete(item, false, "readback mismatch");
            Dictionary<string, object> status = replay.Status();
            Check(Convert.ToInt32(status["attempts"]) == 1 && Convert.ToInt32(status["pending"]) == 1
                && (string)status["state"] == "replaying",
                "retry: a failed item stays pending");

            Check(replay.Tick(now, true, true, false) == null,
                "retry: backoff delays the next attempt");

            now = now.AddMilliseconds(1000);
            item = replay.Tick(now, true, true, false);
            Check(item != null && item.Key == "profile", "retry: the item returns after the first backoff");
            replay.Complete(item, false, "readback mismatch");

            now = now.AddMilliseconds(3000);
            item = replay.Tick(now, true, true, false);
            Check(item != null && item.Key == "profile", "retry: the item returns after the second backoff");
            replay.Complete(item, false, "readback mismatch");

            status = replay.Status();
            Check((string)status["state"] == "partial"
                && Convert.ToInt32(status["failed"]) == 1
                && Convert.ToInt32(status["attempts"]) == 3
                && (string)status["error"] == "readback mismatch",
                "retry: three failed attempts end the item and the round");

            Check(replay.Tick(now.AddHours(1), true, true, false) == null
                && Convert.ToInt32(replay.Status()["attempts"]) == 3,
                "retry: a partial round does not loop");
        }

        private static void ReplayInterruptionAndDisconnect()
        {
            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            ReplayController replay = new ReplayController(
                ReplayState("profile", "Balanced", "passiveCooling", "true"),
                "", delegate { return now; }, null);

            ReplayItem first = replay.Tick(now, true, true, false);
            replay.Interrupted(first);
            Dictionary<string, object> status = replay.Status();
            Check(first != null && first.Key == "profile"
                && Convert.ToInt32(status["attempts"]) == 0
                && Convert.ToInt32(status["pending"]) == 2,
                "replay: an interruption does not consume an attempt");

            first = replay.Tick(now, true, true, false);
            Check(first != null && first.Key == "profile", "replay: an interrupted item returns");
            replay.Complete(first, true, "");

            Check(replay.Tick(now, false, false, false) == null
                && (string)replay.Status()["state"] == "waiting"
                && (string)replay.Status()["error"] == "backend disconnected",
                "replay: a disconnect pauses the round");
            Check(Convert.ToInt32(replay.Status()["done"]) == 1,
                "replay: a disconnect keeps completed items");

            now = now.AddSeconds(ReplayController.StableWindowMs / 1000);
            ReplayItem second = replay.Tick(now, true, true, false);
            Check(second != null && second.Key == "passiveCooling",
                "replay: only the remaining item returns after reconnect");
            replay.Complete(second, true, "");

            status = replay.Status();
            Check((string)status["state"] == "complete"
                && Convert.ToInt32(status["done"]) == 2
                && Convert.ToInt32(status["attempts"]) == 2,
                "replay: a resumed round completes without repeating items");
        }

        private static void ReplayManualWriteAndSkip()
        {
            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            ReplayController replay = new ReplayController(
                ReplayState("profile", "Balanced", "passiveCooling", "true",
                    "whisperMode", "Off", "whisperFps", "45"),
                "", delegate { return now; }, null);

            Dictionary<string, object> status = replay.Status();
            Check(Convert.ToInt32(status["total"]) == 4 && Convert.ToInt32(status["done"]) == 1,
                "replay: whisper fps is skipped while whisper is off");

            Check(!replay.NoteManualConfirmed("benchmarkMode", "true")
                && replay.ValuesState().Items.Count == 4,
                "replay: a manual transient write is not persisted");
            Check(replay.NoteManualConfirmed("profile", "BatterySaver")
                && Convert.ToInt32(replay.Status()["done"]) == 2,
                "replay: a manual confirmed write leaves the round");
            Check(replay.NoteManualConfirmed("profileConfig", "Performance|1|1|1|1")
                && replay.ValuesState().Items.ContainsKey("profileConfig.Performance"),
                "replay: a manual configuration is kept for the next process");

            // A mode recover is transient, but it must drop the persisted custom color key so the
            // next process cannot replay the pre-recover edit over the factory restore.
            ReplayController recover = new ReplayController(
                ReplayState("displayModeConfig.Custom", "Custom|50|50|50|6500|128|128|128",
                    "displayModeConfig.Gaming", "Gaming|50|50|60|6500|100|90|110"),
                "", delegate { return now; }, null);
            Check(recover.NoteManualRemovedKey(ReplayItems.DisplayModeConfigPrefix + "Custom")
                && !recover.ValuesState().Items.ContainsKey("displayModeConfig.Custom")
                && recover.ValuesState().Items.ContainsKey("displayModeConfig.Gaming"),
                "replay: a mode recover drops only that mode's persisted color key");
            Check(!recover.NoteManualRemovedKey(ReplayItems.DisplayModeConfigPrefix + "Custom"),
                "replay: dropping an already-removed color key is a no-op");

            ReplayItem item = replay.Tick(now, true, true, false);
            Check(item != null && item.Key == "passiveCooling",
                "replay: a manual write does not reapply its item");
            replay.Complete(item, true, "");
            item = replay.Tick(now, true, true, false);
            Check(item != null && item.Key == "whisperMode", "replay: the remaining items still run");
            replay.Complete(item, true, "");

            status = replay.Status();
            Check((string)status["state"] == "complete" && Convert.ToInt32(status["done"]) == 4,
                "replay: manual writes settle the round");

            ReplayController empty = new ReplayController(new DesiredState(), "", delegate { return now; }, null);
            Check((string)empty.Status()["state"] == "none" && empty.Tick(now, true, true, false) == null,
                "replay: an empty state does not run");

            ReplayController bad = new ReplayController(new DesiredState(), "state file is invalid: InvalidDataException",
                delegate { return now; }, null);
            Check((string)bad.Status()["state"] == "none"
                && (string)bad.Status()["error"] != "",
                "replay: a load error stays observable");
        }

        private static void ReplayKeyboardLightingGating()
        {
            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            ReplayController off = new ReplayController(ReplayState(
                "keyboardLedsEnabled", "false",
                "keyboardColor", "00FF00",
                "keyboardBrightnessAc", "40",
                "keyboardBrightnessDc", "60",
                "keyboardIdleTimerAc", "300",
                "keyboardIdleTimerDc", "60"),
                "", delegate { return now; }, null);

            Dictionary<string, object> status = off.Status();
            Check(Convert.ToInt32(status["total"]) == 6 && Convert.ToInt32(status["done"]) == 3
                && Convert.ToInt32(status["pending"]) == 3,
                "replay: an off switch skips color and brightness but keeps idle timers");

            ReplayItem switchItem = off.Tick(now, true, true, false);
            Check(switchItem != null && switchItem.Key == "keyboardLedsEnabled",
                "replay: the off switch runs before the idle timers");
            off.Complete(switchItem, true, "");
            ReplayItem idleAc = off.Tick(now, true, true, false);
            Check(idleAc != null && idleAc.Key == "keyboardIdleTimerAc",
                "replay: an off switch does not gate the AC idle timer");
            off.Complete(idleAc, true, "");
            ReplayItem idleDc = off.Tick(now, true, true, false);
            Check(idleDc != null && idleDc.Key == "keyboardIdleTimerDc",
                "replay: an off switch does not gate the DC idle timer");
            off.Complete(idleDc, true, "");
            status = off.Status();
            Check((string)status["state"] == "complete" && Convert.ToInt32(status["done"]) == 6
                && Convert.ToInt32(status["attempts"]) == 3,
                "replay: an off switch completes while idle timers still replay");

            ReplayController missing = new ReplayController(ReplayState(
                "keyboardColor", "00FF00",
                "keyboardBrightnessAc", "40",
                "keyboardBrightnessDc", "60"),
                "", delegate { return now; }, null);
            Check(missing.Tick(now, true, true, false) == null,
                "replay: without a saved switch no lighting item runs");
            status = missing.Status();
            Check((string)status["state"] == "complete" && Convert.ToInt32(status["done"]) == 3
                && Convert.ToInt32(status["attempts"]) == 0,
                "replay: missing switch values are skipped, never defaulted to on");

            ReplayController on = new ReplayController(ReplayState(
                "keyboardLedsEnabled", "true",
                "keyboardColor", "00FF00",
                "keyboardBrightnessAc", "40",
                "keyboardBrightnessDc", "60"),
                "", delegate { return now; }, null);
            string[] expected = { "keyboardLedsEnabled", "keyboardColor", "keyboardBrightnessAc", "keyboardBrightnessDc" };
            bool orderOk = true;
            for (int i = 0; i < expected.Length; i++)
            {
                ReplayItem item = on.Tick(now, true, true, false);
                if (item == null || item.Key != expected[i]) orderOk = false;
                if (item != null) on.Complete(item, true, "");
            }
            Check(orderOk && (string)on.Status()["state"] == "complete"
                && Convert.ToInt32(on.Status()["done"]) == 4,
                "replay: an on switch replays switch, color and both brightness sides");
        }

        private static void PowerResumeReconcile()
        {
            using (CoreService service = new CoreService())
            {
                Check(service.CanHandlePowerEvent,
                    "power resume: CoreService enables power event handling");
            }

            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            ReplayController replay = new ReplayController(
                ReplayState("passiveCooling", "false"), "", delegate { return now; }, null);
            string desired;
            Check(replay.TryGetDesiredValue("passiveCooling", out desired) && desired == "false",
                "power resume: TryGetDesiredValue reads initial desired value");
            string missing;
            Check(!replay.TryGetDesiredValue("profile", out missing) && missing == null,
                "power resume: TryGetDesiredValue returns false for missing key");
            replay.NoteManualConfirmed("passiveCooling", "true");
            Check(replay.TryGetDesiredValue("passiveCooling", out desired) && desired == "true",
                "power resume: TryGetDesiredValue reflects manual confirmed update");

            PowerResumeController controller = new PowerResumeController();
            int gen;
            Check(!controller.Pending && !controller.TryStart(now, true, true, false, out gen),
                "power resume: idle controller does not start");

            Check(!controller.NotifyResume(now), "power resume: first resume is not coalesced");
            now = now.AddMilliseconds(2000);
            Check(controller.NotifyResume(now), "power resume: overlapping resume coalesces");
            Check(controller.Pending, "power resume: controller is pending after resume");

            Check(!controller.TryStart(now.AddMilliseconds(PowerResumeController.SettleWindowMs - 1),
                    true, true, false, out gen),
                "power resume: coalesced resume shifts settle window");

            DateTime settled = now.AddMilliseconds(PowerResumeController.SettleWindowMs);
            Check(!controller.TryStart(settled, false, true, false, out gen),
                "power resume: disconnected blocks start");
            Check(!controller.TryStart(settled, true, false, false, out gen),
                "power resume: pending startup replay blocks start");
            Check(!controller.TryStart(settled, true, true, true, out gen),
                "power resume: running old console blocks start");

            int gen1;
            Check(controller.TryStart(settled, true, true, false, out gen1) && gen1 > 0
                && controller.ShouldRun(gen1),
                "power resume: starts once settled and ready");
            int duplicateGen;
            Check(!controller.TryStart(settled, true, true, false, out duplicateGen),
                "power resume: blocks duplicate start while running");

            controller.Interrupted(gen1);
            Check(controller.Pending && !controller.ShouldRun(gen1),
                "power resume: interruption leaves round pending without consuming attempts");
            Check(controller.TryStart(settled, true, true, false, out gen1) && controller.ShouldRun(gen1),
                "power resume: retries immediately after interruption");

            controller.Complete(gen1, false, settled);
            Check(controller.Pending
                && !controller.TryStart(settled.AddMilliseconds(999), true, true, false, out gen),
                "power resume: first failure backs off 1000ms");
            DateTime retry1 = settled.AddMilliseconds(1000);
            Check(controller.TryStart(retry1, true, true, false, out gen1),
                "power resume: second attempt starts after 1000ms");

            controller.Complete(gen1, false, retry1);
            Check(controller.Pending
                && !controller.TryStart(retry1.AddMilliseconds(2999), true, true, false, out gen),
                "power resume: second failure backs off 3000ms");
            DateTime retry2 = retry1.AddMilliseconds(3000);
            Check(controller.TryStart(retry2, true, true, false, out gen1),
                "power resume: third attempt starts after 3000ms");

            controller.Complete(gen1, false, retry2);
            Check(!controller.Pending && !controller.TryStart(retry2.AddMinutes(1), true, true, false, out gen),
                "power resume: stops after three failed attempts");

            controller.NotifyResume(retry2);
            DateTime cancelAt = retry2.AddMilliseconds(PowerResumeController.SettleWindowMs);
            Check(controller.TryStart(cancelAt, true, true, false, out gen1) && controller.ShouldRun(gen1),
                "power resume: starts fresh round");
            Check(controller.Cancel() && !controller.Pending && !controller.ShouldRun(gen1),
                "power resume: Cancel clears pending and invalidates in-flight generation");
            controller.Complete(gen1, true, cancelAt);
            Check(!controller.Pending, "power resume: stale completion after Cancel stays idle");

            controller.NotifyResume(cancelAt);
            DateTime overlapAt = cancelAt.AddMilliseconds(PowerResumeController.SettleWindowMs);
            int oldGen;
            Check(controller.TryStart(overlapAt, true, true, false, out oldGen),
                "power resume: starts round before overlapping wake");
            Check(controller.NotifyResume(overlapAt) && !controller.ShouldRun(oldGen),
                "power resume: new wake during run supersedes active generation");
            controller.Complete(oldGen, true, overlapAt);
            Check(controller.Pending,
                "power resume: old completion does not clear newer wake round");
            DateTime newAt = overlapAt.AddMilliseconds(PowerResumeController.SettleWindowMs);
            int newGen;
            Check(controller.TryStart(newAt, true, true, false, out newGen) && newGen != oldGen,
                "power resume: newer wake round starts after its settle window");
            controller.Complete(newGen, true, newAt);
            Check(!controller.Pending, "power resume: newer wake round clears on completion");
        }

        private static DesiredState ReplayState(params string[] keysAndValues)
        {
            DesiredState state = new DesiredState();
            for (int i = 0; i + 1 < keysAndValues.Length; i += 2)
                state.Items[keysAndValues[i]] = keysAndValues[i + 1];
            return state;
        }

        private static string NewTempDirectory(string name)
        {
            string directory = Path.Combine(Path.GetTempPath(),
                "nucfix-selftest-" + name + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return directory;
        }

        private static void NullKeyWritesDoNotCoalesce()
        {
            WorkQueue queue = new WorkQueue();
            WorkItem first = queue.Enqueue(null, delegate { return "first"; });
            WorkItem second = queue.Enqueue(null, delegate { return "second"; });

            Check(!ReferenceEquals(first, second), "write: null-key items are not coalesced");
            WorkItem take1 = queue.Take(0);
            WorkItem take2 = queue.Take(0);
            Check(ReferenceEquals(take1, first) && ReferenceEquals(take2, second),
                "write: both null-key items queue");

            if (take1 != null) queue.Complete(take1, "first", null);
            if (take2 != null) queue.Complete(take2, "second", null);
        }

        private static void NoOp()
        {
        }

        private static Func<string> Reads(params string[] values)
        {
            int index = 0;
            return delegate
            {
                string value = values.Length == 0
                    ? ""
                    : (index < values.Length ? values[index] : values[values.Length - 1]);
                index++;
                return value;
            };
        }

        private static Func<string> Throws()
        {
            return delegate { throw new InvalidOperationException("selftest"); };
        }

        private static Dictionary<string, object> ReadProtocolLine(StreamReader reader)
        {
            string line = reader.ReadLine();
            if (line == null) return null;
            return new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
        }

        private static void SnapshotLifecycle()
        {
            StateCache cache = new StateCache();

            Check((string)cache.Build()["connectedSinceUtc"] == "",
                "snapshot: no since timestamp while never connected");
            Check((string)cache.Build()["lastReadUtc"] == "",
                "snapshot: no read timestamp before any device read");
            Check(!(bool)cache.Build()["everConnected"],
                "snapshot: everConnected is false before the first connect");
            Check(!(bool)cache.Build()["benchmarkModeKnown"],
                "snapshot: benchmark mode is unknown before a successful field read");
            Check(!(bool)cache.Build()["passiveCoolingKnown"],
                "snapshot: passive cooling is unknown before a successful field read");
            Check(!(bool)cache.Build()["auroraEnabledKnown"],
                "snapshot: aurora is unknown before a successful field read");
            Check(!(bool)cache.Build()["keyboardLedsEnabledKnown"]
                && (string)cache.Build()["keyboardColor"] == ""
                && !(bool)cache.Build()["keyboardColorKnown"]
                && !(bool)cache.Build()["keyboardBrightnessKnown"]
                && !(bool)cache.Build()["keyboardIdleTimerKnown"]
                && !(bool)cache.Build()["keyboardEffectKnown"],
                "snapshot: keyboard lighting starts unknown");
            Check(cache.Build().ContainsKey("powerPluggedIn") && cache.Build().ContainsKey("powerKnown"),
                "snapshot: AC line status is exposed without a device read");

            Dictionary<string, object> restore = cache.Build()["restore"] as Dictionary<string, object>;
            Check(restore != null && (string)restore["state"] == "none"
                && Convert.ToInt32(restore["total"]) == 0,
                "snapshot: restore starts idle");

            Dictionary<string, object> restoreStatus = new Dictionary<string, object>();
            restoreStatus["state"] = "waiting";
            restoreStatus["error"] = "";
            restoreStatus["total"] = 2;
            restoreStatus["done"] = 0;
            cache.SetRestore(restoreStatus);
            Check((string)((Dictionary<string, object>)cache.Build()["restore"])["state"] == "waiting",
                "snapshot: restore status is exposed");

            cache.SetConnected(true, 100);
            Check((int)cache.Build()["reconnectCount"] == 0, "reconnect: first connect is not a reconnect");
            Check((string)cache.Build()["connectedSinceUtc"] != "", "snapshot: since timestamp while connected");
            Check((bool)cache.Build()["everConnected"], "snapshot: everConnected turns true on connect");
            Check((string)cache.Build()["lastReadUtc"] == "",
                "snapshot: connection alone is not a device read");

            cache.SetConnected(false, 0);
            Check((string)cache.Build()["connectedSinceUtc"] == "",
                "snapshot: since timestamp cleared while disconnected");
            Check((bool)cache.Build()["everConnected"], "snapshot: everConnected stays true after disconnect");

            cache.SetConnected(true, 200);
            Check((int)cache.Build()["reconnectCount"] == 1, "reconnect: second connect counts");

            SystemMonitorData data = new SystemMonitorData();
            data.DataType = SysMonType.Fan;
            data.Data = new Dictionary<string, string>();
            data.Data["fan0"] = "2400";
            cache.ApplySysMon(data);

            Check(!(bool)cache.Build()["benchmarkModeKnown"],
                "snapshot: SysMon does not confirm benchmark mode");
            Check(!(bool)cache.Build()["passiveCoolingKnown"],
                "snapshot: SysMon does not confirm passive cooling");
            Check(!(bool)cache.Build()["auroraEnabledKnown"],
                "snapshot: SysMon does not confirm aurora");

            string lastRead = (string)cache.Build()["lastReadUtc"];
            Check(lastRead != "", "snapshot: device data sets the last read timestamp");
            Check((string)cache.Build()["lastReadUtc"] == lastRead,
                "snapshot: building does not advance the last read timestamp");

            // ApplySysMon is a push callback and the only device data write above: no polling read
            // setter ran, so the timestamp comes from the notification path and must be ISO UTC.
            DateTime parsedRead;
            bool readParses = DateTime.TryParse(lastRead, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out parsedRead);
            Check(readParses && parsedRead.Kind == DateTimeKind.Utc,
                "snapshot: push data sets a parseable last read timestamp");

            Dictionary<string, object> metrics = (Dictionary<string, object>)cache.Build()["metrics"];
            Check(metrics.ContainsKey("Fan"), "snapshot: metric keyed by type");

            Dictionary<string, object> fan = metrics["Fan"] as Dictionary<string, object>;
            Dictionary<string, string> fields = fan != null && fan.ContainsKey("fields")
                ? fan["fields"] as Dictionary<string, string>
                : null;
            Check(fields != null && fields.ContainsKey("fan0") && fields["fan0"] == "2400",
                "snapshot: metric fields nested under fields");
            Check(fan != null && fan.ContainsKey("updatedUtc") && fan.ContainsKey("ageMs"),
                "snapshot: metric timestamps present");

            SystemMonitorData emptyFan = new SystemMonitorData();
            emptyFan.DataType = SysMonType.Fan;
            emptyFan.Data = new Dictionary<string, string>();
            cache.ApplySysMon(emptyFan);
            Dictionary<string, object> afterEmpty = (Dictionary<string, object>)cache.Build()["metrics"];
            Dictionary<string, object> keptFan = afterEmpty["Fan"] as Dictionary<string, object>;
            Dictionary<string, string> keptFields = keptFan != null && keptFan.ContainsKey("fields")
                ? keptFan["fields"] as Dictionary<string, string>
                : null;
            Check(keptFields != null && keptFields.ContainsKey("fan0") && keptFields["fan0"] == "2400",
                "snapshot: an empty frame does not erase the last real sample");

            string json = new JavaScriptSerializer().Serialize(cache.Build());
            Check(json.IndexOf("\"schema\":1", StringComparison.Ordinal) >= 0, "snapshot: serializes to json");
            Check(json.IndexOf("fan0", StringComparison.Ordinal) >= 0, "snapshot: metric fields serialized");

            cache.SetBenchmark(true);
            Dictionary<string, object> known = cache.Build();
            Check((bool)known["benchmarkModeKnown"]
                && !(bool)known["passiveCoolingKnown"]
                && !(bool)known["auroraEnabledKnown"],
                "snapshot: SetBenchmark confirms only benchmark mode");

            StateCache toastCache = new StateCache();
            toastCache.SetProfile(ProfileIndex.Balanced);
            toastCache.SetBenchmark(true);
            Dictionary<string, object> onFrame = toastCache.OsdFrame();
            long onSeq = Convert.ToInt64(onFrame["seq"]);
            Check((string)onFrame["type"] == "BenchmarkMode"
                && Convert.ToInt32(onFrame["status"]) == 1
                && (string)onFrame["origin"] == "core",
                "osd toast: benchmark on synthesizes a core BenchmarkMode frame");
            Check((string)toastCache.Build()["benchmarkPrevProfile"] == "Balanced",
                "osd toast: benchmark on remembers the overridden profile");
            toastCache.SetBenchmark(true);
            Check(Convert.ToInt64(toastCache.OsdFrame()["seq"]) == onSeq,
                "osd toast: a repeated benchmark value does not re-toast");
            toastCache.SetBenchmark(false);
            Dictionary<string, object> offFrame = toastCache.OsdFrame();
            Check((string)offFrame["type"] == "PerformanceMode"
                && Convert.ToInt32(offFrame["status"]) == 2,
                "osd toast: benchmark off replays the remembered profile");

            toastCache.SetProfile(ProfileIndex.Performance);
            toastCache.SetBenchmark(true);
            toastCache.SuppressNextBenchmarkOffToast();
            long suppressedSeq = Convert.ToInt64(toastCache.OsdFrame()["seq"]);
            toastCache.SetBenchmark(false);
            Check(Convert.ToInt64(toastCache.OsdFrame()["seq"]) == suppressedSeq,
                "osd toast: the auto-exit path suppresses the duplicate off toast");

            StateCache unknownCache = new StateCache();
            unknownCache.SetBenchmark(true);
            unknownCache.SetBenchmark(false);
            Dictionary<string, object> unknownFrame = unknownCache.OsdFrame();
            Check((string)unknownFrame["type"] == "BenchmarkMode"
                && Convert.ToInt32(unknownFrame["status"]) == 0,
                "osd toast: an unknown previous profile degrades to a benchmark-off wording");

            StateCache whisperCache = new StateCache();
            whisperCache.SetProfile(ProfileIndex.BatterySaver);
            whisperCache.SetWhisperType(WhisperModeType.Quiet);
            Check((string)whisperCache.Build()["whisperPreProfile"] == "BatterySaver",
                "osd toast: whisper on remembers the profile it overrode");
            whisperCache.SetWhisperType(WhisperModeType.Off);
            Check((string)whisperCache.Build()["whisperPreProfile"] == "Unknown",
                "osd toast: whisper off consumes the remembered profile");

            toastCache.SetOsdEvent(OsdType.FnLock, 0);
            Check((string)toastCache.OsdFrame()["origin"] == "vendor",
                "osd toast: a vendor code keeps the vendor origin");

            StateCache stateCache = new StateCache();
            PerformanceState state = new PerformanceState();
            state.BenchmarkMode = true;
            state.PassiveCooling = true;
            stateCache.SetState(state);
            known = stateCache.Build();
            Check((bool)known["benchmarkModeKnown"]
                && (bool)known["passiveCoolingKnown"]
                && !(bool)known["auroraEnabledKnown"],
                "snapshot: SetState confirms benchmark mode and passive cooling only");

            StateCache auroraCache = new StateCache();
            auroraCache.SetAurora(true);
            known = auroraCache.Build();
            Check(!(bool)known["benchmarkModeKnown"]
                && !(bool)known["passiveCoolingKnown"]
                && (bool)known["auroraEnabledKnown"],
                "snapshot: SetAurora confirms only aurora");

            stateCache.SetAurora(true);
            stateCache.SetConnected(false, 0);
            stateCache.SetError("later failure");
            known = stateCache.Build();
            Check((bool)known["benchmarkModeKnown"]
                && (bool)known["passiveCoolingKnown"]
                && (bool)known["auroraEnabledKnown"],
                "snapshot: disconnect and later errors preserve known flags");
        }

        private static void KeyLockStateCache()
        {
            StateCache cache = new StateCache();
            Dictionary<string, object> snap = cache.Build();
            Check(!(bool)snap["keyWinLock"] && !(bool)snap["keyWinLockKnown"]
                && !(bool)snap["keyFnLock"] && !(bool)snap["keyFnLockKnown"]
                && !(bool)snap["keyTouchpadLock"] && !(bool)snap["keyTouchpadLockKnown"],
                "snapshot: key locks start off and unknown");

            KeyState win = new KeyState();
            win.Type = KeyType.WinKey;
            win.State = true;
            KeyState fn = new KeyState();
            fn.Type = KeyType.FnKey;
            fn.State = true;
            KeyState touchpad = new KeyState();
            touchpad.Type = KeyType.DisableTouchPadToggle;
            touchpad.State = true;
            cache.SetKeyStates(new List<KeyState> { win, fn, touchpad });

            snap = cache.Build();
            Check(!(bool)snap["keyWinLock"] && (bool)snap["keyWinLockKnown"]
                && (bool)snap["keyFnLock"] && (bool)snap["keyFnLockKnown"]
                && (bool)snap["keyTouchpadLock"] && (bool)snap["keyTouchpadLockKnown"],
                "snapshot: vendor WinKey enable=true caches as unlocked, FnKey and touchpad lock stay same-direction");

            cache.SetKeyState(KeyType.WinKey, false);
            snap = cache.Build();
            Check((bool)snap["keyWinLock"] && (bool)snap["keyWinLockKnown"]
                && (bool)snap["keyFnLock"] && (bool)snap["keyFnLockKnown"]
                && (bool)snap["keyTouchpadLock"] && (bool)snap["keyTouchpadLockKnown"],
                "snapshot: a key notification only changes its own key, WinKey inverted");
        }

        private static void DisplayModeStateCache()
        {
            StateCache cache = new StateCache();
            Dictionary<string, object> snap = cache.Build();
            List<Dictionary<string, object>> modes = snap["displayModes"] as List<Dictionary<string, object>>;
            Check((string)snap["displayMode"] == "Unknown" && !(bool)snap["displayModeKnown"]
                && modes != null && modes.Count == 0,
                "snapshot: display mode starts unknown with no saved modes");

            DisplayMode video = new DisplayMode();
            video.Index = 1;
            video.Type = DisplayModeType.Video;
            video.BrightnessAC = 60;
            video.BrightnessDC = 40;
            video.Contrast = 50f;
            video.ColorTemp = 6500;
            video.Red = 100;
            video.Green = 110;
            video.Blue = 120;

            DisplayMode reading = new DisplayMode();
            reading.Index = 2;
            reading.Type = DisplayModeType.Reading;

            cache.SetDisplayModes(new List<DisplayMode> { video, reading });
            snap = cache.Build();
            modes = snap["displayModes"] as List<Dictionary<string, object>>;
            Check(modes != null && modes.Count == 2
                && (int)modes[0]["index"] == 1 && (string)modes[0]["type"] == "Video"
                && (int)modes[0]["brightnessAc"] == 60 && (int)modes[0]["brightnessDc"] == 40
                && (float)modes[0]["contrast"] == 50f && (int)modes[0]["colorTemp"] == 6500
                && (int)modes[0]["red"] == 100 && (int)modes[0]["green"] == 110
                && (int)modes[0]["blue"] == 120
                && (int)modes[1]["index"] == 2 && (string)modes[1]["type"] == "Reading",
                "snapshot: saved display modes keep their fields");

            cache.SetDisplayMode(DisplayModeType.Reading);
            snap = cache.Build();
            Check((bool)snap["displayModeKnown"] && (string)snap["displayMode"] == "Reading",
                "snapshot: a display mode read confirms the current type");
        }

        private static void KeyboardLightingStateCache()
        {
            StateCache cache = new StateCache();
            Dictionary<string, object> snap = cache.Build();
            Check(!(bool)snap["keyboardLedsEnabled"] && !(bool)snap["keyboardLedsEnabledKnown"]
                && !(bool)snap["keyboardColorKnown"] && !(bool)snap["keyboardBrightnessKnown"]
                && !(bool)snap["keyboardIdleTimerKnown"] && !(bool)snap["keyboardEffectKnown"],
                "snapshot: keyboard lighting starts off and unknown");

            KeyboardLedProfile profile = new KeyboardLedProfile();
            profile.Effect = RGBKeyboardEffect.Monocolor;
            profile.ColorLength = 1;
            profile.Color = new RGB[] { new RGB { R = 0x11, G = 0x22, B = 0x33 } };
            profile.KeyColor = new RGB[0];
            profile.Brightness_AC = 40;
            profile.Brightness_DC = 60;
            cache.SetKeyboardProfile(profile);

            snap = cache.Build();
            Check((string)snap["keyboardColor"] == "112233" && (bool)snap["keyboardColorKnown"]
                && (string)snap["keyboardEffect"] == "Monocolor" && (bool)snap["keyboardEffectKnown"]
                && (int)snap["keyboardBrightnessAc"] == 40 && (int)snap["keyboardBrightnessDc"] == 60
                && (bool)snap["keyboardBrightnessKnown"],
                "snapshot: a profile read confirms color, effect and both brightness sides");

            cache.SetKeyboardBrightness(10, 20);
            snap = cache.Build();
            Check((int)snap["keyboardBrightnessAc"] == 10 && (int)snap["keyboardBrightnessDc"] == 20,
                "snapshot: a brightness readback replaces both sides");

            cache.SetKeyboardIdleTimers(300, 60);
            snap = cache.Build();
            Check((int)snap["keyboardIdleTimerAc"] == 300 && (int)snap["keyboardIdleTimerDc"] == 60
                && (bool)snap["keyboardIdleTimerKnown"],
                "snapshot: an idle timer readback replaces both sides");

            cache.SetKeyboardLedsEnabled(false);
            snap = cache.Build();
            Check(!(bool)snap["keyboardLedsEnabled"] && (bool)snap["keyboardLedsEnabledKnown"],
                "snapshot: the vendor power switch is observable");

            KeyboardLedProfile noColor = new KeyboardLedProfile();
            noColor.Effect = RGBKeyboardEffect.UserMode;
            noColor.Color = new RGB[0];
            noColor.Brightness_AC = 5;
            noColor.Brightness_DC = 6;
            cache.SetKeyboardProfile(noColor);
            snap = cache.Build();
            Check(!(bool)snap["keyboardColorKnown"] && (bool)snap["keyboardEffectKnown"]
                && (string)snap["keyboardEffect"] == "UserMode",
                "snapshot: a profile without a single color leaves the color unknown");

            cache.SetConnected(false, 0);
            snap = cache.Build();
            Check((bool)snap["keyboardLedsEnabledKnown"] && !(bool)snap["keyboardLedsEnabled"]
                && (bool)snap["keyboardBrightnessKnown"] && (bool)snap["keyboardIdleTimerKnown"],
                "snapshot: disconnect preserves keyboard lighting known flags");
        }

        private static void FanCurveStateCache()
        {
            StateCache cache = new StateCache();
            Dictionary<string, object> snap = cache.Build();
            List<Dictionary<string, object>> empty = snap["fanCurveDefaults"] as List<Dictionary<string, object>>;
            Check(!(bool)snap["fanCurveDefaultsKnown"] && empty != null && empty.Count == 0,
                "snapshot: fan curve defaults start unknown and empty");

            List<FanCurveSetting> curves = new List<FanCurveSetting>();
            foreach (int mode in new int[] { 1, 2, 3 })
            {
                foreach (FanType type in new FanType[] { FanType.Cpu, FanType.Gpu })
                {
                    foreach (bool ac in new bool[] { true, false })
                        curves.Add(FanCurve(mode, type, ac));
                }
            }
            cache.SetFanCurveDefaults(curves);
            snap = cache.Build();
            List<Dictionary<string, object>> tables = snap["fanCurveDefaults"] as List<Dictionary<string, object>>;
            Check((bool)snap["fanCurveDefaultsKnown"] && tables != null && tables.Count == 12,
                "snapshot: twelve default fan curve tables are exposed");

            bool shape = tables != null && tables.Count == 12;
            if (shape)
            {
                foreach (Dictionary<string, object> table in tables)
                {
                    int[] up = table["up"] as int[];
                    int[] down = table["down"] as int[];
                    int[] duty = table["duty"] as int[];
                    if (up == null || down == null || duty == null
                        || up.Length != 16 || down.Length != 16 || duty.Length != 16)
                    {
                        shape = false;
                        break;
                    }
                }
            }
            Check(shape, "snapshot: every default table carries sixteen up/down/duty points");

            if (tables != null && tables.Count == 12)
            {
                Dictionary<string, object> first = tables[0];
                Check((int)first["mode"] == 1 && (string)first["type"] == "Cpu" && (bool)first["ac"]
                    && ((int[])first["duty"])[15] == 200 && ((int[])first["up"])[9] == 255,
                    "snapshot: raw duty and the 255 threshold sentinel survive the round trip");
            }

            Check(!string.IsNullOrEmpty((string)snap["lastReadUtc"]),
                "snapshot: a default curve read advances lastReadUtc");

            cache.SetConnected(false, 0);
            snap = cache.Build();
            Check((bool)snap["fanCurveDefaultsKnown"]
                && ((List<Dictionary<string, object>>)snap["fanCurveDefaults"]).Count == 12,
                "snapshot: disconnect preserves fan curve defaults");

            StateCache failed = new StateCache();
            failed.SetFanCurveDefaults(null);
            snap = failed.Build();
            Check(!(bool)snap["fanCurveDefaultsKnown"],
                "snapshot: an unavailable default curve read stays unknown");

            List<FanCurveSetting> all = new List<FanCurveSetting>();
            foreach (int mode in new int[] { 1, 2, 3 })
            {
                foreach (FanType type in new FanType[] { FanType.Cpu, FanType.Gpu })
                {
                    foreach (bool ac in new bool[] { true, false })
                        all.Add(FanCurve(mode, type, ac));
                }
            }
            byte[] baseline = FanCurveState.BaselineFromDefaults(all);
            Check(baseline != null && baseline.Length == FanCurveState.BaselineLength,
                "fan curve: twelve default tables seed one baseline blob");
            List<FanCurveSetting> partial = new List<FanCurveSetting>();
            partial.Add(FanCurve(1, FanType.Cpu, true));
            Check(FanCurveState.BaselineFromDefaults(partial) == null,
                "fan curve: an incomplete default read cannot seed the baseline");

            StateCache curveCache = new StateCache();
            curveCache.SetFanCurveBaseline(baseline);
            curveCache.SetFanCurves(null);
            snap = curveCache.Build();
            List<Dictionary<string, object>> effective = snap["fanCurve"] as List<Dictionary<string, object>>;
            Check((bool)snap["fanCurveKnown"] && (bool)snap["fanCurveBaselineKnown"]
                && effective != null && effective.Count == 6 && !(bool)effective[0]["custom"],
                "snapshot: six effective tables fall back to the baseline");

            byte[] blob = new byte[FanCurveState.BlobLength];
            blob[0] = FanCurveState.BlobVersion;
            Array.Copy(baseline, 0, blob, 2, FanCurveState.BaselineLength);
            blob[1] = 1;
            blob[2 + 2] = 60;
            curveCache.SetFanCurves(blob);
            snap = curveCache.Build();
            effective = snap["fanCurve"] as List<Dictionary<string, object>>;
            Check((bool)effective[0]["custom"] && ((int[])effective[0]["duty"])[0] == 60
                && !(bool)effective[1]["custom"] && ((int[])effective[1]["duty"])[0] == 40,
                "snapshot: the mask selects custom rows per table");

            curveCache.SetFanCurves(new byte[10]);
            snap = curveCache.Build();
            effective = snap["fanCurve"] as List<Dictionary<string, object>>;
            Check((bool)snap["fanCurveKnown"] && !(bool)effective[0]["custom"],
                "snapshot: a malformed blob stays on the baseline");
        }

        private static string FanCurveText(string mode, bool cpu)
        {
            string[] rows = new string[FanCurveState.RowCount];
            for (int i = 0; i < rows.Length; i++) rows[i] = "70/40/40";
            return mode + "|" + (cpu ? "Cpu" : "Gpu") + "|" + string.Join(";", rows);
        }

        private static void FanCurveParsing()
        {
            string text = FanCurveText("Performance", true);
            string rowsPart = text.Substring(text.LastIndexOf('|') + 1);
            FanCurveValue value;
            Check(FanCurveState.TryParse(text, out value)
                && FanCurveState.Format(value) == text
                && value.Table.Mode == 1 && value.Table.Cpu
                && value.Table.Up[0] == 70 && value.Table.Duty[0] == 40,
                "fan curve: a canonical value round-trips");
            Check(!FanCurveState.TryParse("Turbo|Cpu|" + rowsPart, out value),
                "fan curve: unknown modes are rejected");
            Check(!FanCurveState.TryParse("Performance|Fan|" + rowsPart, out value),
                "fan curve: unknown fan types are rejected");
            Check(!FanCurveState.TryParse("Performance|Cpu|70/40/40", out value),
                "fan curve: sixteen rows are required");

            string[] rows = new string[FanCurveState.RowCount];
            for (int i = 0; i < rows.Length; i++) rows[i] = "70/40/40";
            rows[0] = "70/40/201";
            Check(!FanCurveState.TryParse("Performance|Cpu|" + string.Join(";", rows), out value),
                "fan curve: duty above the EC range is rejected");
        }

        private static FanCurveTable FactoryTable()
        {
            int[] up = { 70, 72, 75, 78, 81, 84, 87, 89, 255, 255, 255, 255, 255, 255, 255, 255 };
            int[] down = { 0, 40, 73, 76, 79, 82, 85, 87, 89, 255, 255, 255, 255, 255, 255, 255 };
            int[] duty = { 0, 40, 40, 60, 90, 120, 140, 160, 180, 200, 200, 200, 200, 200, 200, 200 };
            FanCurveTable table = new FanCurveTable();
            table.Mode = 1;
            table.Cpu = true;
            Array.Copy(up, table.Up, FanCurveState.RowCount);
            Array.Copy(down, table.Down, FanCurveState.RowCount);
            Array.Copy(duty, table.Duty, FanCurveState.RowCount);
            return table;
        }

        private static void FanCurveRules()
        {
            FanCurveTable baseline = FactoryTable();
            FanCurveValue value = new FanCurveValue();
            value.Mode = "Performance";
            value.Type = "Cpu";
            value.Table = baseline.Copy();
            Check(FanCurveState.Validate(value, baseline) == "",
                "fan curve: the factory table passes the rules");

            value.Table.Duty[3] = 47;
            Check(FanCurveState.Validate(value, baseline).StartsWith("row 3: duty"),
                "fan curve: duty below eighty percent of factory is rejected");
            value.Table.Duty[3] = 48;
            Check(FanCurveState.Validate(value, baseline) == "",
                "fan curve: the eighty percent duty floor is inclusive");

            value.Table.Duty[7] = 159;
            Check(FanCurveState.Validate(value, baseline).StartsWith("row 7: duty"),
                "fan curve: rows whose factory up threshold is eighty or higher keep the factory duty");
            value.Table.Duty[7] = 160;

            value.Table.Up[1] = 73;
            Check(FanCurveState.Validate(value, baseline).StartsWith("row 1: up threshold"),
                "fan curve: up thresholds cannot move later than factory");
            value.Table.Up[1] = 72;
            value.Table.Up[2] = 70;
            Check(FanCurveState.Validate(value, baseline).StartsWith("row 2: up thresholds"),
                "fan curve: up thresholds must not decrease");
            value.Table.Up[2] = 75;
            value.Table.Up[0] = 39;
            Check(FanCurveState.Validate(value, baseline).StartsWith("row 0: up threshold"),
                "fan curve: up thresholds below forty are rejected");
            value.Table.Up[0] = 70;

            value.Table.Down[3] = 77;
            Check(FanCurveState.Validate(value, baseline).StartsWith("row 3: down threshold"),
                "fan curve: down thresholds cannot move later than factory");
            value.Table.Down[3] = 76;

            value.Table.Up[9] = 100;
            Check(FanCurveState.Validate(value, baseline).StartsWith("row 9: up threshold"),
                "fan curve: padding up thresholds are fixed");
            value.Table.Up[9] = 255;
            value.Table.Duty[9] = 150;
            Check(FanCurveState.Validate(value, baseline).StartsWith("row 9: duty"),
                "fan curve: padding duty is fixed");
            value.Table.Duty[9] = 200;

            value.Table.Duty[8] = 143;
            Check(FanCurveState.Validate(value, baseline).StartsWith("row 8: duty"),
                "fan curve: the transition row keeps its duty floor");
            value.Table.Duty[8] = 144;
            Check(FanCurveState.Validate(value, baseline) == "",
                "fan curve: the transition row accepts the floor");

            List<FanCurveSetting> settings = new List<FanCurveSetting>();
            foreach (int mode in new int[] { 1, 2, 3 })
            {
                foreach (FanType type in new FanType[] { FanType.Cpu, FanType.Gpu })
                {
                    foreach (bool ac in new bool[] { true, false }) settings.Add(FanCurve(mode, type, ac));
                }
            }
            byte[] baselineBytes = FanCurveState.BaselineFromDefaults(settings);
            FanCurveTable factoryRow = FanCurveState.ReadBaselineTable(baselineBytes, 1, true);
            FanCurveTable changedDuty = factoryRow != null ? factoryRow.Copy() : null;
            FanCurveTable changedTransition = factoryRow != null ? factoryRow.Copy() : null;
            if (changedDuty != null)
            {
                changedDuty.Duty[7] = 161;
                changedTransition.Duty[8] = 179;
            }
            Check(baselineBytes != null && factoryRow != null &&
                FanCurveState.MatchesBaseline(factoryRow, baselineBytes, 1, true) &&
                !FanCurveState.MatchesBaseline(changedDuty, baselineBytes, 1, true) &&
                !FanCurveState.MatchesBaseline(changedTransition, baselineBytes, 1, true) &&
                !FanCurveState.MatchesBaseline(factoryRow, null, 1, true) &&
                !FanCurveState.MatchesBaseline(factoryRow, new byte[10], 1, true),
                "fan curve: a table equal to the factory rows matches the baseline, any byte change does not");
        }

        private static void RefreshBudget()
        {
            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Check(!UniwillClient.RefreshBudgetExceeded(now.AddSeconds(1), now, true) &&
                UniwillClient.RefreshBudgetExceeded(now, now, true) &&
                UniwillClient.RefreshBudgetExceeded(now.AddSeconds(-1), now, true) &&
                UniwillClient.RefreshBudgetExceeded(now.AddSeconds(1), now, false),
                "refresh: the total budget or a broken channel abandons the remaining reads");
        }

        private static void LightbarStateCache()
        {
            StateCache cache = new StateCache();
            Dictionary<string, object> snap = cache.Build();
            Check(!(bool)snap["lightbarProfileKnown"] && !(bool)snap["lightbarIdleTimerKnown"]
                && (string)snap["lightbarColorAc"] == "" && (int)snap["lightbarIdleTimerAc"] == -1
                && (string)snap["lightbarLastColorAc"] == "" && (string)snap["lightbarLastEffectAc"] == "",
                "snapshot: lightbar starts unknown");

            cache.SetLightbarProfile(MakeLightbarProfile(LightBarEffect.Monocolor, 100, 0, 0, 0, 0, 100, false));
            snap = cache.Build();
            Check((bool)snap["lightbarProfileKnown"]
                && (string)snap["lightbarColorAc"] == "100|0|0"
                && (string)snap["lightbarColorDc"] == "0|0|100"
                && (string)snap["lightbarEffectAc"] == "Monocolor"
                && !(bool)snap["lightbarBreathing"]
                && (string)snap["lightbarLastColorAc"] == "100|0|0"
                && (string)snap["lightbarLastColorDc"] == "0|0|100"
                && (string)snap["lightbarLastEffectAc"] == "Monocolor"
                && (string)snap["lightbarLastEffectDc"] == "Monocolor",
                "snapshot: one profile read carries colors, effects, breathing and the switch memory");

            cache.SetLightbarProfile(MakeLightbarProfile(LightBarEffect.Monocolor, 0, 0, 0, 0, 0, 0, true));
            snap = cache.Build();
            Check((string)snap["lightbarColorAc"] == "0|0|0"
                && (string)snap["lightbarLastColorAc"] == "100|0|0"
                && (string)snap["lightbarLastColorDc"] == "0|0|100"
                && (bool)snap["lightbarBreathing"],
                "snapshot: extinguishing keeps the last non-zero color for the switch row");

            cache.SetLightbarProfile(MakeLightbarProfile(LightBarEffect.Rainbow, 100, 100, 100, 0, 0, 0, false));
            snap = cache.Build();
            Check((string)snap["lightbarEffectAc"] == "Rainbow"
                && (string)snap["lightbarColorAc"] == "100|100|100"
                && (string)snap["lightbarLastEffectAc"] == "Rainbow",
                "snapshot: a vendor rainbow effect is reported and remembered");

            LightbarProfile masterProfile = MakeLightbarProfile(LightBarEffect.Rainbow,
                100, 100, 100, 0, 0, 100, true);
            cache.CaptureLightbarMaster(masterProfile);
            LightbarProfile master;
            Check(cache.TryGetLightbarMaster(out master)
                && master.AcSetting.Effect == LightBarEffect.Rainbow
                && master.AcSetting.R_Brightness == 100
                && master.DcSetting.R_Brightness == 0
                && master.DcSetting.B_Brightness == 100
                && master.BreathingEnable,
                "snapshot: the master switch remembers the whole profile");
            Dictionary<string, string> memory = cache.LightbarMemory();
            Check(memory["lightbarMasterColorAc"] == "100|100|100"
                && memory["lightbarMasterEffectAc"] == "Rainbow"
                && memory["lightbarMasterBreathing"] == "true"
                && memory["lightbarLastEffectAc"] == "Rainbow",
                "snapshot: lightbar memory exposes the master profile and side memory");

            StateCache reloaded = new StateCache();
            reloaded.SetLightbarMemory(memory);
            LightbarProfile reloadedMaster;
            Check(reloaded.TryGetLightbarMaster(out reloadedMaster)
                && reloadedMaster.AcSetting.Effect == LightBarEffect.Rainbow
                && reloadedMaster.BreathingEnable,
                "snapshot: persisted lightbar memory reloads into a new cache");

            Check(LightbarLighting.IsExtinguished(LightbarLighting.Monocolor(0, 0, 0))
                && !LightbarLighting.IsExtinguished(LightbarLighting.Create(LightBarEffect.Rainbow, 0, 0, 0))
                && !LightbarLighting.IsExtinguished(LightbarLighting.Monocolor(1, 0, 0))
                && LightbarLighting.IsColorZero("0|0|0")
                && !LightbarLighting.IsColorZero("0|0|1"),
                "lightbar: only Monocolor with zero levels counts as extinguished");

            cache.SetLightbarIdleTimers(0, 30);
            snap = cache.Build();
            Check((bool)snap["lightbarIdleTimerKnown"] && (int)snap["lightbarIdleTimerAc"] == 0
                && (int)snap["lightbarIdleTimerDc"] == 30,
                "snapshot: lightbar idle timers are exposed per side");

            cache.SetLightbarProfile(null);
            LightbarProfile half = new LightbarProfile();
            half.AcSetting = LightbarLighting.Monocolor(1, 2, 3);
            cache.SetLightbarProfile(half);
            snap = cache.Build();
            Check((string)snap["lightbarColorAc"] == "100|100|100" && (bool)snap["lightbarProfileKnown"],
                "snapshot: a null or half profile never overwrites a good read");

            cache.SetConnected(false, 0);
            snap = cache.Build();
            Check((bool)snap["lightbarProfileKnown"] && (bool)snap["lightbarIdleTimerKnown"]
                && (string)snap["lightbarLastColorAc"] == "100|100|100",
                "snapshot: disconnect preserves the lightbar state and memory");
        }

        private static LightbarProfile MakeLightbarProfile(LightBarEffect acEffect, int ar, int ag, int ab,
            int dr, int dg, int db, bool breathing)
        {
            LightbarProfile profile = new LightbarProfile();
            profile.AcSetting = new LightbarSetting();
            profile.AcSetting.Effect = acEffect;
            profile.AcSetting.R_Brightness = ar;
            profile.AcSetting.G_Brightness = ag;
            profile.AcSetting.B_Brightness = ab;
            profile.DcSetting = LightbarLighting.Monocolor(dr, dg, db);
            profile.BreathingEnable = breathing;
            return profile;
        }

        private static FanCurveSetting FanCurve(int mode, FanType type, bool ac)
        {
            FanCurveSetting curve = new FanCurveSetting();
            curve.FanMode = mode;
            curve.TableType = type;
            curve.AC = ac;
            curve.FanCurve = new List<FanTable>();
            for (int i = 0; i < 16; i++)
            {
                FanTable row = new FanTable();
                row.Id = i;
                row.UpT = i < 9 ? 70 + i : 255;
                row.DownT = i < 9 ? 40 + i : 255;
                row.Duty = i < 9 ? 40 + i * 20 : 200;
                curve.FanCurve.Add(row);
            }
            return curve;
        }

        private static void OsdEventCache()
        {
            StateCache cache = new StateCache();
            Dictionary<string, object> fresh = cache.Build();
            Check(fresh.ContainsKey("keyOsd") && fresh.ContainsKey("keyOsdKnown")
                && fresh.ContainsKey("osdSeq") && fresh.ContainsKey("osdType")
                && fresh.ContainsKey("osdStatus") && fresh.ContainsKey("osdAtUtc"),
                "osd: snapshot carries the flag and the last code");
            Check(!(bool)fresh["keyOsdKnown"] && !(bool)fresh["keyOsd"],
                "osd: an unread flag is unknown, never on");
            Check(Convert.ToInt64(fresh["osdSeq"], CultureInfo.InvariantCulture) == 0,
                "osd: sequence starts at zero");

            cache.SetOsdEvent(OsdType.FnLock, 1);
            cache.SetOsdEvent(OsdType.CapsLock, 0);
            cache.SetOsdEvent(OsdType.NumPad, 0);
            Dictionary<string, object> frame = cache.OsdFrame();
            Check(Convert.ToInt64(frame["seq"], CultureInfo.InvariantCulture) == 1,
                "osd: CapsLock and NumPad are not forwarded and do not advance the sequence");
            Check((string)frame["type"] == "FnLock"
                && Convert.ToInt32(frame["status"], CultureInfo.InvariantCulture) == 1,
                "osd: frame keeps the vendor type and raw status");
            Check(((string)frame["atUtc"]).Length != 0 && !(bool)frame["enabled"],
                "osd: a code does not imply the flag is on");

            Dictionary<string, object> after = cache.Build();
            Check(Convert.ToInt64(after["osdSeq"], CultureInfo.InvariantCulture) == 1
                && (string)after["osdType"] == "FnLock"
                && Convert.ToInt32(after["osdStatus"], CultureInfo.InvariantCulture) == 1,
                "osd: snapshot mirrors the last frame");
            Check(!(bool)after["keyOsdKnown"], "osd: codes do not mark the flag as read");

            cache.SetOsdEnabled(true);
            Check((bool)cache.OsdFrame()["enabled"] && (bool)cache.Build()["keyOsdKnown"],
                "osd: registry readback enables the frame");
            cache.SetOsdEnabled(false);
            Check(!(bool)cache.OsdFrame()["enabled"] && (bool)cache.Build()["keyOsdKnown"],
                "osd: a read false stays known");
        }

        // PipeStream refuses ReadTimeout, so the bound comes from the overlapped read instead.
        private static Dictionary<string, object> ReadPipeFrame(NamedPipeClientStream stream)
        {
            MemoryStream buffer = new MemoryStream();
            byte[] one = new byte[1];
            while (true)
            {
                IAsyncResult async = stream.BeginRead(one, 0, 1, null, null);
                if (!async.AsyncWaitHandle.WaitOne(3000)) return null;
                int count;
                try { count = stream.EndRead(async); }
                catch { return null; }
                if (count == 0) return null;
                if (one[0] == (byte)'\n') break;
                buffer.WriteByte(one[0]);
            }
            string line = Encoding.UTF8.GetString(buffer.ToArray());
            return new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
        }

        private static void OsdPushPipe()
        {
            string name = "NUCFix.SelfTest.Osd." + Process.GetCurrentProcess().Id;
            StateCache cache = new StateCache();
            Logger log = new Logger(false);
            OsdPipeServer server = new OsdPipeServer(name, cache, log);

            string error;
            Check(server.Start(out error), "osd pipe: listens on its own name");

            using (NamedPipeClientStream client = new NamedPipeClientStream(".", name, PipeDirection.In))
            {
                client.Connect(3000);

                Dictionary<string, object> first = ReadPipeFrame(client);
                Check(first != null && (string)first["event"] == "osd"
                    && Convert.ToInt64(first["seq"], CultureInfo.InvariantCulture) == 0
                    && !(bool)first["enabled"] && !(bool)first["known"],
                    "osd pipe: a connecting renderer gets the current state at once");

                // known can settle while enabled stays false; without that frame the renderer
                // would sit on "unknown" forever.
                cache.SetOsdEnabled(false);
                Dictionary<string, object> settled = ReadPipeFrame(client);
                Check(settled != null && (bool)settled["known"] && !(bool)settled["enabled"]
                    && Convert.ToInt64(settled["seq"], CultureInfo.InvariantCulture) == 0,
                    "osd pipe: a known flip is pushed even when enabled stays false");

                bool refused = false;
                try
                {
                    using (NamedPipeClientStream extra = new NamedPipeClientStream(".", name, PipeDirection.In))
                    {
                        extra.Connect(400);
                    }
                }
                catch (TimeoutException) { refused = true; }
                catch (IOException) { refused = true; }
                Check(refused, "osd pipe: admits one renderer at a time");

                cache.SetOsdEvent(OsdType.WindowsKeyLock, 1);
                Dictionary<string, object> code = ReadPipeFrame(client);
                Check(code != null
                    && Convert.ToInt64(code["seq"], CultureInfo.InvariantCulture) == 1
                    && (string)code["type"] == "WindowsKeyLock"
                    && Convert.ToInt32(code["status"], CultureInfo.InvariantCulture) == 1,
                    "osd pipe: a code is pushed without waiting for a watch cycle");

                cache.SetOsdEnabled(true);
                Dictionary<string, object> enabled = ReadPipeFrame(client);
                Check(enabled != null && (bool)enabled["enabled"]
                    && Convert.ToInt64(enabled["seq"], CultureInfo.InvariantCulture) == 1,
                    "osd pipe: an enable change is pushed with the sequence unchanged");
            }

            server.Stop();

            bool rebound = false;
            for (int attempt = 0; attempt < 10 && !rebound; attempt++)
            {
                OsdPipeServer again = new OsdPipeServer(name, cache, log);
                string againError;
                if (again.Start(out againError))
                {
                    rebound = true;
                    again.Stop();
                }
                else
                {
                    Thread.Sleep(200);
                }
            }
            Check(rebound, "osd pipe: stop releases the name");
        }

        private static void StatusFrameResponds()
        {
            Func<Dictionary<string, object>> snapshot = delegate
            {
                return new Dictionary<string, object> { { "profile", "Balanced" } };
            };

            Check(StatusPipeServer.Respond("", snapshot) == null,
                "status frames: an empty line gets no reply");
            Check(StatusPipeServer.Respond("{oops", snapshot).Contains("malformed request"),
                "status frames: broken json is reported");
            Check(StatusPipeServer.Respond("{\"op\":\"ping\",\"id\":7}", snapshot).Contains("\"pong\":true")
                && StatusPipeServer.Respond("{\"op\":\"ping\",\"id\":7}", snapshot).Contains("\"id\":7"),
                "status frames: ping echoes the id");
            Check(StatusPipeServer.Respond("{\"op\":\"status\",\"id\":8}", snapshot).Contains("\"profile\":\"Balanced\"")
                && StatusPipeServer.Respond("{\"op\":\"status\",\"id\":8}", snapshot).Contains("\"ok\":true"),
                "status frames: status carries the snapshot");
            Check(StatusPipeServer.Respond("{\"op\":\"refresh\"}", snapshot).Contains("unsupported op: refresh")
                && StatusPipeServer.Respond("{\"op\":\"set\"}", snapshot).Contains("unsupported op: set"),
                "status frames: every mutating op is refused");
            Check(StatusPipeServer.Respond("{\"op\":\"status\"}", delegate
                {
                    throw new InvalidOperationException("boom");
                }).Contains("snapshot unavailable"),
                "status frames: a throwing snapshot is contained");
            Check(StatusPipeServer.Respond("{\"id\":1}", snapshot).Contains("malformed request"),
                "status frames: a missing op is rejected");

            string idleTarget;
            bool idleOff;
            Check(StatusPipeServer.TryParseIdleIntent(
                    "{\"op\":\"idle\",\"target\":\"keyboard\",\"off\":true}", out idleTarget, out idleOff)
                && idleOff && idleTarget == "keyboard",
                "status frames: the idle cut intent is parsed");
            Check(StatusPipeServer.TryParseIdleIntent(
                    "{\"op\":\"idle\",\"target\":\"lightbar\",\"off\":\"false\"}", out idleTarget, out idleOff)
                && !idleOff && idleTarget == "lightbar",
                "status frames: the idle restore intent accepts a string flag");
            Check(!StatusPipeServer.TryParseIdleIntent("{\"op\":\"idle\",\"off\":true}", out idleTarget, out idleOff)
                && !StatusPipeServer.TryParseIdleIntent(
                    "{\"op\":\"idle\",\"target\":\"mouse\",\"off\":true}", out idleTarget, out idleOff)
                && !StatusPipeServer.TryParseIdleIntent("{\"op\":\"idle\"}", out idleTarget, out idleOff)
                && !StatusPipeServer.TryParseIdleIntent("{\"op\":\"set\"}", out idleTarget, out idleOff)
                && !StatusPipeServer.TryParseIdleIntent("{broken", out idleTarget, out idleOff),
                "status frames: only a well-formed targeted idle intent is accepted");
        }

        private static void StatusPipeNameGuard()
        {
            Check(!StatusPipeServer.NameUsable("", "main", "osd"), "status name: an empty name is refused");
            Check(!StatusPipeServer.NameUsable("main", "main", "osd"),
                "status name: the main pipe name is refused");
            Check(!StatusPipeServer.NameUsable("osd", "main", "osd"),
                "status name: the osd pipe name is refused");
            Check(StatusPipeServer.NameUsable("status", "main", "osd"),
                "status name: a distinct name is accepted");

            Check(!StatusPipeServer.NameUsable("tray", "main", "osd", "tray"),
                "status name: a duplicate sibling is refused");
            Check(!StatusPipeServer.NameUsable("status", "main", "osd", "status"),
                "status name: the diagnostic name cannot be reused as the tray pipe");
            Check(!StatusPipeServer.NameUsable("tray", "main", "osd", ""),
                "status name: an empty sibling is refused");
            Check(StatusPipeServer.NameUsable("status", "main", "osd", "tray")
                && StatusPipeServer.NameUsable("tray", "main", "osd", "status"),
                "status name: the diagnostic and tray names accept each other when distinct");
        }

        private static void StatusPushPipe()
        {
            string name = "NUCFix.SelfTest.Status." + Process.GetCurrentProcess().Id;
            Logger log = new Logger(false);
            StatusPipeServer server = new StatusPipeServer(name, delegate
            {
                return new Dictionary<string, object>
                {
                    { "profile", "Balanced" },
                    { "benchmarkMode", true }
                };
            }, log);

            bool idleValue = false;
            int idleCount = 0;
            string idleTargetSeen = "";
            server.IdleIntent = delegate(string target, bool off)
            {
                idleTargetSeen = target;
                idleValue = off;
                idleCount++;
            };

            string error;
            Check(server.Start(out error), "status pipe: listens on its own name");

            using (NamedPipeClientStream client = new NamedPipeClientStream(".", name, PipeDirection.InOut))
            {
                client.Connect(3000);

                WritePipeLine(client, "{\"op\":\"ping\",\"id\":1}");
                Dictionary<string, object> pong = ReadPipeFrame(client);
                Check(pong != null && (bool)pong["pong"] && Convert.ToInt32(pong["id"]) == 1,
                    "status pipe: ping echoes the request id");

                WritePipeLine(client, "{\"op\":\"status\",\"id\":2}");
                Dictionary<string, object> status = ReadPipeFrame(client);
                Dictionary<string, object> snap = status == null
                    ? null : status["snapshot"] as Dictionary<string, object>;
                Check(status != null && (bool)status["ok"] && snap != null
                    && (string)snap["profile"] == "Balanced" && (bool)snap["benchmarkMode"],
                    "status pipe: status returns the snapshot");

                WritePipeLine(client, "{\"op\":\"idle\",\"target\":\"lightbar\",\"off\":true}");
                Dictionary<string, object> idleReply = ReadPipeFrame(client);
                Check(idleReply != null && (bool)idleReply["ok"] && idleCount == 1 && idleValue
                    && idleTargetSeen == "lightbar",
                    "status pipe: the idle intent reaches the handler with its target");

                WritePipeLine(client, "{\"op\":\"set\",\"item\":\"profile\",\"value\":\"Balanced\"}");
                Dictionary<string, object> refused = ReadPipeFrame(client);
                Check(refused != null && !(bool)refused["ok"]
                    && ((string)refused["error"]).StartsWith("unsupported op: set", StringComparison.Ordinal),
                    "status pipe: writes are not part of the contract");

                WritePipeLine(client, "{\"op\":\"watch\",\"id\":9}");
                Dictionary<string, object> noWatch = ReadPipeFrame(client);
                Check(noWatch != null && !(bool)noWatch["ok"]
                    && ((string)noWatch["error"]).StartsWith("unsupported op: watch", StringComparison.Ordinal)
                    && Convert.ToInt32(noWatch["id"]) == 9,
                    "status pipe: the diagnostic role (no cache) refuses watch");

                bool busy = false;
                try
                {
                    using (NamedPipeClientStream extra = new NamedPipeClientStream(".", name, PipeDirection.InOut))
                    {
                        extra.Connect(400);
                    }
                }
                catch (TimeoutException) { busy = true; }
                catch (IOException) { busy = true; }
                Check(busy, "status pipe: admits one client at a time");
            }

            server.Stop();

            bool rebound = false;
            for (int attempt = 0; attempt < 10 && !rebound; attempt++)
            {
                StatusPipeServer again = new StatusPipeServer(name, delegate
                {
                    return new Dictionary<string, object> { { "profile", "Balanced" } };
                }, log);
                string againError;
                if (again.Start(out againError))
                {
                    rebound = true;
                    again.Stop();
                }
                else
                {
                    Thread.Sleep(200);
                }
            }
            Check(rebound, "status pipe: stop releases the name");
        }

        private static void TrayCommandLine()
        {
            string args = TrayLauncher.BuildArguments("NUCFix.Status.Watch.v1");
            Check(args == "--tray-pipe \"NUCFix.Status.Watch.v1\"",
                "tray args: the tray pipe name is quoted");
            Check(TrayLauncher.BuildArguments("").Contains("--tray-pipe \"\""),
                "tray args: an unavailable tray pipe travels as an empty value");
            string line = TrayLauncher.BuildCommandLine(
                @"C:\Program Files\NUCFix\NUCFix.Tray.exe", "NUCFix.Status.Watch.v1");
            Check(line.StartsWith("\"C:\\Program Files\\NUCFix\\NUCFix.Tray.exe\" ", StringComparison.Ordinal)
                && line.Contains("--tray-pipe \"NUCFix.Status.Watch.v1\""),
                "tray command line: the exe path stays one quoted token");

            DateTime now = new DateTime(2026, 12, 17, 0, 0, 10, DateTimeKind.Utc);
            Check(TrayLauncher.ShouldSkipForCooldown(false, true, now.AddSeconds(-1), now),
                "tray cooldown: skips unforced retry within cooldown");
            Check(!TrayLauncher.ShouldSkipForCooldown(true, true, now.AddSeconds(-1), now),
                "tray cooldown: forced session event bypasses cooldown");
            Check(!TrayLauncher.ShouldSkipForCooldown(false, true, now.AddSeconds(-6), now),
                "tray cooldown: allows retry after cooldown expires");
            Check(!TrayLauncher.ShouldSkipForCooldown(false, false, DateTime.MinValue, now),
                "tray cooldown: allows launch when no prior failure recorded");
            Check(TrayLauncher.ShortExitCooldownSeconds(0) == 5
                && TrayLauncher.ShortExitCooldownSeconds(1) == 10
                && TrayLauncher.ShortExitCooldownSeconds(2) == 20
                && TrayLauncher.ShortExitCooldownSeconds(3) == 40
                && TrayLauncher.ShortExitCooldownSeconds(4) == 60
                && TrayLauncher.ShortExitCooldownSeconds(10) == 60,
                "tray cooldown: short-lived exits back off exponentially up to 60s");
            Check(TrayLauncher.ShouldSkipForCooldown(false, true, now.AddSeconds(-8), now, 10)
                && !TrayLauncher.ShouldSkipForCooldown(false, true, now.AddSeconds(-11), now, 10),
                "tray cooldown: custom backoff duration is enforced");
            Check(TrayLauncher.FindRunningTrayPid(-999) == 0,
                "tray external detection: unmatched session returns 0 and disposes handles");
            TrayLauncher launcher = new TrayLauncher(new Logger(false), "");
            launcher.Dispose();
            launcher.Dispose();
            launcher.Ensure(1, false);
            Check(true, "tray dispose: double dispose and post-dispose ensure are safe");
        }

        private static void WritePipeLine(Stream stream, string line)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        private static void SessionWatchdog()
        {
            Check(!PipeServer.ShouldForceClose(0, 0, false)
                && !PipeServer.ShouldForceClose(2999, 60000, true),
                "watchdog: a healthy slow reader keeps its session");
            Check(PipeServer.ShouldForceClose(3000, 0, true)
                && PipeServer.ShouldForceClose(25000, 0, true),
                "watchdog: a frame write stuck past the budget ends the session");
            Check(!PipeServer.ShouldForceClose(0, 9999, false)
                && PipeServer.ShouldForceClose(0, 10000, false),
                "watchdog: a silent client is ended once the handshake budget runs out");
            Check(!PipeServer.ShouldForceClose(0, 600000, true),
                "watchdog: an idle but talking client is never ended by the handshake rule");
        }

        // The bak chain must shift by exactly one generation per run start and never grow
        // past three backups; an empty or missing current file must evict nothing.
        private static void LogRotation()
        {
            string directory = NewTempDirectory("log-bak");
            string path = Path.Combine(directory, "core.log");

            try
            {
                File.WriteAllText(path, "gen0");
                File.WriteAllText(path + ".bak1", "gen-1");
                File.WriteAllText(path + ".bak2", "gen-2");
                File.WriteAllText(path + ".bak3", "gen-3");

                Logger.RotateForNewRun(directory);

                Check(!File.Exists(path), "log rotation: the current file is moved away");
                Check(File.Exists(path + ".bak1") && File.ReadAllText(path + ".bak1") == "gen0",
                    "log rotation: the current file becomes bak1");
                Check(File.ReadAllText(path + ".bak2") == "gen-1", "log rotation: bak1 becomes bak2");
                Check(File.ReadAllText(path + ".bak3") == "gen-2", "log rotation: bak2 becomes bak3");
                Check(!File.Exists(path + ".bak4"), "log rotation: the oldest generation is dropped");

                File.WriteAllText(path, "");
                Logger.RotateForNewRun(directory);
                Check(File.ReadAllText(path + ".bak1") == "gen0",
                    "log rotation: an empty current file shifts nothing");

                File.Delete(path);
                Logger.RotateForNewRun(directory);
                Check(File.ReadAllText(path + ".bak1") == "gen0",
                    "log rotation: a missing current file shifts nothing");

                string absent = Path.Combine(directory, "absent");
                Logger.RotateForNewRun(absent);
                Check(!Directory.Exists(absent), "log rotation: a missing directory is not created");
            }
            finally
            {
                try { Directory.Delete(directory, true); } catch { }
            }
        }

        // The top-level guard must keep the loop iterating without swallowing a business failure.
        private static void WorkerGuard()
        {
            string pipe = "NUCFix.SelfTest.Guard." + Process.GetCurrentProcess().Id;
            string directory = NewTempDirectory("guard");
            Logger log = new Logger(false);
            Engine engine = new Engine("ws://127.0.0.1:59999/UniwillService", pipe, false, log,
                Path.Combine(directory, "desired.json"), pipe + ".Osd", pipe + ".Status",
                pipe + ".Tray", launchTray: false);

            int code;
            Check(engine.Start(out code), "worker guard: engine starts on a private pipe");
            try
            {
                WorkQueue queue = (WorkQueue)typeof(Engine)
                    .GetField("_queue", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .GetValue(engine);

                WorkItem boom = queue.Enqueue(null, delegate { throw new InvalidOperationException("boom"); });
                bool surfaced = false;
                try { boom.Completion.Task.Wait(5000); }
                catch (AggregateException ex) { surfaced = ex.InnerException is InvalidOperationException; }
                Check(surfaced, "worker guard: a throwing item still surfaces its own exception");

                WorkItem after = queue.Enqueue(null, delegate { return 42; });
                Check(after.Completion.Task.Wait(5000) && Convert.ToInt32(after.Completion.Task.Result) == 42,
                    "worker guard: the worker keeps serving after a throwing item");
            }
            finally
            {
                engine.Stop();
            }
        }

        private static void EngineLifecycle()
        {
            string pipe = "NUCFix.SelfTest." + Process.GetCurrentProcess().Id;
            string osdPipe = pipe + ".Osd";
            string statusPipe = pipe + ".Status";
            string directory = NewTempDirectory("engine");
            string statePath = Path.Combine(directory, "desired.json");
            Logger log = new Logger(false);
            Engine engine = new Engine("ws://127.0.0.1:59999/UniwillService", pipe, false, log,
                statePath, osdPipe, statusPipe, statusPipe + ".Tray", launchTray: false);

            int code;
            Check(engine.Start(out code), "engine: starts on a private pipe");

            Engine second = new Engine("ws://127.0.0.1:59999/UniwillService", pipe, false, log,
                statePath, osdPipe, statusPipe, statusPipe + ".Tray", launchTray: false);
            int secondCode;
            bool secondStarted = second.Start(out secondCode);
            Check(!secondStarted && secondCode == 4, "engine: same pipe refuses a second instance");
            if (secondStarted) second.Stop();

            Stopwatch timer = Stopwatch.StartNew();
            bool stale;
            Dictionary<string, object> snapshot = engine.Refresh(2000, out stale);
            timer.Stop();

            Check(snapshot != null && !(bool)snapshot["connected"], "engine: refresh reports disconnected");
            Check(stale, "engine: refresh marks the cached snapshot stale");
            Check(timer.ElapsedMilliseconds < 2000, "engine: refresh does not wait for a backend");

            using (NamedPipeClientStream client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut))
            {
                client.Connect(3000);
                using (StreamReader reader = new StreamReader(client, new UTF8Encoding(false)))
                using (StreamWriter writer = new StreamWriter(client, new UTF8Encoding(false)))
                {
                    writer.AutoFlush = true;

                    writer.WriteLine("{\"op\":\"ping\",\"id\":11}");
                    Dictionary<string, object> pong = ReadProtocolLine(reader);
                    Check(pong != null && Convert.ToInt32(pong["id"]) == 11 && (bool)pong["pong"],
                        "pipe: ping echoes the request id");

                    Stopwatch setTimer = Stopwatch.StartNew();
                    writer.WriteLine("{\"op\":\"set\",\"id\":12,\"item\":\"profile\",\"value\":\"Balanced\"}");
                    Dictionary<string, object> set = ReadProtocolLine(reader);
                    setTimer.Stop();
                    Check(set != null && !(bool)set["ok"] && !(bool)set["confirmed"]
                        && Convert.ToInt32(set["id"]) == 12 && (string)set["error"] == "not connected",
                        "pipe: disconnected set is rejected without hardware");
                    Check(setTimer.ElapsedMilliseconds < 1000, "pipe: disconnected set fails fast");

                    Dictionary<string, object> setSnapshot = set == null
                        ? null
                        : set["snapshot"] as Dictionary<string, object>;
                    Dictionary<string, object> lastWrite = setSnapshot == null
                        ? null
                        : setSnapshot["lastWrite"] as Dictionary<string, object>;
                    Check(lastWrite != null && (string)lastWrite["item"] == "profile"
                        && !(bool)lastWrite["confirmed"],
                        "pipe: rejected set is observable in lastWrite");

                    writer.WriteLine("{\"op\":\"set\",\"id\":13,\"item\":\"fanTable\",\"value\":\"x\"}");
                    Dictionary<string, object> unknown = ReadProtocolLine(reader);
                    Check(unknown != null && Convert.ToInt32(unknown["id"]) == 13
                        && ((string)unknown["error"]).StartsWith("unknown item:", StringComparison.Ordinal),
                        "pipe: unknown item is rejected with its id");
                }
            }

            using (NamedPipeClientStream status = new NamedPipeClientStream(".", statusPipe, PipeDirection.InOut))
            {
                status.Connect(3000);
                using (StreamReader reader = new StreamReader(status, new UTF8Encoding(false)))
                using (StreamWriter writer = new StreamWriter(status, new UTF8Encoding(false)))
                {
                    writer.AutoFlush = true;

                    writer.WriteLine("{\"op\":\"status\",\"id\":21}");
                    Dictionary<string, object> reply = ReadProtocolLine(reader);
                    Dictionary<string, object> snapshotReply = reply == null
                        ? null : reply["snapshot"] as Dictionary<string, object>;
                    Check(reply != null && (bool)reply["ok"] && Convert.ToInt32(reply["id"]) == 21
                        && snapshotReply != null && snapshotReply.ContainsKey("profiles"),
                        "status pipe: serves the cached snapshot without hardware");

                    writer.WriteLine("{\"op\":\"refresh\",\"id\":22}");
                    Dictionary<string, object> refused = ReadProtocolLine(reader);
                    Check(refused != null && !(bool)refused["ok"]
                        && ((string)refused["error"]).StartsWith("unsupported op: refresh",
                            StringComparison.Ordinal),
                        "status pipe: refresh is not part of the read-only contract");
                }
            }

            timer.Restart();
            engine.Stop();
            timer.Stop();
            Check(timer.ElapsedMilliseconds < 10000, "engine: stop completes within 10s");

            try { Directory.Delete(directory, true); } catch { }
        }
    }
}
