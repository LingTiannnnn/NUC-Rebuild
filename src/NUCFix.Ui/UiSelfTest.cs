using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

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

            Check(report, ref failures, UiState.ErrorPrimary("TimeoutException", false, "", false) == "刷新失败：设备服务响应超时",
                "errors: request error is user-facing");
            Check(report, ref failures, UiState.ErrorDetail("TimeoutException", "ignored") == "TimeoutException",
                "errors: request error keeps the raw name");
            Check(report, ref failures, UiState.ErrorPrimary("", true, "", true) == "本次刷新未读取设备，显示上次读取的数据",
                "errors: stale refresh with history points at the last read");
            Check(report, ref failures, UiState.ErrorPrimary("", true, "", false) == "本次刷新未读取设备，也没有可用的历史数据",
                "errors: stale refresh without history says so");
            Check(report, ref failures, UiState.ErrorPrimary("", false, "EndpointNotFoundException", true) == "设备服务不可达",
                "errors: connection error stays user-facing");
            Check(report, ref failures, UiState.ErrorPrimary("", false, "EndpointNotFoundException", true) ==
                UiState.ErrorPrimary("", false, "EndpointNotFoundException", false),
                "errors: backend wording does not depend on read history");
            Check(report, ref failures, UiState.ErrorPrimary("", true, "EndpointNotFoundException", true) == "设备服务不可达",
                "errors: backend error outranks the stale notice");
            Check(report, ref failures, UiState.ErrorSource("", true, "EndpointNotFoundException") == "backend",
                "errors: source is backend when a device error is present");
            Check(report, ref failures, UiState.ErrorPrimary("TimeoutException", true, "EndpointNotFoundException", true) == "刷新失败：设备服务响应超时",
                "errors: request error outranks backend and stale");
            Check(report, ref failures, UiState.ErrorSource("TimeoutException", true, "EndpointNotFoundException") == "request",
                "errors: source is request when a request error is present");
            Check(report, ref failures, UiState.ErrorSource("", true, "") == "stale",
                "errors: source is stale for the refresh notice");
            Check(report, ref failures, UiState.ErrorDetail("", "EndpointNotFoundException") == "EndpointNotFoundException",
                "errors: connection error keeps the raw name");
            Check(report, ref failures, UiState.ErrorPrimary("", false, "", false) == "—",
                "errors: no error is blank");
            Check(report, ref failures, UiState.ErrorSource("", false, "") == "none",
                "errors: source is none without any error");

            DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime t1 = t0.AddSeconds(1);
            Check(report, ref failures, UiState.ReadAdvanced(false, t0, t1),
                "reads: a newer watch read advances");
            Check(report, ref failures, !UiState.ReadAdvanced(true, t0, t1),
                "reads: a refresh reply never counts as a new read");
            Check(report, ref failures, !UiState.ReadAdvanced(false, t1, t0),
                "reads: an older timestamp does not advance");
            Check(report, ref failures, !UiState.ReadAdvanced(false, t0, t0),
                "reads: an unchanged timestamp does not advance");
            Check(report, ref failures, !UiState.ReadAdvanced(false, DateTime.MinValue, DateTime.MinValue),
                "reads: no read at all does not advance");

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

            RequestErrorPipeTest(report, ref failures);

            string result = failures == 0 ? "ui selftest: PASS" : "ui selftest: FAIL (" + failures + ")";
            report.AppendLine(result);
            Console.WriteLine(result);
            if (reportPath != null)
            {
                try { File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false)); } catch { }
            }
            return failures == 0 ? 0 : 1;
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
