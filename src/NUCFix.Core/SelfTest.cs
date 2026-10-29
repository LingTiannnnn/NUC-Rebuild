using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
            SnapshotLifecycle();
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

        private static void EngineLifecycle()
        {
            string pipe = "NUCFix.SelfTest." + Process.GetCurrentProcess().Id;
            Logger log = new Logger(false);
            Engine engine = new Engine("ws://127.0.0.1:59999/UniwillService", pipe, false, log);

            int code;
            Check(engine.Start(out code), "engine: starts on a private pipe");

            Engine second = new Engine("ws://127.0.0.1:59999/UniwillService", pipe, false, log);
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

            timer.Restart();
            engine.Stop();
            timer.Stop();
            Check(timer.ElapsedMilliseconds < 10000, "engine: stop completes within 10s");
        }
    }
}
