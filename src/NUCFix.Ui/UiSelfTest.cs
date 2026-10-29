using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Threading;

namespace NUCFix.Ui
{
    internal static class UiSelfTest
    {
        public static int Run(string reportPath)
        {
            int failures = 0;
            StringBuilder report = new StringBuilder();

            Dictionary<string, object> connected = Snapshot(true, true, "");
            connected["servicePid"] = 1234;
            connected["reconnectCount"] = 2;
            connected["notifications"] = 99;
            connected["featureCount"] = 5;

            Dictionary<string, object> fan = new Dictionary<string, object>();
            fan["ageMs"] = 1200;
            fan["fields"] = new Dictionary<string, object> { { "fan0", "2400" }, { "fan1", "0" } };
            connected["metrics"] = new Dictionary<string, object> { { "Fan", fan } };

            Dictionary<string, object> cold = Snapshot(false, false, "");
            Dictionary<string, object> failed = Snapshot(false, false, "EndpointNotFoundException");
            Dictionary<string, object> lost = Snapshot(false, true, "backend connection lost");

            Dictionary<string, object> unknown = Snapshot(false, false, "");
            unknown["profile"] = "Unknown";

            Dictionary<string, object> readSnapshot = Snapshot(true, true, "");
            readSnapshot["lastReadUtc"] = "2026-01-01T12:34:56Z";
            readSnapshot["profile"] = "Balanced";
            readSnapshot["batteryMode"] = "AcMode";
            readSnapshot["whisperMode"] = "Quieter";

            Dictionary<string, object> missingFields = Snapshot(true, true, "");
            missingFields["metrics"] = new Dictionary<string, object>
            {
                { "Fan", new Dictionary<string, object> { { "ageMs", 1200 } } }
            };

            Dictionary<string, object> requestError = new Dictionary<string, object>
            {
                { "ok", false }, { "error", "TimeoutException" }
            };
            Dictionary<string, object> snapshotMessage = new Dictionary<string, object>
            {
                { "ok", true }, { "event", "snapshot" }
            };
            Dictionary<string, object> stoppedMessage = new Dictionary<string, object>
            {
                { "ok", true }, { "event", "stopped" }
            };

            Check(report, ref failures, UiState.StatusText(null, "connecting") == "正在连接控制服务…",
                "status: connecting before any snapshot");
            Check(report, ref failures, UiState.Level(null, "connecting") == StatusLevel.Wait,
                "level: connecting is wait");
            Check(report, ref failures, UiState.StatusText(null, "watching") == "正在加载监控数据…",
                "status: watching before the first snapshot");
            Check(report, ref failures, UiState.StatusText(connected, "watching") == "运行中",
                "status: connected snapshot");
            Check(report, ref failures, UiState.Level(connected, "watching") == StatusLevel.Ok,
                "level: connected snapshot is ok");
            Check(report, ref failures, UiState.StatusText(cold, "watching") == "正在读取设备状态…",
                "status: cold backend without an error is still loading");
            Check(report, ref failures, UiState.Level(cold, "watching") == StatusLevel.Wait,
                "level: cold backend is wait");
            Check(report, ref failures, UiState.StatusText(failed, "watching") == "设备服务不可达",
                "status: cold backend with an error is user-facing");
            Check(report, ref failures, UiState.Level(failed, "watching") == StatusLevel.Error,
                "level: service failure is error");
            Check(report, ref failures, UiState.StatusText(lost, "watching") == "设备连接中断，重试中",
                "status: previously connected backend is reported as interrupted");
            Check(report, ref failures, UiState.Level(lost, "watching") == StatusLevel.Error,
                "level: interrupted backend is error");
            Check(report, ref failures, UiState.StatusText(connected, "busy").IndexOf("正忙", StringComparison.Ordinal) >= 0,
                "status: busy pipe is a retryable state");
            Check(report, ref failures, UiState.Level(connected, "busy") == StatusLevel.Wait,
                "level: busy pipe is wait");
            Check(report, ref failures, UiState.StatusText(null, "disconnected") == "控制服务未连接，重试中",
                "status: unreachable pipe is retrying");
            Check(report, ref failures, UiState.FriendlyError("EndpointNotFoundException") == "设备服务不可达",
                "errors: exception types are user-facing");
            Check(report, ref failures, UiState.FriendlyError("busy: another client is active") == "控制服务正忙，稍后重试",
                "errors: busy responses are user-facing");
            Check(report, ref failures, UiState.FriendlyError("send-failed") == "控制服务未连接",
                "errors: an unsent refresh is user-facing");
            Check(report, ref failures, UiState.MetricsText(connected).IndexOf("fan0 = 2400", StringComparison.Ordinal) >= 0,
                "metrics: fields are formatted");
            Check(report, ref failures, UiState.MetricCount(connected) == 1,
                "metrics: count is reported");
            Check(report, ref failures, UiState.FirstMetricValue(connected) == "2400",
                "metrics: first rendered value is available");
            Check(report, ref failures, UiState.FirstMetricValue(missingFields) == "",
                "metrics: missing fields yields no rendered value");

            Check(report, ref failures, UiState.Field(unknown, "profile") == "—",
                "fields: unknown is rendered as blank");
            DateTime footerTime = new DateTime(2026, 1, 1, 12, 34, 56);
            Check(report, ref failures, UiState.FooterText(footerTime, 3).IndexOf("上次读取 12:34:56", StringComparison.Ordinal) >= 0,
                "footer: the device read timestamp is displayed");
            Check(report, ref failures, UiState.FooterText(footerTime, 3).IndexOf("快照 3 条", StringComparison.Ordinal) >= 0,
                "footer: frame count is separate from the read timestamp");
            Check(report, ref failures, UiState.FooterText(DateTime.MinValue, 0).IndexOf("上次读取 —", StringComparison.Ordinal) >= 0,
                "footer: no read keeps the empty timestamp");
            Check(report, ref failures, UiState.ParseUtc(readSnapshot, "lastReadUtc") ==
                new DateTime(2026, 1, 1, 12, 34, 56, DateTimeKind.Utc).ToLocalTime(),
                "footer: lastReadUtc parses as UTC");
            Check(report, ref failures, UiState.ParseUtc(readSnapshot, "missing") == DateTime.MinValue,
                "footer: missing lastReadUtc is empty");

            DateTime refreshTime = new DateTime(2026, 1, 1, 12, 34, 56, DateTimeKind.Utc);
            string refreshStamp = refreshTime.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            Check(report, ref failures, UiState.ErrorPrimary("TimeoutException", false, "", false, refreshTime) ==
                "上次刷新失败（" + refreshStamp + "）：设备服务响应超时",
                "errors: request error is historical and user-facing");
            Check(report, ref failures, UiState.ErrorDetail("TimeoutException", "ignored") == "TimeoutException",
                "errors: request error keeps the raw name");
            Check(report, ref failures, UiState.ErrorPrimary("", true, "", true, refreshTime) ==
                "上次刷新未读取设备（" + refreshStamp + "），显示上次读取的数据",
                "errors: stale refresh with history points at the last read");
            Check(report, ref failures, UiState.ErrorPrimary("", true, "", false, refreshTime) ==
                "上次刷新未读取设备（" + refreshStamp + "），也没有可用的历史数据",
                "errors: stale refresh without history says so");
            Check(report, ref failures, UiState.ErrorPrimary("", false, "EndpointNotFoundException", true, refreshTime) == "设备服务不可达",
                "errors: connection error stays user-facing");
            Check(report, ref failures, UiState.ErrorPrimary("", false, "EndpointNotFoundException", true, refreshTime) ==
                UiState.ErrorPrimary("", false, "EndpointNotFoundException", false, refreshTime.AddMinutes(1)),
                "errors: backend wording does not depend on read history");
            Check(report, ref failures, UiState.ErrorPrimary("", true, "EndpointNotFoundException", true, refreshTime) == "设备服务不可达",
                "errors: backend error outranks the stale notice");
            Check(report, ref failures, UiState.ErrorSource("", true, "EndpointNotFoundException") == "backend",
                "errors: source is backend when a device error is present");
            Check(report, ref failures, UiState.ErrorPrimary("TimeoutException", true, "EndpointNotFoundException", true, refreshTime) ==
                "上次刷新失败（" + refreshStamp + "）：设备服务响应超时",
                "errors: request error outranks backend and stale");
            Check(report, ref failures, UiState.ErrorSource("TimeoutException", true, "EndpointNotFoundException") == "request",
                "errors: source is request when a request error is present");
            Check(report, ref failures, UiState.ErrorSource("", true, "") == "stale",
                "errors: source is stale for the refresh notice");
            Check(report, ref failures, UiState.ErrorDetail("", "EndpointNotFoundException") == "EndpointNotFoundException",
                "errors: connection error keeps the raw name");
            Check(report, ref failures, UiState.ErrorPrimary("", false, "", false, refreshTime) == "—",
                "errors: no error is blank");
            Check(report, ref failures, UiState.ErrorSource("", false, "") == "none",
                "errors: source is none without any error");

            Check(report, ref failures, UiState.BoolText(true, false) == "—" && UiState.BoolText(false, false) == "—",
                "bool: never-read values stay blank");
            Check(report, ref failures, UiState.BoolText(true, true) == "开" && UiState.BoolText(false, true) == "关",
                "bool: read values are localized");
            Dictionary<string, object> noRead = Snapshot(true, true, "");
            noRead["benchmarkMode"] = true;
            bool noReadHasRead = UiState.ParseUtc(noRead, "lastReadUtc") != DateTime.MinValue;
            Check(report, ref failures, !noReadHasRead &&
                UiState.BoolText(UiState.GetBool(noRead, "benchmarkMode"), noReadHasRead) == "—",
                "bool: benchmarkMode=true without lastReadUtc still renders blank");
            Dictionary<string, object> fieldUnknown = Snapshot(true, true, "");
            fieldUnknown["lastReadUtc"] = "2026-01-01T12:34:56Z";
            fieldUnknown["benchmarkMode"] = true;
            fieldUnknown["passiveCooling"] = true;
            fieldUnknown["auroraEnabled"] = true;
            Check(report, ref failures, UiState.ParseUtc(fieldUnknown, "lastReadUtc") != DateTime.MinValue &&
                UiState.BoolText(UiState.GetBool(fieldUnknown, "benchmarkMode"), UiState.GetBool(fieldUnknown, "benchmarkModeKnown")) == "—" &&
                UiState.BoolText(UiState.GetBool(fieldUnknown, "passiveCooling"), UiState.GetBool(fieldUnknown, "passiveCoolingKnown")) == "—" &&
                UiState.BoolText(UiState.GetBool(fieldUnknown, "auroraEnabled"), UiState.GetBool(fieldUnknown, "auroraEnabledKnown")) == "—",
                "bool: unknown fields stay blank after a device read");
            fieldUnknown["benchmarkModeKnown"] = true;
            Check(report, ref failures,
                UiState.BoolText(UiState.GetBool(fieldUnknown, "benchmarkMode"), UiState.GetBool(fieldUnknown, "benchmarkModeKnown")) == "开" &&
                UiState.BoolText(UiState.GetBool(fieldUnknown, "passiveCooling"), UiState.GetBool(fieldUnknown, "passiveCoolingKnown")) == "—" &&
                UiState.BoolText(UiState.GetBool(fieldUnknown, "auroraEnabled"), UiState.GetBool(fieldUnknown, "auroraEnabledKnown")) == "—",
                "bool: one known field does not confirm another");
            Check(report, ref failures, UiState.ProfileText("Balanced") == "均衡",
                "names: profile is localized");
            Check(report, ref failures, UiState.BatteryModeText("AcMode") == "交流电",
                "names: battery mode is localized");
            Check(report, ref failures, UiState.WhisperModeText("Quieter") == "更安静",
                "names: whisper mode is localized");
            Check(report, ref failures, UiState.ProfileText("Unknown") == "—",
                "names: unknown stays blank");
            Check(report, ref failures, UiState.IsRequestError(requestError),
                "pipe: an error response is request-level");
            Check(report, ref failures, !UiState.IsRequestError(snapshotMessage),
                "pipe: a snapshot is not a request error");
            Check(report, ref failures, !UiState.IsRequestError(stoppedMessage),
                "pipe: a stopped event is not a request error");

            string json = "{\"connected\":true,\"everConnected\":true,\"servicePid\":1234,\"lastError\":\"\",\"metrics\":{\"Fan\":{\"ageMs\":1200,\"fields\":{\"fan0\":\"2400\"}}}}";
            Dictionary<string, object> parsed = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            Check(report, ref failures, parsed != null && UiState.GetBool(parsed, "connected") && UiState.GetInt(parsed, "servicePid") == 1234,
                "json: snapshot parses with the expected types");
            Check(report, ref failures, UiState.MetricsText(parsed).IndexOf("fan0 = 2400", StringComparison.Ordinal) >= 0,
                "json: metric fields survive parsing");

            MainWindowRefreshTest(report, ref failures);
            RequestErrorPipeTest(report, ref failures);
            RefreshOnceRetryTest(report, ref failures);

            string result = failures == 0 ? "ui selftest: PASS" : "ui selftest: FAIL (" + failures + ")";
            report.AppendLine(result);
            Console.WriteLine(result);
            if (reportPath != null)
            {
                try { File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false)); } catch { }
            }
            return failures == 0 ? 0 : 1;
        }

        private static void MainWindowRefreshTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "footer") == "上次读取 — · 快照 0 条" &&
                    UiState.GetString(dump, "lastRefreshUtc") == "" && !dump.ContainsKey("lastRefreshStale"),
                    "window: the initial footer and refresh timestamp are empty");

                DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                DateTime t1 = t0.AddSeconds(1);
                DateTime t2 = t0.AddSeconds(2);
                Dictionary<string, object> snapshot = Snapshot(true, true, "");
                snapshot["lastReadUtc"] = t0.ToString("o", CultureInfo.InvariantCulture);

                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "none" &&
                    UiState.GetString(dump, "lastRefreshUtc") == "" && UiState.GetString(dump, "requestError") == "" &&
                    UiState.GetInt(dump, "refreshCount") == 0 && UiState.ParseUtc(dump, "lastReadUtc") == t0.ToLocalTime() &&
                    !dump.ContainsKey("lastRefreshStale"),
                    "window: an ordinary snapshot leaves the refresh outcome untouched");

                CallWindow(window, "OnSnapshot", snapshot, true, true);
                dump = ReadDump(dumpPath);
                string staleRefreshUtc = UiState.GetString(dump, "lastRefreshUtc");
                string staleStamp = UiState.ParseUtc(dump, "lastRefreshUtc").ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "stale" &&
                    staleRefreshUtc.Length > 0 && UiState.GetInt(dump, "refreshCount") == 1 &&
                    UiState.GetString(dump, "errorSource") == "stale" &&
                    UiState.GetString(dump, "errorPrimary") == "上次刷新未读取设备（" + staleStamp + "），显示上次读取的数据" &&
                    !dump.ContainsKey("lastRefreshStale"),
                    "window: a stale refresh is latched with its timestamp");

                snapshot["lastReadUtc"] = t1.ToString("o", CultureInfo.InvariantCulture);
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "stale" &&
                    UiState.GetString(dump, "lastRefreshUtc") == staleRefreshUtc && UiState.GetString(dump, "requestError") == "" &&
                    UiState.GetString(dump, "errorSource") == "stale" && !dump.ContainsKey("lastRefreshStale"),
                    "window: a newer watch does not clear stale state");
                Check(report, ref failures, UiState.ParseUtc(dump, "lastReadUtc") == t1.ToLocalTime() &&
                    UiState.GetString(dump, "footer").IndexOf("上次读取 " + t1.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), StringComparison.Ordinal) >= 0,
                    "window: a stale watch still advances the read time and footer");

                CallWindow(window, "OnPhase", "request-error", "TimeoutException");
                dump = ReadDump(dumpPath);
                string errorRefreshUtc = UiState.GetString(dump, "lastRefreshUtc");
                string errorStamp = UiState.ParseUtc(dump, "lastRefreshUtc").ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "error" &&
                    errorRefreshUtc.Length > 0 && UiState.GetString(dump, "requestError") == "TimeoutException" &&
                    UiState.GetInt(dump, "refreshCount") == 2 && UiState.GetString(dump, "errorSource") == "request" &&
                    UiState.GetString(dump, "errorPrimary") == "上次刷新失败（" + errorStamp + "）：设备服务响应超时" &&
                    UiState.GetString(dump, "errorDetail") == "TimeoutException" && !dump.ContainsKey("lastRefreshStale"),
                    "window: a request error replaces the outcome and keeps its detail");

                snapshot["lastReadUtc"] = t2.ToString("o", CultureInfo.InvariantCulture);
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "error" &&
                    UiState.GetString(dump, "lastRefreshUtc") == errorRefreshUtc && UiState.GetString(dump, "requestError") == "TimeoutException" &&
                    UiState.GetString(dump, "errorSource") == "request" &&
                    UiState.GetString(dump, "errorPrimary") == "上次刷新失败（" + errorStamp + "）：设备服务响应超时" &&
                    !dump.ContainsKey("lastRefreshStale"),
                    "window: a newer watch does not clear a request error");
                Check(report, ref failures, UiState.ParseUtc(dump, "lastReadUtc") == t2.ToLocalTime() &&
                    UiState.GetString(dump, "footer").IndexOf("上次读取 " + t2.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), StringComparison.Ordinal) >= 0,
                    "window: an errored watch still advances the read time and footer");

                CallWindow(window, "OnSnapshot", snapshot, false, true);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "fresh" &&
                    UiState.GetString(dump, "lastRefreshUtc").Length > 0 && UiState.GetString(dump, "requestError") == "" &&
                    UiState.GetInt(dump, "refreshCount") == 3 && UiState.GetString(dump, "errorSource") == "none" &&
                    UiState.GetString(dump, "errorPrimary") == "—" && UiState.GetString(dump, "errorDetail") == "" &&
                    UiState.ParseUtc(dump, "lastReadUtc") == t2.ToLocalTime() && !dump.ContainsKey("lastRefreshStale"),
                    "window: a fresh refresh clears the request error");

                CallWindow(window, "RequestRefresh");
                dump = ReadDump(dumpPath);
                string sendFailedStamp = UiState.ParseUtc(dump, "lastRefreshUtc").ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "error" &&
                    UiState.GetString(dump, "requestError") == "send-failed" && UiState.GetInt(dump, "refreshCount") == 4 &&
                    UiState.GetString(dump, "lastRefreshUtc").Length > 0 && UiState.GetString(dump, "errorSource") == "request" &&
                    UiState.GetString(dump, "errorPrimary") == "上次刷新失败（" + sendFailedStamp + "）：控制服务未连接" &&
                    UiState.GetString(dump, "footer") == "控制服务未连接，暂时无法刷新" && !dump.ContainsKey("lastRefreshStale"),
                    "window: an unsent refresh records a terminal request error");

                CallWindow(window, "OnPhase", "busy", "");
                CallWindow(window, "RequestRefresh");
                dump = ReadDump(dumpPath);
                string busyStamp = UiState.ParseUtc(dump, "lastRefreshUtc").ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                Check(report, ref failures, UiState.GetString(dump, "requestError") == "busy: local" &&
                    UiState.GetString(dump, "status") == "控制服务正忙，稍后重试" &&
                    UiState.GetString(dump, "footer") == "控制服务正忙，刷新未发出" &&
                    UiState.GetInt(dump, "refreshCount") == 5 && UiState.GetString(dump, "errorSource") == "request" &&
                    UiState.GetString(dump, "errorPrimary") == "上次刷新失败（" + busyStamp + "）：控制服务正忙，稍后重试",
                    "window: a refresh during the busy window reports a local busy failure");
            }
            finally
            {
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private static void RefreshOnceRetryTest(StringBuilder report, ref int failures)
        {
            string capDumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            string stopDumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            string probeDumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Dictionary<string, object> healthy = Snapshot(true, true, "");
                healthy["lastReadUtc"] = "2026-01-01T00:00:00Z";

                // The client is never started, so every send fails locally and each terminal is
                // "error"; the retry budget still bounds the attempts.
                MainWindow capped = new MainWindow("NUCFix.UiSelftest.Unused", 1000, capDumpPath, true);
                for (int i = 0; i < 5; i++)
                {
                    CallWindow(capped, "OnSnapshot", healthy, false, false);
                }
                Dictionary<string, object> dump = ReadDump(capDumpPath);
                Check(report, ref failures, UiState.GetInt(dump, "refreshCount") == 3 &&
                    UiState.GetString(dump, "lastRefreshOutcome") == "error" &&
                    UiState.GetString(dump, "requestError") == "send-failed",
                    "refresh-once: healthy watch snapshots stop after three attempts");

                MainWindow stopping = new MainWindow("NUCFix.UiSelftest.Unused", 1000, stopDumpPath, true);
                CallWindow(stopping, "OnSnapshot", healthy, false, false);
                dump = ReadDump(stopDumpPath);
                Check(report, ref failures, UiState.GetInt(dump, "refreshCount") == 1,
                    "refresh-once: the first watch snapshot sends once");
                CallWindow(stopping, "OnSnapshot", healthy, true, true);
                dump = ReadDump(stopDumpPath);
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "stale" &&
                    UiState.GetInt(dump, "refreshCount") == 2,
                    "refresh-once: a stale terminal is recorded");
                CallWindow(stopping, "OnSnapshot", healthy, false, false);
                dump = ReadDump(stopDumpPath);
                Check(report, ref failures, UiState.GetString(dump, "requestError") == "send-failed" &&
                    UiState.GetInt(dump, "refreshCount") == 3,
                    "refresh-once: a stale terminal resends on the next watch snapshot");
                CallWindow(stopping, "OnSnapshot", healthy, false, true);
                dump = ReadDump(stopDumpPath);
                int freshCount = UiState.GetInt(dump, "refreshCount");
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "fresh" &&
                    UiState.GetString(dump, "requestError") == "" && freshCount == 4,
                    "refresh-once: a fresh terminal clears the request error");
                CallWindow(stopping, "OnSnapshot", healthy, false, false);
                dump = ReadDump(stopDumpPath);
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "fresh" &&
                    UiState.GetString(dump, "requestError") == "" &&
                    UiState.GetInt(dump, "refreshCount") == freshCount,
                    "refresh-once: a fresh terminal stops retrying");

                MainWindow probe = new MainWindow("NUCFix.UiSelftest.Unused", 1000, probeDumpPath, true);
                Dictionary<string, object> unreachable = Snapshot(false, false, "EndpointNotFoundException");
                CallWindow(probe, "OnSnapshot", unreachable, false, false);
                CallWindow(probe, "OnSnapshot", unreachable, false, false);
                dump = ReadDump(probeDumpPath);
                Check(report, ref failures, UiState.GetInt(dump, "refreshCount") == 1,
                    "refresh-once: an unreachable probe sends only once");
            }
            finally
            {
                try { File.Delete(capDumpPath); } catch { }
                try { File.Delete(stopDumpPath); } catch { }
                try { File.Delete(probeDumpPath); } catch { }
            }
        }

        private static void CallWindow(MainWindow window, string methodName, params object[] args)
        {
            MethodInfo method = typeof(MainWindow).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            method.Invoke(window, args);
            window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));
        }

        private static Dictionary<string, object> ReadDump(string path)
        {
            return new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>;
        }

        private static void RequestErrorPipeTest(StringBuilder report, ref int failures)
        {
            string pipeName = "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N");
            ManualResetEventSlim firstSnapshot = new ManualResetEventSlim(false);
            ManualResetEventSlim staleRefreshSeen = new ManualResetEventSlim(false);
            ManualResetEventSlim requestErrorSeen = new ManualResetEventSlim(false);
            ManualResetEventSlim laterSnapshot = new ManualResetEventSlim(false);
            string requestDetail = null;
            string serverError = null;
            int watchSnapshots = 0;

            Thread serverThread = new Thread(delegate()
            {
                try
                {
                    using (NamedPipeServerStream pipe = new NamedPipeServerStream(
                        pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None))
                    {
                        pipe.WaitForConnection();
                        using (StreamReader reader = new StreamReader(pipe, new UTF8Encoding(false)))
                        using (StreamWriter writer = new StreamWriter(pipe, new UTF8Encoding(false)))
                        {
                            writer.AutoFlush = true;
                            string watch = reader.ReadLine();
                            if (watch == null) return;

                            writer.WriteLine("{\"ok\":true,\"event\":\"start\"}");
                            writer.WriteLine("{\"event\":\"snapshot\",\"snapshot\":{\"connected\":true,\"everConnected\":true,\"lastError\":\"\",\"lastReadUtc\":\"2026-01-01T00:00:00Z\"}}");

                            string refresh = reader.ReadLine();
                            if (refresh == null) return;
                            writer.WriteLine("{\"ok\":true,\"stale\":true,\"snapshot\":{\"connected\":true,\"everConnected\":true,\"lastError\":\"\",\"lastReadUtc\":\"2026-01-01T00:00:01Z\"}}");

                            refresh = reader.ReadLine();
                            if (refresh == null) return;
                            writer.WriteLine("{\"ok\":false,\"error\":\"TimeoutException\"}");
                            Thread.Sleep(200);
                            writer.WriteLine("{\"event\":\"snapshot\",\"snapshot\":{\"connected\":true,\"everConnected\":true,\"lastError\":\"\",\"lastReadUtc\":\"2026-01-01T00:00:01Z\"}}");
                            Thread.Sleep(2000);
                        }
                    }
                }
                catch (Exception ex)
                {
                    serverError = ex.GetType().Name;
                    firstSnapshot.Set();
                    staleRefreshSeen.Set();
                    requestErrorSeen.Set();
                    laterSnapshot.Set();
                }
            });
            serverThread.IsBackground = true;
            serverThread.Name = "nucfix-ui-selftest-core";
            serverThread.Start();

            CorePipeClient client = new CorePipeClient(
                pipeName, 200,
                delegate(Dictionary<string, object> snapshot, bool stale, bool isRefresh)
                {
                    if (isRefresh)
                    {
                        if (stale) staleRefreshSeen.Set();
                        return;
                    }
                    int count = Interlocked.Increment(ref watchSnapshots);
                    if (count == 1) firstSnapshot.Set();
                    if (count == 2) laterSnapshot.Set();
                },
                delegate(string phase, string detail)
                {
                    if (phase == "request-error")
                    {
                        requestDetail = detail;
                        requestErrorSeen.Set();
                    }
                });

            client.Start();
            bool first = firstSnapshot.Wait(3000);
            bool refreshSent = first && client.Refresh();
            bool staleSeen = staleRefreshSeen.Wait(3000);
            bool secondRefreshSent = staleSeen && client.Refresh();
            bool errorSeen = requestErrorSeen.Wait(3000);
            bool later = laterSnapshot.Wait(3000);

            Check(report, ref failures, first && refreshSent, "pipe: the fake core accepted watch and refresh");
            Check(report, ref failures, staleSeen, "pipe: a successful stale refresh is dispatched as a refresh");
            Check(report, ref failures, errorSeen && requestDetail == "TimeoutException",
                "pipe: a request error is reported without ending the session");
            Check(report, ref failures, secondRefreshSent && later, "pipe: snapshots continue after a request error");
            if (serverError != null) report.AppendLine("note: fake pipe server " + serverError);

            client.Dispose();
            serverThread.Join(2000);
        }

        private static Dictionary<string, object> Snapshot(bool connected, bool everConnected, string lastError)
        {
            Dictionary<string, object> snapshot = new Dictionary<string, object>();
            snapshot["connected"] = connected;
            snapshot["everConnected"] = everConnected;
            snapshot["lastError"] = lastError;
            snapshot["servicePid"] = 0;
            snapshot["reconnectCount"] = 0;
            snapshot["notifications"] = 0;
            snapshot["featureCount"] = -1;
            snapshot["metrics"] = new Dictionary<string, object>();
            return snapshot;
        }

        private static void Check(StringBuilder report, ref int failures, bool condition, string name)
        {
            if (condition)
            {
                report.AppendLine("PASS " + name);
            }
            else
            {
                failures++;
                report.AppendLine("FAIL " + name);
            }
        }
    }
}
