using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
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
            NullKeyWritesDoNotCoalesce();
            SnapshotLifecycle();
            KeyLockStateCache();
            DisplayModeStateCache();
            KeyboardLightingStateCache();
            FanCurveStateCache();
            EngineLifecycle();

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

        private static void ControlCatalog()
        {
            string canonical;
            string error;

            Check(PerformanceControls.KnownItems.Length == 17, "catalog: seventeen control items");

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
            Check(takenOver.Count == 13, "catalog: thirteen entries are taken over");
            Check(string.Join(",", takenOver.ToArray()) == string.Join(",", CapabilityCatalog.TakenOverItems),
                "catalog: taken-over entries match the declared directory");
            Check(takenOver.Contains("fanPower"), "catalog: fan group is taken over");
            Check(!PerformanceControls.IsKnownItem("fanPower"),
                "catalog: fanPower is a directory umbrella, not a write item");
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

                DesiredState replacement = ReplayState("profile", "BatterySaver");
                Check(store.Save(replacement, out error), "state: replace succeeds");
                loaded = store.Load(out error);
                Check(error.Length == 0 && loaded.Items.Count == 1 && loaded.Items["profile"] == "BatterySaver"
                    && !File.Exists(path + ".tmp"),
                    "state: replace exposes only the latest state");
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

                File.WriteAllText(path, "{\"version\":3,\"items\":[]}");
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

                Check(store.Save(cool, out error) && File.ReadAllText(path).IndexOf("\"version\":2", StringComparison.Ordinal) >= 0,
                    "state: a migrated state saves as version 2");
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
            Check(ReplayItems.Order.Length == 16, "replay: the fixed order holds sixteen items");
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
            Check(!ReplayItems.IsReplayableValue("profileConfig.Balanced", "Performance|1|1|1|1"),
                "replay: a configuration value must match its profile key");
            Check(ReplayItems.BaseItem("profileConfig.Performance") == "profileConfig",
                "replay: configuration keys use the profileConfig control");
        }

        private static void ReplayOrderAndStableWindow()
        {
            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DesiredState saved = ReplayState(
                "profileConfig.Performance", "Performance|1|1|1|1",
                "profileConfig.Balanced", "Balanced|2|2|2|2",
                "profileConfig.BatterySaver", "BatterySaver|3|3|3|3",
                "profile", "Balanced",
                "passiveCooling", "true",
                "whisperMode", "Quiet",
                "whisperFps", "45",
                "keyWinLock", "true",
                "keyFnLock", "false",
                "displayMode", "Video",
                "keyboardLedsEnabled", "true",
                "keyboardColor", "00FF00",
                "keyboardBrightnessAc", "40",
                "keyboardBrightnessDc", "60",
                "keyboardIdleTimerAc", "300",
                "keyboardIdleTimerDc", "60");
            ReplayController replay = new ReplayController(saved, "", delegate { return now; }, null);

            Dictionary<string, object> status = replay.Status();
            Check((string)status["state"] == "waiting" && Convert.ToInt32(status["total"]) == 16,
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
                && Convert.ToInt32(status["done"]) == 16
                && Convert.ToInt32(status["failed"]) == 0
                && Convert.ToInt32(status["attempts"]) == 16
                && (string)status["error"] == ""
                && (string)status["startedUtc"] != ""
                && (string)status["finishedUtc"] != "",
                "replay: a confirmed round completes");

            Check(replay.Tick(now.AddHours(1), true, true, false) == null
                && Convert.ToInt32(replay.Status()["attempts"]) == 16,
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

            string json = new JavaScriptSerializer().Serialize(cache.Build());
            Check(json.IndexOf("\"schema\":1", StringComparison.Ordinal) >= 0, "snapshot: serializes to json");
            Check(json.IndexOf("fan0", StringComparison.Ordinal) >= 0, "snapshot: metric fields serialized");

            cache.SetBenchmark(true);
            Dictionary<string, object> known = cache.Build();
            Check((bool)known["benchmarkModeKnown"]
                && !(bool)known["passiveCoolingKnown"]
                && !(bool)known["auroraEnabledKnown"],
                "snapshot: SetBenchmark confirms only benchmark mode");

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
                && !(bool)snap["keyFnLock"] && !(bool)snap["keyFnLockKnown"],
                "snapshot: key locks start off and unknown");

            KeyState win = new KeyState();
            win.Type = KeyType.WinKey;
            win.State = true;
            KeyState fn = new KeyState();
            fn.Type = KeyType.FnKey;
            fn.State = true;
            cache.SetKeyStates(new List<KeyState> { win, fn });

            snap = cache.Build();
            Check((bool)snap["keyWinLock"] && (bool)snap["keyWinLockKnown"]
                && (bool)snap["keyFnLock"] && (bool)snap["keyFnLockKnown"],
                "snapshot: a key state read confirms both locks");

            cache.SetKeyState(KeyType.WinKey, false);
            snap = cache.Build();
            Check(!(bool)snap["keyWinLock"] && (bool)snap["keyWinLockKnown"]
                && (bool)snap["keyFnLock"] && (bool)snap["keyFnLockKnown"],
                "snapshot: a key notification only changes its own key");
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

        private static void EngineLifecycle()
        {
            string pipe = "NUCFix.SelfTest." + Process.GetCurrentProcess().Id;
            string directory = NewTempDirectory("engine");
            string statePath = Path.Combine(directory, "desired.json");
            Logger log = new Logger(false);
            Engine engine = new Engine("ws://127.0.0.1:59999/UniwillService", pipe, false, log, statePath);

            int code;
            Check(engine.Start(out code), "engine: starts on a private pipe");

            Engine second = new Engine("ws://127.0.0.1:59999/UniwillService", pipe, false, log, statePath);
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

            timer.Restart();
            engine.Stop();
            timer.Stop();
            Check(timer.ElapsedMilliseconds < 10000, "engine: stop completes within 10s");

            try { Directory.Delete(directory, true); } catch { }
        }
    }
}
