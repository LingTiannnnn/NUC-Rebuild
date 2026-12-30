using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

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
            Check(report, ref failures, UiState.StatusText(connected, "watching") == "服务已连接",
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

            Dictionary<string, object> staleMetrics = Snapshot(true, true, "");
            staleMetrics["lastReadUtc"] = "2026-01-01T12:34:56Z";
            staleMetrics["metrics"] = new Dictionary<string, object>
            {
                { "SystemInfo", new Dictionary<string, object> { { "ageMs", 900000L } } },
                { "Cpu", new Dictionary<string, object> { { "ageMs", 680000L } } }
            };
            Check(report, ref failures, UiState.MetricsStaleNote(staleMetrics).IndexOf("监控推送已停止", StringComparison.Ordinal) >= 0,
                "metrics: a frozen push is called out even though lastReadUtc is fresh");
            Check(report, ref failures, UiState.MetricsStaleNote(connected) == "" &&
                UiState.MetricsStaleNote(null) == "",
                "metrics: a live push and an absent snapshot carry no stale note");

            Dictionary<string, object> mixedMetrics = Snapshot(true, true, "");
            mixedMetrics["metrics"] = new Dictionary<string, object>
            {
                { "SystemInfo", new Dictionary<string, object> { { "ageMs", 900000L } } },
                { "Cpu", new Dictionary<string, object> { { "ageMs", 600L } } }
            };
            Check(report, ref failures, UiState.MetricsStaleNote(mixedMetrics) == "",
                "metrics: a rarely pushed channel does not make the panel look stale");

            Dictionary<string, object> hardware = Snapshot(true, true, "");
            hardware["metrics"] = new Dictionary<string, object>
            {
                { "Memory", new Dictionary<string, object> { { "ageMs", 500L }, { "fields", new Dictionary<string, object>
                    { { "Usage", "67" }, { "MemoryUsableSize", "10.5 GB" }, { "MemoryTotalSize", "31.5 GB" }, { "MemoryFrequency", "3200 MHz" } } } } },
                { "dGpu", new Dictionary<string, object> { { "ageMs", 800L }, { "fields", new Dictionary<string, object>
                    { { "Usage", "49" }, { "Temperature", "68" }, { "Memory", "8.0 GB" } } } } },
                { "dGpu_basic", new Dictionary<string, object> { { "ageMs", 900L }, { "fields", new Dictionary<string, object>
                    { { "Usage", "0" }, { "Temperature", "67" } } } } },
                { "Fan", new Dictionary<string, object> { { "ageMs", 1200L }, { "fields", new Dictionary<string, object>
                    { { "CpuFanSpeed", "3654" }, { "CpuFanDuty", "60" } } } } },
                { "Battery", new Dictionary<string, object> { { "ageMs", 1000L }, { "fields", new Dictionary<string, object>
                    { { "Percent", "99" }, { "Abnormal", "0" } } } } }
            };
            Dictionary<string, string> memoryFields = UiState.MetricFields(hardware, "Memory");
            Dictionary<string, string> gpuFields = UiState.MergedGpuFields(hardware);
            Check(report, ref failures, UiState.FieldText(memoryFields, "Usage", "%") == "67%" &&
                UiState.FieldText(memoryFields, "MemoryTotalSize", "") == "31.5 GB" &&
                UiState.FieldText(new Dictionary<string, string> { { "HostClockFrequency", "4395" } }, "HostClockFrequency", "MHz") == "4395 MHz" &&
                UiState.FieldText(memoryFields, "Temperature", "°C") == "—",
                "metrics: hardware units are labelled without doubling vendor units");
            Check(report, ref failures, UiState.FieldText(gpuFields, "Usage", "%") == "49%" &&
                UiState.FieldText(gpuFields, "Temperature", "°C") == "68 °C",
                "metrics: the full dGpu channel wins over the basic one");
            Check(report, ref failures, UiState.FieldText(null, "Usage", "%") == "—" &&
                UiState.FieldText(new Dictionary<string, string> { { "Temperature", "" } }, "Temperature", "°C") == "—" &&
                UiState.FieldText(new Dictionary<string, string> { { "Temperature", "Unknown" } }, "Temperature", "°C") == "—",
                "metrics: missing, empty and unknown fields stay blank");
            Check(report, ref failures, UiState.NewestMetricAgeMs(hardware) == 500L &&
                UiState.NewestMetricAgeMs(null) == -1,
                "metrics: the hardware age uses the newest channel");
            Check(report, ref failures, UiState.BatteryStateText(UiState.MetricFields(hardware, "Battery")) == "正常" &&
                UiState.PowerText(hardware) == "—",
                "metrics: the battery flag and unknown power source are localized");

            Check(report, ref failures, UiState.Field(unknown, "profile") == "—",
                "fields: unknown is rendered as blank");
            DateTime footerTime = new DateTime(2026, 1, 1, 12, 34, 56);
            Check(report, ref failures, UiState.FooterText(footerTime, 3).IndexOf("上次读取 12:34:56", StringComparison.Ordinal) >= 0,
                "footer: the device read timestamp is displayed");
            Check(report, ref failures, UiState.FooterText(footerTime, 3).IndexOf("快照 3 条", StringComparison.Ordinal) >= 0,
                "footer: frame count is separate from the read timestamp");
            Check(report, ref failures, UiState.FooterText(DateTime.MinValue, 0).IndexOf("上次读取 —", StringComparison.Ordinal) >= 0,
                "footer: no read keeps the empty timestamp");
            Check(report, ref failures, UiState.FormatDuration(TimeSpan.FromSeconds(30)) == "30 秒" &&
                UiState.FormatDuration(TimeSpan.FromSeconds(90)) == "1 分钟" &&
                UiState.FormatDuration(TimeSpan.FromHours(2.5)) == "2 小时" &&
                UiState.FormatDuration(TimeSpan.FromDays(3)) == "3 天",
                "footer: the connected duration is coarse and readable");
            DateTime connectedSince = DateTime.Now.AddMinutes(-5).AddSeconds(-5);
            Check(report, ref failures, UiState.FooterText(footerTime, 3, connectedSince).IndexOf("已连接 5 分钟", StringComparison.Ordinal) >= 0 &&
                UiState.FooterText(footerTime, 3).IndexOf("已连接", StringComparison.Ordinal) < 0,
                "footer: a connected session appends its duration");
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
            Dictionary<string, object> restoreSnapshot = Snapshot(true, true, "");
            Dictionary<string, object> restoreWaiting = new Dictionary<string, object>();
            restoreWaiting["state"] = "waiting";
            restoreWaiting["error"] = "old console is running";
            restoreWaiting["total"] = 3;
            restoreWaiting["done"] = 1;
            restoreWaiting["failed"] = 0;
            restoreSnapshot["restore"] = restoreWaiting;
            Check(report, ref failures, UiState.RestoreText(restoreSnapshot) == "等待旧控制台退出",
                "restore: an open old console is named");
            restoreWaiting["error"] = "";
            Check(report, ref failures, UiState.RestoreText(restoreSnapshot) == "等待稳定",
                "restore: waiting has no error text");
            restoreWaiting["state"] = "replaying";
            Check(report, ref failures, UiState.RestoreText(restoreSnapshot) == "正在恢复 1/3",
                "restore: progress is shown while replaying");
            restoreWaiting["state"] = "complete";
            Check(report, ref failures, UiState.RestoreText(restoreSnapshot) == "已完成",
                "restore: a complete round is named");
            restoreWaiting["state"] = "partial";
            restoreWaiting["failed"] = 2;
            Check(report, ref failures, UiState.RestoreText(restoreSnapshot) == "部分失败 2/3",
                "restore: a partial round reports failures");
            restoreWaiting["error"] = "benchmark mode is on";
            Check(report, ref failures, UiState.RestoreText(restoreSnapshot) == "部分失败 2/3 · 狂暴模式开启",
                "restore: a partial round includes the last error");
            restoreWaiting["state"] = "none";
            Check(report, ref failures, UiState.RestoreText(restoreSnapshot) == "无需恢复",
                "restore: an empty state needs no recovery");
            Check(report, ref failures, UiState.RestoreText(new Dictionary<string, object>()) == "—",
                "restore: a missing status is blank");
            Check(report, ref failures, UiState.ProfileText("Balanced") == "平衡",
                "names: profile is localized");
            Check(report, ref failures, UiState.BatteryModeText("AcMode") == "100%" &&
                UiState.BatteryModeText("BestBattery") == "65%" &&
                UiState.BatteryModeText("Custom") == "自定义",
                "names: battery mode is localized as charge limits");
            Check(report, ref failures, UiState.WhisperModeText("Quieter") == "更低噪声" &&
                UiState.WhisperModeText("Quiet") == "低噪声" &&
                UiState.WhisperModeText("Balanced") == "平衡",
                "names: whisper mode is localized as fan volume");
            Check(report, ref failures, UiState.WhisperFpsText("45") == "45 帧" &&
                UiState.WhisperFpsText("0") == "—",
                "names: whisper fps is localized");
            Check(report, ref failures, UiState.FanModeText(1) == "性能" &&
                UiState.FanModeText(2) == "标准" && UiState.FanModeText(3) == "静音" &&
                UiState.PowerModeText(1) == "性能" && UiState.PowerModeText(2) == "平衡",
                "names: profile power and fan modes are localized");
            Check(report, ref failures, UiState.ItemText("keyboardLedsEnabled") == "键盘背光" &&
                UiState.ItemText("keyboardColor") == "单区颜色" &&
                UiState.ItemText("keyboardBrightnessAc") == "外接电源亮度" &&
                UiState.ItemText("keyboardBrightnessDc") == "电池亮度" &&
                UiState.ItemValueText("keyboardLedsEnabled", "true") == "开" &&
                UiState.ItemValueText("keyboardColor", "00FF00") == "#00FF00" &&
                UiState.ItemValueText("keyboardBrightnessAc", "40") == "40%" &&
                UiState.WriteErrorText("KeyboardLightingNotFoundException") == "设备未提供键盘背光状态",
                "names: keyboard lighting items are localized");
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
            SetPipeTest(report, ref failures);
            RefreshOnceRetryTest(report, ref failures);
            MessageLogTest(report, ref failures);
            MessageTextTest(report, ref failures);
            ControlPageTest(report, ref failures);
            MonitorPageTest(report, ref failures);
            CatalogStateTest(report, ref failures);
            SettingsPageTest(report, ref failures);
            ShortcutsPageTest(report, ref failures);
            OsdAutostartTest(report, ref failures);
            OsdDumpTest(report, ref failures);
            OsdSyncActionTest(report, ref failures);
            HotkeySpecTest(report, ref failures);
            DisplayPageTest(report, ref failures);
            DisplayEffectStateTest(report, ref failures);
            DisplayNavigationTest(report, ref failures);
            DisplayApplyTest(report, ref failures);
            LightingPageTest(report, ref failures);
            LightbarPageTest(report, ref failures);
            ProfileConfigPageTest(report, ref failures);
            PowerWallPageTest(report, ref failures);
            FanPageTest(report, ref failures);
            FanNavigationTest(report, ref failures);
            SetOnceTest(report, ref failures);
            UnsentWriteTest(report, ref failures);
            NavigationTest(report, ref failures);
            LazyPageTest(report, ref failures);
            PreloadTest(report, ref failures);
            ResidentTest(report, ref failures);
            DefaultsFileTest(report, ref failures);
            DefaultsTest(report, ref failures);
            DisconnectTruthTest(report, ref failures);
            ConsoleSettingsFeedbackTest(report, ref failures);
            MessageEventTest(report, ref failures);
            ThemeTest(report, ref failures);
            InputQuietTest(report, ref failures);
            RetryAndStatusTest(report, ref failures);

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

        private static void SetPipeTest(StringBuilder report, ref int failures)
        {
            string pipeName = "NUCFix.UiSelftest.Set." + Guid.NewGuid().ToString("N");
            ManualResetEventSlim firstSnapshot = new ManualResetEventSlim(false);
            ManualResetEventSlim allowLate = new ManualResetEventSlim(false);
            ManualResetEventSlim replyReady = new ManualResetEventSlim(false);
            ManualResetEventSlim lateSnapshot = new ManualResetEventSlim(false);
            WriteReply lastReply = null;
            int watchCount = 0;
            int refreshCount = 0;
            string serverError = null;
            List<Dictionary<string, object>> requests = new List<Dictionary<string, object>>();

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
                            if (reader.ReadLine() == null) return;
                            writer.WriteLine("{\"ok\":true,\"event\":\"start\"}");
                            writer.WriteLine(SetSnapshotLine(1));

                            Dictionary<string, object> first = ParseSetRequest(reader.ReadLine());
                            if (first == null) return;
                            requests.Add(first);
                            writer.WriteLine(SetReplyLine(UiState.GetInt(first, "id"), true,
                                UiState.GetString(first, "item"), UiState.GetString(first, "value"), "", 1));

                            Dictionary<string, object> second = ParseSetRequest(reader.ReadLine());
                            if (second == null) return;
                            requests.Add(second);
                            writer.WriteLine(SetReplyLine(UiState.GetInt(second, "id"), false,
                                UiState.GetString(second, "item"), UiState.GetString(second, "value"),
                                "readback mismatch", 2));

                            Dictionary<string, object> third = ParseSetRequest(reader.ReadLine());
                            if (third == null) return;
                            requests.Add(third);
                            if (!allowLate.Wait(5000)) return;
                            writer.WriteLine(SetReplyLine(UiState.GetInt(third, "id"), true,
                                UiState.GetString(third, "item"), UiState.GetString(third, "value"), "", 3));
                            writer.WriteLine(SetSnapshotLine(2));

                            Dictionary<string, object> fourth = ParseSetRequest(reader.ReadLine());
                            if (fourth == null) return;
                            requests.Add(fourth);
                        }
                    }
                }
                catch (Exception ex)
                {
                    serverError = ex.GetType().Name;
                    firstSnapshot.Set();
                    allowLate.Set();
                    replyReady.Set();
                    lateSnapshot.Set();
                }
            });
            serverThread.IsBackground = true;
            serverThread.Name = "nucfix-ui-selftest-set";
            serverThread.Start();

            CorePipeClient client = new CorePipeClient(pipeName, 200,
                delegate(Dictionary<string, object> snapshot, bool stale, bool isRefresh)
                {
                    if (isRefresh)
                    {
                        Interlocked.Increment(ref refreshCount);
                        return;
                    }
                    int count = Interlocked.Increment(ref watchCount);
                    if (count == 1) firstSnapshot.Set();
                    if (count == 2) lateSnapshot.Set();
                },
                delegate(string phase, string detail) { });

            client.Start();
            bool firstSeen = firstSnapshot.Wait(3000);

            replyReady.Reset();
            lastReply = null;
            bool sent1 = client.SendSet("profile", "Balanced", 3000,
                delegate(WriteReply reply) { lastReply = reply; replyReady.Set(); });
            bool got1 = sent1 && replyReady.Wait(3000);
            Dictionary<string, object> firstRequest = requests.Count > 0 ? requests[0] : null;
            Check(report, ref failures, firstSeen && got1 && lastReply != null && lastReply.Confirmed &&
                lastReply.Item == "profile" && lastReply.Observed == "Balanced",
                "set: a confirmed reply is routed by id");
            Check(report, ref failures, firstRequest != null &&
                UiState.GetString(firstRequest, "op") == "set" && firstRequest.ContainsKey("id") &&
                UiState.GetString(firstRequest, "item") == "profile" &&
                UiState.GetString(firstRequest, "value") == "Balanced",
                "set: the request carries op, id, item and value");
            Check(report, ref failures, watchCount == 1 && refreshCount == 0,
                "set: a write reply is not dispatched as a refresh");

            replyReady.Reset();
            lastReply = null;
            bool sent2 = client.SendSet("benchmarkMode", "true", 3000,
                delegate(WriteReply reply) { lastReply = reply; replyReady.Set(); });
            bool got2 = sent2 && replyReady.Wait(3000);
            Check(report, ref failures, got2 && lastReply != null && !lastReply.Confirmed &&
                lastReply.Error == "readback mismatch",
                "set: a readback mismatch is surfaced");

            replyReady.Reset();
            lastReply = null;
            bool sent3 = client.SendSet("whisperMode", "Quieter", 400,
                delegate(WriteReply reply) { lastReply = reply; replyReady.Set(); });
            bool secondSent = client.SendSet("batteryMode", "AcMode", 400,
                delegate(WriteReply reply) { lastReply = reply; replyReady.Set(); });
            bool got3 = replyReady.Wait(3000);
            Check(report, ref failures, sent3 && !secondSent && got3 && lastReply != null && lastReply.TimedOut,
                "set: a pending write times out and rejects a second write");

            replyReady.Reset();
            lastReply = null;
            allowLate.Set();
            bool lateSeen = lateSnapshot.Wait(3000);
            Check(report, ref failures, lateSeen && !replyReady.IsSet && watchCount >= 2,
                "set: a late reply is ignored and snapshots continue");

            replyReady.Reset();
            lastReply = null;
            bool sent4 = client.SendSet("passiveCooling", "true", 3000,
                delegate(WriteReply reply) { lastReply = reply; replyReady.Set(); });
            bool got4 = sent4 && replyReady.Wait(3000);
            Check(report, ref failures, got4 && lastReply != null && lastReply.Disconnected,
                "set: a session end fails the pending write");

            if (serverError != null) report.AppendLine("note: fake set pipe server " + serverError);
            client.Dispose();
            serverThread.Join(2000);
        }

        private static Dictionary<string, object> ParseSetRequest(string line)
        {
            if (line == null) return null;
            try
            {
                return new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
            }
            catch
            {
                return null;
            }
        }

        private static string SetReplyLine(int id, bool confirmed, string item, string value, string error, int version)
        {
            Dictionary<string, object> snapshot = new Dictionary<string, object>();
            snapshot["connected"] = true;
            snapshot["lastReadUtc"] = "2026-01-01T00:00:0" + version.ToString(CultureInfo.InvariantCulture) + "Z";

            Dictionary<string, object> reply = new Dictionary<string, object>();
            reply["ok"] = confirmed;
            reply["id"] = id;
            reply["item"] = item;
            reply["requested"] = value;
            reply["observed"] = confirmed ? value : "Performance";
            reply["confirmed"] = confirmed;
            reply["elapsedMs"] = 12;
            if (!string.IsNullOrEmpty(error)) reply["error"] = error;
            reply["snapshot"] = snapshot;
            return new JavaScriptSerializer().Serialize(reply);
        }

        private static string SetSnapshotLine(int version)
        {
            Dictionary<string, object> snapshot = new Dictionary<string, object>();
            snapshot["connected"] = true;
            snapshot["lastReadUtc"] = "2026-01-01T00:00:0" + version.ToString(CultureInfo.InvariantCulture) + "Z";

            Dictionary<string, object> message = new Dictionary<string, object>();
            message["event"] = "snapshot";
            message["snapshot"] = snapshot;
            return new JavaScriptSerializer().Serialize(message);
        }

        private static void RefreshOnceRetryTest(StringBuilder report, ref int failures)
        {
            string capDumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            string stopDumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            string partialDumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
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

                MainWindow partial = new MainWindow("NUCFix.UiSelftest.Unused", 1000, partialDumpPath, true);
                CallWindow(partial, "OnSnapshot", healthy, false, false);
                Dictionary<string, object> partialSnapshot = Snapshot(true, true, "refresh partial: fan unavailable");
                CallWindow(partial, "OnSnapshot", partialSnapshot, false, true);
                dump = ReadDump(partialDumpPath);
                Check(report, ref failures, UiState.GetString(dump, "lastRefreshOutcome") == "fresh" &&
                    UiState.GetString(dump, "lastError") == "refresh partial: fan unavailable" &&
                    UiState.GetInt(dump, "refreshCount") == 2,
                    "refresh-once: a partial refresh is fresh but retains its backend error");
                CallWindow(partial, "OnSnapshot", partialSnapshot, false, false);
                dump = ReadDump(partialDumpPath);
                Check(report, ref failures, UiState.GetString(dump, "requestError") == "send-failed" &&
                    UiState.GetInt(dump, "refreshCount") == 3,
                    "refresh-once: a fresh terminal with a backend error resends on the next watch snapshot");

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
                try { File.Delete(partialDumpPath); } catch { }
                try { File.Delete(probeDumpPath); } catch { }
            }
        }

        private static void CallWindow(MainWindow window, string methodName, params object[] args)
        {
            MethodInfo method = typeof(MainWindow).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            method.Invoke(window, args);
            window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));
        }

        private static Border InvokeBuildHeader(MainWindow window)
        {
            MethodInfo method = typeof(MainWindow).GetMethod("BuildHeader", BindingFlags.Instance | BindingFlags.NonPublic);
            return method == null ? null : method.Invoke(window, null) as Border;
        }

        private static T FindControlById<T>(DependencyObject root, string automationId) where T : DependencyObject
        {
            if (root == null) return null;
            if (root is T && AutomationProperties.GetAutomationId(root) == automationId)
                return (T)root;
            if (root is Visual)
            {
                int count = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < count; i++)
                {
                    T found = FindControlById<T>(VisualTreeHelper.GetChild(root, i), automationId);
                    if (found != null) return found;
                }
            }
            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                DependencyObject node = child as DependencyObject;
                if (node == null) continue;
                T found = FindControlById<T>(node, automationId);
                if (found != null) return found;
            }
            return null;
        }

        private static TextBlock FindTextBlock(DependencyObject root, string text)
        {
            if (root == null) return null;
            TextBlock direct = root as TextBlock;
            if (direct != null && direct.Text == text) return direct;
            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                DependencyObject node = child as DependencyObject;
                if (node == null) continue;
                TextBlock found = FindTextBlock(node, text);
                if (found != null) return found;
            }
            return null;
        }

        private static void RetryAndStatusTest(StringBuilder report, ref int failures)
        {
            Check(report, ref failures, UiState.StatusText(null, "timeout") == "服务连接超时",
                "retry: the timeout phase reads as a connection timeout");
            Check(report, ref failures, UiState.Level(null, "timeout") == StatusLevel.Error,
                "retry: the timeout phase is an error level");
            Check(report, ref failures, Theme.Alert.Color == Color.FromRgb(0xE7, 0x48, 0x56),
                "retry: the timeout red matches the OSD off red");

            CorePipeClient client = new CorePipeClient("NUCFix.UiSelftest.Unused", 1000,
                delegate(Dictionary<string, object> s, bool stale, bool refresh) { },
                delegate(string phase, string detail) { });
            FieldInfo attempts = typeof(CorePipeClient).GetField("_failedAttempts",
                BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo gate = typeof(CorePipeClient).GetField("_retryGate",
                BindingFlags.Instance | BindingFlags.NonPublic);
            ManualResetEventSlim park = (ManualResetEventSlim)gate.GetValue(client);
            Check(report, ref failures, !park.IsSet,
                "retry: the timeout park gate starts unsignaled so the first timeout holds");
            attempts.SetValue(client, 7);
            client.RetryConnection();
            Check(report, ref failures, (int)attempts.GetValue(client) == 0 && park.IsSet,
                "retry: RetryConnection resets the budget and releases the park");

            List<CatalogItem> items = new List<CatalogItem>();
            items.Add(new CatalogItem("shortcuts", "keyWinLock", "KeyWinLock", true));
            items.Add(new CatalogItem("shortcuts", "keyFnLock", "KeyFnLock", true));
            items.Add(new CatalogItem("shortcuts", "keyOsd", "KeyOSD", true));
            Dictionary<string, object> snapshot = Snapshot(true, true, "");
            HashSet<string> features = new HashSet<string>(StringComparer.Ordinal);
            features.Add("KeyWinLock");
            features.Add("KeyFnLock");
            features.Add("KeyOSD");
            SettingsPage shortcuts = new SettingsPage();
            shortcuts.Show("shortcuts", "快捷开关", "键锁与屏显提示", items, snapshot, features, true);
            FieldInfo rowsPanel = typeof(SettingsPage).GetField("_rowsPanel",
                BindingFlags.Instance | BindingFlags.NonPublic);
            StackPanel panel = (StackPanel)rowsPanel.GetValue(shortcuts);
            Grid halves = panel.Children.Count > 0 ? panel.Children[0] as Grid : null;
            Check(report, ref failures, halves != null && halves.ColumnDefinitions.Count == 2,
                "shortcuts: the page is split into two halves");
        }

        private static void ThemeTest(StringBuilder report, ref int failures)
        {
            object origUiMode = null, origUiDark = null, origTrayMode = null, origUiAccent = null, origTrayAccent = null;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
            {
                if (key != null)
                {
                    origUiMode = key.GetValue("UiThemeMode");
                    origUiDark = key.GetValue("UiDarkMode");
                    origTrayMode = key.GetValue("TrayThemeMode");
                    origUiAccent = key.GetValue("UiFollowAccent");
                    origTrayAccent = key.GetValue("TrayFollowAccent");
                }
            }

            try
            {
                Theme.WriteDarkFlag(false);
                Theme.Apply(false);

                Color paperLight = Theme.Paper.Color;
                Color cardLight = Theme.White.Color;

                // Realize a button template first: seal-time freezing would already have happened.
                Button probe = Theme.OutlinedButton("probe", null);
                probe.Measure(new Size(120, 40));
                probe.Arrange(new Rect(0, 0, 120, 40));
                probe.UpdateLayout();
                probe.ApplyTemplate();

                SolidColorBrush[] all = new SolidColorBrush[]
                {
                    Theme.Ink, Theme.Muted, Theme.Line, Theme.LineSubtle, Theme.Paper, Theme.SurfaceSubtle,
                    Theme.Green, Theme.Amber, Theme.Red,
                    Theme.HeaderMuted, Theme.BarFill, Theme.BarHover, Theme.BarPressed, Theme.TileHover,
                    Theme.TilePressed, Theme.PrimaryHover, Theme.PrimaryPressed, Theme.Header, Theme.HeaderInk,
                    Theme.White, Theme.IconMark, Theme.Accent, Theme.AccentInk, Theme.StatusBadgeFill,
                    Theme.StatusBadgeBorder
                };
                bool unfrozen = true;
                for (int i = 0; i < all.Length; i++) if (all[i].IsFrozen) unfrozen = false;
                Check(report, ref failures, unfrozen,
                    "theme: shared brushes stay unfrozen after a button template is realized");

                Check(report, ref failures,
                    ThemePrefs.RelativeLuminance(new RgbColor(Theme.BarFill.Color.R, Theme.BarFill.Color.G, Theme.BarFill.Color.B))
                        > ThemePrefs.RelativeLuminance(new RgbColor(Theme.BarHover.Color.R, Theme.BarHover.Color.G, Theme.BarHover.Color.B))
                    && ThemePrefs.RelativeLuminance(new RgbColor(Theme.BarHover.Color.R, Theme.BarHover.Color.G, Theme.BarHover.Color.B))
                        > ThemePrefs.RelativeLuminance(new RgbColor(Theme.BarPressed.Color.R, Theme.BarPressed.Color.G, Theme.BarPressed.Color.B))
                    && ThemePrefs.RelativeLuminance(new RgbColor(Theme.White.Color.R, Theme.White.Color.G, Theme.White.Color.B))
                        > ThemePrefs.RelativeLuminance(new RgbColor(Theme.TileHover.Color.R, Theme.TileHover.Color.G, Theme.TileHover.Color.B))
                    && ThemePrefs.RelativeLuminance(new RgbColor(Theme.TileHover.Color.R, Theme.TileHover.Color.G, Theme.TileHover.Color.B))
                        > ThemePrefs.RelativeLuminance(new RgbColor(Theme.TilePressed.Color.R, Theme.TilePressed.Color.G, Theme.TilePressed.Color.B)),
                    "theme: light mode hover and pressed states darken monotonically");

                Check(report, ref failures, !ReferenceEquals(Theme.White, Brushes.White),
                    "theme: White is a mutable instance, not the frozen Brushes.White");

                Button optProbe = Theme.OptionButton("opt", null);
                Button dangerProbe = Theme.DangerOutlinedButton("danger", null);
                Border subtleProbe = Theme.SubtleCard(new TextBlock());
                optProbe.Measure(new Size(120, 40));
                dangerProbe.Measure(new Size(120, 40));
                Check(report, ref failures,
                    optProbe.MinHeight == 30 && optProbe.MinWidth == 76
                    && ReferenceEquals(dangerProbe.BorderBrush, Theme.Red)
                    && ReferenceEquals(dangerProbe.Foreground, Theme.Red)
                    && ReferenceEquals(subtleProbe.Background, Theme.SurfaceSubtle)
                    && ReferenceEquals(subtleProbe.BorderBrush, Theme.LineSubtle),
                    "theme: OptionButton, DangerOutlinedButton and SubtleCard bind mutable shared brushes");

                Theme.SetOptionSelected(probe, true);
                Check(report, ref failures, ReferenceEquals(probe.Background, Theme.Accent)
                    && ReferenceEquals(probe.Foreground, Theme.AccentInk)
                    && ReferenceEquals(probe.BorderBrush, Theme.Accent)
                    && ReferenceEquals(probe.GetValue(Theme.HoverBrushProperty), Theme.PrimaryHover)
                    && ReferenceEquals(probe.GetValue(Theme.PressedBrushProperty), Theme.PrimaryPressed),
                    "theme: selecting an option binds accent, border and hover/pressed brushes");
                Theme.SetOptionSelected(probe, false);
                Check(report, ref failures, ReferenceEquals(probe.Background, Theme.White)
                    && ReferenceEquals(probe.Foreground, Theme.Ink)
                    && ReferenceEquals(probe.BorderBrush, Theme.Line)
                    && ReferenceEquals(probe.GetValue(Theme.HoverBrushProperty), Theme.BarHover)
                    && ReferenceEquals(probe.GetValue(Theme.PressedBrushProperty), Theme.BarPressed),
                    "theme: unselecting an option restores outlined brushes");

                // Chrome templates must survive ApplyTemplate (triggered by Measure), not just
                // XamlReader.Parse, which accepts members the loader later rejects.
                bool chromeLoads = true;
                try
                {
                    ScrollViewer chromeScroll = new ScrollViewer();
                    Theme.Chrome(chromeScroll);
                    chromeScroll.Content = new TextBlock();
                    chromeScroll.Measure(new Size(240, 200));
                    chromeScroll.Arrange(new Rect(0, 0, 240, 200));
                    chromeScroll.UpdateLayout();
                    Slider chromeSlider = new Slider();
                    Theme.Chrome(chromeSlider);
                    chromeSlider.Minimum = 0;
                    chromeSlider.Maximum = 100;
                    chromeSlider.Value = 50;
                    chromeSlider.Measure(new Size(240, 40));
                    chromeSlider.Arrange(new Rect(0, 0, 240, 40));
                    chromeSlider.UpdateLayout();
                    FrameworkElement sliderRoot = chromeSlider.Template == null
                        ? null : chromeSlider.Template.FindName("Root", chromeSlider) as FrameworkElement;
                    chromeSlider.IsEnabled = false;
                    chromeSlider.UpdateLayout();
                    if (sliderRoot == null || Math.Abs(sliderRoot.Opacity - 0.45) > 0.001) chromeLoads = false;
                    chromeSlider.IsEnabled = true;
                    chromeSlider.UpdateLayout();
                    if (sliderRoot == null || Math.Abs(sliderRoot.Opacity - 1.0) > 0.001) chromeLoads = false;
                    TextBox chromeBox = new TextBox();
                    Theme.Chrome(chromeBox);
                    chromeBox.Text = "FF0000";
                    chromeBox.Measure(new Size(120, 30));
                    chromeBox.Arrange(new Rect(0, 0, 120, 30));
                    chromeBox.UpdateLayout();
                }
                catch { chromeLoads = false; }
                Check(report, ref failures, chromeLoads && !Theme.Accent.IsFrozen && !Theme.Line.IsFrozen,
                    "theme: chrome templates load when measured without freezing shared brushes");

                Border surface = Theme.Card(new TextBlock());
                SolidColorBrush held = (SolidColorBrush)surface.Background;
                Theme.Apply(true);
                Check(report, ref failures, ReferenceEquals(surface.Background, held) && held.Color != cardLight,
                    "theme: dark mode recolors a card through its held brush instance without rebuilding");
                Check(report, ref failures, Theme.Paper.Color != paperLight,
                    "theme: dark mode recolors the window paper brush");

                SolidColorBrush hardware = Theme.Brush(0x12, 0x34, 0x56);
                Color hardwareColor = hardware.Color;
                Theme.Apply(false);
                Theme.Apply(true);
                Check(report, ref failures, hardware.Color == hardwareColor,
                    "theme: hardware color brushes are unaffected by Apply");

                Theme.Apply(false);
                Check(report, ref failures, Theme.Accent.Color == Theme.Ink.Color
                    && Theme.AccentInk.Color == Theme.White.Color
                    && Theme.StatusBadgeFill.Color.A == 0,
                    "theme: accent off mirrors neutral Ink/White with transparent header badge");
                Check(report, ref failures,
                    !Theme.HeaderGreen.IsFrozen && !Theme.HeaderAmber.IsFrozen && !Theme.HeaderRed.IsFrozen
                    && ThemePrefs.ContrastRatio(
                        new RgbColor(Theme.HeaderGreen.Color.R, Theme.HeaderGreen.Color.G, Theme.HeaderGreen.Color.B),
                        new RgbColor(Theme.Header.Color.R, Theme.Header.Color.G, Theme.Header.Color.B)) >= 4.5
                    && ThemePrefs.ContrastRatio(
                        new RgbColor(Theme.HeaderAmber.Color.R, Theme.HeaderAmber.Color.G, Theme.HeaderAmber.Color.B),
                        new RgbColor(Theme.Header.Color.R, Theme.Header.Color.G, Theme.Header.Color.B)) >= 4.5
                    && ThemePrefs.ContrastRatio(
                        new RgbColor(Theme.HeaderRed.Color.R, Theme.HeaderRed.Color.G, Theme.HeaderRed.Color.B),
                        new RgbColor(Theme.Header.Color.R, Theme.Header.Color.G, Theme.Header.Color.B)) >= 4.5,
                    "theme: default light header status brushes stay unfrozen and meet WCAG AA on charcoal header");

                int fired = 0;
                Action counter = delegate { fired++; };
                Theme.Changed += counter;
                Theme.Apply(true);
                Theme.Changed -= counter;
                Check(report, ref failures, fired == 1, "theme: Changed fires once per Apply");
                Theme.Apply(false);

                // Verify contrast safety across extreme Windows accent colors.
                RgbColor[] samples = new RgbColor[]
                {
                    new RgbColor(0x62, 0x13, 0x15),
                    new RgbColor(0x00, 0x78, 0xD4),
                    new RgbColor(0xFF, 0xB9, 0x00)
                };
                bool accentContrastOk = true;
                for (int i = 0; i < samples.Length; i++)
                {
                    RgbColor lightCard = new RgbColor(0xFF, 0xFF, 0xFF);
                    AccentSet lightSet = ThemePrefs.DeriveAccentSet(samples[i], false, lightCard);
                    if (ThemePrefs.ContrastRatio(lightSet.Accent, lightCard) < 4.5
                        || ThemePrefs.ContrastRatio(lightSet.AccentInk, lightSet.Accent) < 4.5
                        || ThemePrefs.ContrastRatio(lightSet.HeaderInk, lightSet.Header) < 5.0
                        || lightSet.Hover == lightSet.Accent || lightSet.Pressed == lightSet.Accent
                        || lightSet.Hover == lightSet.Pressed)
                        accentContrastOk = false;

                    DarkSurfaceSet darkSurf = ThemePrefs.DeriveDarkSurfaces(samples[i]);
                    AccentSet darkSet = ThemePrefs.DeriveAccentSet(samples[i], true, darkSurf.Card);
                    if (ThemePrefs.ContrastRatio(darkSet.Accent, darkSurf.Card) < 4.5
                        || ThemePrefs.ContrastRatio(darkSet.AccentInk, darkSet.Accent) < 4.5
                        || ThemePrefs.ContrastRatio(darkSet.HeaderInk, darkSet.Header) < 5.0
                        || darkSet.Hover == darkSet.Accent || darkSet.Pressed == darkSet.Accent
                        || darkSet.Hover == darkSet.Pressed)
                        accentContrastOk = false;
                }
                Check(report, ref failures, accentContrastOk,
                    "theme: derived accent and header colors maintain WCAG AA contrast in light and dark modes");

                Check(report, ref failures,
                    !ThemePrefs.ResolveUiDark(ThemeMode.Auto, true) &&
                    ThemePrefs.ResolveUiDark(ThemeMode.Auto, false) &&
                    !ThemePrefs.ResolveUiDark(ThemeMode.Light, false) &&
                    ThemePrefs.ResolveUiDark(ThemeMode.Dark, true) &&
                    ThemePrefs.ResolveTrayLight(ThemeMode.Auto, true) &&
                    !ThemePrefs.ResolveTrayLight(ThemeMode.Auto, false) &&
                    ThemePrefs.ResolveTrayLight(ThemeMode.Light, false) &&
                    !ThemePrefs.ResolveTrayLight(ThemeMode.Dark, true),
                    "theme: auto/light/dark mode resolution follows system or overrides cleanly");

                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
                {
                    key.DeleteValue("UiThemeMode", false);
                    key.SetValue("UiDarkMode", 1, RegistryValueKind.DWord);
                }
                Check(report, ref failures, ThemePrefs.ReadUiThemeMode() == ThemeMode.Dark,
                    "theme: legacy UiDarkMode=1 falls back to Dark when UiThemeMode is absent");
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
                {
                    key.DeleteValue("UiThemeMode", false);
                    key.DeleteValue("UiDarkMode", false);
                }
                Check(report, ref failures, ThemePrefs.ReadUiThemeMode() == ThemeMode.Auto,
                    "theme: missing UiThemeMode and UiDarkMode default to Auto");

                ThemePrefs.WriteUiThemeMode(ThemeMode.Light);
                ThemePrefs.WriteUiFollowAccent(false);
                ThemePrefs.WriteTrayThemeMode(ThemeMode.Auto);
                ThemePrefs.WriteTrayFollowAccent(false);

                string dumpPath = Path.Combine(Path.GetTempPath(), "nuc-theme-" + Guid.NewGuid().ToString("N") + ".json");
                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
                window.Show();
                window.UpdateLayout();
                window.Dispatcher.Invoke(DispatcherPriority.Render, new Action(delegate { }));
                string[] probeNames = new string[] { "Ink", "Muted", "Line", "LineSubtle", "Paper", "SurfaceSubtle",
                    "Green", "Amber", "Red",
                    "HeaderMuted", "BarFill", "BarHover", "BarPressed", "TileHover", "TilePressed",
                    "PrimaryHover", "PrimaryPressed", "Header", "HeaderInk", "White", "IconMark",
                    "Accent", "AccentInk", "StatusBadgeFill", "StatusBadgeBorder" };
                ControlPage controlPage = (ControlPage)typeof(MainWindow)
                    .GetField("_controlPage", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                Button settingsBtn = controlPage == null ? null : controlPage.SettingsButton;
                if (settingsBtn != null) settingsBtn.Focus();
                window.Dispatcher.Invoke(DispatcherPriority.Render, new Action(delegate { }));
                for (int i = 0; i < all.Length; i++)
                    Check(report, ref failures, !all[i].IsFrozen,
                        "theme: " + probeNames[i] + " stays unfrozen after focus trigger fires");
                Theme.Apply(true, true, new RgbColor(0x62, 0x13, 0x15));
                for (int i = 0; i < all.Length; i++)
                    Check(report, ref failures, !all[i].IsFrozen,
                        "theme: " + probeNames[i] + " stays unfrozen after accent Apply on a shown window");
                Check(report, ref failures, Theme.StatusBadgeFill.Color == Theme.White.Color
                    && Theme.StatusBadgeBorder.Color == Theme.Line.Color
                    && Theme.Header.Color != Theme.Ink.Color,
                    "theme: accent mode enables the header status badge and distinct header color");

                Theme.Apply(false);

                Border header = InvokeBuildHeader(window);
                TextBlock title = FindTextBlock(header, SystemInfo.ProductTitle);
                Check(report, ref failures, ReferenceEquals(header == null ? null : header.Background, Theme.Header),
                    "theme: header background uses the dedicated Header brush");
                Check(report, ref failures, ReferenceEquals(title == null ? null : title.Foreground, Theme.HeaderInk),
                    "theme: header title uses the dedicated HeaderInk brush");
                TextBlock headerStatus = (TextBlock)typeof(MainWindow)
                    .GetField("_statusText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                FieldInfo phaseField = typeof(MainWindow)
                    .GetField("_phase", BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo snapshotField = typeof(MainWindow)
                    .GetField("_snapshot", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo updateStatusMethod = typeof(MainWindow)
                    .GetMethod("UpdateStatus", BindingFlags.Instance | BindingFlags.NonPublic);
                object prevPhase = phaseField.GetValue(window);
                object prevSnapshot = snapshotField.GetValue(window);
                try
                {
                    phaseField.SetValue(window, "watching");
                    snapshotField.SetValue(window, Snapshot(true, true, ""));
                    Theme.Apply(false, false, default(RgbColor));
                    updateStatusMethod.Invoke(window, null);
                    Check(report, ref failures, ReferenceEquals(headerStatus.Foreground, Theme.HeaderGreen),
                        "theme: non-accent header ok status uses bright HeaderGreen");
                    Theme.Apply(false, true, new RgbColor(0x00, 0x78, 0xD4));
                    Check(report, ref failures, ReferenceEquals(headerStatus.Foreground, Theme.Green),
                        "theme: switching accent on updates header ok status to Theme.Green for the white badge");
                    Theme.Apply(false, false, default(RgbColor));
                    Check(report, ref failures, ReferenceEquals(headerStatus.Foreground, Theme.HeaderGreen),
                        "theme: switching accent off restores header ok status to bright HeaderGreen");
                    phaseField.SetValue(window, "connecting");
                    snapshotField.SetValue(window, null);
                    updateStatusMethod.Invoke(window, null);
                    Check(report, ref failures, ReferenceEquals(headerStatus.Foreground, Theme.HeaderAmber),
                        "theme: non-accent header wait status uses bright HeaderAmber");
                    phaseField.SetValue(window, "watching");
                    snapshotField.SetValue(window, Snapshot(false, false, "EndpointNotFoundException"));
                    updateStatusMethod.Invoke(window, null);
                    Check(report, ref failures, ReferenceEquals(headerStatus.Foreground, Theme.HeaderRed),
                        "theme: non-accent header error status uses bright HeaderRed");
                    Theme.Apply(false, true, new RgbColor(0x00, 0x78, 0xD4));
                    Check(report, ref failures, ReferenceEquals(headerStatus.Foreground, Theme.Red),
                        "theme: switching accent on updates header error status to Theme.Red for the white badge");
                }
                finally
                {
                    phaseField.SetValue(window, prevPhase);
                    snapshotField.SetValue(window, prevSnapshot);
                    Theme.Apply(false, false, default(RgbColor));
                    updateStatusMethod.Invoke(window, null);
                }
                Check(report, ref failures, FindControlById<Button>(header, "ConsoleSettingsButton") == null
                    && FindControlById<Button>(header, "ThemeToggle") == null
                    && settingsBtn != null
                    && AutomationProperties.GetAutomationId(settingsBtn) == "ConsoleSettingsButton",
                    "theme: settings button sits in the control bottom bar, not the header");

                // Verify settings page navigation from bottom bar and live preference toggling.
                if (settingsBtn != null) settingsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "appSettings",
                    "theme: control bottom settings button opens appSettings");

                ConsoleSettingsPage appSettings = (ConsoleSettingsPage)typeof(MainWindow)
                    .GetProperty("_appSettingsPage", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window, null);
                Button darkModeBtn = FindControlById<Button>(appSettings.Root, "AppSetting.UiTheme.Dark");
                Button uiAccentOnBtn = FindControlById<Button>(appSettings.Root, "AppSetting.UiAccent.true");
                Button trayLightBtn = FindControlById<Button>(appSettings.Root, "AppSetting.TrayTheme.Light");
                Button trayAccentOnBtn = FindControlById<Button>(appSettings.Root, "AppSetting.TrayAccent.true");
                if (darkModeBtn != null) darkModeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (uiAccentOnBtn != null) uiAccentOnBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (trayLightBtn != null) trayLightBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (trayAccentOnBtn != null) trayAccentOnBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dump = ReadDump(dumpPath);
                Check(report, ref failures, Theme.IsDark && Theme.FollowAccent
                    && UiState.GetString(dump, "uiThemeMode") == "dark"
                    && UiState.GetBool(dump, "uiDark")
                    && UiState.GetBool(dump, "uiFollowAccent")
                    && UiState.GetString(dump, "trayThemeMode") == "light"
                    && UiState.GetBool(dump, "trayFollowAccent"),
                    "theme: settings page toggles apply immediately and reflect in dump");

                Button backBtn = FindControlById<Button>(appSettings.Root, "AppSettingsBack");
                if (backBtn != null) backBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "control",
                    "theme: appSettings back returns to the control page");

                Window shortDlg = ConfirmDialog.CreateDialog(null, "确认", "单行提示", "确定", "取消");
                Border shortFrame = shortDlg.Content as Border;
                Window multiDlg = ConfirmDialog.CreateDialog(null, "恢复默认值", "行1\n行2\n行3", "恢复默认值", "取消");
                Border multiFrame = multiDlg.Content as Border;
                Check(report, ref failures, shortFrame != null && shortFrame.Width == 400
                    && ReferenceEquals(shortFrame.Background, Theme.White)
                    && multiFrame != null && multiFrame.Width == 480
                    && FindControlById<Button>(multiDlg, "CancelDefaults") != null
                    && FindControlById<Button>(multiDlg, "ConfirmDefaults") != null,
                    "confirm: dialog adapts width for multiline bodies and keeps AutomationIds");

                PlaceholderPage placeholder = new PlaceholderPage();
                placeholder.Show("lighting", "灯效", "键盘背光", "unsupported", true);
                TextBlock placeholderNote = FindTextBlock(placeholder.Root, "尚未发出任何写请求，请检查与控制服务后端的连接");
                Check(report, ref failures, placeholderNote != null && placeholderNote.Visibility == Visibility.Collapsed,
                    "placeholder: unsupported state hides backend connection note");
                placeholder.Show("lighting", "灯效", "键盘背光", "unknown", false);
                Check(report, ref failures, placeholderNote != null && placeholderNote.Visibility == Visibility.Visible,
                    "placeholder: unknown state shows backend connection note");

                window.Close();
                try { File.Delete(dumpPath); } catch { }

                Theme.WriteDarkFlag(true);
                Check(report, ref failures, Theme.ReadDarkFlag(),
                    "theme: dark flag round-trips through the registry");
                Theme.WriteDarkFlag(false);
                Check(report, ref failures, !Theme.ReadDarkFlag(),
                    "theme: light flag round-trips through the registry");
            }
            finally
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
                {
                    if (key != null)
                    {
                        RestoreRegValue(key, "UiThemeMode", origUiMode);
                        RestoreRegValue(key, "UiDarkMode", origUiDark);
                        RestoreRegValue(key, "TrayThemeMode", origTrayMode);
                        RestoreRegValue(key, "UiFollowAccent", origUiAccent);
                        RestoreRegValue(key, "TrayFollowAccent", origTrayAccent);
                    }
                }
                bool empty = false;
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
                {
                    empty = key != null && key.ValueCount == 0 && key.SubKeyCount == 0;
                }
                if (empty) Registry.CurrentUser.DeleteSubKey(@"Software\NUCFix", false);
                Theme.ApplyFromPrefs(true);
            }
        }

        private static void InputQuietTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "nuc-input-" + Guid.NewGuid().ToString("N") + ".json");
            MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
            try
            {
                Check(report, ref failures,
                    KeyboardNavigation.GetTabNavigation(window) == KeyboardNavigationMode.None,
                    "input: the window disables Tab navigation");
                Check(report, ref failures, window.FocusVisualStyle == null,
                    "input: the window draws no focus visual");
            }
            finally
            {
                try { File.Delete(dumpPath); } catch { }
            }

            TextBox box = new TextBox();
            Theme.Chrome(box);
            Check(report, ref failures, box.FocusVisualStyle == null,
                "input: text boxes draw no focus visual");

            Slider slider = new Slider();
            Theme.Chrome(slider);
            slider.Measure(new Size(240, 40));
            Track track = slider.Template == null ? null : slider.Template.FindName("PART_Track", slider) as Track;
            Check(report, ref failures, track != null && track.Thumb != null && !track.Thumb.Focusable,
                "input: the slider thumb never takes focus");

            ScrollViewer view = new ScrollViewer();
            Theme.Chrome(view);
            view.Content = new TextBlock();
            view.Measure(new Size(240, 200));
            ScrollBar bar = view.Template == null ? null : view.Template.FindName("PART_VerticalScrollBar", view) as ScrollBar;
            Check(report, ref failures, bar != null && !bar.Focusable,
                "input: the scroll bar never takes focus");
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

        private static void MessageLogTest(StringBuilder report, ref int failures)
        {
            MessageLog log = new MessageLog();
            Check(report, ref failures, log.Count == 0 && log.Latest == null, "messages: a new log is empty");

            log.Add(StatusLevel.Wait, "first");
            log.Add(StatusLevel.Ok, "second");
            log.Add(StatusLevel.Error, "third");
            Check(report, ref failures, log.Count == 3 && log.Latest.Text == "third" && log.Latest.Level == StatusLevel.Error,
                "messages: latest is the last entry");
            UiMessage[] recent = log.Recent();
            Check(report, ref failures, recent.Length == 3 && recent[0].Text == "third" && recent[2].Text == "first",
                "messages: history is newest first");

            for (int i = 0; i < 120; i++)
            {
                log.Add(StatusLevel.Ok, "m" + i.ToString(CultureInfo.InvariantCulture));
            }
            Check(report, ref failures, log.Count == MessageLog.Capacity && log.Latest.Text == "m119" &&
                log.Recent()[MessageLog.Capacity - 1].Text == "m20",
                "messages: capacity drops the oldest entry");
        }

        private static void MessageTextTest(StringBuilder report, ref int failures)
        {
            Check(report, ref failures, UiState.MessageText("watching", "") == "已连接控制服务",
                "messages: watching text");
            Check(report, ref failures, UiState.MessageText("busy", "") == "控制服务正忙，稍后重试",
                "messages: busy text");
            Check(report, ref failures, UiState.MessageText("disconnected", "") == "控制服务断开，重试中",
                "messages: disconnect without detail");
            Check(report, ref failures, UiState.MessageText("disconnected", "EndpointNotFoundException") == "控制服务断开：设备服务不可达",
                "messages: disconnect with a known backend error");
            Check(report, ref failures, UiState.MessageText("disconnected", "订阅已停止") == "控制服务断开：订阅已停止",
                "messages: a Chinese detail is not flattened into a generic error");
            Check(report, ref failures, UiState.MessageText("request-error", "TimeoutException") == "刷新请求失败：设备服务响应超时",
                "messages: request errors are user-facing");
            Check(report, ref failures, UiState.MessageText("request-error", "") == "刷新请求失败",
                "messages: a request error without detail stays readable");

            Check(report, ref failures, UiState.ItemText("profile") == "性能配置" &&
                UiState.ItemText("profileConfig") == "性能配置" &&
                UiState.ItemText("benchmarkMode") == "狂暴模式" &&
                UiState.ItemText("passiveCooling") == "被动散热" &&
                UiState.ItemText("whisperMode") == "NVIDIA Whisper Mode" &&
                UiState.ItemText("whisperFps") == "Whisper 目标帧率" &&
                UiState.ItemText("batteryMode") == "充电上限" &&
                UiState.ItemText("batteryChargeLimit") == "自定义充电上限" &&
                UiState.ItemText("keyWinLock") == "Windows 键" &&
                UiState.ItemText("keyFnLock") == "Fn 锁定" &&
                UiState.ItemText("displayMode") == "显示模式" &&
                UiState.ItemText("vendorConsole") == "厂商色彩组件" &&
                UiState.ItemText("fanTable") == "fanTable",
                "messages: item names are stable");
            Check(report, ref failures, UiState.ItemValueText("profile", "Balanced") == "平衡" &&
                UiState.ItemValueText("benchmarkMode", "true") == "开" &&
                UiState.ItemValueText("passiveCooling", "false") == "关" &&
                UiState.ItemValueText("whisperMode", "Quieter") == "更低噪声" &&
                UiState.ItemValueText("whisperFps", "45") == "45 帧" &&
                UiState.ItemValueText("batteryMode", "AcMode") == "100%" &&
                UiState.ItemValueText("batteryMode", "BestBattery") == "65%" &&
                UiState.ItemValueText("batteryChargeLimit", "80") == "80%" &&
                UiState.ItemValueText("keyWinLock", "true") == "关" &&
                UiState.ItemValueText("keyFnLock", "false") == "关" &&
                UiState.ItemValueText("displayMode", "Video") == "视频" &&
                UiState.ItemValueText("vendorConsole", "true") == "启用" &&
                UiState.ItemValueText("vendorConsole", "false") == "屏蔽",
                "messages: item values reuse the display names");
            Check(report, ref failures, UiState.WriteErrorText("readback mismatch") == "回读不一致" &&
                UiState.WriteErrorText("readback timeout") == "回读超时" &&
                UiState.WriteErrorText("write abandoned") == "写入超时已放弃" &&
                UiState.WriteErrorText("not connected") == "控制服务未连接" &&
                UiState.WriteErrorText("write timeout") == "写入超时" &&
                UiState.WriteErrorText("unknown item: fanTable") == "未知项目（fanTable）" &&
                UiState.WriteErrorText("invalid value: 9") == "无效值（9）" &&
                UiState.WriteErrorText("KeyStateNotFoundException") == "设备未报告该按键状态" &&
                UiState.WriteErrorText("DisplayModeNotFoundException") == "设备未提供该显示模式" &&
                UiState.WriteErrorText("TimeoutException") == "设备服务响应超时" &&
                UiState.WriteErrorText("ConsoleProcessDidNotExitException") == "厂商色彩组件进程未结束" &&
                UiState.WriteErrorText("VendorConsoleRenameException") == "厂商色彩组件改名被拒绝：名字或哈希不符",
                "messages: write errors are localized");
        }

        private static void ControlPageTest(StringBuilder report, ref int failures)
        {
            MessageLog log = new MessageLog();
            ControlPage page = new ControlPage(log);

            bool tileActivated = false;
            string activatedKey = "";
            page.TileActivated += delegate(string key)
            {
                tileActivated = true;
                activatedKey = key;
            };
            bool settingsRequested = false;
            page.SettingsRequested += delegate { settingsRequested = true; };
            bool monitorRequested = false;
            page.MonitorRequested += delegate { monitorRequested = true; };

            Check(report, ref failures, page.TileCount == 6 && page.PendingTileCount == 6 &&
                page.ReadyTileCount == 0 && page.UnsupportedTileCount == 0 &&
                page.MessageBarButton != null && page.SettingsButton != null && page.MonitorButton != null,
                "control: six pending tiles and a three-button bottom bar are built");

            string[] expected = new string[] { "性能", "风扇", "灯效", "快捷开关", "显示设置", "电池" };
            bool titles = true;
            for (int i = 0; i < expected.Length; i++)
            {
                if (page.TileTitle(i) != expected[i] || page.TileState(i) != "pending") titles = false;
            }
            Check(report, ref failures, titles, "control: tile titles and states are stable");

            bool icons = true;
            for (int i = 0; i < page.TileCount; i++)
            {
                var icon = page.TileIcon(i);
                if (icon == null || icon.Data == null ||
                    Math.Abs(icon.Data.Bounds.Width - 33) > 0.01 ||
                    Math.Abs(icon.Data.Bounds.Height - 33) > 0.01 ||
                    !ReferenceEquals(icon.Fill, Theme.IconMark)) icons = false;
            }
            Check(report, ref failures, icons,
                "control: six tiles carry theme-colored icons inside the viewBox margin");

            bool wasDark = Theme.IsDark;
            Theme.Apply(false);
            Color iconLight = Theme.IconMark.Color;
            Theme.Apply(true);
            Color iconDark = Theme.IconMark.Color;
            Theme.Apply(wasDark);
            Check(report, ref failures,
                iconLight.R == 0 && iconLight.G == 0 && iconLight.B == 0 &&
                iconDark.R == 0xFF && iconDark.G == 0xFF && iconDark.B == 0xFF,
                "control: tile icons follow the theme in place");

            page.TileButton(1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.MonitorButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, tileActivated && activatedKey == "fan" && settingsRequested && monitorRequested,
                "control: tile, settings and monitor actions are wired");

            log.Add(StatusLevel.Wait, "message one");
            Check(report, ref failures, page.LatestMessageText == "message one",
                "control: the message bar shows the latest entry");
            log.Add(StatusLevel.Ok, "message two");
            Check(report, ref failures, page.LatestMessageText == "message two" && !page.HistoryOpen,
                "control: the latest entry advances and history stays closed");
            page.MessageBarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, page.HistoryOpen,
                "control: the message bar opens history");
            StackPanel historyPanel = (StackPanel)typeof(ControlPage)
                .GetField("_historyPanel", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(page);
            Grid lastRow = historyPanel.Children[historyPanel.Children.Count - 1] as Grid;
            bool newestAtBottom = false;
            if (lastRow != null)
            {
                foreach (UIElement child in lastRow.Children)
                {
                    TextBlock rowText = child as TextBlock;
                    if (rowText != null && rowText.Text == "message two") newestAtBottom = true;
                }
            }
            Check(report, ref failures, newestAtBottom,
                "control: history lists the newest entry at the bottom");
            page.MessageBarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, !page.HistoryOpen,
                "control: the message bar toggles history closed");
            page.CloseHistory();
        }

        private static void MonitorPageTest(StringBuilder report, ref int failures)
        {
            MonitorPage page = new MonitorPage();

            Dictionary<string, object> snapshot = Snapshot(true, true, "");
            snapshot["powerPluggedIn"] = true;
            snapshot["powerKnown"] = true;
            snapshot["metrics"] = new Dictionary<string, object>
            {
                { "Cpu", new Dictionary<string, object> { { "ageMs", 500L }, { "fields", new Dictionary<string, object>
                    { { "Usage", "55" }, { "Temperature", "81" }, { "HostClockFrequency", "4395 Mhz" }, { "MaxTurboFrequency", "4600 Mhz" } } } } },
                { "Memory", new Dictionary<string, object> { { "ageMs", 600L }, { "fields", new Dictionary<string, object>
                    { { "Usage", "67" }, { "MemoryUsableSize", "10.5 GB" }, { "MemoryTotalSize", "31.5 GB" }, { "MemoryFrequency", "3200 MHz" } } } } },
                { "Fan", new Dictionary<string, object> { { "ageMs", 900L }, { "fields", new Dictionary<string, object>
                    { { "CpuFanSpeed", "3654" }, { "GpuFanSpeed", "3558" }, { "CpuFanDuty", "60" }, { "fan0", "2400" } } } } },
                { "Battery", new Dictionary<string, object> { { "ageMs", 800L }, { "fields", new Dictionary<string, object>
                    { { "Percent", "99" }, { "Voltage", "12.1" }, { "Abnormal", "0" } } } } }
            };

            page.SetSnapshot(snapshot);
            page.SetMetrics(UiState.MetricsText(snapshot));

            Check(report, ref failures, page.CellCount == 32 && page.FilledCells >= 10,
                "monitor: hardware cells are built and filled from the snapshot");
            Check(report, ref failures, page.Value("MonCpuUsage") == "55%" &&
                page.Value("MonCpuTemp") == "81 °C" &&
                page.Value("MonCpuClock") == "4395 Mhz" &&
                page.Value("MonMemUsage") == "67%" &&
                page.Value("MonMemTotal") == "31.5 GB" &&
                page.Value("MonFanCpu") == "3654 RPM" &&
                page.Value("MonBatPower") == "外接电源" &&
                page.Value("MonBatVoltage") == "12.1 V" &&
                page.Value("MonBatState") == "正常",
                "monitor: hardware values carry localized units and states");
            Check(report, ref failures, page.Value("MonGpuUsage") == "—" && page.Value("MonIgpuUsage") == "—",
                "monitor: absent channels stay blank");
            Check(report, ref failures, !page.RawExpanded && (page.RawToggle.Content as string) == "展开",
                "monitor: the raw dump starts collapsed");
            page.RawToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, page.RawExpanded && (page.RawToggle.Content as string) == "收起",
                "monitor: the raw toggle expands the dump");
            page.RawToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, !page.RawExpanded,
                "monitor: the raw toggle collapses again");

            Dictionary<string, object> empty = Snapshot(true, true, "");
            page.SetSnapshot(empty);
            Check(report, ref failures, page.CellCount == 32 && page.FilledCells == 0,
                "monitor: a snapshot without metrics leaves every hardware cell blank");
        }

        private static void CatalogStateTest(StringBuilder report, ref int failures)
        {
            Dictionary<string, object> snapshot = Snapshot(true, true, "");
            snapshot["features"] = "WhisperMode,KeyWinLock,KeyFnLock,KeyOSD";
            snapshot["catalog"] = FakeCatalog();

            CatalogModel catalog = CatalogModel.Parse(snapshot);
            Check(report, ref failures, catalog.Present && catalog.ItemCount == 8 && catalog.TakenOverCount == 7,
                "catalog: groups and item counts parse");

            HashSet<string> features = CatalogModel.FeatureSet(snapshot);
            Check(report, ref failures, features.Count == 4 && features.Contains("WhisperMode") &&
                features.Contains("KeyWinLock") && features.Contains("KeyFnLock") &&
                features.Contains("KeyOSD"),
                "catalog: the feature string parses");
            Check(report, ref failures, catalog.GroupState("performance", features, true, true) == "ready" &&
                catalog.GroupState("fan", features, true, true) == "unsupported" &&
                catalog.GroupState("lighting", features, true, true) == "pending" &&
                catalog.GroupState("shortcuts", features, true, true) == "ready" &&
                catalog.GroupState("display", features, true, true) == "pending" &&
                catalog.GroupState("battery", features, true, true) == "pending",
                "catalog: group states follow takeover and feature support");

            MessageLog log = new MessageLog();
            ControlPage page = new ControlPage(log);
            page.SetCatalog(catalog, features, true, true);
            Check(report, ref failures, page.TileState("performance") == "ready" &&
                page.TileBadgeText(0) == "" &&
                page.TileState("fan") == "unsupported" &&
                page.TileBadgeText(1) == "设备不支持" &&
                page.TileState("lighting") == "pending" &&
                page.TileBadgeText(2) == "未接管" &&
                page.TileState("shortcuts") == "ready" &&
                page.TileBadgeText(3) == "" &&
                page.TileState("display") == "pending" &&
                page.TileState("battery") == "pending",
                "catalog: the six tiles render the takeover, unsupported and pending states");
            Check(report, ref failures, page.ReadyTileCount == 2 && page.UnsupportedTileCount == 1 &&
                page.PendingTileCount == 3 && page.UnknownTileCount == 0 &&
                page.CatalogItems == 8 && page.CatalogTakenOver == 7,
                "catalog: tile and catalog counts are exposed");

            ControlPage bare = new ControlPage(new MessageLog());
            bare.SetCatalog(CatalogModel.Parse(Snapshot(true, true, "")), features, true, true);
            Check(report, ref failures, bare.UnknownTileCount == 6 && bare.TileBadgeText(0) == "目录未知",
                "catalog: an absent directory renders every tile as unknown");

            ControlPage offline = new ControlPage(new MessageLog());
            offline.SetCatalog(catalog, features, false, true);
            Check(report, ref failures, offline.PendingTileCount == 6 && offline.UnknownTileCount == 0,
                "catalog: disconnected snapshots keep the last tile states");

            HashSet<string> noFeatures = new HashSet<string>(StringComparer.Ordinal);
            ControlPage unreadFeatures = new ControlPage(new MessageLog());
            unreadFeatures.SetCatalog(catalog, noFeatures, true, false);
            Check(report, ref failures, unreadFeatures.TileState("fan") == "unknown" &&
                unreadFeatures.TileState("shortcuts") == "ready" &&
                unreadFeatures.TileState("performance") == "ready" &&
                unreadFeatures.UnsupportedTileCount == 0 &&
                unreadFeatures.TileBadgeText(1) == "特性未知",
                "catalog: unread features render gated groups as unknown, not unsupported");
        }

        private static Dictionary<string, object> FakeCatalog()
        {
            List<object> groups = new List<object>();
            groups.Add(FakeCatalogGroup("performance", new object[]
            {
                FakeCatalogItem("profile", "", true),
                FakeCatalogItem("whisperMode", "WhisperMode", true)
            }));
            groups.Add(FakeCatalogGroup("fan", new object[]
            {
                FakeCatalogItem("fanPower", "FanPowerMode", true)
            }));
            groups.Add(FakeCatalogGroup("lighting", new object[]
            {
                FakeCatalogItem("chassisLed", "ChassisLed", false)
            }));
            groups.Add(FakeCatalogGroup("shortcuts", new object[]
            {
                FakeCatalogItem("keyWinLock", "KeyWinLock", true),
                FakeCatalogItem("keyFnLock", "KeyFnLock", true),
                FakeCatalogItem("keyTouchpadLock", "", true),
                FakeCatalogItem("keyOsd", "KeyOSD", true)
            }));
            groups.Add(FakeCatalogGroup("display", new object[0]));
            groups.Add(FakeCatalogGroup("battery", new object[0]));

            Dictionary<string, object> catalog = new Dictionary<string, object>();
            catalog["groups"] = groups;
            return catalog;
        }

        private static Dictionary<string, object> FakeLightingCatalog()
        {
            List<object> groups = new List<object>();
            groups.Add(FakeCatalogGroup("lighting", new object[]
            {
                FakeCatalogItem("keyboardLed", "KeyboardLedIndividualKeyControl", true),
                FakeCatalogItem("lightbarSingleColor", "LightbarSingleColor", true),
                FakeCatalogItem("lightbarMultiColor", "LightbarMultiColor", false)
            }));
            Dictionary<string, object> catalog = new Dictionary<string, object>();
            catalog["groups"] = groups;
            return catalog;
        }

        private static Dictionary<string, object> FakeCatalogGroup(string key, object[] items)
        {
            Dictionary<string, object> group = new Dictionary<string, object>();
            group["key"] = key;
            group["items"] = new List<object>(items);
            return group;
        }

        private static Dictionary<string, object> FakeCatalogItem(string id, string feature, bool takenOver)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["id"] = id;
            item["feature"] = feature;
            item["takenOver"] = takenOver;
            return item;
        }

        private static void SettingsPageTest(StringBuilder report, ref int failures)
        {
            List<CatalogItem> items = new List<CatalogItem>();
            items.Add(new CatalogItem("performance", "profile", "", true));
            items.Add(new CatalogItem("performance", "benchmarkMode", "", true));
            items.Add(new CatalogItem("performance", "passiveCooling", "", true));
            items.Add(new CatalogItem("performance", "whisperMode", "WhisperMode", true));
            items.Add(new CatalogItem("performance", "whisperFps", "WhisperMode", true));

            Dictionary<string, object> snapshot = Snapshot(true, true, "");
            snapshot["profile"] = "Balanced";
            snapshot["benchmarkMode"] = false;
            snapshot["benchmarkModeKnown"] = true;
            snapshot["passiveCooling"] = false;
            snapshot["passiveCoolingKnown"] = true;
            snapshot["whisperMode"] = "Off";
            snapshot["whisperFps"] = 0;
            HashSet<string> features = new HashSet<string>(StringComparer.Ordinal);
            features.Add("WhisperMode");

            SettingsPage page = new SettingsPage();
            List<KeyValuePair<string, string>> applied = new List<KeyValuePair<string, string>>();
            page.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { applied = writes; };
            page.Show("performance", "性能", "性能配置", items, snapshot, features, true);

            Check(report, ref failures, page.CurrentGroup == "performance" && page.RowCount == 5 &&
                page.RowLabel(0) == "狂暴模式" && page.RowLabel(1) == "性能配置" &&
                page.RowLabel(2) == "被动散热" &&
                page.RowLabel(3) == "NVIDIA Whisper Mode" &&
                page.RowLabel(4) == "目标最低帧率",
                "settings: performance rows follow the spec order");
            Check(report, ref failures, page.RowState(0) == "ready" && page.RowState(1) == "ready" &&
                page.RowState(4) == "locked" &&
                page.RowCurrent(0).IndexOf("关", StringComparison.Ordinal) >= 0 &&
                page.RowCurrent(1).IndexOf("平衡", StringComparison.Ordinal) >= 0,
                "settings: live values and support render");

            Check(report, ref failures, page.SelectValue("profile", "BatterySaver") &&
                page.PendingChanges().Count == 1 && page.PendingChanges()[0].Key == "profile" &&
                page.PendingChanges()[0].Value == "BatterySaver" && page.RowState(1) == "staged",
                "settings: a change is staged");
            Check(report, ref failures, page.SelectValue("benchmarkMode", "true") &&
                page.PendingChanges().Count == 2 && page.PendingChanges()[0].Key == "profile" &&
                page.PendingChanges()[1].Key == "benchmarkMode",
                "settings: staged changes keep the safe order");
            Check(report, ref failures, page.SelectValue("profile", "Balanced") &&
                page.PendingChanges().Count == 1 && page.PendingChanges()[0].Key == "benchmarkMode",
                "settings: selecting the live value removes the staged change");

            page.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, applied.Count == 1 && applied[0].Key == "benchmarkMode" &&
                applied[0].Value == "true",
                "settings: apply sends the pending changes");
            page.ApplyCompleted(1, 0, false, "");
            Check(report, ref failures, page.RowState(0) == "ready" && page.PendingChanges().Count == 0 &&
                page.ApplyButton.IsEnabled == false,
                "settings: completion clears the staged state");

            SettingsPage offline = new SettingsPage();
            offline.Show("performance", "性能", "性能配置", items, snapshot, features, true);
            bool stagedBeforeDrop = offline.SelectValue("profile", "BatterySaver");
            offline.Update(snapshot, items, features, false);
            Check(report, ref failures, stagedBeforeDrop && offline.RowState(3) == "locked" &&
                !offline.RowEnabled(3) && offline.ApplyButton.IsEnabled == false,
                "settings: a dropped connection locks every supported row and the apply button");
            offline.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, offline.PendingChanges().Count == 1 &&
                offline.PendingChanges()[0].Key == "profile",
                "settings: apply on a disconnected page keeps the staged change");

            SettingsPage whisperPage = new SettingsPage();
            whisperPage.Show("performance", "性能", "性能配置", items, snapshot, features, true);
            bool whisperStaged = whisperPage.SelectValue("whisperMode", "Balanced");
            List<KeyValuePair<string, string>> whisperChanges = whisperPage.PendingChanges();
            Check(report, ref failures, whisperStaged && whisperChanges.Count == 2 &&
                whisperChanges[0].Key == "whisperMode" && whisperChanges[0].Value == "Balanced" &&
                whisperChanges[1].Key == "whisperFps" && whisperChanges[1].Value == "60",
                "settings: enabling whisper pairs the fan level with a default frame target");
            Check(report, ref failures, whisperPage.RowEnabled(4),
                "settings: the frame target unlocks when whisper is enabled");

            Dictionary<string, object> whisperOn = Snapshot(true, true, "");
            whisperOn["benchmarkMode"] = false;
            whisperOn["benchmarkModeKnown"] = true;
            whisperOn["passiveCooling"] = false;
            whisperOn["passiveCoolingKnown"] = true;
            whisperOn["whisperMode"] = "Balanced";
            whisperOn["whisperFps"] = 45;
            SettingsPage whisperOnPage = new SettingsPage();
            whisperOnPage.Show("performance", "性能", "性能配置", items, whisperOn, features, true);
            Check(report, ref failures, whisperOnPage.RowState(0) == "locked" &&
                whisperOnPage.RowState(3) == "ready" && whisperOnPage.RowState(4) == "ready" &&
                whisperOnPage.RowLockNote(0).IndexOf("Whisper", StringComparison.Ordinal) >= 0,
                "settings: whisper blocks enabling benchmark mode");
            Check(report, ref failures, whisperOnPage.SelectValue("whisperMode", "Off") &&
                whisperOnPage.PendingChanges().Count == 1 &&
                whisperOnPage.PendingChanges()[0].Key == "whisperMode" &&
                whisperOnPage.PendingChanges()[0].Value == "Off",
                "settings: disabling whisper does not send a frame target");

            Dictionary<string, object> benchmarkOn = Snapshot(true, true, "");
            benchmarkOn["benchmarkMode"] = true;
            benchmarkOn["benchmarkModeKnown"] = true;
            benchmarkOn["passiveCooling"] = false;
            benchmarkOn["passiveCoolingKnown"] = true;
            benchmarkOn["whisperMode"] = "Off";
            benchmarkOn["whisperFps"] = 0;
            benchmarkOn["profile"] = "Balanced";
            SettingsPage benchmarkPage = new SettingsPage();
            benchmarkPage.Show("performance", "性能", "性能配置", items, benchmarkOn, features, true);
            Check(report, ref failures, benchmarkPage.RowState(0) == "ready" &&
                benchmarkPage.RowState(1) == "locked" && benchmarkPage.RowState(2) == "locked" &&
                benchmarkPage.RowState(3) == "locked" && benchmarkPage.RowState(4) == "locked" &&
                !benchmarkPage.SelectValue("profile", "BatterySaver"),
                "settings: benchmark mode locks every other performance control");

            SettingsPage stagedBench = new SettingsPage();
            stagedBench.Show("performance", "性能", "性能配置", items, snapshot, features, true);
            Check(report, ref failures, stagedBench.SelectValue("benchmarkMode", "true") &&
                stagedBench.RowState(0) == "staged" && stagedBench.RowEnabled(0) &&
                stagedBench.RowState(1) == "ready" && stagedBench.RowEnabled(1) &&
                stagedBench.RowState(2) == "locked" && !stagedBench.RowEnabled(2) &&
                stagedBench.RowLockNote(2) == "已暂存开启狂暴模式" &&
                stagedBench.RowState(3) == "locked" && !stagedBench.RowEnabled(3) &&
                stagedBench.RowLockNote(3) == "已暂存开启狂暴模式" &&
                stagedBench.RowState(4) == "locked" && !stagedBench.RowEnabled(4) &&
                stagedBench.RowLockNote(4) == "已暂存开启狂暴模式" &&
                !stagedBench.SelectValue("passiveCooling", "true") &&
                !stagedBench.SelectValue("whisperMode", "Balanced") &&
                !stagedBench.SelectValue("whisperFps", "45"),
                "settings: staging benchmark mode locks passiveCooling, whisperMode and whisperFps");
            Check(report, ref failures, stagedBench.SelectValue("profile", "BatterySaver") &&
                stagedBench.PendingChanges().Count == 2 &&
                stagedBench.PendingChanges()[0].Key == "profile" &&
                stagedBench.PendingChanges()[1].Key == "benchmarkMode",
                "settings: staging benchmark mode keeps profile editable and ordered before benchmarkMode");
            Check(report, ref failures, stagedBench.SelectValue("benchmarkMode", "false") &&
                stagedBench.PendingChanges().Count == 1 &&
                stagedBench.PendingChanges()[0].Key == "profile" &&
                stagedBench.RowState(2) == "ready" && stagedBench.RowEnabled(2) &&
                stagedBench.RowState(3) == "ready" && stagedBench.RowEnabled(3) &&
                stagedBench.RowState(4) == "locked" &&
                stagedBench.RowLockNote(4) == "启用 Whisper 后可调",
                "settings: reverting staged benchmark mode unlocks passiveCooling and whisperMode");

            SettingsPage extPassive = new SettingsPage();
            extPassive.Show("performance", "性能", "性能配置", items, snapshot, features, true);
            bool extPassiveStaged = extPassive.SelectValue("benchmarkMode", "true");
            Dictionary<string, object> passiveFlip = Snapshot(true, true, "");
            passiveFlip["profile"] = "Balanced";
            passiveFlip["benchmarkMode"] = false;
            passiveFlip["benchmarkModeKnown"] = true;
            passiveFlip["passiveCooling"] = true;
            passiveFlip["passiveCoolingKnown"] = true;
            passiveFlip["whisperMode"] = "Off";
            passiveFlip["whisperFps"] = 0;
            extPassive.Update(passiveFlip, items, features, true);
            Check(report, ref failures, extPassiveStaged &&
                extPassive.RowEnabled(0) && extPassive.RowState(0) == "staged" &&
                extPassive.RowNote(0).IndexOf("被动散热", StringComparison.Ordinal) >= 0 &&
                extPassive.RowState(2) == "locked" && extPassive.RowState(3) == "locked" &&
                extPassive.RowState(4) == "locked",
                "settings: external passiveCooling flip keeps staged benchmarkMode revertible with warning");
            Check(report, ref failures, extPassive.SelectValue("benchmarkMode", "false") &&
                extPassive.RowState(0) == "locked" && !extPassive.RowEnabled(0) &&
                extPassive.RowLockNote(0) == "请先关闭被动散热" &&
                extPassive.RowState(2) == "ready" && extPassive.RowState(3) == "ready",
                "settings: reverting benchmarkMode after passiveCooling flip locks benchmarkMode and unlocks conflicts");

            SettingsPage extWhisper = new SettingsPage();
            extWhisper.Show("performance", "性能", "性能配置", items, snapshot, features, true);
            bool extWhisperStaged = extWhisper.SelectValue("benchmarkMode", "true");
            Dictionary<string, object> whisperFlip = Snapshot(true, true, "");
            whisperFlip["profile"] = "Balanced";
            whisperFlip["benchmarkMode"] = false;
            whisperFlip["benchmarkModeKnown"] = true;
            whisperFlip["passiveCooling"] = false;
            whisperFlip["passiveCoolingKnown"] = true;
            whisperFlip["whisperMode"] = "Balanced";
            whisperFlip["whisperFps"] = 45;
            extWhisper.Update(whisperFlip, items, features, true);
            Check(report, ref failures, extWhisperStaged &&
                extWhisper.RowEnabled(0) && extWhisper.RowState(0) == "staged" &&
                extWhisper.RowNote(0).IndexOf("Whisper", StringComparison.Ordinal) >= 0 &&
                extWhisper.RowState(2) == "locked" && extWhisper.RowState(3) == "locked" &&
                extWhisper.RowState(4) == "locked",
                "settings: external whisperMode flip keeps staged benchmarkMode revertible with warning");
            Check(report, ref failures, extWhisper.SelectValue("benchmarkMode", "false") &&
                extWhisper.RowState(0) == "locked" && !extWhisper.RowEnabled(0) &&
                extWhisper.RowLockNote(0).IndexOf("Whisper", StringComparison.Ordinal) >= 0 &&
                extWhisper.RowState(3) == "ready" && extWhisper.RowState(4) == "ready",
                "settings: reverting benchmarkMode after whisperMode flip locks benchmarkMode and unlocks whisper rows");

            SettingsPage closeWhisperThenBench = new SettingsPage();
            closeWhisperThenBench.Show("performance", "性能", "性能配置", items, whisperOn, features, true);
            Check(report, ref failures, closeWhisperThenBench.SelectValue("whisperMode", "Off") &&
                closeWhisperThenBench.SelectValue("benchmarkMode", "true") &&
                closeWhisperThenBench.PendingChanges().Count == 2 &&
                closeWhisperThenBench.PendingChanges()[0].Key == "whisperMode" &&
                closeWhisperThenBench.PendingChanges()[0].Value == "Off" &&
                closeWhisperThenBench.PendingChanges()[1].Key == "benchmarkMode" &&
                closeWhisperThenBench.PendingChanges()[1].Value == "true" &&
                closeWhisperThenBench.RowState(3) == "locked" &&
                closeWhisperThenBench.RowState(4) == "locked" &&
                closeWhisperThenBench.RowEnabled(0),
                "settings: disabling live whisper then staging benchmarkMode keeps safe order and locks whisper");
            Check(report, ref failures, closeWhisperThenBench.SelectValue("benchmarkMode", "false") &&
                closeWhisperThenBench.RowState(3) == "staged" &&
                closeWhisperThenBench.RowEnabled(3) &&
                closeWhisperThenBench.PendingChanges().Count == 1 &&
                closeWhisperThenBench.PendingChanges()[0].Key == "whisperMode" &&
                closeWhisperThenBench.PendingChanges()[0].Value == "Off",
                "settings: reverting benchmarkMode unlocks whisperMode and preserves its staged Off value");

            Check(report, ref failures, benchmarkPage.SelectValue("benchmarkMode", "false") &&
                benchmarkPage.RowState(0) == "staged" &&
                benchmarkPage.RowState(1) == "locked" && benchmarkPage.RowLockNote(1) == "狂暴模式已开启" &&
                benchmarkPage.RowState(2) == "locked" && benchmarkPage.RowLockNote(2) == "狂暴模式已开启" &&
                benchmarkPage.RowState(3) == "locked" && benchmarkPage.RowLockNote(3) == "狂暴模式已开启" &&
                benchmarkPage.RowState(4) == "locked" && benchmarkPage.RowLockNote(4) == "狂暴模式已开启" &&
                benchmarkPage.SelectValue("benchmarkMode", "true") &&
                benchmarkPage.PendingChanges().Count == 0,
                "settings: staging benchmarkMode off keeps other performance controls locked until applied");

            HashSet<string> noFeatures = new HashSet<string>(StringComparer.Ordinal);
            SettingsPage unsupported = new SettingsPage();
            unsupported.Show("performance", "性能", "性能配置", items, snapshot, noFeatures, true);
            Check(report, ref failures, unsupported.RowState(3) == "unsupported" &&
                unsupported.RowState(4) == "unsupported" &&
                !unsupported.SelectValue("whisperMode", "Quiet"),
                "settings: an unsupported item is disabled");

            Dictionary<string, object> unknown = Snapshot(true, true, "");
            SettingsPage unknownPage = new SettingsPage();
            unknownPage.Show("performance", "性能", "性能配置", items, unknown, features, true);
            Check(report, ref failures, unknownPage.RowState(1) == "unknown" &&
                !unknownPage.SelectValue("profile", "BatterySaver"),
                "settings: unknown live values are disabled");

            List<CatalogItem> batteryItems = new List<CatalogItem>();
            batteryItems.Add(new CatalogItem("battery", "batteryMode", "", true));
            batteryItems.Add(new CatalogItem("battery", "batteryChargeLimit", "BatteryChargeLimit", true));
            Dictionary<string, object> batterySnapshot = Snapshot(true, true, "");
            batterySnapshot["batteryMode"] = "AcMode";
            batterySnapshot["batteryCharge"] = 90;
            HashSet<string> batteryFeatures = new HashSet<string>(StringComparer.Ordinal);
            batteryFeatures.Add("BatteryChargeLimit");
            SettingsPage battery = new SettingsPage();
            battery.Show("battery", "电池", "充电上限", batteryItems, batterySnapshot, batteryFeatures, true);
            Check(report, ref failures, battery.RowCount == 2 && battery.RowLabel(0) == "充电上限" &&
                battery.RowLabel(1) == "自定义充电上限" && battery.RowState(1) == "locked" &&
                battery.RowLockNote(1) == "选择「自定义」后可调" && battery.RowCurrent(1) == "存档：90%" &&
                !battery.SelectValue("batteryChargeLimit", "90"),
                "settings: the custom charge limit is locked outside custom mode");
            Check(report, ref failures, battery.SelectValue("batteryMode", "Custom") &&
                battery.PendingChanges().Count == 1 &&
                battery.PendingChanges()[0].Key == "batteryMode" &&
                battery.PendingChanges()[0].Value == "Custom",
                "settings: custom mode keeps a stored limit that already matches");
            Check(report, ref failures, battery.SelectValue("batteryMode", "AcMode") &&
                battery.PendingChanges().Count == 0 &&
                battery.RowState(1) == "locked",
                "settings: leaving custom mode drops the custom limit");
            battery.SelectValue("batteryMode", "Custom");
            Check(report, ref failures, !battery.SelectValue("batteryChargeLimit", "60"),
                "settings: the custom charge limit offers only 70, 80 and 90");
            Check(report, ref failures, battery.SelectValue("batteryChargeLimit", "70") &&
                battery.PendingChanges().Count == 2 &&
                battery.PendingChanges()[1].Value == "70",
                "settings: custom mode stages the selected charge limit");

            Dictionary<string, object> rememberedSnapshot = Snapshot(true, true, "");
            rememberedSnapshot["batteryMode"] = "Custom";
            rememberedSnapshot["batteryCharge"] = 90;
            SettingsPage remembered = new SettingsPage();
            remembered.Show("battery", "电池", "充电上限", batteryItems, rememberedSnapshot, batteryFeatures, true);
            Check(report, ref failures, remembered.SelectValue("batteryChargeLimit", "80") &&
                remembered.SelectValue("batteryMode", "AcMode") &&
                remembered.SelectValue("batteryMode", "Custom") &&
                remembered.PendingChanges().Count == 1 &&
                remembered.PendingChanges()[0].Key == "batteryChargeLimit" &&
                remembered.PendingChanges()[0].Value == "80",
                "settings: the last custom limit survives a preset round trip");

            Dictionary<string, object> nonPresetSnapshot = Snapshot(true, true, "");
            nonPresetSnapshot["batteryMode"] = "AcMode";
            nonPresetSnapshot["batteryCharge"] = 60;
            SettingsPage nonPreset = new SettingsPage();
            nonPreset.Show("battery", "电池", "充电上限", batteryItems, nonPresetSnapshot, batteryFeatures, true);
            Check(report, ref failures, nonPreset.SelectValue("batteryMode", "Custom") &&
                nonPreset.PendingChanges().Count == 1 &&
                nonPreset.PendingChanges()[0].Key == "batteryMode" &&
                nonPreset.RowCurrent(1) == "存档：60%",
                "settings: custom mode keeps a non-preset stored limit instead of staging 80");
        }

        private static void ShortcutsPageTest(StringBuilder report, ref int failures)
        {
            List<CatalogItem> items = new List<CatalogItem>();
            items.Add(new CatalogItem("shortcuts", "keyWinLock", "KeyWinLock", true));
            items.Add(new CatalogItem("shortcuts", "keyFnLock", "KeyFnLock", true));
            items.Add(new CatalogItem("shortcuts", "keyTouchpadLock", "", true));
            items.Add(new CatalogItem("shortcuts", "keyOsd", "KeyOSD", true));

            Dictionary<string, object> snapshot = Snapshot(true, true, "");
            snapshot["keyWinLock"] = true;
            snapshot["keyWinLockKnown"] = true;
            snapshot["keyFnLock"] = false;
            snapshot["keyFnLockKnown"] = true;
            snapshot["keyTouchpadLock"] = false;
            snapshot["keyTouchpadLockKnown"] = true;
            snapshot["keyOsd"] = false;
            snapshot["keyOsdKnown"] = true;

            HashSet<string> features = new HashSet<string>(StringComparer.Ordinal);
            features.Add("KeyWinLock");
            features.Add("KeyFnLock");
            features.Add("KeyOSD");

            SettingsPage page = new SettingsPage();
            page.Show("shortcuts", "快捷开关", "键锁与屏显提示", items, snapshot, features, true);
            // The numpad row reads the real system toggle, so its current value is not asserted.
            Check(report, ref failures, page.CurrentGroup == "shortcuts" && page.RowCount == 9 &&
                page.RowLabel(0) == "Windows 键" && page.RowLabel(1) == "Fn 锁定" &&
                page.RowLabel(2) == "数字键盘" && page.RowLabel(3) == "触控板切换键" &&
                page.RowLabel(4) == "屏显提示（OSD）" &&
                page.RowLabel(5) == "全屏时显示OSD" && page.RowLabel(6) == "全局快捷键" &&
                page.RowLabel(7) == "切换档位快捷键" &&
                page.RowLabel(8) == "狂暴模式快捷键" &&
                page.RowState(0) == "ready" && page.RowState(1) == "ready" && page.RowState(2) == "ready" &&
                page.RowState(3) == "ready" && page.RowState(4) == "ready" &&
                page.RowState(5) == "ready" && page.RowState(6) == "ready" &&
                page.RowState(7) == "ready" && page.RowState(8) == "ready" &&
                page.RowCurrent(0) == "当前：关" && page.RowCurrent(1) == "当前：关" &&
                page.RowCurrent(3) == "当前：开" && page.RowCurrent(4) == "当前：关",
                "shortcuts: touchpad toggle key sits under numpad and the switches render live state");

            Check(report, ref failures, page.SelectValue("keyWinLock", "true") &&
                page.SelectValue("keyTouchpadLock", "false") &&
                page.SelectValue("keyFnLock", "true") &&
                page.SelectValue("keyOsd", "true") &&
                page.PendingChanges().Count == 4 &&
                page.PendingChanges()[0].Key == "keyWinLock" &&
                page.PendingChanges()[0].Value == "false" &&
                page.PendingChanges()[1].Key == "keyTouchpadLock" &&
                page.PendingChanges()[1].Value == "true" &&
                page.PendingChanges()[2].Key == "keyFnLock" &&
                page.PendingChanges()[2].Value == "true" &&
                page.PendingChanges()[3].Key == "keyOsd" &&
                page.PendingChanges()[3].Value == "true" &&
                page.ApplyButton.IsEnabled,
                "shortcuts: staged switches keep the fixed order and invert the enable-switch writes");

            Check(report, ref failures, SystemNumLock.NeedsPress(false, true)
                && SystemNumLock.NeedsPress(true, false)
                && !SystemNumLock.NeedsPress(true, true)
                && !SystemNumLock.NeedsPress(false, false),
                "shortcuts: the numpad press is only needed when the toggle differs from the target");

            // Stage the opposite of the live value: staging something equal to live is cleared.
            string numLockTarget = SystemNumLock.IsOn() ? "false" : "true";
            Check(report, ref failures, page.SelectValue("numLock", numLockTarget) &&
                page.StagedNumLockPreference() == numLockTarget &&
                page.PendingChanges().Count == 4 &&
                page.ApplyButton.IsEnabled,
                "shortcuts: the numpad preference stages locally without a Core write");
            Check(report, ref failures, page.RowSelected(2) == numLockTarget,
                "shortcuts: the numpad row renders the staged value before applying");

            string fullscreenTarget = SettingsPage.ReadFullscreenFlag() ? "false" : "true";
            Check(report, ref failures, page.SelectValue("osdFullscreen", fullscreenTarget) &&
                page.StagedFullscreenPreference() == fullscreenTarget &&
                page.PendingChanges().Count == 4 &&
                page.ApplyButton.IsEnabled,
                "shortcuts: the fullscreen preference stages locally without a Core write");

            string hotkeyToggleTarget = MainWindow.ReadHotkeyFlag() ? "false" : "true";
            string bindingTarget = SettingsPage.ReadHotkeyBinding("hotkeyProfileNext") == "Ctrl+Shift+Alt+J"
                ? "Ctrl+Shift+Alt+H" : "Ctrl+Shift+Alt+J";
            Check(report, ref failures, page.SelectValue("hotkeyEnabled", hotkeyToggleTarget) &&
                page.SelectValue("hotkeyProfileNext", bindingTarget) &&
                page.HasStagedHotkeys() &&
                page.PendingChanges().Count == 4 &&
                page.ApplyButton.IsEnabled,
                "shortcuts: hotkey preferences stage locally without a Core write");
            Check(report, ref failures, !page.SelectValue("hotkeyProfileNext", "K") &&
                !page.SelectValue("hotkeyBenchmark", "Ctrl+K+L") &&
                !page.SelectValue("profileNext", "false"),
                "shortcuts: a bare key, two keys or a non-trigger command value is refused");
            Check(report, ref failures, ControlSpec.CanonicalValue("profileNext", "true") == "true"
                && ControlSpec.CanonicalValue("benchmarkToggle", "true") == "true"
                && ControlSpec.CanonicalValue("profileNext", "false") == null,
                "shortcuts: the hotkey command items canonicalize to a trigger for the write sequence");
            Check(report, ref failures, ControlSpec.Find("keyTouchpadLock") != null
                && ControlSpec.CanonicalValue("keyTouchpadLock", "true") == "true"
                && ControlSpec.CanonicalValue("keyTouchpadLock", "false") == "false"
                && ControlSpec.CanonicalValue("keyTouchpadLock", "on") == null,
                "shortcuts: the touchpad toggle key item canonicalizes as a bool lock");

            Dictionary<string, object> unread = Snapshot(true, true, "");
            SettingsPage unreadPage = new SettingsPage();
            unreadPage.Show("shortcuts", "快捷开关", "键锁与屏显提示", items, unread, features, true);
            Check(report, ref failures, unreadPage.RowCount == 9 &&
                unreadPage.RowState(0) == "unknown" && unreadPage.RowState(1) == "unknown" &&
                unreadPage.RowState(2) == "ready" && unreadPage.RowState(3) == "unknown" &&
                unreadPage.RowState(4) == "unknown" && unreadPage.RowState(5) == "ready" &&
                unreadPage.RowState(6) == "ready" && unreadPage.RowState(7) == "ready" &&
                unreadPage.RowState(8) == "ready" &&
                !unreadPage.RowEnabled(0) && !unreadPage.RowEnabled(1) && !unreadPage.RowEnabled(3) &&
                !unreadPage.RowEnabled(4) &&
                unreadPage.RowEnabled(2) &&
                !unreadPage.SelectValue("keyWinLock", "true") &&
                !unreadPage.SelectValue("keyOsd", "true") &&
                unreadPage.PendingChanges().Count == 0,
                "shortcuts: an unread key state stays unknown and read-only, the local numpad does not");

            HashSet<string> noFeatures = new HashSet<string>(StringComparer.Ordinal);
            SettingsPage unsupported = new SettingsPage();
            unsupported.Show("shortcuts", "快捷开关", "键锁与屏显提示", items, snapshot, noFeatures, true);
            Check(report, ref failures, unsupported.RowCount == 9 &&
                unsupported.RowState(0) == "unsupported" && unsupported.RowState(1) == "unsupported" &&
                unsupported.RowState(2) == "ready" && unsupported.RowState(3) == "ready" &&
                unsupported.RowState(4) == "unsupported" && unsupported.RowState(5) == "ready" &&
                unsupported.RowState(6) == "ready" && unsupported.RowState(7) == "ready" &&
                unsupported.RowState(8) == "ready" &&
                !unsupported.RowEnabled(0) && !unsupported.RowEnabled(1) && !unsupported.RowEnabled(4) &&
                unsupported.RowEnabled(2) && unsupported.RowEnabled(3) &&
                !unsupported.SelectValue("keyFnLock", "true") &&
                !unsupported.SelectValue("keyOsd", "true") &&
                unsupported.PendingChanges().Count == 0,
                "shortcuts: a missing key lock feature is unsupported and read-only");

            SettingsPage disconnected = new SettingsPage();
            disconnected.Show("shortcuts", "快捷开关", "键锁与屏显提示", items, snapshot, features, false);
            Check(report, ref failures, disconnected.RowCount == 9 &&
                disconnected.RowState(2) == "locked" && !disconnected.RowEnabled(2) &&
                disconnected.RowState(3) == "locked" && !disconnected.RowEnabled(3) &&
                disconnected.RowState(4) == "locked" && !disconnected.RowEnabled(4) &&
                disconnected.RowState(5) == "locked" && !disconnected.RowEnabled(5) &&
                disconnected.RowState(6) == "locked" && !disconnected.RowEnabled(6) &&
                disconnected.RowState(7) == "locked" && !disconnected.RowEnabled(7) &&
                disconnected.RowState(8) == "locked" && !disconnected.RowEnabled(8) &&
                !disconnected.SelectValue("numLock", "true") &&
                !disconnected.SelectValue("keyOsd", "true") &&
                !disconnected.SelectValue("hotkeyProfileNext", "Ctrl+Shift+Alt+J") &&
                disconnected.PendingChanges().Count == 0,
                "shortcuts: a disconnect locks the OSD switch and every local preference");

            object originalFullscreenRaw = null;
            using (Microsoft.Win32.RegistryKey key =
                Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
            {
                if (key != null) originalFullscreenRaw = key.GetValue("OsdShowInFullscreen");
            }
            try
            {
                // The apply path writes the real hive, so the user's flag is restored below.
                typeof(SettingsPage).GetMethod("Apply",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(page, null);
                page.ApplyFullscreenPreference();
                page.ApplyCompleted(0, 0, false, "");
                Check(report, ref failures, SettingsPage.ReadFullscreenFlag() == (fullscreenTarget == "true") &&
                    page.RowCurrent(5) == (fullscreenTarget == "true" ? "当前：开" : "当前：关") &&
                    page.StagedFullscreenPreference().Length == 0,
                    "shortcuts: applying writes the fullscreen preference and clears its staging");
                // The numpad row reads a system toggle that reacts to the injected key off-frame,
                // so completion must not snap it back to a read that has not caught up yet.
                Check(report, ref failures, page.RowSelected(2) == numLockTarget &&
                    page.StagedNumLockPreference().Length == 0,
                    "shortcuts: a completed apply keeps the numpad row on the requested value");
                string numLockLive = SystemNumLock.IsOn() ? "true" : "false";
                Check(report, ref failures, page.SelectValue("numLock", numLockLive) &&
                    page.RowSelected(2) == numLockLive,
                    "shortcuts: reselecting the numpad live value hands the row back to the toggle read");
            }
            finally
            {
                using (Microsoft.Win32.RegistryKey key =
                    Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NUCFix", true))
                {
                    if (key != null)
                    {
                        RestoreRegValue(key, "OsdShowInFullscreen", originalFullscreenRaw);
                        if (key.ValueCount == 0 && key.SubKeyCount == 0)
                            Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\NUCFix");
                    }
                }
            }

            // Clearing a hotkey is a real preference: the capture stages "off", apply writes a
            // present-but-empty REG_SZ, and the read side reports it as not listening. The user's
            // binding is restored in finally, like the fullscreen flag above.
            string bindingName = "HotkeyBenchmark";
            object originalBinding = null;
            using (Microsoft.Win32.RegistryKey key =
                Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
            {
                originalBinding = key == null ? null : key.GetValue(bindingName);
            }
            try
            {
                using (Microsoft.Win32.RegistryKey key =
                    Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
                {
                    key.SetValue(bindingName, "Ctrl+Shift+Alt+J", Microsoft.Win32.RegistryValueKind.String);
                }
                SettingsPage cleared = new SettingsPage();
                cleared.Show("shortcuts", "快捷开关", "键锁与屏显提示", items, snapshot, features, true);
                typeof(SettingsPage).GetMethod("OnHotkeyCaptured",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(cleared, new object[] { "hotkeyBenchmark", "" });
                Check(report, ref failures,
                    cleared.RowState(8) == "staged" && cleared.RowSelected(8) == HotkeySpec.Off &&
                    cleared.HasStagedHotkeys() && cleared.ApplyButton.IsEnabled,
                    "shortcuts: clearing a hotkey stages an explicit off and lights apply");
                Check(report, ref failures,
                    ControlSpec.CanonicalValue("hotkeyProfileNext", "") == null &&
                    ControlSpec.CanonicalValue("hotkeyProfileNext", HotkeySpec.Off) == HotkeySpec.Off &&
                    ControlSpec.HotkeyProfileNextSpec.Labeler(HotkeySpec.Off) == "未设置" &&
                    HotkeySpec.Normalize(HotkeySpec.Off) == null,
                    "shortcuts: the off sentinel is stageable but never parses as a binding");

                typeof(SettingsPage).GetMethod("Apply",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(cleared, null);
                cleared.ApplyHotkeyPreferences();
                cleared.ApplyCompleted(0, 0, false, "");
                Check(report, ref failures,
                    SettingsPage.ReadHotkeyBinding("hotkeyBenchmark") == HotkeySpec.Off &&
                    cleared.RowCurrent(8) == "当前：未设置" && cleared.RowState(8) == "ready",
                    "shortcuts: applying a cleared hotkey writes an empty value and reads back off");
                Check(report, ref failures,
                    cleared.SelectValue("hotkeyBenchmark", HotkeySpec.Off) &&
                    !cleared.ApplyButton.IsEnabled,
                    "shortcuts: clearing an already cleared hotkey stages nothing");
            }
            finally
            {
                using (Microsoft.Win32.RegistryKey key =
                    Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
                {
                    if (originalBinding == null) key.DeleteValue(bindingName, false);
                    else key.SetValue(bindingName, originalBinding);
                    if (key.ValueCount == 0)
                        Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\NUCFix");
                }
            }

            Check(report, ref failures, ControlSpec.CanonicalValue("keyWinLock", "True") == "true" &&
                ControlSpec.CanonicalValue("keyFnLock", "FALSE") == "false" &&
                ControlSpec.CanonicalValue("numLock", "TRUE") == "true" &&
                ControlSpec.CanonicalValue("numLock", "1") == null &&
                ControlSpec.CanonicalValue("keyOsd", "TRUE") == "true" &&
                ControlSpec.CanonicalValue("keyOsd", "1") == null &&
                ControlSpec.CanonicalValue("keyWinLock", "maybe") == null,
                "shortcuts: key lock values canonicalize as booleans");

            Check(report, ref failures, UiState.ItemText("keyOsd") == "屏显提示（OSD）" &&
                UiState.ItemValueText("keyOsd", "true") == "开" &&
                UiState.ItemValueText("keyOsd", "false") == "关" &&
                UiState.ItemText("numLock") == "数字键盘" &&
                UiState.ItemValueText("numLock", "true") == "开" &&
                UiState.ItemValueText("numLock", "false") == "关",
                "shortcuts: the OSD switch and the numpad are labelled like the other booleans");

            // Regression (batch 03 item 1): pure-local apply uses _pending* after _staged.Clear(),
            // and a rejected mixed write discards local preferences instead of leaking them.
            string localRunPath = @"Software\NUCFix.SelfTest." + Guid.NewGuid().ToString("N");
            string localDumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            object origFsRaw = null;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
            {
                if (key != null) origFsRaw = key.GetValue("OsdShowInFullscreen");
            }
            bool origNumLockState = SystemNumLock.IsOn();
            bool origFsFlag = SettingsPage.ReadFullscreenFlag();
            try
            {
                MainWindow localWin = new MainWindow("NUCFix.UiSelftest.Unused", 1000, localDumpPath, false);
                localWin.OsdRuntime = new OsdAutostart(localRunPath,
                    Path.Combine(Path.GetTempPath(), "NUCFix.Osd.Absent.exe"));
                Dictionary<string, object> localSnap = Snapshot(true, true, "");
                localSnap["features"] = "KeyWinLock,KeyFnLock,KeyOSD";
                localSnap["catalog"] = FakeCatalog();
                localSnap["keyWinLock"] = true;
                localSnap["keyWinLockKnown"] = true;
                localSnap["keyFnLock"] = false;
                localSnap["keyFnLockKnown"] = true;
                localSnap["keyTouchpadLock"] = false;
                localSnap["keyTouchpadLockKnown"] = true;
                localSnap["keyOsd"] = false;
                localSnap["keyOsdKnown"] = true;
                CallWindow(localWin, "OnSnapshot", localSnap, false, false);
                CallWindow(localWin, "OpenTile", "shortcuts");
                SettingsPage liveShortcuts = (SettingsPage)typeof(MainWindow)
                    .GetField("_settingsPageStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(localWin);
                MethodInfo applyMethod = typeof(SettingsPage).GetMethod("Apply",
                    BindingFlags.NonPublic | BindingFlags.Instance);

                string fsTarget = origFsFlag ? "false" : "true";
                liveShortcuts.SelectValue("osdFullscreen", fsTarget);
                applyMethod.Invoke(liveShortcuts, null);
                Dictionary<string, object> localDump = ReadDump(localDumpPath);
                Check(report, ref failures,
                    SettingsPage.ReadFullscreenFlag() == (fsTarget == "true") &&
                    !liveShortcuts.HasPendingFullscreen() &&
                    UiState.GetString(localDump, "lastMessage") == "本地偏好已应用" &&
                    UiState.GetString(localDump, "lastMessageLevel") == "Ok",
                    "shortcuts: applying only osdFullscreen succeeds without a false empty-write error");

                SettingsPage pendingNumLockPage = new SettingsPage();
                pendingNumLockPage.Show("shortcuts", "快捷开关", "键锁与屏显提示", items, snapshot, features, true);
                string nlTarget = origNumLockState ? "false" : "true";
                pendingNumLockPage.SelectValue("numLock", nlTarget);
                applyMethod.Invoke(pendingNumLockPage, null);
                Check(report, ref failures,
                    pendingNumLockPage.StagedNumLockPreference().Length == 0 &&
                    pendingNumLockPage.HasPendingNumLock(),
                    "shortcuts: Apply keeps HasPendingNumLock true after clearing _staged");
                pendingNumLockPage.DiscardPendingLocalPreferences();
                pendingNumLockPage.ApplyCompleted(0, 0, true, "busy");
                Check(report, ref failures,
                    !pendingNumLockPage.HasPendingNumLock() &&
                    pendingNumLockPage.RowSelected(2) == (origNumLockState ? "true" : "false"),
                    "shortcuts: discarding pending numLock clears its unapplied display state");

                bool afterFs = SettingsPage.ReadFullscreenFlag();
                string rejectFsTarget = afterFs ? "false" : "true";
                liveShortcuts.SelectValue("numLock", nlTarget);
                liveShortcuts.SelectValue("osdFullscreen", rejectFsTarget);
                liveShortcuts.SelectValue("keyOsd", "true");
                FieldInfo writeActiveField = typeof(MainWindow).GetField("_writeActive",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                writeActiveField.SetValue(localWin, true);
                try
                {
                    applyMethod.Invoke(liveShortcuts, null);
                }
                finally
                {
                    writeActiveField.SetValue(localWin, false);
                }
                Dictionary<string, object> rejectDump = ReadDump(localDumpPath);
                Check(report, ref failures,
                    SettingsPage.ReadFullscreenFlag() == afterFs &&
                    SystemNumLock.IsOn() == origNumLockState &&
                    !liveShortcuts.HasPendingNumLock() &&
                    !liveShortcuts.HasPendingFullscreen() &&
                    !liveShortcuts.HasPendingHotkeys() &&
                    liveShortcuts.RowSelected(2) == (origNumLockState ? "true" : "false") &&
                    UiState.GetString(rejectDump, "lastMessageLevel") == "Error" &&
                    UiState.GetString(rejectDump, "lastMessage").IndexOf("已有写入正在进行", StringComparison.Ordinal) >= 0,
                    "shortcuts: rejected mixed apply discards local preferences instead of leaking writes");
            }
            finally
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\NUCFix", true))
                {
                    if (key != null)
                    {
                        RestoreRegValue(key, "OsdShowInFullscreen", origFsRaw);
                        if (key.ValueCount == 0 && key.SubKeyCount == 0)
                            Registry.CurrentUser.DeleteSubKey(@"Software\NUCFix");
                    }
                }
                try { Registry.CurrentUser.DeleteSubKeyTree(localRunPath, false); } catch { }
                try { File.Delete(localDumpPath); } catch { }
            }

            // Regression (batch 03 item 3): rejected hotkey capture restores the effective binding
            // and retains its red row error across snapshot updates until replaced/cleared/applied.
            string hkBenchName = "HotkeyBenchmark";
            object origBenchRaw = null;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
            {
                origBenchRaw = key == null ? null : key.GetValue(hkBenchName);
            }
            try
            {
                SettingsPage hkPage = new SettingsPage();
                hkPage.Show("shortcuts", "快捷开关", "键锁与屏显提示", items, snapshot, features, true);
                System.Collections.IList hkRows = (System.Collections.IList)typeof(SettingsPage)
                    .GetField("_rows", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(hkPage);
                object profileRow = hkRows[7];
                Type rowType = profileRow.GetType();
                HotkeyBox profileBox = (HotkeyBox)rowType.GetField("Hotkey").GetValue(profileRow);
                TextBlock profileNote = (TextBlock)rowType.GetField("Note").GetValue(profileRow);
                string profileLive = (string)rowType.GetField("Live").GetValue(profileRow);
                string profileExpected = ControlSpec.HotkeyProfileNextSpec.Labeler(profileLive);
                MethodInfo captureMethod = typeof(SettingsPage).GetMethod("OnHotkeyCaptured",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                MethodInfo hkApplyMethod = typeof(SettingsPage).GetMethod("Apply",
                    BindingFlags.NonPublic | BindingFlags.Instance);

                profileBox.Binding = "Win+L";
                captureMethod.Invoke(hkPage, new object[] { "hotkeyProfileNext", "Win+L" });
                Check(report, ref failures,
                    profileBox.Binding == profileExpected &&
                    profileNote.Text == "该组合被系统保留" &&
                    ReferenceEquals(profileNote.Foreground, Theme.Red) &&
                    profileNote.Visibility == Visibility.Visible,
                    "shortcuts: reserved hotkey capture restores binding and shows red error");

                hkPage.Update(snapshot, items, features, true);
                Check(report, ref failures,
                    profileBox.Binding == profileExpected &&
                    profileNote.Text == "该组合被系统保留" &&
                    ReferenceEquals(profileNote.Foreground, Theme.Red) &&
                    profileNote.Visibility == Visibility.Visible,
                    "shortcuts: snapshot update preserves rejected hotkey error and restored binding");

                string benchLive = (string)rowType.GetField("Live").GetValue(hkRows[8]);
                string stageTarget = "Ctrl+Shift+Alt+H";
                if (stageTarget == profileLive || stageTarget == benchLive) stageTarget = "Ctrl+Shift+Alt+G";
                if (stageTarget == profileLive || stageTarget == benchLive) stageTarget = "Ctrl+Shift+Alt+F";
                Check(report, ref failures, hkPage.SelectValue("hotkeyProfileNext", stageTarget) &&
                    profileNote.Text == "待应用：" + stageTarget &&
                    ReferenceEquals(profileNote.Foreground, Theme.Amber),
                    "shortcuts: valid selection clears rejected hotkey error and shows staged note");

                if (benchLive != HotkeySpec.Off)
                {
                    profileBox.Binding = benchLive;
                    captureMethod.Invoke(hkPage, new object[] { "hotkeyProfileNext", benchLive });
                    Check(report, ref failures,
                        profileBox.Binding == stageTarget &&
                        profileNote.Text == "与另一个快捷键冲突" &&
                        ReferenceEquals(profileNote.Foreground, Theme.Red) &&
                        profileNote.Visibility == Visibility.Visible,
                        "shortcuts: conflicting hotkey restores staged value and prioritizes red error");
                    hkPage.Update(snapshot, items, features, true);
                    Check(report, ref failures,
                        profileBox.Binding == stageTarget &&
                        profileNote.Text == "与另一个快捷键冲突" &&
                        ReferenceEquals(profileNote.Foreground, Theme.Red),
                        "shortcuts: snapshot update preserves internal hotkey conflict error");
                }

                captureMethod.Invoke(hkPage, new object[] { "hotkeyProfileNext", "" });
                Check(report, ref failures,
                    profileBox.Binding == "未设置" &&
                    profileNote.Text == "待应用：未设置" &&
                    ReferenceEquals(profileNote.Foreground, Theme.Amber),
                    "shortcuts: clearing hotkey clears the rejected error");

                profileBox.Binding = "Win+L";
                captureMethod.Invoke(hkPage, new object[] { "hotkeyProfileNext", "Win+L" });
                hkApplyMethod.Invoke(hkPage, null);
                Check(report, ref failures,
                    (string)rowType.GetField("HotkeyError").GetValue(profileRow) == "",
                    "shortcuts: Apply clears rejected hotkey error");

                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
                {
                    key.SetValue(hkBenchName, "", RegistryValueKind.String);
                }
                SettingsPage offHkPage = new SettingsPage();
                offHkPage.Show("shortcuts", "快捷开关", "键锁与屏显提示", items, snapshot, features, true);
                System.Collections.IList offRows = (System.Collections.IList)typeof(SettingsPage)
                    .GetField("_rows", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(offHkPage);
                HotkeyBox offBenchBox = (HotkeyBox)rowType.GetField("Hotkey").GetValue(offRows[8]);
                offBenchBox.Binding = "";
                captureMethod.Invoke(offHkPage, new object[] { "hotkeyBenchmark", "" });
                Check(report, ref failures, offBenchBox.Binding == "未设置",
                    "shortcuts: clearing an already-off hotkey restores the unset label");
            }
            finally
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
                {
                    if (origBenchRaw == null) key.DeleteValue(hkBenchName, false);
                    else key.SetValue(hkBenchName, origBenchRaw);
                    if (key.ValueCount == 0)
                        Registry.CurrentUser.DeleteSubKey(@"Software\NUCFix");
                }
            }
        }

        private static void OsdAutostartTest(StringBuilder report, ref int failures)
        {
            string runPath = @"Software\NUCFix.SelfTest." + Guid.NewGuid().ToString("N");
            string exePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NUCFix.Osd.exe");
            OsdAutostart runtime = new OsdAutostart(runPath, exePath);

            try
            {
                Check(report, ref failures, !runtime.RunKeyPresent && !runtime.ProcessRunning,
                    "osd autostart: a fresh run key holds no value");

                string error;
                bool enabled = runtime.Enable(out error);
                Check(report, ref failures, enabled && error.Length == 0 && runtime.RunKeyPresent,
                    "osd autostart: enabling writes the conditional run value");

                bool again = runtime.Enable(out error);
                Check(report, ref failures, again && runtime.RunKeyPresent,
                    "osd autostart: enabling twice does not start a second renderer");

                bool disabled = runtime.Disable(out error);
                Check(report, ref failures, disabled && error.Length == 0 &&
                    !runtime.RunKeyPresent && !runtime.ProcessRunning,
                    "osd autostart: disabling removes the value and ends the renderer");

                bool twice = runtime.Disable(out error);
                Check(report, ref failures, twice && !runtime.RunKeyPresent,
                    "osd autostart: disabling an already-off feature is a no-op");

                OsdAutostart missing = new OsdAutostart(runPath,
                    Path.Combine(Path.GetTempPath(), "NUCFix.Osd.Absent.exe"));
                string missingError;
                Check(report, ref failures, !missing.Enable(out missingError) &&
                    missingError == "osd executable not found" && !missing.RunKeyPresent,
                    "osd autostart: a missing executable never creates a broken run value");
            }
            finally
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(runPath, false); } catch { }
                string cleanup;
                runtime.Disable(out cleanup);
            }
        }

        private static void OsdDumpTest(StringBuilder report, ref int failures)
        {
            string runPath = @"Software\NUCFix.SelfTest." + Guid.NewGuid().ToString("N");
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            OsdAutostart runtime = new OsdAutostart(runPath,
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NUCFix.Osd.exe"));
            MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
            window.OsdRuntime = runtime;

            // Hotkeys default on and keep the renderer resident, so the off-path assertions need
            // them explicitly off. The real preference is restored in finally.
            object savedHotkey = null;
            using (RegistryKey prefs = Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
            {
                savedHotkey = prefs.GetValue("HotkeyEnabled");
                prefs.SetValue("HotkeyEnabled", 0, RegistryValueKind.DWord);
            }

            try
            {
                Dictionary<string, object> snapshot = Snapshot(true, true, "");
                snapshot["features"] = "KeyWinLock,KeyFnLock,KeyOSD";
                snapshot["catalog"] = FakeCatalog();
                snapshot["keyWinLock"] = true;
                snapshot["keyWinLockKnown"] = true;
                snapshot["keyFnLock"] = false;
                snapshot["keyFnLockKnown"] = true;
                snapshot["keyTouchpadLock"] = false;
                snapshot["keyTouchpadLockKnown"] = true;
                snapshot["keyOsd"] = false;
                snapshot["keyOsdKnown"] = true;
                snapshot["osdSeq"] = 0;

                CallWindow(window, "OnSnapshot", snapshot, false, false);
                CallWindow(window, "OpenTile", "shortcuts");
                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "group") == "shortcuts" &&
                    UiState.GetInt(dump, "shortcutRowCount") == 9,
                    "osd dump: the shortcuts page renders nine rows");
                ConsoleSettingsPage appSettingsPage = (ConsoleSettingsPage)typeof(MainWindow)
                    .GetProperty("_appSettingsPage", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window, null);
                Check(report, ref failures, appSettingsPage != null && appSettingsPage.ExitButton != null
                    && "退出控制台".Equals(appSettingsPage.ExitButton.Content as string)
                    && appSettingsPage.ExitButton.MinWidth >= 108
                    && ReferenceEquals(appSettingsPage.ExitButton.Background, Theme.White)
                    && ReferenceEquals(appSettingsPage.ExitButton.BorderBrush, Theme.Red)
                    && ReferenceEquals(appSettingsPage.ExitButton.Foreground, Theme.Red)
                    && appSettingsPage.ExitButton.MinHeight == 32
                    && appSettingsPage.RestoreButton != null
                    && ReferenceEquals(appSettingsPage.RestoreButton.BorderBrush, Theme.Red)
                    && "恢复默认值".Equals(appSettingsPage.RestoreButton.Content as string),
                    "appSettings: the page offers danger-outlined exit and restore-defaults buttons");
                Check(report, ref failures, !UiState.GetBool(dump, "keyOsd") &&
                    UiState.GetBool(dump, "keyOsdKnown") &&
                    !UiState.GetBool(dump, "osdRunKeyPresent") &&
                    !UiState.GetBool(dump, "osdProcessRunning") &&
                    UiState.GetString(dump, "osdSyncError") == "",
                    "osd dump: an off flag leaves no run value and no renderer");

                snapshot["keyOsd"] = true;
                snapshot["osdSeq"] = 4;
                snapshot["osdType"] = "FnLock";
                snapshot["osdStatus"] = 0;
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetBool(dump, "keyOsd") &&
                    UiState.GetInt(dump, "osdSeq") == 4 &&
                    UiState.GetString(dump, "osdType") == "FnLock" &&
                    UiState.GetInt(dump, "osdStatus") == 0,
                    "osd dump: the flag and the last code are dumped");
                Check(report, ref failures, UiState.GetBool(dump, "osdRunKeyPresent") &&
                    UiState.GetBool(dump, "osdProcessRunning") &&
                    UiState.GetString(dump, "osdSyncError") == "",
                    "osd dump: an on flag creates the run value and starts the renderer");

                snapshot["keyOsd"] = false;
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, !UiState.GetBool(dump, "osdRunKeyPresent") &&
                    !UiState.GetBool(dump, "osdProcessRunning"),
                    "osd dump: turning the flag off removes the run value and ends the renderer");

                Dictionary<string, object> unread = Snapshot(true, true, "");
                unread["features"] = "KeyWinLock,KeyFnLock,KeyOSD";
                unread["catalog"] = FakeCatalog();
                CallWindow(window, "OnSnapshot", unread, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, !UiState.GetBool(dump, "keyOsdKnown") &&
                    !UiState.GetBool(dump, "osdRunKeyPresent"),
                    "osd dump: an unread flag never creates a run value");

                using (RegistryKey prefs = Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
                {
                    prefs.SetValue("HotkeyEnabled", 1, RegistryValueKind.DWord);
                }
                snapshot["keyOsdKnown"] = true;
                snapshot["keyOsd"] = false;
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, !UiState.GetBool(dump, "keyOsd") &&
                    UiState.GetBool(dump, "osdRunKeyPresent"),
                    "osd dump: hotkeys keep the run value while toasts are off");
            }
            finally
            {
                using (RegistryKey prefs = Registry.CurrentUser.CreateSubKey(@"Software\NUCFix"))
                {
                    if (savedHotkey == null) prefs.DeleteValue("HotkeyEnabled", false);
                    else prefs.SetValue("HotkeyEnabled", savedHotkey);
                }
                string error;
                runtime.Disable(out error);
                try { Registry.CurrentUser.DeleteSubKeyTree(runPath, false); } catch { }
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private static Dictionary<string, object> DisplayModeFull(int index, string type,
            int ac, int dc, int contrast, int temp, int r, int g, int b)
        {
            Dictionary<string, object> mode = new Dictionary<string, object>();
            mode["index"] = index;
            mode["type"] = type;
            mode["brightnessAc"] = ac;
            mode["brightnessDc"] = dc;
            mode["contrast"] = contrast;
            mode["colorTemp"] = temp;
            mode["red"] = r;
            mode["green"] = g;
            mode["blue"] = b;
            return mode;
        }

        private static Dictionary<string, object> DisplaySnapshot()
        {
            Dictionary<string, object> snapshot = Snapshot(true, true, "");
            snapshot["displayMode"] = "Video";
            snapshot["displayModeKnown"] = true;
            snapshot["vendorConsoleEnabled"] = false;
            snapshot["vendorConsoleKnown"] = true;
            snapshot["vendorConsoleRunning"] = false;
            snapshot["displayModeManagement"] = true;
            snapshot["displayModeManagementKnown"] = true;
            List<object> modes = new List<object>();
            modes.Add(DisplayModeFull(1, "Standard", 50, 50, 50, 6500, 128, 128, 128));
            modes.Add(DisplayModeFull(2, "Gaming", 50, 50, 60, 6500, 100, 90, 110));
            modes.Add(DisplayModeFull(3, "Video", 50, 50, 50, 6500, 111, 120, 115));
            modes.Add(DisplayModeFull(4, "Reading", 50, 50, 50, 5000, 128, 128, 128));
            modes.Add(DisplayModeFull(5, "Custom", 50, 50, 50, 6500, 128, 128, 128));
            snapshot["displayModes"] = modes;
            return snapshot;
        }

        private static void OsdSyncActionTest(StringBuilder report, ref int failures)
        {
            Check(report, ref failures, MainWindow.OsdRetryCooldownMs == 10000,
                "osd sync: the relaunch cooldown is 10 seconds");

            Check(report, ref failures,
                MainWindow.OsdSyncAction(false, true, false, false, false, false, false, 999999) == "" &&
                MainWindow.OsdSyncAction(false, false, false, true, true, true, true, 999999) == "",
                "osd sync: an unknown flag never touches the Run value or the process");

            Check(report, ref failures,
                MainWindow.OsdSyncAction(true, true, false, false, false, false, false, 0) == "enable" &&
                MainWindow.OsdSyncAction(true, true, false, true, true, true, false, 0) == "enable",
                "osd sync: a flag that just turned on launches at once");

            Check(report, ref failures,
                MainWindow.OsdSyncAction(true, true, false, true, true, true, true, 999999) == "",
                "osd sync: a settled on flag with a live process does nothing");

            Check(report, ref failures,
                MainWindow.OsdSyncAction(true, true, false, false, true, true, true, 0) == "" &&
                MainWindow.OsdSyncAction(true, true, false, false, true, true, true, 9999) == "" &&
                MainWindow.OsdSyncAction(true, true, false, false, true, true, true, 10000) == "enable",
                "osd sync: a renderer that exited on its own is relaunched only after the cooldown");

            Check(report, ref failures,
                MainWindow.OsdSyncAction(true, false, false, false, false, true, false, 0) == "" &&
                MainWindow.OsdSyncAction(true, false, false, true, false, true, false, 0) == "disable" &&
                MainWindow.OsdSyncAction(true, false, false, false, true, true, false, 0) == "disable" &&
                MainWindow.OsdSyncAction(true, false, false, false, false, true, true, 0) == "disable",
                "osd sync: turning off cleans a leftover process or Run value, and is otherwise idle");

            Check(report, ref failures,
                MainWindow.OsdSyncAction(true, false, true, false, false, false, false, 0) == "enable" &&
                MainWindow.OsdSyncAction(true, false, true, true, true, true, true, 999999) == "",
                "osd sync: hotkeys keep the renderer resident while toasts are off");
            Check(report, ref failures,
                MainWindow.OsdSyncAction(true, false, true, false, true, true, true, 9999) == "" &&
                MainWindow.OsdSyncAction(true, false, true, false, true, true, true, 10000) == "enable",
                "osd sync: the hotkey-only residency uses the same relaunch cooldown");
            Check(report, ref failures,
                MainWindow.OsdSyncAction(true, false, false, true, true, true, true, 0) == "disable",
                "osd sync: both flags off still cleans up");
        }

        private static void HotkeySpecTest(StringBuilder report, ref int failures)
        {
            uint modifiers, key;
            Check(report, ref failures,
                HotkeySpec.TryParse("Ctrl+Shift+Alt+K", out modifiers, out key) && key == 'K'
                && HotkeySpec.Format(modifiers, key) == "Ctrl+Shift+Alt+K",
                "hotkey: the default binding round-trips through parse and format");
            Check(report, ref failures,
                HotkeySpec.Normalize("alt+ctrl+shift+k") == "Ctrl+Shift+Alt+K",
                "hotkey: modifier order and case normalize to one canonical text");
            Check(report, ref failures,
                HotkeySpec.Normalize("Ctrl+F5") == "Ctrl+F5" && HotkeySpec.Normalize("Ctrl+Space") == "Ctrl+Space",
                "hotkey: function and named keys round-trip");
            Check(report, ref failures,
                HotkeySpec.Normalize("K") == null && HotkeySpec.Normalize("Ctrl+K+L") == null
                && HotkeySpec.Normalize("Ctrl+") == null && HotkeySpec.Normalize("Ctrl+F25") == null
                && HotkeySpec.Normalize("") == null && HotkeySpec.Normalize(null) == null,
                "hotkey: a bare key, two keys or an unknown key is refused");

            Check(report, ref failures,
                HotkeySpec.ConflictsInternal("Ctrl+Shift+Alt+K", "ctrl+shift+alt+k")
                && !HotkeySpec.ConflictsInternal("Ctrl+Shift+Alt+K", "Ctrl+Shift+Alt+L"),
                "hotkey: internal conflict compares canonical text");
            Check(report, ref failures,
                HotkeySpec.IsReserved(HotkeySpec.ModWin, 'L')
                && HotkeySpec.IsReserved(HotkeySpec.ModAlt, 0x09)
                && !HotkeySpec.IsReserved(HotkeySpec.ModControl | HotkeySpec.ModShift | HotkeySpec.ModAlt, 'K'),
                "hotkey: shell-owned combos are flagged before probing");

            Check(report, ref failures,
                HotkeySpec.ClassifyConflict(true, "Ctrl+Shift+Alt+K", "Ctrl+Shift+Alt+K", "Ctrl+Shift+Alt+L", true) == "none"
                && HotkeySpec.ClassifyConflict(false, "Ctrl+Shift+Alt+K", "Ctrl+Shift+Alt+K", "Ctrl+Shift+Alt+L", true) == "self"
                && HotkeySpec.ClassifyConflict(false, "Ctrl+Shift+Alt+K", "Ctrl+Shift+Alt+J", "Ctrl+Shift+Alt+L", true) == "external"
                && HotkeySpec.ClassifyConflict(false, "Ctrl+Shift+Alt+K", "Ctrl+Shift+Alt+K", "Ctrl+Shift+Alt+L", false) == "external"
                && HotkeySpec.ClassifyConflict(false, "nonsense", "Ctrl+Shift+Alt+K", "Ctrl+Shift+Alt+L", true) == "invalid",
                "hotkey: a failed registration is self only when our own renderer holds it");
            Check(report, ref failures,
                HotkeySpec.TryParse(HotkeySpec.DefaultProfileNext, out modifiers, out key)
                && HotkeySpec.TryParse(HotkeySpec.DefaultBenchmark, out modifiers, out key),
                "hotkey: both shipped defaults parse");
        }

        private static void DisplayPageTest(StringBuilder report, ref int failures)
        {
            Dictionary<string, object> snapshot = DisplaySnapshot();
            DisplayPage page = new DisplayPage();
            page.Show(snapshot, true);
            Check(report, ref failures, page.RowCount == 6 && page.EditMode == "Video" && !page.Locked,
                "display: six sections render and the edit target defaults to the active mode");

            System.Collections.IList sliderRows = (System.Collections.IList)typeof(DisplayPage)
                .GetField("_sliders", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(page);
            List<string> sliderIds = new List<string>();
            foreach (object row in sliderRows)
            {
                System.Windows.Controls.Slider slider = (System.Windows.Controls.Slider)row.GetType()
                    .GetField("Slider", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .GetValue(row);
                sliderIds.Add(System.Windows.Automation.AutomationProperties.GetAutomationId(slider));
            }
            Check(report, ref failures, string.Join(",", sliderIds.ToArray()) ==
                "Display.BrightnessAc,Display.BrightnessDc,Display.Contrast,Display.ColorTemp,Display.Color.R,Display.Color.G,Display.Color.B",
                "display: slider automation ids use Display.Color.* for the RGB channels");

            Check(report, ref failures, page.ConsoleNote == "已屏蔽，厂商色彩管理不生效",
                "display: a blocked component says the block takes effect now");

            Check(report, ref failures, page.SelectConsole("true") && page.SelectManagement("false") &&
                page.SelectMode("Standard") && page.SelectEditMode("Reading") &&
                page.SetField("BrightnessAc", 40) &&
                page.PendingChanges().Count == 4 &&
                page.PendingChanges()[0].Key == "vendorConsole" && page.PendingChanges()[0].Value == "true" &&
                page.PendingChanges()[1].Key == "displayModeManagement" && page.PendingChanges()[1].Value == "false" &&
                page.PendingChanges()[2].Key == "displayMode" && page.PendingChanges()[2].Value == "Standard" &&
                page.PendingChanges()[3].Key == "displayModeConfig" &&
                page.PendingChanges()[3].Value == "Reading|40|50|50|5000|128|128|128" &&
                page.ApplyButton.IsEnabled,
                "display: staging order is component, management, mode, then the edited config");

            Check(report, ref failures, page.SetField("ColorTemp", 5050) == false &&
                page.SetField("BrightnessAc", 101) == false &&
                page.SetField("R", 256) == false,
                "display: sliders reject off-step and out-of-range values");

            page.StageRecover();
            Check(report, ref failures, page.PendingChanges().Count == 4 &&
                page.PendingChanges()[3].Key == "displayModeRecover" && page.PendingChanges()[3].Value == "Reading" &&
                page.RecoverNote == "待应用：恢复默认",
                "display: recover replaces the edited fields for that mode");

            bool recoverRaised = false;
            page.RecoverRequested += delegate { recoverRaised = true; };
            page.SelectEditMode("Custom");
            page.RecoverButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(report, ref failures, recoverRaised && page.PendingChanges().Count == 4,
                "display: the recover button asks for confirmation before staging");
            Check(report, ref failures, page.EditMode == "Custom" && page.PendingChanges().Count == 4,
                "display: switching the edit target keeps the other mode's staged recover");

            Dictionary<string, object> enabled = DisplaySnapshot();
            enabled["vendorConsoleEnabled"] = true;
            DisplayPage waiting = new DisplayPage();
            waiting.Show(enabled, true);
            Check(report, ref failures, waiting.ConsoleNote == "已启用，下次登录后才会生效",
                "display: an enabled component without a process waits for the next logon");
            enabled["vendorConsoleRunning"] = true;
            DisplayPage running = new DisplayPage();
            running.Show(enabled, true);
            Check(report, ref failures, running.ConsoleNote == "已启用并运行中",
                "display: an enabled component with a process reports it is running");

            DisplayPage follow = new DisplayPage();
            follow.Show(snapshot, true);
            follow.Update(enabled, true);
            Check(report, ref failures, follow.ConsoleNote == "已启用并运行中" && follow.PendingChanges().Count == 0,
                "display: an un-staged component switch follows a later snapshot instead of latching");

            DisplayPage offline = new DisplayPage();
            offline.Show(snapshot, true);
            offline.SelectConsole("true");
            offline.Show(snapshot, false);
            Check(report, ref failures, offline.Locked && offline.PendingChanges().Count == 1 &&
                !offline.SelectConsole("false") && !offline.SelectManagement("false") &&
                !offline.SelectMode("Standard") && !offline.SetField("BrightnessAc", 40) &&
                !offline.ApplyButton.IsEnabled,
                "display: disconnect locks the page but keeps the staged batch");

            Dictionary<string, object> unknown = DisplaySnapshot();
            unknown.Remove("displayModeManagementKnown");
            DisplayPage unknownPage = new DisplayPage();
            unknownPage.Show(unknown, true);
            Check(report, ref failures, !unknownPage.SelectManagement("false") &&
                unknownPage.RowState(1) == "locked",
                "display: an unknown management flag stays read-only");

            Dictionary<string, object> noModes = DisplaySnapshot();
            noModes["displayModes"] = new List<object>();
            DisplayPage noModesPage = new DisplayPage();
            noModesPage.Show(noModes, true);
            Check(report, ref failures, !noModesPage.SelectMode("Standard") &&
                noModesPage.RowState(2) == "locked" && noModesPage.RowState(4) == "locked" &&
                !noModesPage.SetField("BrightnessAc", 40),
                "display: without saved modes the mode and color sections stay locked");

            Check(report, ref failures, ControlSpec.CanonicalValue("displayMode", "Reading") == "Reading" &&
                ControlSpec.CanonicalValue("displayMode", "video") == null &&
                ControlSpec.CanonicalValue("displayModeRecover", "Custom") == "Custom" &&
                ControlSpec.CanonicalValue("vendorConsole", "true") == "true" &&
                ControlSpec.CanonicalValue("vendorConsole", @"C:\Windows\System32\UniwillService\UniwillConsole.exe") == null &&
                ControlSpec.CanonicalValue("displayModeManagement", "FALSE") == "false",
                "display: the write surface canonicalizes names and bools, never paths");

            // Status text survives connected snapshot updates, then clears on edit, disconnect or re-entry.
            DisplayPage statusPage = new DisplayPage();
            statusPage.Show(snapshot, true);
            TextBlock displayStatus = FindControlById<TextBlock>(statusPage.Root, "SettingsStatus");
            statusPage.ApplyCompleted(2, 0, false, "");
            statusPage.Update(snapshot, true);
            Check(report, ref failures, displayStatus != null && displayStatus.Text == "已应用 2 项",
                "display: connected snapshot update preserves the latest ApplyCompleted status");
            statusPage.SelectEditMode("Reading");
            Check(report, ref failures, displayStatus != null && displayStatus.Text == "选择后点击应用更改",
                "display: editing clears the stale ApplyCompleted status");
            statusPage.ApplyCompleted(0, 1, false, "");
            statusPage.Update(snapshot, false);
            Check(report, ref failures, displayStatus != null && displayStatus.Text == "控制服务未连接",
                "display: disconnect clears the stale ApplyCompleted status");
            statusPage.Update(snapshot, true);
            statusPage.ApplyCompleted(1, 0, false, "");
            statusPage.Show(snapshot, true);
            Check(report, ref failures, displayStatus != null && displayStatus.Text == "选择后点击应用更改",
                "display: re-entering the page clears the stale ApplyCompleted status");

            // While applying, all edit entries and both option-button groups stay disabled.
            DisplayPage applyingPage = new DisplayPage();
            applyingPage.Show(snapshot, true);
            applyingPage.SetApplyingProgress(0, 1, "显示模式");
            Button modeStd = FindControlById<Button>(applyingPage.Root, "Display.Mode.Standard");
            Button editReading = FindControlById<Button>(applyingPage.Root, "Display.EditMode.Reading");
            Button consoleOn = FindControlById<Button>(applyingPage.Root, "Display.VendorConsole.true");
            Button mgmtOff = FindControlById<Button>(applyingPage.Root, "Display.Management.false");
            applyingPage.StageRecover();
            Check(report, ref failures,
                !applyingPage.SelectConsole("true") &&
                !applyingPage.SelectManagement("false") &&
                !applyingPage.SelectMode("Standard") &&
                !applyingPage.SelectEditMode("Reading") &&
                !applyingPage.SetField("BrightnessAc", 40) &&
                applyingPage.PendingChanges().Count == 0 &&
                applyingPage.RowState(0) == "locked" && applyingPage.RowState(1) == "locked" &&
                applyingPage.RowState(2) == "locked" && applyingPage.RowState(3) == "locked" &&
                applyingPage.RowState(4) == "locked" && applyingPage.RowState(5) == "locked" &&
                modeStd != null && !modeStd.IsEnabled &&
                editReading != null && !editReading.IsEnabled &&
                consoleOn != null && !consoleOn.IsEnabled &&
                mgmtOff != null && !mgmtOff.IsEnabled,
                "display: applying locks every edit entry and option button group");

            // Mode buttons must disable when displayModeKnown flips false even without rebuilding options.
            DisplayPage modeKnownPage = new DisplayPage();
            modeKnownPage.Show(snapshot, true);
            Dictionary<string, object> modeUnknown = DisplaySnapshot();
            modeUnknown["displayModeKnown"] = false;
            modeKnownPage.Update(modeUnknown, true);
            Button modeBtnUnknown = FindControlById<Button>(modeKnownPage.Root, "Display.Mode.Standard");
            modeKnownPage.Update(snapshot, false);
            Button editBtnOffline = FindControlById<Button>(modeKnownPage.Root, "Display.EditMode.Reading");
            Check(report, ref failures, modeBtnUnknown != null && !modeBtnUnknown.IsEnabled &&
                editBtnOffline != null && !editBtnOffline.IsEnabled,
                "display: mode and edit buttons disable on unknown mode state and disconnect");

            // Locked display rows fade sibling labels/values without double-fading the slider container.
            DisplayPage opacityPage = new DisplayPage();
            opacityPage.Show(snapshot, true);
            Slider contrastSlider = FindControlById<Slider>(opacityPage.Root, "Display.Contrast");
            Panel contrastLine = contrastSlider == null ? null : VisualTreeHelper.GetParent(contrastSlider) as Panel;
            bool contrastSiblingsFaded = contrastLine != null && Math.Abs(contrastLine.Opacity - 1.0) < 0.001;
            if (contrastLine != null)
            {
                foreach (UIElement child in contrastLine.Children)
                {
                    if (child != contrastSlider && Math.Abs(child.Opacity - 0.45) > 0.001)
                        contrastSiblingsFaded = false;
                }
            }
            Check(report, ref failures, contrastSlider != null && !contrastSlider.IsEnabled && contrastSiblingsFaded,
                "display: locked slider row keeps parent opaque and fades only non-slider siblings");
        }

        private static Dictionary<string, object> LightbarSnapshot(string ac, string dc, string acEffect,
            bool breathing, int idleAc, int idleDc, string lastAc, string lastDc)
        {
            Dictionary<string, object> snapshot = LedSnapshot(true, "FF0000", 40, 60, true);
            snapshot["lightbarColorAc"] = ac;
            snapshot["lightbarColorDc"] = dc;
            snapshot["lightbarEffectAc"] = acEffect;
            snapshot["lightbarEffectDc"] = "Monocolor";
            snapshot["lightbarBreathing"] = breathing;
            snapshot["lightbarProfileKnown"] = true;
            snapshot["lightbarIdleTimerAc"] = idleAc;
            snapshot["lightbarIdleTimerDc"] = idleDc;
            snapshot["lightbarIdleTimerKnown"] = true;
            snapshot["lightbarLastColorAc"] = lastAc;
            snapshot["lightbarLastColorDc"] = lastDc;
            snapshot["lightbarLastEffectAc"] = acEffect == "Rainbow" ? "Rainbow" : "Monocolor";
            snapshot["lightbarLastEffectDc"] = "Monocolor";
            return snapshot;
        }

        private static void LightbarPageTest(StringBuilder report, ref int failures)
        {
            Dictionary<string, object> snapshot = LightbarSnapshot("100|0|0", "0|0|100", "Monocolor",
                false, 0, 30, "100|0|0", "0|0|100");
            LightingPage page = new LightingPage();
            page.Show(snapshot, true, true, true);

            Check(report, ref failures, page.RowCount == 13 &&
                page.RowLabel(6) == "外接电源灯条" && page.RowLabel(7) == "外接电源颜色" &&
                page.RowLabel(8) == "电池灯条" && page.RowLabel(9) == "电池颜色" &&
                page.RowLabel(10) == "睡眠时应用呼吸效果" && page.RowLabel(11) == "灯条外接电源空闲熄灭" &&
                page.RowLabel(12) == "灯条电池空闲熄灭" &&
                page.RowState(6) == "ready" && page.RowState(7) == "ready" && page.RowState(8) == "ready" &&
                page.RowState(10) == "ready" && page.RowState(11) == "ready" && page.RowState(12) == "ready",
                "lightbar: seven detail rows render after the keyboard rows");
            Check(report, ref failures, page.RowCurrent(6) == "当前：开" &&
                page.RowCurrent(8) == "当前：开" &&
                page.RowCurrent(7).IndexOf("R100 G0 B0", StringComparison.Ordinal) >= 0 &&
                page.RowCurrent(7).IndexOf("Monocolor", StringComparison.Ordinal) >= 0 &&
                page.RowCurrent(7).IndexOf("生效中", StringComparison.Ordinal) >= 0 &&
                page.RowCurrent(9).IndexOf("R0 G0 B100", StringComparison.Ordinal) >= 0 &&
                page.RowCurrent(10) == "当前：关" &&
                page.RowCurrent(11) == "当前：不超时 · 生效中" &&
                page.RowCurrent(12) == "当前：30 秒" &&
                page.LightbarSwitchAc == "true" && page.LightbarSwitchDc == "true" &&
                page.LightbarSwitchEnabled == "true",
                "lightbar: levels, effect, breathing and timers show the live state");

            Check(report, ref failures, page.SelectLightbarEnabled(true, "false") &&
                page.StagedLightbarColorAc == "0|0|0" && page.RowState(6) == "staged" &&
                page.PendingChanges().Count == 1 &&
                page.PendingChanges()[0].Key == "lightbarColorAc" &&
                page.PendingChanges()[0].Value == "0|0|0",
                "lightbar: switching off stages the extinguished color exactly once");
            Check(report, ref failures, page.SelectLightbarEnabled(true, "true") &&
                page.StagedLightbarColorAc == "" && page.PendingChanges().Count == 0,
                "lightbar: switching back on to the live color leaves nothing pending");

            page.Show(snapshot, true, true, true);
            Check(report, ref failures, page.SetLightbarLevel(false, 1, 50) &&
                page.StagedLightbarColorDc == "0|50|100" &&
                page.SelectLightbarEffect(true, "Rainbow") && page.StagedLightbarEffectAc == "Rainbow" &&
                page.SelectLightbarBreathing("true") && page.StagedLightbarBreathing == "true" &&
                page.SelectLightbarIdleTimer(true, "300") && page.StagedLightbarIdleTimerAc == "300" &&
                page.SelectLightbarIdleTimer(false, "60") && page.StagedLightbarIdleTimerDc == "60",
                "lightbar: levels, effects, breathing and both timers stage");
            List<KeyValuePair<string, string>> changes = page.PendingChanges();
            Check(report, ref failures, changes.Count == 5 &&
                changes[0].Key == "lightbarColorDc" && changes[0].Value == "0|50|100" &&
                changes[1].Key == "lightbarEffectAc" && changes[1].Value == "Rainbow" &&
                changes[2].Key == "lightbarBreathing" && changes[2].Value == "true" &&
                changes[3].Key == "lightbarIdleTimerAc" && changes[3].Value == "300" &&
                changes[4].Key == "lightbarIdleTimerDc" && changes[4].Value == "60",
                "lightbar: pending changes follow colors, effects, breathing then timers");

            Dictionary<string, object> remembered = LightbarSnapshot("0|0|0", "0|0|0", "Monocolor",
                false, 0, 30, "100|0|0", "");
            LightingPage offPage = new LightingPage();
            offPage.Show(remembered, true, true, true);
            Check(report, ref failures, offPage.LightbarSwitchAc == "false" &&
                offPage.SelectLightbarEnabled(true, "true") && offPage.StagedLightbarColorAc == "100|0|0",
                "lightbar: switching on restores the remembered color");

            Dictionary<string, object> noMemory = LightbarSnapshot("0|0|0", "0|0|0", "Monocolor",
                false, 0, 30, "", "");
            LightingPage fresh = new LightingPage();
            fresh.Show(noMemory, true, true, true);
            Check(report, ref failures, fresh.SelectLightbarEnabled(true, "true") &&
                fresh.StagedLightbarColorAc == "100|100|100" &&
                fresh.SelectLightbarEnabled(false, "true") && fresh.StagedLightbarColorDc == "100|100|100",
                "lightbar: without a remembered color switching on uses white on both sides");

            Dictionary<string, object> rainbow = LightbarSnapshot("100|100|100", "0|0|0", "Rainbow",
                false, 0, 30, "100|100|100", "");
            LightingPage rainbowPage = new LightingPage();
            rainbowPage.Show(rainbow, true, true, true);
            Check(report, ref failures, rainbowPage.RowCurrent(7).IndexOf("Rainbow", StringComparison.Ordinal) >= 0 &&
                rainbowPage.RowNote(7).IndexOf("颜色值保留", StringComparison.Ordinal) >= 0 &&
                rainbowPage.SelectLightbarEffect(true, "Monocolor") &&
                rainbowPage.StagedLightbarEffectAc == "Monocolor",
                "lightbar: a vendor rainbow effect is reported and switching to single color stages the effect");
            rainbowPage.Show(rainbow, true, true, true);
            Check(report, ref failures, rainbowPage.SelectLightbarEnabled(true, "false") &&
                rainbowPage.StagedLightbarColorAc == "0|0|0" &&
                rainbowPage.StagedLightbarEffectAc == "Monocolor" &&
                rainbowPage.PendingChanges().Count == 2 &&
                rainbowPage.PendingChanges()[0].Key == "lightbarColorAc" &&
                rainbowPage.PendingChanges()[1].Key == "lightbarEffectAc",
                "lightbar: switching a rainbow side off stages both the extinguished color and Monocolor");
            rainbowPage.Show(rainbow, true, true, true);
            Check(report, ref failures, rainbowPage.SetLightbarLevel(true, 0, 50) &&
                rainbowPage.StagedLightbarColorAc == "50|100|100" &&
                rainbowPage.StagedLightbarEffectAc == "",
                "lightbar: a color write preserves the current rainbow effect");

            // Effect-only and combined color+effect edits must mark the color row as staged.
            LightingPage effectHintPage = new LightingPage();
            effectHintPage.Show(snapshot, true, true, true);
            effectHintPage.SelectLightbarEffect(true, "Rainbow");
            Check(report, ref failures, effectHintPage.RowState(7) == "staged" &&
                effectHintPage.RowNote(7) == "待应用：彩虹",
                "lightbar: switching effect alone marks the color row staged with the effect label");
            effectHintPage.SetLightbarLevel(true, 0, 50);
            Check(report, ref failures, effectHintPage.RowState(7) == "staged" &&
                effectHintPage.RowNote(7) == "待应用：R50 G0 B0 · 彩虹",
                "lightbar: combining color and effect shows both in the staged note");

            Dictionary<string, object> rainbowZero = LightbarSnapshot("0|0|0", "0|0|0", "Rainbow",
                false, 0, 30, "100|100|100", "");
            LightingPage rainbowZeroPage = new LightingPage();
            rainbowZeroPage.Show(rainbowZero, true, true, true);
            Check(report, ref failures, rainbowZeroPage.LightbarSwitchAc == "true" &&
                rainbowZeroPage.LightbarSwitchEnabled == "true" &&
                rainbowZeroPage.RowCurrent(6) == "当前：开",
                "lightbar: rainbow over zero levels counts as lit");
            Check(report, ref failures, rainbowZeroPage.SelectLightbarEnabled(true, "false") &&
                rainbowZeroPage.StagedLightbarColorAc == "" &&
                rainbowZeroPage.StagedLightbarEffectAc == "Monocolor" &&
                rainbowZeroPage.RowState(7) == "staged" &&
                rainbowZeroPage.RowNote(7) == "待应用：单色" &&
                rainbowZeroPage.PendingChanges().Count == 1 &&
                rainbowZeroPage.PendingChanges()[0].Key == "lightbarEffectAc" &&
                rainbowZeroPage.PendingChanges()[0].Value == "Monocolor",
                "lightbar: turning a rainbow zero side off stages the effect alone");
            rainbowZeroPage.Show(rainbowZero, true, true, true);
            Check(report, ref failures, rainbowZeroPage.SelectLightbarEnabled(true, "true") &&
                rainbowZeroPage.StagedLightbarColorAc == "" &&
                rainbowZeroPage.StagedLightbarEffectAc == "" &&
                rainbowZeroPage.PendingChanges().Count == 0,
                "lightbar: turning an already lit side on stays a no-op");

            LightingPage unsupported = new LightingPage();
            unsupported.Show(snapshot, true, true, false);
            Check(report, ref failures, unsupported.RowState(0) == "ready" &&
                unsupported.RowState(6) == "unsupported" && unsupported.RowState(7) == "unsupported" &&
                unsupported.RowState(11) == "unsupported" &&
                !unsupported.SelectLightbarEnabled(true, "false") &&
                !unsupported.SetLightbarLevel(true, 0, 50) &&
                !unsupported.SelectLightbarIdleTimer(true, "300"),
                "lightbar: a missing lightbar feature locks only the lightbar rows");

            Dictionary<string, object> unread = Snapshot(true, true, "");
            LightingPage unreadPage = new LightingPage();
            unreadPage.Show(unread, true, true, true);
            TextBlock lbAcR = FindControlById<TextBlock>(unreadPage.Root, "Setting.lightbarColorAc.R.Value");
            TextBlock lbAcG = FindControlById<TextBlock>(unreadPage.Root, "Setting.lightbarColorAc.G.Value");
            TextBlock lbAcB = FindControlById<TextBlock>(unreadPage.Root, "Setting.lightbarColorAc.B.Value");
            TextBlock lbDcR = FindControlById<TextBlock>(unreadPage.Root, "Setting.lightbarColorDc.R.Value");
            Border lbAcSwatch = FindControlById<Border>(unreadPage.Root, "Setting.lightbarColorAc.Preview");
            Border lbDcSwatch = FindControlById<Border>(unreadPage.Root, "Setting.lightbarColorDc.Preview");
            Check(report, ref failures, unreadPage.RowState(6) == "unknown" &&
                unreadPage.RowState(11) == "unknown" && !unreadPage.RowEnabled(7) &&
                !unreadPage.SelectLightbarBreathing("true") &&
                lbAcR != null && lbAcR.Text == "—" && lbAcG != null && lbAcG.Text == "—" &&
                lbAcB != null && lbAcB.Text == "—" && lbDcR != null && lbDcR.Text == "—" &&
                lbAcSwatch != null && ReferenceEquals(lbAcSwatch.Background, Theme.SurfaceSubtle) &&
                lbDcSwatch != null && ReferenceEquals(lbDcSwatch.Background, Theme.SurfaceSubtle),
                "lightbar: an unread profile stays unknown and read-only");

            LightingPage disconnected = new LightingPage();
            disconnected.Show(snapshot, false, true, true);
            Check(report, ref failures, disconnected.RowState(6) == "locked" &&
                disconnected.RowNote(7).IndexOf("未连接", StringComparison.Ordinal) >= 0,
                "lightbar: a disconnected control service locks the lightbar rows");

            Check(report, ref failures,
                ControlSpec.CanonicalValue("lightbarColorAc", "00|5|000") == "0|5|0" &&
                ControlSpec.CanonicalValue("lightbarColorDc", "101|0|0") == null &&
                ControlSpec.CanonicalValue("lightbarColorAc", "1|0") == null &&
                ControlSpec.CanonicalValue("lightbarColorAc", "a|0|0") == null &&
                ControlSpec.CanonicalValue("lightbarBreathing", "TRUE") == "true" &&
                ControlSpec.CanonicalValue("lightbarEffectAc", "rainbow") == "Rainbow" &&
                ControlSpec.CanonicalValue("lightbarEffectDc", "Monocolor") == "Monocolor" &&
                ControlSpec.CanonicalValue("lightbarEffectAc", "Breathing") == null &&
                ControlSpec.CanonicalValue("lightbarResetAc", "true") == "true" &&
                ControlSpec.CanonicalValue("lightbarResetDc", "false") == null &&
                ControlSpec.CanonicalValue("lightbarIdleTimerAc", "18000") == "18000" &&
                ControlSpec.CanonicalValue("lightbarIdleTimerDc", "18001") == null &&
                ControlSpec.LevelsLabel("100|0|50") == "R100 G0 B50" &&
                ControlSpec.Find("lightbarEffectAc") != null &&
                ControlSpec.Find("lightbarEnabled") == null &&
                ControlSpec.Find("lightbarResetDc") != null &&
                ControlSpec.Find("lightbarEnabledAc") == null,
                "lightbar: levels, effects, reset and the vendor timer ceiling canonicalize");
        }

        private static void LightingPageTest(StringBuilder report, ref int failures)
        {
            Dictionary<string, object> snapshot = LedSnapshot(true, "FF0000", 40, 60, true);
            LightingPage page = new LightingPage();
            List<KeyValuePair<string, string>> applied = new List<KeyValuePair<string, string>>();
            page.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { applied = writes; };
            page.Show(snapshot, true, true, true);

            Check(report, ref failures, page.RowCount == 13 &&
                page.RowLabel(0) == "键盘背光" && page.RowLabel(1) == "单区颜色" &&
                page.RowLabel(2) == "外接电源亮度" && page.RowLabel(3) == "电池亮度" &&
                page.RowLabel(4) == "外接电源空闲熄灭" && page.RowLabel(5) == "电池空闲熄灭" &&
                page.RowState(0) == "ready" && page.RowState(1) == "ready" &&
                page.RowState(2) == "ready" && page.RowState(3) == "ready" &&
                page.RowState(4) == "ready" && page.RowState(5) == "ready",
                "lighting: six keyboard rows render with live state");
            Check(report, ref failures, page.RowCurrent(0) == "当前：开" &&
                page.RowCurrent(1) == "当前：#FF0000" &&
                page.RowCurrent(2).IndexOf("40%", StringComparison.Ordinal) >= 0 &&
                page.RowCurrent(2).IndexOf("生效中", StringComparison.Ordinal) >= 0 &&
                page.RowCurrent(3).IndexOf("60%", StringComparison.Ordinal) >= 0 &&
                page.RowCurrent(4) == "当前：不超时 · 生效中" &&
                page.RowCurrent(5) == "当前：30 秒" &&
                page.PowerText.IndexOf("外接电源", StringComparison.Ordinal) >= 0,
                "lighting: current values mark the active power side");

            Dictionary<string, object> warm = LedSnapshot(true, "FF7300", 40, 60, true);
            warm["desired"] = new Dictionary<string, string> { { "keyboardColor", "FFA500" } };
            LightingPage warmPage = new LightingPage();
            warmPage.Show(warm, true, true, true);
            Check(report, ref failures, warmPage.SelectedColor == "FFA500" &&
                warmPage.RowCurrent(1) == "当前：#FFA500" &&
                warmPage.RowCurrent(1).IndexOf("FF7300", StringComparison.Ordinal) < 0,
                "lighting: the page shows the color request and hides the vendor profile color");

            Dictionary<string, object> restored = LedSnapshot(true, "FF7300", 40, 60, true);
            restored.Remove("desired");
            List<object> restoreItems = new List<object>();
            Dictionary<string, object> restoreColor = new Dictionary<string, object>();
            restoreColor["key"] = "keyboardColor";
            restoreColor["value"] = "FFA500";
            restoreColor["state"] = "done";
            restoreColor["attempts"] = 1;
            restoreItems.Add(restoreColor);
            restored["restore"] = new Dictionary<string, object> { { "items", restoreItems } };
            LightingPage restoredPage = new LightingPage();
            restoredPage.Show(restored, true, true, true);
            Check(report, ref failures, restoredPage.SelectedColor == "FFA500" &&
                restoredPage.RowCurrent(1) == "当前：#FFA500",
                "lighting: after a Core restart the saved replay request is shown");

            Check(report, ref failures, page.SelectColor("#00ff00") &&
                page.StagedColor == "00FF00" && page.RowState(1) == "staged" &&
                page.SetBrightness(true, 35) && page.StagedBrightnessAc == 35 &&
                page.SetBrightness(false, 55) && page.StagedBrightnessDc == 55 &&
                page.SelectIdleTimer(true, "300") && page.StagedIdleTimerAc == "300" &&
                page.SelectIdleTimer(false, "60") && page.StagedIdleTimerDc == "60" &&
                page.SelectEnabled("false") && page.StagedEnabled == "false",
                "lighting: switch, color, brightness and idle timers stage");
            List<KeyValuePair<string, string>> changes = page.PendingChanges();
            Check(report, ref failures, changes.Count == 6 &&
                changes[0].Key == "keyboardColor" && changes[0].Value == "00FF00" &&
                changes[1].Key == "keyboardBrightnessAc" && changes[1].Value == "35" &&
                changes[2].Key == "keyboardBrightnessDc" && changes[2].Value == "55" &&
                changes[3].Key == "keyboardIdleTimerAc" && changes[3].Value == "300" &&
                changes[4].Key == "keyboardIdleTimerDc" && changes[4].Value == "60" &&
                changes[5].Key == "keyboardLedsEnabled" && changes[5].Value == "false" &&
                page.ApplyButton.IsEnabled,
                "lighting: applying off goes last so it wins over lighting changes");

            page.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, applied.Count == 6 &&
                applied[0].Key == "keyboardColor" && applied[5].Key == "keyboardLedsEnabled",
                "lighting: apply sends the pending changes");
            page.ApplyCompleted(6, 0, false, "");

            LightingPage disconnectedApply = new LightingPage();
            List<KeyValuePair<string, string>> disconnectedWrites = null;
            disconnectedApply.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { disconnectedWrites = writes; };
            Dictionary<string, object> disconnectedStaged = LedSnapshot(true, "FF0000", 40, 60, true);
            disconnectedApply.Show(disconnectedStaged, true, true, true);
            disconnectedApply.SelectColor("#00ff00");
            disconnectedApply.Update(disconnectedStaged, false, true, true);
            disconnectedApply.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, !disconnectedApply.ApplyButton.IsEnabled && disconnectedWrites == null &&
                disconnectedApply.StagedColor == "00FF00" && disconnectedApply.PendingChanges().Count == 1,
                "lighting: a disconnected apply button stays disabled and keeps the staged batch");

            Dictionary<string, object> off = LedSnapshot(false, "FF0000", 40, 60, true);
            LightingPage offPage = new LightingPage();
            offPage.Show(off, true, true, true);
            Check(report, ref failures, offPage.RowState(1) == "ready" &&
                offPage.RowState(2) == "ready" && offPage.RowState(3) == "ready" &&
                offPage.RowState(4) == "ready" && offPage.RowState(5) == "ready",
                "lighting: lighting values and idle timers stay editable while off");
            Check(report, ref failures, offPage.RowCurrent(0) == "当前：关" &&
                offPage.SelectEnabled("true") && offPage.SelectColor("00FF00") &&
                offPage.SetBrightness(true, 30) && offPage.SetBrightness(false, 50) &&
                offPage.SelectIdleTimer(true, "300") && offPage.SelectIdleTimer(false, "60"),
                "lighting: an off keyboard can be switched on with lighting values");
            changes = offPage.PendingChanges();
            Check(report, ref failures, changes.Count == 6 &&
                changes[0].Key == "keyboardLedsEnabled" && changes[0].Value == "true" &&
                changes[1].Key == "keyboardColor" &&
                changes[2].Key == "keyboardBrightnessAc" &&
                changes[3].Key == "keyboardBrightnessDc" &&
                changes[4].Key == "keyboardIdleTimerAc" &&
                changes[5].Key == "keyboardIdleTimerDc",
                "lighting: switching on goes first so the service reapplies the profile");

            Dictionary<string, object> battery = LedSnapshot(true, "FF0000", 40, 60, false);
            LightingPage batteryPage = new LightingPage();
            batteryPage.Show(battery, true, true, true);
            Check(report, ref failures, batteryPage.PowerText.IndexOf("电池", StringComparison.Ordinal) >= 0 &&
                batteryPage.RowCurrent(3).IndexOf("生效中", StringComparison.Ordinal) >= 0 &&
                batteryPage.RowCurrent(2).IndexOf("生效中", StringComparison.Ordinal) < 0 &&
                batteryPage.RowCurrent(5).IndexOf("生效中", StringComparison.Ordinal) >= 0 &&
                batteryPage.RowCurrent(4).IndexOf("生效中", StringComparison.Ordinal) < 0,
                "lighting: the battery side is marked when unplugged");

            Dictionary<string, object> unread = Snapshot(true, true, "");
            LightingPage unreadPage = new LightingPage();
            unreadPage.Show(unread, true, true, true);
            TextBox unreadColorInput = FindControlById<TextBox>(unreadPage.Root, "Setting.keyboardColor.Input");
            TextBlock unreadAcVal = FindControlById<TextBlock>(unreadPage.Root, "Setting.keyboardBrightnessAc.Value");
            TextBlock unreadDcVal = FindControlById<TextBlock>(unreadPage.Root, "Setting.keyboardBrightnessDc.Value");
            Check(report, ref failures, unreadPage.RowCount == 13 &&
                unreadPage.RowState(0) == "unknown" && unreadPage.RowState(1) == "unknown" &&
                unreadPage.RowState(2) == "unknown" && unreadPage.RowState(3) == "unknown" &&
                unreadPage.RowState(4) == "unknown" && unreadPage.RowState(5) == "unknown" &&
                !unreadPage.RowEnabled(0) && !unreadPage.SelectEnabled("true") &&
                !unreadPage.SelectColor("00FF00") && !unreadPage.SetBrightness(true, 30) &&
                !unreadPage.SelectIdleTimer(true, "300") &&
                unreadColorInput != null && !unreadColorInput.IsEnabled &&
                unreadAcVal != null && unreadAcVal.Text == "—" &&
                unreadDcVal != null && unreadDcVal.Text == "—",
                "lighting: an unread state stays unknown and read-only");

            LightingPage unsupported = new LightingPage();
            unsupported.Show(snapshot, true, false, false);
            TextBox unsupportedColorInput = FindControlById<TextBox>(unsupported.Root, "Setting.keyboardColor.Input");
            Check(report, ref failures, unsupported.RowState(0) == "unsupported" &&
                unsupported.RowState(1) == "unsupported" && unsupported.RowState(4) == "unsupported" &&
                unsupported.RowState(5) == "unsupported" && !unsupported.RowEnabled(1) &&
                !unsupported.SelectColor("00FF00") && !unsupported.SelectIdleTimer(true, "300") &&
                unsupportedColorInput != null && !unsupportedColorInput.IsEnabled,
                "lighting: a missing keyboard feature is unsupported and read-only");

            LightingPage disconnected = new LightingPage();
            disconnected.Show(snapshot, true, true, true);
            TextBox disconnectedColorInput = FindControlById<TextBox>(disconnected.Root, "Setting.keyboardColor.Input");
            if (disconnectedColorInput != null) disconnectedColorInput.Text = "#BAD";
            disconnected.Update(snapshot, false, true, true);
            Check(report, ref failures, disconnected.RowState(0) == "locked" &&
                disconnected.RowState(1) == "locked" && disconnected.RowState(4) == "locked" &&
                !disconnected.RowEnabled(0) &&
                disconnected.RowNote(1).IndexOf("未连接", StringComparison.Ordinal) >= 0 &&
                disconnectedColorInput != null && !disconnectedColorInput.IsEnabled &&
                disconnected.ColorInputNote == "",
                "lighting: a disconnected control service locks every row");

            Check(report, ref failures,
                ControlSpec.CanonicalValue("keyboardLedsEnabled", "TRUE") == "true" &&
                ControlSpec.CanonicalValue("keyboardColor", "#00ff00") == "00FF00" &&
                ControlSpec.CanonicalColor("112233") == "112233" &&
                ControlSpec.CanonicalColor("#GG0000") == null &&
                ControlSpec.CanonicalValue("keyboardBrightnessAc", "100") == "100" &&
                ControlSpec.CanonicalValue("keyboardBrightnessDc", "101") == null &&
                ControlSpec.CanonicalValue("keyboardBrightnessAc", "-1") == null &&
                ControlSpec.CanonicalValue("keyboardIdleTimerAc", "300") == "300" &&
                ControlSpec.CanonicalValue("keyboardIdleTimerDc", "86400") == "86400" &&
                ControlSpec.CanonicalValue("keyboardIdleTimerAc", "86401") == null &&
                ControlSpec.CanonicalValue("keyboardIdleTimerDc", "abc") == null,
                "lighting: color, brightness and idle timer values canonicalize");
            Check(report, ref failures,
                UiState.IdleTimerText("0") == "不超时" &&
                UiState.IdleTimerText("5") == "5 秒" &&
                UiState.IdleTimerText("60") == "1 分钟" &&
                UiState.IdleTimerText("300") == "5 分钟" &&
                UiState.IdleTimerText("10") == "10 秒（非预设）" &&
                UiState.WriteValueText("keyboardColor", "FFA500", "FF7300") == "#FFA500" &&
                UiState.WriteValueText("keyboardBrightnessAc", "40", "41") == "41%" &&
                UiState.KeyboardColorRequested(warm) == "FFA500",
                "lighting: idle text, color messages and saved request are localized");
        }

        private static Dictionary<string, object> LedSnapshot(bool enabled, string color,
            int ac, int dc, bool plugged)
        {
            Dictionary<string, object> snapshot = Snapshot(true, true, "");
            snapshot["keyboardLedsEnabled"] = enabled;
            snapshot["keyboardLedsEnabledKnown"] = true;
            snapshot["keyboardColor"] = color;
            snapshot["keyboardColorKnown"] = true;
            snapshot["keyboardBrightnessAc"] = ac;
            snapshot["keyboardBrightnessDc"] = dc;
            snapshot["keyboardBrightnessKnown"] = true;
            snapshot["keyboardIdleTimerAc"] = 0;
            snapshot["keyboardIdleTimerDc"] = 30;
            snapshot["keyboardIdleTimerKnown"] = true;
            snapshot["keyboardEffect"] = "Monocolor";
            snapshot["keyboardEffectKnown"] = true;
            snapshot["powerPluggedIn"] = plugged;
            snapshot["powerKnown"] = true;
            snapshot["desired"] = new Dictionary<string, string> { { "keyboardColor", color } };
            return snapshot;
        }

        private static Dictionary<string, object> DisplayModeEntry(int index, string type)
        {
            Dictionary<string, object> mode = new Dictionary<string, object>();
            mode["index"] = index;
            mode["type"] = type;
            mode["brightnessAc"] = 50;
            mode["brightnessDc"] = 40;
            mode["contrast"] = 60;
            mode["colorTemp"] = 6500;
            mode["red"] = 100;
            mode["green"] = 100;
            mode["blue"] = 100;
            return mode;
        }

        private static void ProfileConfigPageTest(StringBuilder report, ref int failures)
        {
            ProfileConfigPage page = new ProfileConfigPage();
            List<KeyValuePair<string, string>> applied = new List<KeyValuePair<string, string>>();
            page.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { applied = writes; };
            page.Show(DefaultsSnapshot(), true, false);

            Check(report, ref failures, page.RowCount == 3 &&
                page.RowLabel(0) == "性能" && page.RowLabel(1) == "平衡" && page.RowLabel(2) == "省电" &&
                page.RowValues(0) == "1/1/1/1" && page.PendingChanges().Count == 0 &&
                page.BackButtonText == "返回性能",
                "profile config: three profiles render as advanced settings");
            Check(report, ref failures, page.SelectMode("Balanced", true, true, 2) &&
                page.RowChanged(1) && page.RowValues(1) == "2/2/2/1" &&
                page.PendingChanges().Count == 1 &&
                page.PendingChanges()[0].Key == "profileConfig" &&
                page.PendingChanges()[0].Value == "Balanced|2|2|2|1",
                "profile config: an ac fan change is staged");
            Check(report, ref failures, !page.SelectMode("Performance", true, true, 3) &&
                !page.IsOptionEnabled("Performance", true, true, 3) &&
                page.IsOptionEnabled("Performance", true, true, 1) &&
                page.RowValues(0) == "1/1/1/1" && !page.RowChanged(0),
                "profile config: quiet fan is disabled and refused with performance power");

            page.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, applied.Count == 1 &&
                applied[0].Key == "profileConfig" && applied[0].Value == "Balanced|2|2|2|1",
                "profile config: apply sends only the profile configuration");
            page.ApplyCompleted(1, 0, false, "");

            Check(report, ref failures, page.IsOptionEnabled("Balanced", true, true, 3) &&
                page.SelectMode("Balanced", true, true, 3) && page.RowValues(1) == "2/3/2/1" &&
                page.SelectMode("Balanced", true, false, 1) && page.RowValues(1) == "1/1/2/1" &&
                !page.IsOptionEnabled("Balanced", true, true, 3),
                "profile config: switching power mode to performance resets quiet fan and disables it");

            page.Show(DefaultsSnapshot(), true, false, "返回风扇");
            Check(report, ref failures, page.BackButtonText == "返回风扇",
                "profile config: custom back button text reflects entry source");
            page.Show(DefaultsSnapshot(), true, false);
            Check(report, ref failures, page.BackButtonText == "返回性能",
                "profile config: default show resets back button text to performance");

            Dictionary<string, object> locked = DefaultsSnapshot();
            locked["benchmarkMode"] = true;
            locked["benchmarkModeKnown"] = true;
            locked["profile"] = "Performance";
            page.Update(locked, true, true);
            Check(report, ref failures, page.IsLocked && !page.SelectMode("Balanced", false, false, 2) &&
                page.PendingChanges().Count == 0 &&
                page.StatusText == "狂暴模式已开启，无法调整高级设置",
                "profile config: benchmark mode locks the page");
            page.Update(DefaultsSnapshot(), true, false);
            Check(report, ref failures, !page.IsLocked && page.StatusText == "调整后点击应用更改",
                "profile config: clearing benchmark restores default guidance");
            page.Update(DefaultsSnapshot(), false, false);
            Check(report, ref failures, page.IsLocked && page.StatusText == "控制服务未连接",
                "profile config: disconnect sets status text");
            page.Update(DefaultsSnapshot(), true, false);
            Check(report, ref failures, !page.IsLocked && page.StatusText == "调整后点击应用更改",
                "profile config: reconnect clears disconnect status text");
            page.SelectMode("Balanced", true, true, 2);
            page.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.ApplyCompleted(1, 0, false, "");
            page.Update(DefaultsSnapshot(), true, false);
            Check(report, ref failures, page.StatusText == "已应用 1 项",
                "profile config: periodic update preserves apply result text");
            page.Update(DefaultsSnapshot(), false, false);
            page.Update(DefaultsSnapshot(), true, false);
            Check(report, ref failures, page.StatusText == "调整后点击应用更改",
                "profile config: reconnect after apply result restores default guidance");
        }

        private static Dictionary<string, object> PowerWallSnapshot()
        {
            Dictionary<string, object> snapshot = DefaultsSnapshot();
            snapshot["cpuPowerKnown"] = true;
            snapshot["cpuPower"] = WallList(65, 90, 45, 65, 30, 60, 100, 110);
            snapshot["cpuPowerDefaults"] = WallList(65, 90, 45, 65, 30, 60, 100, 110);
            snapshot["gpuPowerKnown"] = true;
            snapshot["gpuPower"] = GpuWallList(25, 20, 0, 20, 0, 0, 45, 20);
            snapshot["gpuPowerDefaults"] = GpuWallList(25, 20, 0, 20, 0, 0, 45, 20);
            return snapshot;
        }

        private static List<object> GpuWallList(int p1, int p2, int b1, int b2, int s1, int s2, int m1, int m2)
        {
            return new List<object>
            {
                new Dictionary<string, object> { { "mode", "Performance" }, { "tgp", p1 }, { "db", p2 } },
                new Dictionary<string, object> { { "mode", "Balanced" }, { "tgp", b1 }, { "db", b2 } },
                new Dictionary<string, object> { { "mode", "BatterySaver" }, { "tgp", s1 }, { "db", s2 } },
                new Dictionary<string, object> { { "mode", "Benchmark" }, { "tgp", m1 }, { "db", m2 } }
            };
        }

        private static List<object> WallList(int p1, int p2, int b1, int b2, int s1, int s2, int m1, int m2)
        {
            return new List<object>
            {
                new Dictionary<string, object> { { "mode", "Performance" }, { "pl1", p1 }, { "pl2", p2 } },
                new Dictionary<string, object> { { "mode", "Balanced" }, { "pl1", b1 }, { "pl2", b2 } },
                new Dictionary<string, object> { { "mode", "BatterySaver" }, { "pl1", s1 }, { "pl2", s2 } },
                new Dictionary<string, object> { { "mode", "Benchmark" }, { "pl1", m1 }, { "pl2", m2 } }
            };
        }

        private static void PowerWallPageTest(StringBuilder report, ref int failures)
        {
            PowerWallPage page = new PowerWallPage();
            List<KeyValuePair<string, string>> applied = new List<KeyValuePair<string, string>>();
            page.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { applied = writes; };
            page.Show(PowerWallSnapshot(), true, false, false);

            Check(report, ref failures, page.RowCount == 4 &&
                page.RowLabel(0) == "性能" && page.RowLabel(1) == "平衡" &&
                page.RowLabel(2) == "省电" && page.RowLabel(3) == "狂暴" &&
                page.RowValues(0) == "65/90" && page.PendingChanges().Count == 0,
                "power wall: four modes render with their committed pair");

            Check(report, ref failures, page.SetWall("Balanced", false, 50) &&
                page.RowChanged(1) && page.RowValues(1) == "50/65" &&
                page.PendingChanges().Count == 1 &&
                page.PendingChanges()[0].Key == "cpuPower" &&
                page.PendingChanges()[0].Value == "Balanced|50|65",
                "power wall: a PL1 change stages one composite for that mode only");

            Check(report, ref failures, page.SetWall("BatterySaver", false, 80) &&
                page.RowValues(2) == "80/80",
                "power wall: PL2 is raised so it never sits below PL1");

            Check(report, ref failures, page.SetWall("Performance", false, 500) &&
                page.RowValues(0) == "100/100",
                "power wall: PL1 clamps to the highest value the vendor writes");

            Check(report, ref failures, page.SetWall("Performance", false, 1) &&
                page.RowValues(0) == "15/100",
                "power wall: PL1 clamps to the lowest value the vendor writes");

            page.Show(PowerWallSnapshot(), true, false, false);
            page.SetWall("Balanced", false, 50);
            page.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, applied.Count == 1 &&
                applied[0].Key == "cpuPower" && applied[0].Value == "Balanced|50|65",
                "power wall: apply sends only the changed mode");
            page.ApplyCompleted(1, 0, false, "");

            page.Show(PowerWallSnapshot(), true, true, false);
            Check(report, ref failures, !page.IsLocked && page.RowLocked(0) && page.RowLocked(1) &&
                page.RowLocked(2) && !page.RowLocked(3) &&
                !page.SetWall("Balanced", false, 50) && page.SetWall("Benchmark", false, 95) &&
                page.RowValues(3) == "95/110",
                "power wall: benchmark locks the three profile rows but not its own");

            page.Show(PowerWallSnapshot(), true, true, false);
            Check(report, ref failures, page.StatusText.IndexOf("狂暴开启", StringComparison.Ordinal) >= 0,
                "power wall: benchmark on announces its restriction in the status line");
            page.Update(PowerWallSnapshot(), true, false, false);
            Check(report, ref failures, page.StatusText == "调整后点击应用更改",
                "power wall: turning benchmark off clears the restriction line");

            page.Show(PowerWallSnapshot(), true, false, true);
            Check(report, ref failures, page.IsLocked && !page.SetWall("Performance", false, 70) &&
                page.PendingChanges().Count == 0,
                "power wall: whisper locks the whole page because the vendor owns the pair");

            Dictionary<string, object> unknown = PowerWallSnapshot();
            unknown["cpuPowerKnown"] = false;
            page.Show(unknown, true, false, false);
            Check(report, ref failures, page.IsLocked && page.PendingChanges().Count == 0,
                "power wall: an unreadable blob stays unknown and locked");

            page.Show(PowerWallSnapshot(), true, false, false);
            page.SetWall("Balanced", false, 50);
            page.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.ApplyCompleted(1, 0, false, "");
            Dictionary<string, object> committed = PowerWallSnapshot();
            committed["cpuPower"] = WallList(65, 90, 50, 65, 30, 60, 100, 110);
            page.Update(committed, true, false, false);
            Check(report, ref failures, page.RowValues(1) == "50/65" && !page.RowChanged(1) &&
                page.PendingChanges().Count == 0,
                "power wall: after apply the row keeps the committed pair instead of snapping back");

            Dictionary<string, object> custom = PowerWallSnapshot();
            custom["cpuPower"] = WallList(55, 85, 45, 65, 30, 60, 100, 110);
            page.Show(custom, true, false, false);
            int dispatches = applied.Count;
            page.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, page.RowValues(0) == "65/90" && page.RowChanged(0) &&
                page.PendingChanges().Count == 1 &&
                page.PendingChanges()[0].Value == "Performance|65|90" && applied.Count == dispatches,
                "power wall: reset stages the factory pair without writing");

            page.Show(custom, true, false, true);
            page.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, page.PendingChanges().Count == 0 && page.RowValues(0) == "55/85",
                "power wall: reset does nothing while whisper owns the pair");

            Dictionary<string, object> benchmarkCustom = PowerWallSnapshot();
            benchmarkCustom["cpuPower"] = WallList(55, 85, 45, 65, 30, 60, 95, 105);
            page.Show(benchmarkCustom, true, true, false);
            page.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, page.PendingChanges().Count == 1 &&
                page.PendingChanges()[0].Value == "Benchmark|100|110" && page.RowValues(0) == "55/85",
                "power wall: reset only stages the row benchmark leaves editable");

            Check(report, ref failures, ControlSpec.CanonicalValue("cpuPower", "Balanced|50|70") == "Balanced|50|70"
                && ControlSpec.CanonicalValue("cpuPower", "Balanced|70|50") == null
                && ControlSpec.CanonicalValue("cpuPower", "Quiet|30|60") == null
                && ControlSpec.CanonicalValue("cpuPower", "Performance|101|110") == null
                && ControlSpec.CanonicalValue("cpuPower", "Performance|70|111") == null,
                "power wall: the console canonicalizer mirrors the Core bounds");

            page.Show(PowerWallSnapshot(), true, false, false);
            Check(report, ref failures, page.RowGpuValues(0) == "25/20" && page.RowGpuValues(2) == "0/0"
                && page.RowGpuValues(3) == "45/20",
                "gpu wall: four modes render their committed TGP/DB pair");

            page.Show(PowerWallSnapshot(), true, false, false);
            page.SetGpuWall("Performance", false, 20);
            Check(report, ref failures, page.RowGpuChanged(0) && !page.RowCpuChanged(0)
                && page.PendingChanges().Count == 1
                && page.PendingChanges()[0].Key == "gpuPower"
                && page.PendingChanges()[0].Value == "Performance|20|20",
                "gpu wall: a TGP drag stages only gpuPower, never the CPU pair");

            page.Show(PowerWallSnapshot(), true, false, false);
            page.SetWall("Performance", false, 50);
            Check(report, ref failures, page.RowCpuChanged(0) && !page.RowGpuChanged(0)
                && page.PendingChanges().Count == 1
                && page.PendingChanges()[0].Key == "cpuPower",
                "gpu wall: a CPU drag still stages only cpuPower");

            page.Show(PowerWallSnapshot(), true, false, false);
            page.SetWall("Performance", false, 50);
            page.SetGpuWall("Performance", true, 10);
            Check(report, ref failures, page.PendingChanges().Count == 2,
                "gpu wall: changing both knobs on one mode stages two writes");

            page.Show(PowerWallSnapshot(), true, false, false);
            Check(report, ref failures, page.SetGpuWall("Performance", false, 0)
                && page.RowGpuValues(0) == "0/20" && page.RowGpuChanged(0),
                "gpu wall: zero is a legal staged value meaning disabled");

            Check(report, ref failures, page.SetGpuWall("Performance", false, 500)
                && page.RowGpuValues(0) == "45/20",
                "gpu wall: TGP clamps to the highest offset the vendor writes");

            Check(report, ref failures, page.SetGpuWall("Performance", true, 500)
                && page.RowGpuValues(0) == "45/20",
                "gpu wall: Dynamic Boost clamps to the vendor maximum");

            Check(report, ref failures, page.SetGpuWall("Performance", false, -5)
                && page.RowGpuValues(0) == "0/20",
                "gpu wall: a negative offset clamps to zero");

            // The vendor's own table ships cTGP off in Balanced and both knobs off in
            // BatterySaver, so the page shows those read-only. UI only: the backend still accepts them.
            page.Show(PowerWallSnapshot(), true, false, false);
            Check(report, ref failures, !page.SetGpuWall("Balanced", false, 20)
                && page.SetGpuWall("Balanced", true, 10) && page.RowGpuValues(1) == "0/10",
                "gpu wall: Balanced locks TGP but keeps Dynamic Boost editable");
            Check(report, ref failures, !page.SetGpuWall("BatterySaver", false, 10)
                && !page.SetGpuWall("BatterySaver", true, 5) && page.RowGpuValues(2) == "0/0",
                "gpu wall: BatterySaver locks both GPU knobs");

            Dictionary<string, object> gpuUnknown = PowerWallSnapshot();
            gpuUnknown["gpuPowerKnown"] = false;
            page.Show(gpuUnknown, true, false, false);
            Check(report, ref failures, page.IsLocked && !page.SetGpuWall("Performance", false, 30),
                "gpu wall: an unreadable GPU blob locks the page");

            page.Show(PowerWallSnapshot(), true, true, false);
            Check(report, ref failures, !page.SetGpuWall("Performance", false, 20)
                && page.SetGpuWall("Benchmark", false, 40) && page.RowGpuValues(3) == "40/20",
                "gpu wall: benchmark locks the three profile rows but not its own");

            page.Show(PowerWallSnapshot(), true, false, true);
            Check(report, ref failures, !page.SetGpuWall("Performance", false, 30)
                && page.PendingChanges().Count == 0,
                "gpu wall: whisper locks the GPU knobs too");

            Dictionary<string, object> gpuCustom = PowerWallSnapshot();
            gpuCustom["gpuPower"] = GpuWallList(35, 15, 20, 10, 10, 5, 45, 20);
            page.Show(gpuCustom, true, false, false);
            int gpuDispatches = applied.Count;
            page.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, page.RowGpuValues(0) == "25/20" && page.RowGpuValues(2) == "10/5"
                && page.RowGpuChanged(0) && applied.Count == gpuDispatches,
                "gpu wall: reset stages the factory TGP but leaves the locked rows alone");

            Check(report, ref failures, ControlSpec.CanonicalValue("gpuPower", "Balanced|20|10") == "Balanced|20|10"
                && ControlSpec.CanonicalValue("gpuPower", "BatterySaver|0|0") == "BatterySaver|0|0"
                && ControlSpec.CanonicalValue("gpuPower", "Quiet|25|20") == null
                && ControlSpec.CanonicalValue("gpuPower", "Performance|46|20") == null
                && ControlSpec.CanonicalValue("gpuPower", "Performance|25|21") == null
                && ControlSpec.CanonicalValue("gpuPower", "Performance|-1|10") == null,
                "gpu wall: the console canonicalizer mirrors the Core GPU bounds");

            PowerWallPage presetPage = new PowerWallPage();
            presetPage.Show(PowerWallSnapshot(), true, false, false);
            Check(report, ref failures, !presetPage.PresetReady &&
                presetPage.PresetNote == "未配置推荐预设" &&
                !presetPage.PresetButton.IsEnabled &&
                !presetPage.ApplyRecommendedPreset(),
                "power wall: an unconfigured preset keeps the preset button disabled");

            List<string> recCpu = new List<string>
            {
                "Performance|65|90", "Balanced|45|65", "BatterySaver|30|60", "Benchmark|100|110"
            };
            List<string> recGpu = new List<string>
            {
                "Performance|25|0", "Balanced|0|20", "BatterySaver|0|0", "Benchmark|25|10"
            };
            List<KeyValuePair<string, string>> presetApplied = new List<KeyValuePair<string, string>>();
            presetPage.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { presetApplied = writes; };
            presetPage.SetRecommendedPreset(recCpu, recGpu, "");
            Check(report, ref failures, presetPage.PresetReady &&
                presetPage.PresetButton.IsEnabled &&
                presetPage.ApplyRecommendedPreset() &&
                presetPage.RowGpuValues(0) == "25/0" &&
                presetPage.RowGpuValues(3) == "25/10" &&
                presetPage.PendingChanges().Count == 2 &&
                presetPage.PendingChanges()[0].Key == "gpuPower" &&
                presetPage.PendingChanges()[0].Value == "Performance|25|0" &&
                presetPage.PendingChanges()[1].Key == "gpuPower" &&
                presetPage.PendingChanges()[1].Value == "Benchmark|25|10",
                "power wall: recommended preset stages only changed cpu/gpu pairs");
            presetPage.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, presetApplied.Count == 2 &&
                presetApplied[0].Value == "Performance|25|0" &&
                presetApplied[1].Value == "Benchmark|25|10",
                "power wall: apply dispatches the staged recommended preset writes");
            presetPage.ApplyCompleted(2, 0, false, "");

            Dictionary<string, object> alreadyPreset = PowerWallSnapshot();
            alreadyPreset["gpuPower"] = GpuWallList(25, 0, 0, 20, 0, 0, 25, 10);
            presetPage.Show(alreadyPreset, true, false, false);
            Check(report, ref failures, presetPage.ApplyRecommendedPreset() &&
                presetPage.PendingChanges().Count == 0 &&
                presetPage.StatusText == "已是推荐预设",
                "power wall: applying a preset that matches live shows already-preset status");

            presetPage.Show(PowerWallSnapshot(), true, true, false);
            Check(report, ref failures, presetPage.PresetReady &&
                presetPage.ApplyRecommendedPreset() &&
                presetPage.PendingChanges().Count == 1 &&
                presetPage.PendingChanges()[0].Key == "gpuPower" &&
                presetPage.PendingChanges()[0].Value == "Benchmark|25|10" &&
                presetPage.RowGpuValues(0) == "25/20",
                "power wall: benchmark mode limits recommended preset staging to benchmark row");

            presetPage.Show(PowerWallSnapshot(), true, false, true);
            Check(report, ref failures, !presetPage.PresetReady && !presetPage.ApplyRecommendedPreset(),
                "power wall: whisper locks out the recommended preset");
            presetPage.Show(PowerWallSnapshot(), false, false, false);
            Check(report, ref failures, !presetPage.PresetReady && !presetPage.ApplyRecommendedPreset(),
                "power wall: disconnect locks out the recommended preset");
            Dictionary<string, object> unknownWall = PowerWallSnapshot();
            unknownWall["gpuPowerKnown"] = false;
            presetPage.Show(unknownWall, true, false, false);
            Check(report, ref failures, !presetPage.PresetReady && !presetPage.ApplyRecommendedPreset(),
                "power wall: unknown blobs lock out the recommended preset");

            // Locked knobs keep their line container opaque and fade only non-slider siblings.
            PowerWallPage opacityPage = new PowerWallPage();
            opacityPage.Show(PowerWallSnapshot(), true, false, false);
            Slider lockedTgp = FindControlById<Slider>(opacityPage.Root, "PowerWall.Balanced.Tgp");
            Panel tgpLine = lockedTgp == null ? null : VisualTreeHelper.GetParent(lockedTgp) as Panel;
            bool tgpSiblingsFaded = tgpLine != null && Math.Abs(tgpLine.Opacity - 1.0) < 0.001;
            if (tgpLine != null)
            {
                foreach (UIElement child in tgpLine.Children)
                {
                    if (child != lockedTgp && Math.Abs(child.Opacity - 0.45) > 0.001)
                        tgpSiblingsFaded = false;
                }
            }
            Check(report, ref failures, lockedTgp != null && !lockedTgp.IsEnabled && tgpSiblingsFaded,
                "power wall: locked knob row keeps parent opaque and fades only non-slider siblings");

            PowerWallPage statusPage = new PowerWallPage();
            statusPage.SetRecommendedPreset(recCpu, recGpu, "");
            statusPage.Show(PowerWallSnapshot(), true, false, false);
            statusPage.Update(PowerWallSnapshot(), false, false, false);
            Check(report, ref failures, statusPage.StatusText == "控制服务未连接",
                "power wall: disconnect sets status text");
            statusPage.Update(PowerWallSnapshot(), true, false, false);
            Check(report, ref failures, statusPage.StatusText == "调整后点击应用更改",
                "power wall: reconnect clears disconnect status text");
            Dictionary<string, object> gpuUnknownOnly = PowerWallSnapshot();
            gpuUnknownOnly["gpuPowerKnown"] = false;
            statusPage.Update(gpuUnknownOnly, true, false, false);
            Check(report, ref failures, statusPage.IsLocked && statusPage.StatusText == "功耗墙状态未知",
                "power wall: unknown gpu blob sets unknown status text");
            statusPage.Update(PowerWallSnapshot(), true, false, false);
            Check(report, ref failures, !statusPage.IsLocked && statusPage.StatusText == "调整后点击应用更改",
                "power wall: recovering gpu blob restores default guidance");
            statusPage.SetWall("Performance", false, 55);
            Slider perfPl1 = FindControlById<Slider>(statusPage.Root, "PowerWall.Performance.Pl1");
            statusPage.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, !statusPage.ApplyButton.IsEnabled &&
                !statusPage.ResetButton.IsEnabled &&
                !statusPage.PresetButton.IsEnabled &&
                perfPl1 != null && !perfPl1.IsEnabled && !statusPage.RowLocked(0),
                "power wall: applying disables apply, reset, preset and sliders without altering RowLocked");
            statusPage.ApplyCompleted(0, 0, true, "已有写入正在进行");
            Check(report, ref failures, statusPage.ResetButton.IsEnabled &&
                statusPage.PresetButton.IsEnabled &&
                perfPl1 != null && perfPl1.IsEnabled &&
                statusPage.StatusText.IndexOf("已有写入正在进行", StringComparison.Ordinal) >= 0,
                "power wall: rejected apply re-enables reset, preset and sliders while preserving reason");
            statusPage.Update(PowerWallSnapshot(), true, false, false);
            Check(report, ref failures, statusPage.StatusText.IndexOf("已有写入正在进行", StringComparison.Ordinal) >= 0,
                "power wall: periodic update preserves apply result text");
            statusPage.Update(PowerWallSnapshot(), false, false, false);
            statusPage.Update(PowerWallSnapshot(), true, false, false);
            Check(report, ref failures, statusPage.StatusText == "调整后点击应用更改",
                "power wall: reconnect after apply result restores default guidance");
            statusPage.Show(alreadyPreset, true, false, false);
            statusPage.ApplyRecommendedPreset();
            statusPage.Update(alreadyPreset, true, false, false);
            Check(report, ref failures, statusPage.StatusText == "已是推荐预设",
                "power wall: already-preset status survives periodic update");
            statusPage.SetRecommendedPreset(recCpu, new List<string> { "Performance|25|0" }, "");
            Check(report, ref failures, statusPage.StatusText.StartsWith("推荐预设不可用：", StringComparison.Ordinal),
                "power wall: invalid preset update replaces already-preset status with preset error");
        }

        private static void FanPageTest(StringBuilder report, ref int failures)
        {
            FanPage page = new FanPage();
            List<KeyValuePair<string, string>> applied = new List<KeyValuePair<string, string>>();
            page.ApplyRequested += delegate(List<KeyValuePair<string, string>> writes) { applied = writes; };
            page.Show(FanSnapshot(), true, false, false);

            Check(report, ref failures, page.PendingChanges().Count == 0 &&
                page.ProfileSummaryText == "档位风扇策略（外接电源）：性能：性能 · 平衡：性能 · 省电：性能",
                "fan: the summary bar shows the active power side fan strategy");
            Check(report, ref failures, page.CurveKnown && page.FanCurveKnown && !page.CurveLocked &&
                page.CurveTableCount == 12 && page.CurveRowCount == 8 &&
                page.CurveMode == 1 && page.CurveType == "Cpu" && page.SelectedCurveRow == 1 &&
                page.CurveRowText(0) == "70 / 40 / 20%" &&
                page.CurveRowText(9) == "— / — / 100%",
                "fan: the curve section hides the base row and the padding rows");
            Check(report, ref failures, page.RpmText.IndexOf("2400", StringComparison.Ordinal) >= 0 &&
                page.PowerText.IndexOf("外接电源", StringComparison.Ordinal) >= 0,
                "fan: live rpm and the current power side are shown");

            Dictionary<string, object> dcSnap = FanSnapshot();
            dcSnap["powerPluggedIn"] = false;
            List<object> dcProfiles = new List<object>
            {
                ProfileMap("Performance", 1, 1, 1, 1),
                ProfileMap("Balanced", 2, 1, 2, 2),
                ProfileMap("BatterySaver", 3, 1, 3, 3)
            };
            dcSnap["profiles"] = dcProfiles;
            page.Update(dcSnap, true, false, false);
            Check(report, ref failures,
                page.ProfileSummaryText == "档位风扇策略（电池）：性能：性能 · 平衡：标准 · 省电：静音",
                "fan: battery power switches the summary bar to the dc fan strategy");

            Dictionary<string, object> unknownPower = FanSnapshot();
            unknownPower["powerKnown"] = false;
            unknownPower["profiles"] = dcProfiles;
            page.Update(unknownPower, true, false, false);
            Check(report, ref failures,
                page.ProfileSummaryText == "档位风扇策略（外接/电池）：性能：性能/性能 · 平衡：性能/标准 · 省电：性能/静音",
                "fan: unknown power shows both ac and dc fan modes in the summary bar");

            Dictionary<string, object> missingProfiles = FanSnapshot();
            missingProfiles.Remove("profiles");
            page.Update(missingProfiles, true, false, false);
            Check(report, ref failures, page.ProfileSummaryText == "档位风扇策略：暂不可用",
                "fan: missing profiles show an unavailable summary");
            page.Update(missingProfiles, false, false, false);
            Check(report, ref failures, page.ProfileSummaryText == "档位风扇策略：控制服务未连接",
                "fan: disconnected without profiles shows a disconnected summary");

            page.Show(FanSnapshot(), true, false, false);
            Check(report, ref failures, page.SelectCurveMode(3) && page.SelectCurveType("Gpu") &&
                page.CurveMode == 3 && page.CurveType == "Gpu" && page.CurveRowCount == 8 &&
                page.SelectedCurveRow == 1,
                "fan: the curve selector switches mode and fan type");
            page.SelectCurveMode(1);
            page.SelectCurveType("Cpu");
            Check(report, ref failures, page.SelectCurveRow(1) && page.SelectedCurveRow == 1 &&
                !page.SelectCurveRow(0) && !page.SelectCurveRow(9) && page.SelectedCurveRow == 1,
                "fan: hidden and sentinel rows cannot be selected");

            Check(report, ref failures, page.NudgeCurve("up", 50) &&
                page.CurveFieldText("up") == "71" && page.NudgeCurve("up", -50) &&
                page.CurveFieldText("up") == "40" && page.NudgeCurve("up", 1) &&
                page.CurveFieldText("up") == "41",
                "fan: the first point moves freely while later points follow the previous one");
            Check(report, ref failures, page.NudgeCurve("down", 500) &&
                page.CurveFieldText("down") == "41" && page.NudgeCurve("down", -500) &&
                page.CurveFieldText("down") == "40",
                "fan: the down threshold stays between its factory cap and the previous row");
            Check(report, ref failures, page.NudgeCurve("duty", -1000) &&
                page.CurveFieldText("duty") == "24%" && page.NudgeCurve("duty", 1000) &&
                page.CurveFieldText("duty") == "40%",
                "fan: duty clamps between the neighbouring points and the factory floor");

            Check(report, ref failures, page.DragCurve(2, false, 100, 90) &&
                page.SelectedCurveRow == 2 && page.CurveRowText(2) == "72 / 42 / 45%" &&
                page.CurveStagedCount == 1 && page.PendingChanges().Count == 1 &&
                page.PendingChanges()[0].Key == "fanCurve" &&
                page.PendingChanges()[0].Value.StartsWith(
                    "Performance|Cpu|41/40/40;41/40/80;72/42/90;", StringComparison.Ordinal),
                "fan: a dragged point clamps and stages one fanCurve write for its table");

            Check(report, ref failures, page.NudgeCurve("duty", -1000) &&
                page.CurveFieldText("duty") == "40%" && page.CurveRowText(2) == "72 / 42 / 40%",
                "fan: duty never drops below the previous point");

            Check(report, ref failures, page.RestoreCurveTable() &&
                page.CurveRowText(0) == "70 / 40 / 20%" &&
                page.CurveRowText(1) == "71 / 41 / 30%" && page.CurveRowText(2) == "72 / 42 / 40%" &&
                page.CurveStagedCount == 0 && page.PendingChanges().Count == 0,
                "fan: restore returns every row, including the hidden base row, to the factory baseline");

            page.SelectCurveRow(1);
            Check(report, ref failures, page.NudgeCurve("up", -50) &&
                page.CurveRowText(0).StartsWith("40 /", StringComparison.Ordinal) &&
                page.PendingChanges().Count == 1 &&
                page.NudgeCurve("up", 50) &&
                page.CurveRowText(0).StartsWith("70 /", StringComparison.Ordinal) &&
                page.CurveRowText(1).StartsWith("71 /", StringComparison.Ordinal) &&
                page.CurveStagedCount == 0 && page.PendingChanges().Count == 0,
                "fan: raising point 1 back restores hidden row 0 and clears ghost pending change");

            Dictionary<string, object> customRow0Snap = FanSnapshot();
            List<object> customRow0Tables = FanCurveTables(true);
            Dictionary<string, object> perfCpuCustom = (Dictionary<string, object>)customRow0Tables[0];
            ((List<object>)perfCpuCustom["up"])[0] = 55;
            ((List<object>)perfCpuCustom["up"])[1] = 55;
            customRow0Snap["fanCurve"] = customRow0Tables;
            page.Show(customRow0Snap, true, false, false);
            Check(report, ref failures, page.RestoreCurveTable() &&
                page.CurveRowText(0).StartsWith("70 /", StringComparison.Ordinal) &&
                page.NudgeCurve("duty", 1) &&
                page.CurveRowText(0).StartsWith("70 /", StringComparison.Ordinal),
                "fan: nudging duty on row 1 after restore does not pull hidden row 0 back to live");
            page.Show(FanSnapshot(), true, false, false);

            Dictionary<string, object> sentinel = FanSnapshot();
            sentinel["fanCurve"] = RealCurveTables();
            sentinel["fanCurveBaseline"] = RealCurveTables();
            page.Show(sentinel, true, false, false);
            Check(report, ref failures, page.CurveRowCount == 8 &&
                page.SelectCurveRow(7) && page.NudgeCurve("duty", 100) &&
                page.CurveFieldText("duty") == "100%" && !page.SelectCurveRow(8),
                "fan: the last editable point ignores the trailing transition row duty");

            Dictionary<string, object> custom = FanSnapshot();
            custom["fanCurve"] = FanCurveTables(true);
            page.Show(custom, true, false, false);
            Check(report, ref failures, page.CurveCustom,
                "fan: a customised table is reported as custom");

            page.Show(FanSnapshot(), true, false, false);
            page.NudgeCurve("duty", 20);
            Check(report, ref failures, page.PendingChanges().Count == 1 &&
                page.PendingChanges()[0].Key == "fanCurve",
                "fan: curve edit stages only a fanCurve write");
            applied.Clear();
            page.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(report, ref failures, applied.Count == 1 &&
                applied[0].Key == "fanCurve",
                "fan: apply sends only the staged curve");
            page.ApplyCompleted(1, 0, false, "");
            Check(report, ref failures, page.PendingChanges().Count == 0,
                "fan: a completed apply clears the staged curve batch");

            page.Show(FanSnapshot(), true, false, true);
            Check(report, ref failures, page.CurveLocked && !page.NudgeCurve("duty", 20) &&
                !page.DragCurve(1, false, 60, 60) && !page.RestoreCurveTable() &&
                page.CurveNote == "Whisper 已开启，风扇曲线由厂商接管。",
                "fan: whisper locks the curve editor");

            page.Show(FanSnapshot(), true, true, false);
            Check(report, ref failures, page.CurveLocked && !page.NudgeCurve("duty", 20) &&
                page.CurveNote == "狂暴模式已开启，无法调整风扇曲线。",
                "fan: benchmark mode locks the curve editor");

            page.Show(FanSnapshot(), true, false, false);
            page.NudgeCurve("duty", 20);
            Dictionary<string, object> locked = FanSnapshot();
            locked["benchmarkMode"] = true;
            locked["benchmarkModeKnown"] = true;
            page.Update(locked, true, true, false);
            Check(report, ref failures, page.IsLocked && page.StagedCount == 0 &&
                page.CurveStagedCount == 0,
                "fan: benchmark mode rising clears the staged curves and fan modes");

            page.Show(FanSnapshot(), true, false, false);
            page.NudgeCurve("duty", 20);
            page.Update(FanSnapshot(), false, false, false);
            Check(report, ref failures, page.IsLocked && page.CurveLocked && page.StagedCount == 1 &&
                page.CurveNote == "控制服务未连接。" && !page.NudgeCurve("duty", 20),
                "fan: disconnect locks the editor and keeps the staged batch");

            Dictionary<string, object> noCurve = FanSnapshot();
            noCurve["fanCurveDefaultsKnown"] = false;
            FanPage bare = new FanPage();
            bare.Show(noCurve, true, false, false);
            Check(report, ref failures, !bare.CurveKnown && bare.CurveLocked &&
                bare.CurveNote == "厂商默认曲线不可用。",
                "fan: an unavailable default curve degrades to a note");

            Dictionary<string, object> noState = FanSnapshot();
            noState["fanCurveKnown"] = false;
            FanPage stale = new FanPage();
            stale.Show(noState, true, false, false);
            Check(report, ref failures, stale.CurveLocked && !stale.NudgeCurve("duty", 20) &&
                stale.CurveNote == "自定义曲线状态不可用。",
                "fan: a missing fan curve state locks the editor with a note");

            Dictionary<string, object> noRpm = FanSnapshot();
            noRpm["metrics"] = new Dictionary<string, object>();
            FanPage quiet = new FanPage();
            quiet.Show(noRpm, true, false, false);
            Check(report, ref failures, quiet.RpmText == "风扇转速 —",
                "fan: missing fan metrics show an unknown rpm");

            string fanCurveText = FanCurveText();
            Check(report, ref failures,
                ControlSpec.CanonicalValue("fanCurve", fanCurveText) == fanCurveText
                && ControlSpec.CanonicalValue("fanCurve", fanCurveText.Replace("Performance", "Turbo")) == null
                && ControlSpec.CanonicalValue("fanCurve", fanCurveText.Replace("|Cpu|", "|Fan|")) == null
                && ControlSpec.CanonicalValue("fanCurve",
                    fanCurveText.Substring(0, fanCurveText.LastIndexOf(';')) + ";100/50/40;100/60/40") == null
                && ControlSpec.CanonicalValue("fanCurve", fanCurveText.Replace("/200;", "/201;")) == null,
                "fan: the console canonicalizer mirrors the Core curve structure");

            string baseCpu = FanCurveText();
            string presetCpu = baseCpu.Replace("71/41/60;", "71/41/70;");
            string presetGpu = presetCpu.Replace("|Cpu|", "|Gpu|");
            List<string> validPreset = new List<string> { presetCpu, presetGpu };

            FanPage presetPage = new FanPage();
            presetPage.Show(FanSnapshot(), true, false, false);
            Check(report, ref failures, !presetPage.CurvePresetReady &&
                presetPage.CurvePresetNote == "未配置推荐预设" &&
                !presetPage.ApplyRecommendedPreset(),
                "fan: an unconfigured preset stays disabled with a note");

            presetPage.SetRecommendedPreset(validPreset, "");
            presetPage.SelectCurveMode(2);
            Check(report, ref failures, presetPage.CurvePresetReady &&
                presetPage.ApplyRecommendedPreset() &&
                presetPage.CurveMode == 1 &&
                presetPage.PendingChanges().Count == 2 &&
                presetPage.PendingChanges()[0].Key == "fanCurve" &&
                presetPage.PendingChanges()[0].Value.StartsWith("Performance|Cpu|", StringComparison.Ordinal) &&
                presetPage.PendingChanges()[1].Key == "fanCurve" &&
                presetPage.PendingChanges()[1].Value.StartsWith("Performance|Gpu|", StringComparison.Ordinal),
                "fan: recommended preset switches to performance and stages cpu+gpu tables");

            FanPage alreadyPage = new FanPage();
            alreadyPage.SetRecommendedPreset(new List<string> { baseCpu, baseCpu.Replace("|Cpu|", "|Gpu|") }, "");
            alreadyPage.Show(FanSnapshot(), true, false, false);
            Check(report, ref failures, alreadyPage.CurvePresetReady &&
                alreadyPage.ApplyRecommendedPreset() &&
                alreadyPage.PendingChanges().Count == 0 &&
                alreadyPage.StatusText == "已是推荐预设",
                "fan: applying a preset that already matches live leaves nothing staged");

            string lowDutyCpu = baseCpu.Replace("71/41/60;", "71/41/20;");
            presetPage.SetRecommendedPreset(new List<string> { lowDutyCpu, presetGpu }, "");
            Check(report, ref failures, !presetPage.CurvePresetReady &&
                !presetPage.ApplyRecommendedPreset() &&
                presetPage.CurvePresetNote.IndexOf("原厂安全下限", StringComparison.Ordinal) >= 0 &&
                presetPage.CurveNote.IndexOf("原厂安全下限", StringComparison.Ordinal) >= 0,
                "fan: an incompatible preset disables the button and reports the conflict");

            presetPage.SetRecommendedPreset(validPreset, "");
            presetPage.Show(FanSnapshot(), true, false, true);
            Check(report, ref failures, !presetPage.CurvePresetReady && !presetPage.ApplyRecommendedPreset(),
                "fan: whisper locks out the recommended preset");
            presetPage.Show(FanSnapshot(), true, true, false);
            Check(report, ref failures, !presetPage.CurvePresetReady && !presetPage.ApplyRecommendedPreset(),
                "fan: benchmark locks out the recommended preset");
            presetPage.Show(FanSnapshot(), false, false, false);
            Check(report, ref failures, !presetPage.CurvePresetReady && !presetPage.ApplyRecommendedPreset(),
                "fan: disconnect locks out the recommended preset");

            FanPage statusPage = new FanPage();
            statusPage.SetRecommendedPreset(new List<string> { baseCpu, baseCpu.Replace("|Cpu|", "|Gpu|") }, "");
            statusPage.Show(FanSnapshot(), true, false, false);
            statusPage.Update(FanSnapshot(), false, false, false);
            Check(report, ref failures, statusPage.StatusText == "控制服务未连接",
                "fan: disconnect sets status text");
            statusPage.Update(FanSnapshot(), true, false, false);
            Check(report, ref failures, statusPage.StatusText == "调整后点击应用更改",
                "fan: reconnect clears disconnect status text");
            statusPage.Update(FanSnapshot(), true, false, true);
            Check(report, ref failures, statusPage.StatusText == "当前不可调整风扇曲线",
                "fan: whisper lock sets status text");
            statusPage.Update(FanSnapshot(), true, false, false);
            Check(report, ref failures, statusPage.StatusText == "调整后点击应用更改",
                "fan: clearing whisper restores default guidance");
            statusPage.NudgeCurve("duty", 20);
            statusPage.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            statusPage.ApplyCompleted(1, 0, false, "");
            statusPage.Update(FanSnapshot(), true, false, false);
            Check(report, ref failures, statusPage.StatusText == "已应用 1 项",
                "fan: periodic update preserves apply result text");
            statusPage.Update(FanSnapshot(), false, false, false);
            statusPage.Update(FanSnapshot(), true, false, false);
            Check(report, ref failures, statusPage.StatusText == "调整后点击应用更改",
                "fan: reconnect after apply result restores default guidance");
            statusPage.ApplyRecommendedPreset();
            statusPage.Update(FanSnapshot(), true, false, false);
            Check(report, ref failures, statusPage.StatusText == "已是推荐预设",
                "fan: already-preset status survives periodic update");

            FanCurveChart chart = new FanCurveChart();
            FieldInfo dragRowField = typeof(FanCurveChart).GetField("_dragRow",
                BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo lostCapture = typeof(FanCurveChart).GetMethod("OnLostMouseCapture",
                BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo mouseMove = typeof(FanCurveChart).GetMethod("OnMouseMove",
                BindingFlags.Instance | BindingFlags.NonPublic);
            int draggedEvents = 0;
            chart.PointDragged += delegate(int row, bool down, int temp, int duty) { draggedEvents++; };
            MouseEventArgs moveArgs = new MouseEventArgs(Mouse.PrimaryDevice, 0);
            dragRowField.SetValue(chart, 1);
            lostCapture.Invoke(chart, new object[] { moveArgs });
            Check(report, ref failures, (int)dragRowField.GetValue(chart) == -1,
                "fan chart: losing mouse capture cancels active drag");
            dragRowField.SetValue(chart, 1);
            mouseMove.Invoke(chart, new object[] { moveArgs });
            Check(report, ref failures, (int)dragRowField.GetValue(chart) == -1 && draggedEvents == 0,
                "fan chart: mouse move without capture or pressed left button cancels drag without moving");
            dragRowField.SetValue(chart, 1);
            chart.SetEnabled(false);
            Check(report, ref failures, (int)dragRowField.GetValue(chart) == -1,
                "fan chart: disabling chart cancels active drag");

            FieldInfo themeChangedField = typeof(Theme).GetField("Changed",
                BindingFlags.Static | BindingFlags.NonPublic);
            FieldInfo chartSubscribedField = typeof(FanCurveChart).GetField("_themeSubscribed",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Delegate beforeChanged = (Delegate)themeChangedField.GetValue(null);
            int beforeCount = beforeChanged == null ? 0 : beforeChanged.GetInvocationList().Length;
            FanCurveChart lifecycleChart = new FanCurveChart();
            Delegate afterCtor = (Delegate)themeChangedField.GetValue(null);
            int ctorCount = afterCtor == null ? 0 : afterCtor.GetInvocationList().Length;
            Check(report, ref failures,
                !(bool)chartSubscribedField.GetValue(lifecycleChart) && ctorCount == beforeCount,
                "fan chart: constructor does not subscribe static Theme.Changed");
            lifecycleChart.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            lifecycleChart.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Delegate afterLoad = (Delegate)themeChangedField.GetValue(null);
            int loadCount = afterLoad == null ? 0 : afterLoad.GetInvocationList().Length;
            Check(report, ref failures,
                (bool)chartSubscribedField.GetValue(lifecycleChart) && loadCount == beforeCount + 1,
                "fan chart: repeated Loaded subscribes Theme.Changed exactly once");
            lifecycleChart.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Delegate afterUnload = (Delegate)themeChangedField.GetValue(null);
            int unloadCount = afterUnload == null ? 0 : afterUnload.GetInvocationList().Length;
            Check(report, ref failures,
                !(bool)chartSubscribedField.GetValue(lifecycleChart) && unloadCount == beforeCount,
                "fan chart: Unloaded detaches Theme.Changed subscription");

            Window chartHost = new Window();
            chartHost.Width = 200;
            chartHost.Height = 160;
            chartHost.ShowInTaskbar = false;
            chartHost.WindowStyle = WindowStyle.None;
            chartHost.Left = -10000;
            chartHost.Top = -10000;
            chartHost.Content = lifecycleChart;
            chartHost.Show();
            chartHost.Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(delegate { }));
            bool subscribedInWindow = (bool)chartSubscribedField.GetValue(lifecycleChart);
            chartHost.Close();
            chartHost.Dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));
            Delegate afterClose = (Delegate)themeChangedField.GetValue(null);
            int closeCount = afterClose == null ? 0 : afterClose.GetInvocationList().Length;
            Check(report, ref failures,
                subscribedInWindow && !(bool)chartSubscribedField.GetValue(lifecycleChart) && closeCount == beforeCount,
                "fan chart: closing host window fires Unloaded and detaches Theme.Changed");

            FanPage guardPage = new FanPage();
            guardPage.SetRecommendedPreset(validPreset, "");
            guardPage.Show(FanSnapshot(), true, false, false);
            Button presetButton = FindControlById<Button>(guardPage.Root, "Fan.Curve.Preset");
            Button mode1Btn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Mode.1");
            Button mode2Btn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Mode.2");
            Button cpuBtn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Type.Cpu");
            Button gpuBtn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Type.Gpu");
            Check(report, ref failures, presetButton != null &&
                Convert.ToString(presetButton.Content, CultureInfo.InvariantCulture) == "性能档推荐预设" &&
                mode1Btn != null && Convert.ToString(mode1Btn.Content, CultureInfo.InvariantCulture) == "性能" &&
                cpuBtn != null && Convert.ToString(cpuBtn.Content, CultureInfo.InvariantCulture) == "CPU" &&
                gpuBtn != null && Convert.ToString(gpuBtn.Content, CultureInfo.InvariantCulture) == "GPU",
                "fan: preset label scopes to performance and clean selectors have no dirty marker");

            int confirmCalls = 0;
            bool confirmReply = false;
            guardPage.SetPresetConfirm(delegate(string title, string body, string confirmText, string cancelText)
            {
                confirmCalls++;
                return confirmReply;
            });

            // Editing only mode 2 (Standard) must not prompt when applying Performance preset.
            guardPage.SelectCurveMode(2);
            guardPage.NudgeCurve("duty", 10);
            mode1Btn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Mode.1");
            mode2Btn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Mode.2");
            cpuBtn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Type.Cpu");
            gpuBtn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Type.Gpu");
            Check(report, ref failures,
                mode1Btn != null && Convert.ToString(mode1Btn.Content, CultureInfo.InvariantCulture) == "性能" &&
                mode2Btn != null && Convert.ToString(mode2Btn.Content, CultureInfo.InvariantCulture) == "标准 ·" &&
                cpuBtn != null && Convert.ToString(cpuBtn.Content, CultureInfo.InvariantCulture) == "CPU ·" &&
                gpuBtn != null && Convert.ToString(gpuBtn.Content, CultureInfo.InvariantCulture) == "GPU",
                "fan: selector buttons append dirty dot only for mode/table with staged edits");
            Check(report, ref failures, guardPage.ApplyRecommendedPreset() &&
                confirmCalls == 0 && guardPage.CurveMode == 1,
                "fan: clean performance tables apply preset without confirmation even when standard mode is dirty");

            // Now Performance CPU/GPU are dirty; cancel must leave them untouched, confirm must apply.
            guardPage.Show(FanSnapshot(), true, false, false);
            guardPage.NudgeCurve("duty", 20);
            string beforeCancel = guardPage.CurveRowText(1);
            confirmCalls = 0;
            confirmReply = false;
            guardPage.SelectCurveMode(2);
            mode1Btn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Mode.1");
            cpuBtn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Type.Cpu");
            Check(report, ref failures,
                mode1Btn != null && Convert.ToString(mode1Btn.Content, CultureInfo.InvariantCulture) == "性能 ·" &&
                cpuBtn != null && Convert.ToString(cpuBtn.Content, CultureInfo.InvariantCulture) == "CPU",
                "fan: switching to clean mode keeps dot on dirty mode button and hides it on clean type button");
            Check(report, ref failures, !guardPage.ApplyRecommendedPreset() &&
                confirmCalls == 1 && guardPage.CurveMode == 2 &&
                guardPage.SelectCurveMode(1) && guardPage.CurveRowText(1) == beforeCancel,
                "fan: cancelling preset overwrite keeps staged performance edits and current mode");
            confirmReply = true;
            guardPage.SelectCurveMode(2);
            Check(report, ref failures, guardPage.ApplyRecommendedPreset() &&
                confirmCalls == 2 && guardPage.CurveMode == 1 &&
                guardPage.CurveRowText(1) != beforeCancel &&
                guardPage.PendingChanges().Count == 2,
                "fan: confirming preset overwrite switches to performance and applies preset tables");
            guardPage.RestoreCurveTable();
            cpuBtn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Type.Cpu");
            gpuBtn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Type.Gpu");
            mode1Btn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Mode.1");
            Check(report, ref failures,
                cpuBtn != null && Convert.ToString(cpuBtn.Content, CultureInfo.InvariantCulture) == "CPU" &&
                gpuBtn != null && Convert.ToString(gpuBtn.Content, CultureInfo.InvariantCulture) == "GPU ·" &&
                mode1Btn != null && Convert.ToString(mode1Btn.Content, CultureInfo.InvariantCulture) == "性能 ·",
                "fan: restoring cpu clears cpu dot while keeping mode dot for dirty gpu table");
            guardPage.SelectCurveType("Gpu");
            guardPage.RestoreCurveTable();
            gpuBtn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Type.Gpu");
            mode1Btn = FindControlById<Button>(guardPage.Root, "Fan.Curve.Mode.1");
            Check(report, ref failures,
                gpuBtn != null && Convert.ToString(gpuBtn.Content, CultureInfo.InvariantCulture) == "GPU" &&
                mode1Btn != null && Convert.ToString(mode1Btn.Content, CultureInfo.InvariantCulture) == "性能",
                "fan: restoring last dirty table clears both type and mode dots");
        }

        private static void FanNavigationTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
                CallWindow(window, "OnSnapshot", FanSnapshot(), false, false);
                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetInt(dump, "tileReady") == 1 &&
                    UiState.GetInt(dump, "catalogTakenOver") == 1 &&
                    UiState.GetString(dump, "page") == "control",
                    "fan navigation: a supported fan group becomes ready");

                CallWindow(window, "OpenTile", "fan");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "fan" &&
                    UiState.GetString(dump, "group") == "fan" &&
                    UiState.GetString(dump, "groupState") == "ready" &&
                    UiState.GetString(dump, "fanProfileSummary").IndexOf("外接电源", StringComparison.Ordinal) >= 0 &&
                    UiState.GetBool(dump, "fanCurveDefaultsKnown") &&
                    UiState.GetInt(dump, "fanCurveTableCount") == 12 &&
                    UiState.GetInt(dump, "fanCurveRowCount") == 8 &&
                    UiState.GetBool(dump, "fanCurveKnown") &&
                    UiState.GetInt(dump, "fanCurveMode") == 1 &&
                    UiState.GetString(dump, "fanCurveType") == "Cpu" &&
                    UiState.GetBool(dump, "fanCurvePresetReady") == false &&
                    UiState.GetString(dump, "fanCurvePresetNote").Length > 0 &&
                    UiState.GetInt(dump, "fanCurveSelectedRow") == 1 &&
                    UiState.GetInt(dump, "fanCurveStaged") == 0 &&
                    !UiState.GetBool(dump, "fanCurveLocked") &&
                    !UiState.GetBool(dump, "fanCurveCustomized") &&
                    UiState.GetString(dump, "fanRpm").IndexOf("2400", StringComparison.Ordinal) >= 0,
                    "fan navigation: the fan tile opens the fan page and dumps its fields");

                FanPage fanPage = typeof(MainWindow).GetProperty("_fanPage",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window, null) as FanPage;
                ProfileConfigPage profileConfigPage = typeof(MainWindow).GetProperty("_profileConfigPage",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window, null) as ProfileConfigPage;
                Check(report, ref failures, fanPage != null && fanPage.NudgeCurve("duty", 20),
                    "fan navigation: curve edit stages before opening profile config");

                string baseCpu = FanCurveText();
                string presetCpu = baseCpu.Replace("71/41/60;", "71/41/70;");
                string presetGpu = presetCpu.Replace("|Cpu|", "|Gpu|");
                fanPage.SetRecommendedPreset(new List<string> { presetCpu, presetGpu }, "");
                int mainConfirmCalls = 0;
                window.SetConfirmPrompt(delegate(string title, string body, string confirmText, string cancelText)
                {
                    mainConfirmCalls++;
                    return false;
                });
                Check(report, ref failures, !fanPage.ApplyRecommendedPreset() &&
                    mainConfirmCalls == 1 && fanPage.CurveStagedCount == 1,
                    "fan navigation: main window wires fan preset overwrite through confirm prompt");

                CallWindow(window, "OpenProfileConfigFromFan");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "profileConfig" &&
                    UiState.GetString(dump, "group") == "fan" &&
                    UiState.GetInt(dump, "profileConfigRows") == 3 &&
                    profileConfigPage != null && profileConfigPage.BackButtonText == "返回风扇",
                    "fan navigation: fan page opens profile config with return to fan");

                CallWindow(window, "BackFromProfileConfig");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "fan" &&
                    UiState.GetInt(dump, "fanCurveStaged") == 1,
                    "fan navigation: returning from profile config keeps staged curve edits");

                CallWindow(window, "BackToControl");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "control",
                    "fan navigation: the fan page returns to the control page");
            }
            finally
            {
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private static void DisplayNavigationTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelfTest." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
                Dictionary<string, object> snapshot = DisplaySnapshot();
                List<object> groups = new List<object>();
                groups.Add(FakeCatalogGroup("display", new object[]
                {
                    FakeCatalogItem("displayMode", "DisplaySettings", true),
                    FakeCatalogItem("displaySettings", "DisplaySettings", true),
                    FakeCatalogItem("vendorConsole", "", true)
                }));
                Dictionary<string, object> catalog = new Dictionary<string, object>();
                catalog["groups"] = groups;
                snapshot["catalog"] = catalog;
                snapshot["features"] = new List<object> { "DisplaySettings" };
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                CallWindow(window, "OpenTile", "display");
                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "display" &&
                    UiState.GetString(dump, "group") == "display" &&
                    UiState.GetInt(dump, "displayRowCount") == 6 &&
                    UiState.GetString(dump, "displayEditMode") == "Video" &&
                    UiState.GetBool(dump, "displayManagement") &&
                    UiState.GetBool(dump, "displayManagementKnown") &&
                    !UiState.GetBool(dump, "displayVendorConsole") &&
                    !UiState.GetBool(dump, "displayLocked"),
                    "display navigation: the display tile opens the display page and dumps its state");

                Check(report, ref failures, UiState.GetString(dump, "displayEffectState") == "blocked" &&
                    UiState.GetString(dump, "displayEffectText").IndexOf("已屏蔽", StringComparison.Ordinal) >= 0,
                    "display navigation: the effect state and its text are dumped");

                PropertyInfo displayProperty = typeof(MainWindow).GetProperty("_displayPage",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                DisplayPage displayPage = (DisplayPage)displayProperty.GetValue(window, null);
                displayPage.SelectEditMode("Reading");
                displayPage.SetField("BrightnessAc", 40);
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                IList stagedFields = dump["displayStagedFields"] as IList;
                Dictionary<string, object> stagedField = stagedFields != null && stagedFields.Count == 1
                    ? stagedFields[0] as Dictionary<string, object> : null;
                Check(report, ref failures, UiState.GetInt(dump, "displayStaged") == 1 &&
                    stagedField != null &&
                    UiState.GetString(stagedField, "item") == "displayModeConfig" &&
                    UiState.GetString(stagedField, "value") == "Reading|40|50|50|5000|128|128|128",
                    "display navigation: the dump lists every staged field with its canonical value");

                CallWindow(window, "BackToControl");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "control" &&
                    UiState.GetInt(dump, "displayRowCount") == 0,
                    "display navigation: returning to control clears the display row count");
            }
            finally
            {
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private static void DisplayEffectStateTest(StringBuilder report, ref int failures)
        {
            Dictionary<string, object> snapshot = DisplaySnapshot();
            DisplayPage page = new DisplayPage();
            page.Show(snapshot, true);
            Check(report, ref failures, page.EffectState == "blocked" &&
                page.EffectText.IndexOf("已屏蔽", StringComparison.Ordinal) >= 0,
                "display effect: a blocked component reports that edits only touch the vendor archive");

            Dictionary<string, object> unknown = DisplaySnapshot();
            unknown["vendorConsoleKnown"] = false;
            page.Show(unknown, true);
            Check(report, ref failures, page.EffectState == "unknown",
                "display effect: an unknown component is its own state");

            Dictionary<string, object> off = DisplaySnapshot();
            off["vendorConsoleEnabled"] = true;
            off["vendorConsoleRunning"] = true;
            off["displayModeManagement"] = false;
            page.Show(off, true);
            Check(report, ref failures, page.EffectState == "management-off",
                "display effect: management off outranks a running component");

            Dictionary<string, object> idle = DisplaySnapshot();
            idle["vendorConsoleEnabled"] = true;
            page.Show(idle, true);
            Check(report, ref failures, page.EffectState == "enabled-idle",
                "display effect: enabled without a process is a legal pre-edit state");

            Dictionary<string, object> active = DisplaySnapshot();
            active["vendorConsoleEnabled"] = true;
            active["vendorConsoleRunning"] = true;
            page.Show(active, true);
            Check(report, ref failures, page.EffectState == "active",
                "display effect: a running component with management on is active");

            Dictionary<string, object> mgmtUnknown = DisplaySnapshot();
            mgmtUnknown["displayModeManagementKnown"] = false;
            page.Show(mgmtUnknown, true);
            Check(report, ref failures, page.EffectState == "locked",
                "display effect: unknown management locks the state line");

            Dictionary<string, object> noModes = DisplaySnapshot();
            noModes["displayModes"] = new List<object>();
            page.Show(noModes, true);
            Check(report, ref failures, page.EffectState == "locked",
                "display effect: no saved mode locks the state line");

            page.Show(snapshot, false);
            Check(report, ref failures, page.EffectState == "locked",
                "display effect: a disconnected session locks the state line");

            // Editing stays available in every non-locked state, and staging survives the flips.
            page.Show(snapshot, true);
            page.SelectEditMode("Reading");
            page.SetField("BrightnessAc", 40);
            page.Show(off, true);
            page.Show(idle, true);
            page.Show(active, true);
            page.Show(snapshot, false);
            page.Show(snapshot, true);
            Check(report, ref failures, page.RowCount == 6 &&
                page.PendingChanges().Count == 1 &&
                page.PendingChanges()[0].Value == "Reading|40|50|50|5000|128|128|128" &&
                page.RowState(4) == "ready" && page.RowState(5) == "ready",
                "display effect: state flips keep six sections, the staged edit and editable colour rows");

            Check(report, ref failures,
                ControlSpec.CanonicalValue("displayModeConfig", "Reading|040|50|50|6000|128|128|128")
                    == "Reading|40|50|50|6000|128|128|128",
                "display config: leading zeros are canonicalized away");
            Check(report, ref failures,
                ControlSpec.CanonicalValue("displayModeConfig", "Standard|0|0|0|4000|0|0|0")
                    == "Standard|0|0|0|4000|0|0|0" &&
                ControlSpec.CanonicalValue("displayModeConfig", "Custom|100|100|100|10000|255|255|255")
                    == "Custom|100|100|100|10000|255|255|255",
                "display config: both range endpoints are accepted");

            string[] invalid =
            {
                "NoSuchMode|40|50|50|6000|128|128|128",
                "Reading|101|50|50|6000|128|128|128",
                "Reading|40|-1|50|6000|128|128|128",
                "Reading|40|50|101|6000|128|128|128",
                "Reading|40|50|50|6050|128|128|128",
                "Reading|40|50|50|3900|128|128|128",
                "Reading|40|50|50|10100|128|128|128",
                "Reading|40|50|50|6000|256|128|128",
                "Reading|40|50|50|6000|128|-1|128",
                "Reading|40|50|50|6000|128|128|256",
                "Reading|40|50|50|6000|128|128",
                "Reading|40|50|50|6000|128|128|128|0",
                "Reading|x|50|50|6000|128|128|128",
                ""
            };
            bool allRejected = true;
            foreach (string value in invalid)
            {
                if (ControlSpec.CanonicalValue("displayModeConfig", value) != null) allRejected = false;
            }
            Check(report, ref failures, allRejected,
                "display config: bad mode, out-of-range fields, non-step colour temp and wrong segment counts are rejected");
        }

        private static void DisplayApplyTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelfTest." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
                FakeWriteClient client = new FakeWriteClient();
                window.SetWriteClientForTest(client);
                window.SetProfileSettleMsForTest(0);
                Dictionary<string, object> snapshot = DisplaySnapshot();
                CallWindow(window, "OnSnapshot", snapshot, false, false);

                DisplayPage page = (DisplayPage)typeof(MainWindow)
                    .GetProperty("_displayPage", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window, null);
                page.SelectEditMode("Reading");
                page.SetField("BrightnessAc", 40);
                page.SetField("ColorTemp", 6000);
                CallWindow(window, "OnSnapshot", snapshot, false, false);

                // Drive the button, not the page staging: ApplyRequested is the path the gates missed.
                typeof(DisplayPage).GetMethod("RequestApply", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(page, null);
                window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));

                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, client.Requests.Count == 1 &&
                    client.Requests[0].Key == "displayModeConfig" &&
                    client.Requests[0].Value == "Reading|40|50|50|6000|128|128|128" &&
                    UiState.GetString(dump, "writeState") == "done" &&
                    UiState.GetInt(dump, "writeFailed") == 0 &&
                    UiState.GetString(dump, "lastMessage").IndexOf("无效写入", StringComparison.Ordinal) < 0,
                    "display apply: a staged colour edit reaches the write client through MainWindow");

                // A colour edit must not take the rest of the batch down with it.
                page.SelectConsole("true");
                page.SetField("BrightnessAc", 40);
                typeof(DisplayPage).GetMethod("RequestApply", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(page, null);
                window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));

                dump = ReadDump(dumpPath);
                Check(report, ref failures, client.Requests.Count == 3 &&
                    client.Requests[1].Key == "vendorConsole" && client.Requests[1].Value == "true" &&
                    client.Requests[2].Key == "displayModeConfig" &&
                    client.Requests[2].Value == "Reading|40|50|50|5000|128|128|128" &&
                    UiState.GetString(dump, "writeState") == "done" &&
                    UiState.GetInt(dump, "displayStaged") == 0,
                    "display apply: a mixed batch sends the component switch and the colour edit in order");

                MethodInfo apply = typeof(MainWindow).GetMethod("StartDisplayApply",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                apply.Invoke(window, new object[]
                {
                    new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("vendorConsole", "true"),
                        new KeyValuePair<string, string>("displayModeConfig", "Reading|40|50|50|6050|128|128|128")
                    }
                });
                window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));

                dump = ReadDump(dumpPath);
                Check(report, ref failures, client.Requests.Count == 3 &&
                    UiState.GetString(dump, "lastMessage").IndexOf("无效写入：displayModeConfig", StringComparison.Ordinal) >= 0,
                    "display apply: an illegal colour value is refused locally before anything is sent");

                // Reply snapshots must reach DisplayPage immediately so ApplyCompleted does not snap back.
                Dictionary<string, object> replySnap = DisplaySnapshot();
                replySnap["vendorConsoleEnabled"] = true;
                window.SetWriteClientForTest(new SnapshotWriteClient(replySnap));
                page.SelectConsole("true");
                typeof(DisplayPage).GetMethod("RequestApply", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(page, null);
                window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));
                Check(report, ref failures, page.ConsoleNote == "已启用，下次登录后才会生效" &&
                    page.PendingChanges().Count == 0,
                    "display apply: UpdateAfterWrite refreshes DisplayPage from the reply snapshot");
            }
            finally
            {
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private sealed class SnapshotWriteClient : IWriteClient
        {
            private readonly Dictionary<string, object> _snapshot;

            public SnapshotWriteClient(Dictionary<string, object> snapshot)
            {
                _snapshot = snapshot;
            }

            public bool Refresh()
            {
                return true;
            }

            public bool SendSet(string item, string value, int timeoutMs, Action<WriteReply> onReply)
            {
                WriteReply reply = new WriteReply();
                reply.Id = 1;
                reply.Item = item;
                reply.Requested = value;
                reply.Observed = value;
                reply.Confirmed = true;
                reply.Snapshot = _snapshot;
                if (onReply != null) onReply(reply);
                return true;
            }
        }

        private static void SetOnceTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                List<KeyValuePair<string, string>> setOnce = new List<KeyValuePair<string, string>>();
                setOnce.Add(new KeyValuePair<string, string>("profile", "Performance"));
                setOnce.Add(new KeyValuePair<string, string>("whisperMode", "Quieter"));

                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false,
                    "control", null, setOnce);
                FakeWriteClient client = new FakeWriteClient();
                window.SetWriteClientForTest(client);
                window.SetProfileSettleMsForTest(0);
                CallWindow(window, "OnSnapshot", DefaultsSnapshot(), false, false);

                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, client.Requests.Count == 2 &&
                    client.Requests[0].Key == "profile" && client.Requests[0].Value == "Performance" &&
                    client.Requests[1].Key == "whisperMode" && client.Requests[1].Value == "Quieter" &&
                    UiState.GetBool(dump, "setOnceDone") &&
                    UiState.GetInt(dump, "setOnceConfirmed") == 2 &&
                    UiState.GetInt(dump, "setOnceFailed") == 0,
                    "set-once: the sequence runs through the write client");

                IList results = dump["setOnceResults"] as IList;
                Check(report, ref failures, results != null && results.Count == 2,
                    "set-once: per-item results are dumped");
            }
            finally
            {
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private static void UnsentWriteTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                List<KeyValuePair<string, string>> setOnce = new List<KeyValuePair<string, string>>();
                setOnce.Add(new KeyValuePair<string, string>("profile", "Performance"));
                setOnce.Add(new KeyValuePair<string, string>("whisperMode", "Quieter"));

                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false,
                    "control", null, setOnce);
                UnsentWriteClient client = new UnsentWriteClient();
                window.SetWriteClientForTest(client);
                window.SetProfileSettleMsForTest(0);
                CallWindow(window, "OnSnapshot", DefaultsSnapshot(), false, false);

                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, client.Requests.Count == 1 &&
                    !UiState.GetBool(dump, "writeActive") &&
                    UiState.GetBool(dump, "setOnceDone") &&
                    UiState.GetString(dump, "lastMessage").IndexOf("写入未发出", StringComparison.Ordinal) >= 0,
                    "write: a rejected send closes the sequence instead of hanging");

                // A stuck _writeActive would reject this start with "已有写入正在进行".
                MethodInfo start = typeof(MainWindow).GetMethod("StartWriteSequence",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                object[] args =
                {
                    new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("profile", "Balanced")
                    },
                    "settings", null, null
                };
                bool started = (bool)start.Invoke(window, args);
                window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));

                dump = ReadDump(dumpPath);
                Check(report, ref failures, started && client.Requests.Count == 2 &&
                    !UiState.GetBool(dump, "writeActive") &&
                    UiState.GetString(dump, "writeState") == "done",
                    "write: a fresh sequence runs after a rejected send");
            }
            finally
            {
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private sealed class UnsentWriteClient : IWriteClient
        {
            public readonly List<KeyValuePair<string, string>> Requests =
                new List<KeyValuePair<string, string>>();
            private bool _rejectNext = true;

            public bool Refresh()
            {
                return true;
            }

            public bool SendSet(string item, string value, int timeoutMs, Action<WriteReply> onReply)
            {
                Requests.Add(new KeyValuePair<string, string>(item, value));
                if (_rejectNext)
                {
                    // The single-slot path of the real client: no callback will ever arrive.
                    _rejectNext = false;
                    return false;
                }

                WriteReply reply = new WriteReply();
                reply.Id = Requests.Count;
                reply.Item = item;
                reply.Requested = value;
                reply.Observed = value;
                reply.Confirmed = true;
                if (onReply != null) onReply(reply);
                return true;
            }
        }

        private static readonly string[] HiddenPageStoreNames =
        {
            "_monitorPageStore", "_settingsPageStore", "_profileConfigPageStore",
            "_powerWallPageStore", "_lightingPageStore", "_fanPageStore", "_displayPageStore",
            "_appSettingsPageStore"
        };

        // Showing the window fires ContentRendered, which starts the idle preload. Pumping the
        // dispatcher at ApplicationIdle lets the one-page-per-turn loop finish.
        private static void PreloadTest(StringBuilder report, ref int failures)
        {
            MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, null, false);
            try
            {
                window.Show();
                for (int i = 0; i < 60 && HiddenPagesAbsent(window, HiddenPageStoreNames); i++)
                {
                    window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
                    Thread.Sleep(10);
                }
                Check(report, ref failures, !HiddenPagesAbsent(window, HiddenPageStoreNames),
                    "preload: idle turns build every hidden page after the first frame");
            }
            finally
            {
                window.Close();
            }

            MainWindow pausedWindow = new MainWindow("NUCFix.UiSelftest.Unused", 1000, null, false);
            FieldInfo writeActiveField = typeof(MainWindow).GetField("_writeActive",
                BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo pausedStepField = typeof(MainWindow).GetField("_pausedPreloadStep",
                BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo closedField = typeof(MainWindow).GetField("_closed",
                BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo preloadStep = typeof(MainWindow).GetMethod("PreloadStep",
                BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo postPreload = typeof(MainWindow).GetMethod("PostPreload",
                BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo finishWrite = typeof(MainWindow).GetMethod("FinishWriteSequence",
                BindingFlags.Instance | BindingFlags.NonPublic);
            try
            {
                writeActiveField.SetValue(pausedWindow, true);
                preloadStep.Invoke(pausedWindow, new object[] { 0 });
                pausedWindow.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
                Check(report, ref failures,
                    (int)pausedStepField.GetValue(pausedWindow) == 0
                    && HiddenPagesAbsent(pausedWindow, HiddenPageStoreNames),
                    "preload: active write pauses preload without busy-looping or building pages");

                finishWrite.Invoke(pausedWindow, new object[] { false, "" });
                Check(report, ref failures, (int)pausedStepField.GetValue(pausedWindow) == -1,
                    "preload: FinishWriteSequence clears paused step and reschedules preload");
                for (int i = 0; i < 60 && HiddenPagesAbsent(pausedWindow, HiddenPageStoreNames); i++)
                {
                    pausedWindow.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
                    Thread.Sleep(10);
                }
                Check(report, ref failures, !HiddenPagesAbsent(pausedWindow, HiddenPageStoreNames),
                    "preload: paused preload resumes and builds remaining hidden pages");
            }
            finally
            {
                pausedWindow.Close();
            }

            MainWindow closedWindow = new MainWindow("NUCFix.UiSelftest.Unused", 1000, null, false);
            try
            {
                writeActiveField.SetValue(closedWindow, true);
                preloadStep.Invoke(closedWindow, new object[] { 0 });
                closedWindow.Close();
                Check(report, ref failures,
                    (bool)closedField.GetValue(closedWindow)
                    && (int)pausedStepField.GetValue(closedWindow) == -1,
                    "preload: Close marks window closed and clears paused preload step");
                postPreload.Invoke(closedWindow, new object[] { 0 });
                closedWindow.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
                Check(report, ref failures, HiddenPagesAbsent(closedWindow, HiddenPageStoreNames),
                    "preload: closed window never builds hidden pages");
            }
            catch
            {
                closedWindow.Close();
                throw;
            }
        }

        private static void ResidentTest(StringBuilder report, ref int failures)
        {
            // Rewriting the current value keeps the user's setting intact even if the run aborts;
            // a value that did not exist before is deleted again so the hive returns to baseline.
            bool hadValue = false;
            try
            {
                using (Microsoft.Win32.RegistryKey key =
                    Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
                {
                    hadValue = key != null && key.GetValue("UiResident") != null;
                }
            }
            catch
            {
            }
            try
            {
                bool before = UiResidency.Enabled;
                UiResidency.Write(before);
                Check(report, ref failures, UiResidency.Enabled == before,
                    "resident: the stored toggle round-trips without changing the saved value");
            }
            finally
            {
                if (!hadValue)
                {
                    try
                    {
                        using (Microsoft.Win32.RegistryKey key =
                            Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NUCFix", true))
                        {
                            if (key != null)
                            {
                                key.DeleteValue("UiResident", false);
                                if (key.ValueCount == 0)
                                    Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\NUCFix");
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        // The lazy path only exists without a dump path: Dump materializes every page so the gates
        // keep their structure assertions. This drives the normal tray-launched shape instead.
        private static void LazyPageTest(StringBuilder report, ref int failures)
        {
            MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, null, false);
            try
            {
                Check(report, ref failures, HiddenPagesAbsent(window, HiddenPageStoreNames),
                    "lazy: hidden pages are not built before the first snapshot");

                Dictionary<string, object> snapshot = Snapshot(true, true, "");
                snapshot["catalog"] = FakeLightingCatalog();
                snapshot["features"] = new List<object> { "KeyboardLedIndividualKeyControl", "LightbarSingleColor" };
                snapshot["featureCount"] = 2;
                snapshot["powerPluggedIn"] = true;
                snapshot["powerKnown"] = true;
                snapshot["metrics"] = new Dictionary<string, object>
                {
                    { "Cpu", new Dictionary<string, object> { { "ageMs", 500L }, { "fields", new Dictionary<string, object>
                        { { "Usage", "55" }, { "Temperature", "81" } } } } }
                };
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                Check(report, ref failures, HiddenPagesAbsent(window, HiddenPageStoreNames),
                    "lazy: a snapshot does not build hidden pages");

                CallWindow(window, "NavigateTo", "monitor");
                MonitorPage monitor = (MonitorPage)typeof(MainWindow)
                    .GetProperty("_monitorPage", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window, null);
                Check(report, ref failures, monitor.CellCount == 32 && monitor.Value("MonCpuUsage") == "55%",
                    "lazy: the monitor page is caught up with the latest snapshot when first opened");

                CallWindow(window, "BackToControl");
                CallWindow(window, "OpenTile", "lighting");
                LightingPage lighting = (LightingPage)typeof(MainWindow)
                    .GetProperty("_lightingPage", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window, null);
                Check(report, ref failures, lighting.RowCount == 13,
                    "lazy: the lighting page builds its rows when first opened");
            }
            finally
            {
                window.Close();
            }
        }

        private static bool HiddenPagesAbsent(MainWindow window, string[] stores)
        {
            for (int i = 0; i < stores.Length; i++)
            {
                if (typeof(MainWindow).GetField(stores[i], BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(window) != null) return false;
            }
            return true;
        }

        private static void NavigationTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "control" &&
                    UiState.GetInt(dump, "tiles") == 6 && UiState.GetInt(dump, "tilePending") == 6 &&
                    UiState.GetInt(dump, "tileReady") == 0 && UiState.GetInt(dump, "tileUnsupported") == 0,
                    "navigation: the window starts on the control page with six pending tiles");
                Check(report, ref failures, UiState.GetInt(dump, "messageCount") >= 1 &&
                    UiState.GetString(dump, "lastMessage").Length > 0 &&
                    UiState.GetString(dump, "lastMessageLevel") == "Wait" &&
                    UiState.GetString(dump, "defaultsState") == "ready" &&
                    UiState.GetInt(dump, "defaultsEntries") == 10 &&
                    UiState.GetInt(dump, "defaultsConfirmations") == 0,
                    "navigation: the initial dump exposes messages and the defaults file");

                CallWindow(window, "OpenTile", "fan");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "placeholder" &&
                    UiState.GetString(dump, "group") == "fan",
                    "navigation: a tile opens the shared placeholder");

                Dictionary<string, object> snapshot = Snapshot(true, true, "");
                snapshot["lastReadUtc"] = "2026-01-01T00:00:00Z";
                snapshot["keyWinLock"] = true;
                snapshot["keyWinLockKnown"] = true;
                snapshot["keyFnLock"] = false;
                snapshot["keyFnLockKnown"] = true;
                snapshot["displayMode"] = "Video";
                snapshot["displayModeKnown"] = true;
                List<object> displayModes = new List<object>();
                displayModes.Add(DisplayModeEntry(1, "Video"));
                displayModes.Add(DisplayModeEntry(2, "Reading"));
                displayModes.Add(DisplayModeEntry(3, "Standard"));
                snapshot["displayModes"] = displayModes;
                snapshot["vendorConsoleEnabled"] = true;
                snapshot["vendorConsoleKnown"] = true;
                snapshot["vendorConsoleRunning"] = false;
                Dictionary<string, object> fan = new Dictionary<string, object>();
                fan["ageMs"] = 1200;
                fan["fields"] = new Dictionary<string, object> { { "fan0", "2400" } };
                snapshot["metrics"] = new Dictionary<string, object> { { "Fan", fan } };
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "placeholder" &&
                    UiState.GetInt(dump, "snapshots") == 1 &&
                    UiState.ParseUtc(dump, "lastReadUtc") != DateTime.MinValue &&
                    UiState.GetString(dump, "footer").IndexOf("快照 1 条", StringComparison.Ordinal) >= 0,
                    "navigation: snapshots keep updating while the monitor page is hidden");
                Check(report, ref failures, UiState.GetBool(dump, "keyWinLock") &&
                    UiState.GetBool(dump, "keyWinLockKnown") &&
                    !UiState.GetBool(dump, "keyFnLock") &&
                    UiState.GetBool(dump, "keyFnLockKnown"),
                    "navigation: key lock snapshot fields are dumped");
                Check(report, ref failures, UiState.GetString(dump, "displayMode") == "Video" &&
                    UiState.GetBool(dump, "displayModeKnown") &&
                    UiState.GetInt(dump, "displayModeCount") == 3,
                    "navigation: display mode snapshot fields are dumped");
                Check(report, ref failures, UiState.GetBool(dump, "vendorConsoleEnabled") &&
                    UiState.GetBool(dump, "vendorConsoleKnown") &&
                    !UiState.GetBool(dump, "vendorConsoleRunning"),
                    "navigation: vendor component snapshot fields are dumped");

                CallWindow(window, "BackToControl");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "control" &&
                    UiState.GetString(dump, "group") == "",
                    "navigation: the placeholder returns to the control page");

                CallWindow(window, "NavigateTo", "monitor");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "monitor" &&
                    UiState.GetInt(dump, "monitorCells") == 32 &&
                    !UiState.GetBool(dump, "monitorRawExpanded"),
                    "navigation: the monitor page is a second-level page with collapsed raw data");
                CallWindow(window, "BackToControl");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "control",
                    "navigation: the monitor page returns to the control page");

                CallWindow(window, "OnSnapshot", DefaultsSnapshot(), false, false);
                CallWindow(window, "OpenTile", "performance");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "settings" &&
                    UiState.GetString(dump, "group") == "performance",
                    "navigation: the performance tile opens its settings page");

                CallWindow(window, "OpenProfileConfig");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "profileConfig" &&
                    UiState.GetString(dump, "group") == "performance" &&
                    UiState.GetInt(dump, "profileConfigRows") == 3 &&
                    UiState.GetInt(dump, "profileCount") == 3,
                    "navigation: the profile config page is a third-level page");

                CallWindow(window, "BackToSettings");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "settings" &&
                    UiState.GetString(dump, "group") == "performance",
                    "navigation: the profile config page returns to performance");

                CallWindow(window, "BackToControl");
                Dictionary<string, object> lighting = LedSnapshot(true, "00FF00", 35, 55, true);
                lighting["lastReadUtc"] = "2026-01-01T00:00:00Z";
                lighting["features"] = "KeyboardLedIndividualKeyControl,LightbarSingleColor";
                lighting["catalog"] = FakeLightingCatalog();
                lighting["lightbarColorAc"] = "100|0|0";
                lighting["lightbarColorDc"] = "0|0|100";
                lighting["lightbarEffectAc"] = "Monocolor";
                lighting["lightbarEffectDc"] = "Monocolor";
                lighting["lightbarBreathing"] = false;
                lighting["lightbarProfileKnown"] = true;
                lighting["lightbarIdleTimerAc"] = 0;
                lighting["lightbarIdleTimerDc"] = 30;
                lighting["lightbarIdleTimerKnown"] = true;
                lighting["lightbarLastColorAc"] = "100|0|0";
                lighting["lightbarLastColorDc"] = "0|0|100";
                CallWindow(window, "OnSnapshot", lighting, false, false);
                CallWindow(window, "OpenTile", "lighting");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "lighting" &&
                    UiState.GetString(dump, "group") == "lighting" &&
                    UiState.GetInt(dump, "lightingRowCount") == 13 &&
                    UiState.GetBool(dump, "keyboardLedsEnabled") &&
                    UiState.GetBool(dump, "keyboardLedsEnabledKnown") &&
                    UiState.GetString(dump, "keyboardColor") == "00FF00" &&
                    UiState.GetString(dump, "keyboardColorRequested") == "00FF00" &&
                    UiState.GetString(dump, "lightingSelectedColor") == "00FF00" &&
                    UiState.GetInt(dump, "keyboardBrightnessAc") == 35 &&
                    UiState.GetInt(dump, "keyboardBrightnessDc") == 55 &&
                    UiState.GetInt(dump, "keyboardIdleTimerAc") == 0 &&
                    UiState.GetInt(dump, "keyboardIdleTimerDc") == 30 &&
                    UiState.GetBool(dump, "keyboardIdleTimerKnown") &&
                    UiState.GetString(dump, "lightbarColorAc") == "100|0|0" &&
                    UiState.GetString(dump, "lightbarColorDc") == "0|0|100" &&
                    UiState.GetString(dump, "lightbarEffectAc") == "Monocolor" &&
                    UiState.GetBool(dump, "lightbarProfileKnown") &&
                    UiState.GetInt(dump, "lightbarIdleTimerAc") == 0 &&
                    UiState.GetInt(dump, "lightbarIdleTimerDc") == 30 &&
                    UiState.GetBool(dump, "lightbarIdleTimerKnown") &&
                    UiState.GetString(dump, "lightbarLastColorAc") == "100|0|0" &&
                    UiState.GetString(dump, "lightbarSwitchAc") == "true" &&
                    UiState.GetString(dump, "lightbarSwitchDc") == "true" &&
                    UiState.GetBool(dump, "powerPluggedIn"),
                    "navigation: the lighting tile opens the lighting page and dumps its fields");
                CallWindow(window, "BackToControl");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "page") == "control",
                    "navigation: the lighting page returns to the control page");
            }
            finally
            {
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private static void DefaultsFileTest(StringBuilder report, ref int failures)
        {
            DefaultsDocument shipped = DefaultsFile.Load(DefaultsFile.DefaultPath);
            Check(report, ref failures, shipped.IsValid && shipped.Items.Count == 10 &&
                shipped.Items[0].Item == "profileConfig" && shipped.Items[0].Value == "Performance|1|1|1|1" &&
                shipped.Items[1].Item == "profileConfig" && shipped.Items[1].Value == "Balanced|2|2|2|2" &&
                shipped.Items[2].Item == "profileConfig" && shipped.Items[2].Value == "BatterySaver|3|3|3|3" &&
                shipped.Items[3].Item == "profile" && shipped.Items[3].Value == "Balanced" &&
                shipped.Items[4].Item == "benchmarkMode" && shipped.Items[4].Value == "false" &&
                shipped.Items[5].Item == "passiveCooling" && shipped.Items[5].Value == "false" &&
                shipped.Items[6].Item == "whisperMode" && shipped.Items[6].Value == "Off" &&
                shipped.Items[7].Item == "whisperFps" && shipped.Items[7].Value == "60" &&
                shipped.Items[8].Item == "batteryMode" && shipped.Items[8].Value == "AcMode" &&
                shipped.Items[9].Item == "batteryChargeLimit" && shipped.Items[9].Value == "80",
                "defaults: the shipped file has the ordered ten targets");
            Check(report, ref failures, shipped.RecommendedFanCurves.Count == 2 &&
                shipped.RecommendedError.Length == 0 &&
                shipped.RecommendedFanCurves[0].StartsWith("Performance|Cpu|", StringComparison.Ordinal) &&
                shipped.RecommendedFanCurves[1].StartsWith("Performance|Gpu|", StringComparison.Ordinal),
                "defaults: the shipped file carries valid cpu and gpu recommended fan curves");
            Check(report, ref failures, shipped.RecommendedCpuPowerWalls.Count == 4 &&
                shipped.RecommendedGpuPowerWalls.Count == 4 &&
                shipped.RecommendedPowerWallError.Length == 0 &&
                shipped.RecommendedGpuPowerWalls[0] == "Performance|25|0" &&
                shipped.RecommendedGpuPowerWalls[3] == "Benchmark|25|10",
                "defaults: the shipped file carries valid recommended power walls");

            string missing = Path.Combine(Path.GetTempPath(), "NUCFix.Defaults." + Guid.NewGuid().ToString("N") + ".json");
            DefaultsDocument absent = DefaultsFile.Load(missing);
            Check(report, ref failures, !absent.FileExists && !absent.IsValid &&
                absent.Error.IndexOf("不存在", StringComparison.Ordinal) >= 0,
                "defaults: a missing file is rejected");

            string invalid = Path.Combine(Path.GetTempPath(), "NUCFix.Defaults." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(invalid,
                    "{\"version\":2,\"items\":[{\"item\":\"profile\",\"value\":\"Balanced\"},{\"item\":\"fanTable\",\"value\":\"x\"},{\"item\":\"benchmarkMode\",\"value\":\"false\"},{\"item\":\"passiveCooling\",\"value\":\"false\"},{\"item\":\"whisperMode\",\"value\":\"Off\"}]}",
                    new UTF8Encoding(false));
                DefaultsDocument bad = DefaultsFile.Load(invalid);
                Check(report, ref failures, bad.FileExists && !bad.IsValid &&
                    bad.Error.IndexOf("fanTable", StringComparison.Ordinal) >= 0,
                    "defaults: unknown items are rejected");

                string validItems = "\"version\":2,\"items\":["
                    + "{\"item\":\"profileConfig\",\"value\":\"Performance|1|1|1|1\"},"
                    + "{\"item\":\"profileConfig\",\"value\":\"Balanced|2|2|2|2\"},"
                    + "{\"item\":\"profileConfig\",\"value\":\"BatterySaver|3|3|3|3\"},"
                    + "{\"item\":\"profile\",\"value\":\"Balanced\"},"
                    + "{\"item\":\"benchmarkMode\",\"value\":\"false\"},"
                    + "{\"item\":\"passiveCooling\",\"value\":\"false\"},"
                    + "{\"item\":\"whisperMode\",\"value\":\"Off\"},"
                    + "{\"item\":\"whisperFps\",\"value\":\"60\"},"
                    + "{\"item\":\"batteryMode\",\"value\":\"AcMode\"},"
                    + "{\"item\":\"batteryChargeLimit\",\"value\":\"80\"}"
                    + "]";
                string cpuCurve = FanCurveText();
                string gpuCurve = cpuCurve.Replace("|Cpu|", "|Gpu|");

                File.WriteAllText(invalid,
                    "{" + validItems + ",\"recommendedFanCurves\":[\"" + cpuCurve.Replace("Performance", "Standard") + "\",\"" + gpuCurve + "\"]}",
                    new UTF8Encoding(false));
                DefaultsDocument badMode = DefaultsFile.Load(invalid);
                Check(report, ref failures, badMode.IsValid && badMode.RecommendedFanCurves.Count == 0 &&
                    badMode.RecommendedError.IndexOf("性能档位", StringComparison.Ordinal) >= 0,
                    "defaults: non-performance recommended preset does not break home defaults");

                File.WriteAllText(invalid,
                    "{" + validItems + ",\"recommendedFanCurves\":[\"" + cpuCurve + "\"]}",
                    new UTF8Encoding(false));
                DefaultsDocument missingGpu = DefaultsFile.Load(invalid);
                Check(report, ref failures, missingGpu.IsValid && missingGpu.RecommendedFanCurves.Count == 0 &&
                    missingGpu.RecommendedError.IndexOf("GPU", StringComparison.Ordinal) >= 0,
                    "defaults: incomplete recommended preset reports an error without failing items");

                File.WriteAllText(invalid,
                    "{" + validItems + ",\"recommendedFanCurves\":[\"bad-curve\"]}",
                    new UTF8Encoding(false));
                DefaultsDocument badFormat = DefaultsFile.Load(invalid);
                Check(report, ref failures, badFormat.IsValid && badFormat.RecommendedFanCurves.Count == 0 &&
                    badFormat.RecommendedError.Length > 0,
                    "defaults: malformed recommended preset reports an error without failing items");

                File.WriteAllText(invalid,
                    "{" + validItems + ",\"recommendedPowerWalls\":{\"cpu\":[\"Performance|65|90\",\"Balanced|45|65\",\"BatterySaver|30|60\"],\"gpu\":[\"Performance|25|0\",\"Balanced|0|20\",\"BatterySaver|0|0\",\"Benchmark|25|10\"]}}",
                    new UTF8Encoding(false));
                DefaultsDocument missingWallMode = DefaultsFile.Load(invalid);
                Check(report, ref failures, missingWallMode.IsValid &&
                    missingWallMode.RecommendedCpuPowerWalls.Count == 0 &&
                    missingWallMode.RecommendedGpuPowerWalls.Count == 0 &&
                    missingWallMode.RecommendedPowerWallError.IndexOf("Benchmark", StringComparison.Ordinal) >= 0,
                    "defaults: incomplete recommended power walls do not break home defaults");

                File.WriteAllText(invalid,
                    "{" + validItems + ",\"recommendedPowerWalls\":{\"cpu\":[\"Performance|90|65\",\"Balanced|45|65\",\"BatterySaver|30|60\",\"Benchmark|100|110\"],\"gpu\":[\"Performance|25|0\",\"Balanced|0|20\",\"BatterySaver|0|0\",\"Benchmark|25|10\"]}}",
                    new UTF8Encoding(false));
                DefaultsDocument invertedPl = DefaultsFile.Load(invalid);
                Check(report, ref failures, invertedPl.IsValid &&
                    invertedPl.RecommendedCpuPowerWalls.Count == 0 &&
                    invertedPl.RecommendedPowerWallError.Length > 0,
                    "defaults: invalid recommended cpu power bounds do not break home defaults");

                File.WriteAllText(invalid,
                    "{" + validItems + ",\"recommendedPowerWalls\":{\"cpu\":[\"Performance|65|90\",\"Balanced|45|65\",\"BatterySaver|30|60\",\"Benchmark|100|110\"],\"gpu\":[\"Performance|25|0\",\"Balanced|10|20\",\"BatterySaver|0|0\",\"Benchmark|25|10\"]}}",
                    new UTF8Encoding(false));
                DefaultsDocument lockedKnobWall = DefaultsFile.Load(invalid);
                Check(report, ref failures, lockedKnobWall.IsValid &&
                    lockedKnobWall.RecommendedGpuPowerWalls.Count == 0 &&
                    lockedKnobWall.RecommendedPowerWallError.IndexOf("固定旋钮", StringComparison.Ordinal) >= 0,
                    "defaults: non-zero locked gpu knob in recommended power walls is rejected without breaking home defaults");
            }
            finally
            {
                try { File.Delete(invalid); } catch { }
            }
        }

        private static void DefaultsTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            string cancelPath = dumpPath + ".cancel";
            string failPath = dumpPath + ".fail";
            string lockPath = dumpPath + ".locked";
            string unknownPath = dumpPath + ".unknown";
            object origFullscreen = null, origHotkey = null, origResident = null;
            bool origNumLock = SystemNumLock.IsOn();
            try
            {
                using (RegistryKey prefs = Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
                {
                    if (prefs != null)
                    {
                        origFullscreen = prefs.GetValue("OsdShowInFullscreen");
                        origHotkey = prefs.GetValue("HotkeyEnabled");
                        origResident = prefs.GetValue("UiResident");
                    }
                }
                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
                FakeWriteClient client = new FakeWriteClient();
                window.SetWriteClientForTest(client);
                window.SetProfileSettleMsForTest(0);
                string promptBody = "";
                window.SetConfirmPrompt(delegate(string title, string body, string confirmText, string cancelText)
                {
                    promptBody = body;
                    return true;
                });
                CallWindow(window, "OnSnapshot", DefaultsSnapshot(), false, false);
                CallWindow(window, "OnRestoreDefaults");

                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, client.Requests.Count == 43 &&
                    client.Requests[0].Key == "benchmarkMode" && client.Requests[0].Value == "false" &&
                    client.Requests[1].Key == "whisperMode" && client.Requests[1].Value == "Off" &&
                    client.Requests[2].Key == "cpuPower" && client.Requests[2].Value == "Performance|65|90" &&
                    client.Requests[6].Key == "gpuPower" && client.Requests[6].Value == "Performance|25|20" &&
                    client.Requests[10].Key == "fanCurve" &&
                    client.Requests[16].Key == "profileConfig" && client.Requests[16].Value == "Performance|1|1|1|1" &&
                    client.Requests[17].Key == "profileConfig" && client.Requests[17].Value == "Balanced|2|2|2|2" &&
                    client.Requests[18].Key == "profileConfig" && client.Requests[18].Value == "BatterySaver|3|3|3|3" &&
                    client.Requests[19].Key == "profile" && client.Requests[19].Value == "Balanced" &&
                    client.Requests[20].Key == "passiveCooling" && client.Requests[20].Value == "false" &&
                    client.Requests[21].Key == "batteryMode" && client.Requests[21].Value == "AcMode" &&
                    client.Requests[22].Key == "keyWinLock" && client.Requests[22].Value == "false" &&
                    client.Requests[23].Key == "keyFnLock" && client.Requests[23].Value == "true" &&
                    client.Requests[24].Key == "keyTouchpadLock" && client.Requests[24].Value == "false" &&
                    client.Requests[25].Key == "keyOsd" && client.Requests[25].Value == "false" &&
                    client.Requests[26].Key == "vendorConsole" && client.Requests[26].Value == "false" &&
                    client.Requests[27].Key == "displayModeManagement" && client.Requests[27].Value == "false" &&
                    client.Requests[28].Key == "displayModeRecover" && client.Requests[28].Value == "Gaming" &&
                    client.Requests[31].Key == "displayModeRecover" && client.Requests[31].Value == "Custom" &&
                    client.Requests[32].Key == "displayMode" && client.Requests[32].Value == "Video" &&
                    client.Requests[33].Key == "keyboardLedsEnabled" && client.Requests[33].Value == "true" &&
                    client.Requests[34].Key == "keyboardColor" && client.Requests[34].Value.ToUpperInvariant() == "FF0000" &&
                    client.Requests[39].Key == "lightbarResetAc" && client.Requests[39].Value == "true" &&
                    client.Requests[40].Key == "lightbarColorDc" && client.Requests[40].Value == "100|100|100" &&
                    client.Requests[42].Key == "lightbarIdleTimerDc" && client.Requests[42].Value == "0",
                    "defaults: guard unlockers lead, then wall/curve blobs, file items, and extended defaults");
                Check(report, ref failures, UiState.GetInt(dump, "defaultsConfirmations") == 1 &&
                    UiState.GetString(dump, "lastDefaultsUtc").Length > 0 &&
                    UiState.GetString(dump, "defaultsState") == "done" &&
                    UiState.GetInt(dump, "defaultsApplied") == 43 &&
                    UiState.GetInt(dump, "defaultsFailed") == 0 &&
                    UiState.GetInt(dump, "defaultsSkipped") == 2 &&
                    UiState.GetInt(dump, "writeConfirmed") == 43 &&
                    UiState.GetString(dump, "lastMessage").IndexOf("43 成功", StringComparison.Ordinal) >= 0 &&
                    promptBody.IndexOf("平衡", StringComparison.Ordinal) >= 0 &&
                    promptBody.IndexOf("关闭", StringComparison.Ordinal) >= 0 &&
                    promptBody.IndexOf("100%", StringComparison.Ordinal) >= 0 &&
                    promptBody.IndexOf("不适用", StringComparison.Ordinal) >= 0 &&
                    promptBody.IndexOf("功耗墙", StringComparison.Ordinal) >= 0 &&
                    promptBody.IndexOf("风扇曲线", StringComparison.Ordinal) >= 0 &&
                    promptBody.IndexOf("键盘背光", StringComparison.Ordinal) >= 0 &&
                    promptBody.IndexOf("灯条", StringComparison.Ordinal) >= 0 &&
                    promptBody.IndexOf("触控板切换键 开", StringComparison.Ordinal) >= 0 &&
                    promptBody.IndexOf("本地偏好", StringComparison.Ordinal) >= 0,
                    "defaults: confirm applies all applicable items and reports the summary");

                MainWindow cancelled = new MainWindow("NUCFix.UiSelftest.Unused", 1000, cancelPath, false);
                FakeWriteClient cancelClient = new FakeWriteClient();
                cancelled.SetWriteClientForTest(cancelClient);
                cancelled.SetConfirmPrompt(delegate(string title, string body, string confirmText, string cancelText)
                {
                    return false;
                });
                CallWindow(cancelled, "OnSnapshot", DefaultsSnapshot(), false, false);
                CallWindow(cancelled, "OnRestoreDefaults");
                Dictionary<string, object> cancelDump = ReadDump(cancelPath);
                Check(report, ref failures, cancelClient.Requests.Count == 0 &&
                    UiState.GetInt(cancelDump, "defaultsConfirmations") == 0 &&
                    UiState.GetString(cancelDump, "lastMessage").IndexOf("已取消", StringComparison.Ordinal) >= 0 &&
                    UiState.GetString(cancelDump, "defaultsState") == "ready",
                    "defaults: cancelling sends nothing");

                MainWindow failed = new MainWindow("NUCFix.UiSelftest.Unused", 1000, failPath, false);
                FakeWriteClient failClient = new FakeWriteClient();
                failClient.Confirm = false;
                failClient.Error = "readback mismatch";
                failed.SetWriteClientForTest(failClient);
                failed.SetProfileSettleMsForTest(0);
                failed.SetConfirmPrompt(delegate(string title, string body, string confirmText, string cancelText)
                {
                    return true;
                });
                CallWindow(failed, "OnSnapshot", DefaultsSnapshot(), false, false);
                CallWindow(failed, "OnRestoreDefaults");
                Dictionary<string, object> failDump = ReadDump(failPath);
                Check(report, ref failures, failClient.Requests.Count == 43 &&
                    UiState.GetString(failDump, "defaultsState") == "failed" &&
                    UiState.GetInt(failDump, "defaultsFailed") == 43 &&
                    UiState.GetString(failDump, "lastMessage").IndexOf("43 失败", StringComparison.Ordinal) >= 0,
                    "defaults: a failing item does not stop the remaining writes");

                MainWindow locked = new MainWindow("NUCFix.UiSelftest.Unused", 1000, lockPath, false);
                GuardedWriteClient guardClient = new GuardedWriteClient();
                guardClient.BenchmarkOn = true;
                locked.SetWriteClientForTest(guardClient);
                locked.SetProfileSettleMsForTest(0);
                locked.SetConfirmPrompt(delegate(string title, string body, string confirmText, string cancelText)
                {
                    return true;
                });
                Dictionary<string, object> lockedSnapshot = DefaultsSnapshot();
                lockedSnapshot["benchmarkMode"] = true;
                lockedSnapshot["benchmarkModeKnown"] = true;
                CallWindow(locked, "OnSnapshot", lockedSnapshot, false, false);
                CallWindow(locked, "OnRestoreDefaults");
                Dictionary<string, object> lockDump = ReadDump(lockPath);
                Check(report, ref failures, guardClient.Requests.Count == 43 &&
                    guardClient.Requests[0].Key == "benchmarkMode" &&
                    guardClient.GuardedFailures == 0 &&
                    UiState.GetString(lockDump, "defaultsState") == "done" &&
                    UiState.GetInt(lockDump, "defaultsApplied") == 43 &&
                    UiState.GetInt(lockDump, "defaultsFailed") == 0,
                    "defaults: a benchmark-on machine clears the gate before the guarded items");

                MainWindow unknownFeatures = new MainWindow("NUCFix.UiSelftest.Unused", 1000, unknownPath, false);
                FakeWriteClient unknownClient = new FakeWriteClient();
                unknownFeatures.SetWriteClientForTest(unknownClient);
                bool unknownPrompt = false;
                unknownFeatures.SetConfirmPrompt(delegate(string title, string body, string confirmText, string cancelText)
                {
                    unknownPrompt = true;
                    return true;
                });
                Dictionary<string, object> unreadDefaults = DefaultsSnapshot();
                unreadDefaults["features"] = "";
                unreadDefaults["featureCount"] = -1;
                CallWindow(unknownFeatures, "OnSnapshot", unreadDefaults, false, false);
                CallWindow(unknownFeatures, "OnRestoreDefaults");
                Dictionary<string, object> unreadDump = ReadDump(unknownPath);
                Check(report, ref failures, unknownClient.Requests.Count == 0 && !unknownPrompt &&
                    UiState.GetString(unreadDump, "defaultsState") == "ready" &&
                    UiState.GetString(unreadDump, "lastMessage").IndexOf("特性未知", StringComparison.Ordinal) >= 0,
                    "defaults: unread features refuse the batch with an unknown-feature reason");
            }
            finally
            {
                RestoreDefaultsLocals(origFullscreen, origHotkey, origResident, origNumLock);
                try { File.Delete(dumpPath); } catch { }
                try { File.Delete(cancelPath); } catch { }
                try { File.Delete(failPath); } catch { }
                try { File.Delete(lockPath); } catch { }
                try { File.Delete(unknownPath); } catch { }
            }
        }

        // The home restore lands HKCU preferences and a NumLock press at finish; put the machine
        // back exactly as found, deleting values (and an emptied key) that did not exist before.
        private static void DisconnectTruthTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
                Dictionary<string, object> snapshot = PowerWallSnapshot();
                snapshot["powerKnown"] = true;
                snapshot["powerPluggedIn"] = true;
                snapshot["fanCurveDefaultsKnown"] = true;
                snapshot["fanCurveDefaults"] = FanCurveDefaults();
                snapshot["fanCurveKnown"] = true;
                snapshot["fanCurveBaselineKnown"] = true;
                snapshot["fanCurve"] = FanCurveTables(false);
                snapshot["fanCurveBaseline"] = FanCurveTables(false);
                snapshot["displayMode"] = "Video";
                snapshot["displayModeKnown"] = true;
                snapshot["vendorConsoleEnabled"] = false;
                snapshot["vendorConsoleKnown"] = true;
                snapshot["vendorConsoleRunning"] = false;
                snapshot["displayModeManagement"] = true;
                snapshot["displayModeManagementKnown"] = true;
                snapshot["displayModes"] = new List<object>
                {
                    DisplayModeFull(1, "Standard", 50, 50, 50, 6500, 128, 128, 128),
                    DisplayModeFull(2, "Gaming", 50, 50, 60, 6500, 100, 90, 110),
                    DisplayModeFull(3, "Video", 50, 50, 50, 6500, 111, 120, 115)
                };
                snapshot["keyboardLedsEnabled"] = true;
                snapshot["keyboardLedsEnabledKnown"] = true;
                snapshot["keyboardColor"] = "FF0000";
                snapshot["keyboardColorKnown"] = true;
                snapshot["keyboardBrightnessAc"] = 50;
                snapshot["keyboardBrightnessDc"] = 50;
                snapshot["keyboardBrightnessKnown"] = true;
                snapshot["lightbarProfileKnown"] = true;
                snapshot["lightbarColorAc"] = "100|0|0";
                snapshot["lightbarColorDc"] = "0|0|100";
                snapshot["lightbarEffectAc"] = "Monocolor";
                snapshot["lightbarEffectDc"] = "Monocolor";
                snapshot["lightbarBreathing"] = false;

                // Test null-snapshot broadcast before any snapshot arrives.
                CallWindow(window, "OnPhase", "disconnected", "IOException");
                MethodInfo isConnected = typeof(MainWindow).GetMethod("IsCoreConnected",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Check(report, ref failures, !(bool)isConnected.Invoke(window, null),
                    "disconnect: IsCoreConnected is false before any snapshot");

                CallWindow(window, "OnSnapshot", snapshot, false, false);
                Check(report, ref failures, (bool)isConnected.Invoke(window, null),
                    "disconnect: OnSnapshot clears disconnected state");

                CallWindow(window, "OpenTile", "performance");
                CallWindow(window, "OpenTile", "lighting");
                CallWindow(window, "OpenTile", "fan");
                CallWindow(window, "OpenTile", "display");
                CallWindow(window, "OpenProfileConfig");
                CallWindow(window, "OpenPowerWall");
                CallWindow(window, "OpenAppSettings");

                ControlPage controlPage = (ControlPage)typeof(MainWindow)
                    .GetField("_controlPage", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                SettingsPage settingsPage = (SettingsPage)typeof(MainWindow)
                    .GetField("_settingsPageStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                LightingPage lightingPage = (LightingPage)typeof(MainWindow)
                    .GetField("_lightingPageStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                ProfileConfigPage profileConfigPage = (ProfileConfigPage)typeof(MainWindow)
                    .GetField("_profileConfigPageStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                PowerWallPage powerWallPage = (PowerWallPage)typeof(MainWindow)
                    .GetField("_powerWallPageStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                FanPage fanPage = (FanPage)typeof(MainWindow)
                    .GetField("_fanPageStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                DisplayPage displayPage = (DisplayPage)typeof(MainWindow)
                    .GetField("_displayPageStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                ConsoleSettingsPage appSettingsPage = (ConsoleSettingsPage)typeof(MainWindow)
                    .GetField("_appSettingsPageStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);

                bool stagedAll = settingsPage.SelectValue("passiveCooling", "true")
                    && lightingPage.SetBrightness(true, 80)
                    && profileConfigPage.SelectMode("Performance", true, false, 2)
                    && powerWallPage.SetWall("Performance", false, 55)
                    && fanPage.NudgeCurve("up", -1)
                    && displayPage.SelectManagement("false");
                Check(report, ref failures, stagedAll && controlPage.TileLiveSummary("performance") != "—",
                    "disconnect: pages accept staged edits while connected");

                CallWindow(window, "OnPhase", "disconnected", "IOException");
                TextBlock appStatus = FindControlById<TextBlock>(appSettingsPage.Root, "AppSettingsStatus");
                Check(report, ref failures, !(bool)isConnected.Invoke(window, null)
                    && controlPage.TileLiveSummary("performance") == "—"
                    && !settingsPage.RowEnabled(0) && !settingsPage.ApplyButton.IsEnabled
                    && !lightingPage.ApplyButton.IsEnabled
                    && profileConfigPage.IsLocked
                    && powerWallPage.IsLocked
                    && fanPage.IsLocked && fanPage.CurveLocked
                    && displayPage.Locked
                    && !appSettingsPage.RestoreButton.IsEnabled,
                    "disconnect: disconnected phase locks every constructed page and clears tile summaries");
                Check(report, ref failures, settingsPage.PendingChanges().Count == 1
                    && lightingPage.PendingChanges().Count == 1
                    && profileConfigPage.PendingChanges().Count == 1
                    && powerWallPage.RowCpuChanged(0) && powerWallPage.RowValues(0) == "55/90"
                    && fanPage.CurveStagedCount == 1
                    && displayPage.PendingChanges().Count == 1,
                    "disconnect: disconnected phase keeps staged edits on every page");

                CallWindow(window, "OnRestoreDefaults");
                Check(report, ref failures, appStatus != null
                    && appStatus.Text.IndexOf("控制服务未连接", StringComparison.Ordinal) >= 0
                    && ReferenceEquals(appStatus.Foreground, Theme.Red),
                    "disconnect: restore refuses with disconnected feedback despite stale snapshot");

                CallWindow(window, "OnSnapshot", snapshot, false, false);
                Check(report, ref failures, (bool)isConnected.Invoke(window, null)
                    && !profileConfigPage.IsLocked
                    && !powerWallPage.IsLocked
                    && !fanPage.IsLocked
                    && !displayPage.Locked
                    && appSettingsPage.RestoreButton.IsEnabled
                    && settingsPage.PendingChanges().Count == 1
                    && powerWallPage.PendingChanges().Count == 1
                    && displayPage.PendingChanges().Count == 1,
                    "disconnect: a fresh snapshot unlocks pages and preserves staged edits");

                CallWindow(window, "OnPhase", "timeout", "连续 10 次连接失败");
                Check(report, ref failures, !(bool)isConnected.Invoke(window, null)
                    && profileConfigPage.IsLocked
                    && powerWallPage.IsLocked
                    && fanPage.IsLocked
                    && displayPage.Locked
                    && !appSettingsPage.RestoreButton.IsEnabled
                    && fanPage.CurveStagedCount == 1,
                    "disconnect: timeout phase also locks pages and keeps staged edits");
            }
            finally
            {
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private static void ConsoleSettingsFeedbackTest(StringBuilder report, ref int failures)
        {
            ConsoleSettingsPage page = new ConsoleSettingsPage();
            TextBlock status = FindControlById<TextBlock>(page.Root, "AppSettingsStatus");

            page.Refresh(true, true);
            Check(report, ref failures, !page.ExitButton.IsEnabled && !page.RestoreButton.IsEnabled
                && status != null && status.Text == "正在写入硬件，完成后可执行恢复或退出"
                && ReferenceEquals(status.Foreground, Theme.Muted),
                "console settings: writeActive disables exit and restore buttons");

            page.SetApplyingProgress(1, 5, "风扇曲线");
            Check(report, ref failures, status != null && status.Text == "正在恢复 2/5：风扇曲线…"
                && ReferenceEquals(status.Foreground, Theme.Muted),
                "console settings: progress callback shows item index and label");

            page.ApplyCompleted(3, 2, false, "");
            page.Refresh(true, false);
            Check(report, ref failures, status != null && status.Text == "恢复结果：3 成功，2 失败"
                && ReferenceEquals(status.Foreground, Theme.Amber)
                && page.ExitButton.IsEnabled && page.RestoreButton.IsEnabled,
                "console settings: partial completion survives Refresh in amber and re-enables exit");

            page.ApplyCompleted(5, 0, false, "");
            page.Refresh(true, false);
            Check(report, ref failures, status != null && status.Text == "恢复完成：5 成功"
                && ReferenceEquals(status.Foreground, Theme.Muted),
                "console settings: full success survives Refresh in muted color");

            page.ApplyCompleted(0, 1, true, "写入超时");
            page.Refresh(false, false);
            Check(report, ref failures, status != null && status.Text == "恢复结果：0 成功，1 失败（写入超时）"
                && ReferenceEquals(status.Foreground, Theme.Red)
                && page.ExitButton.IsEnabled && !page.RestoreButton.IsEnabled,
                "console settings: stopped zero-confirmed result survives Refresh in red");

            page.ClearFeedback();
            page.Refresh(true, false);
            Check(report, ref failures, status != null && status.Text == "外观与启动设置点击即生效"
                && ReferenceEquals(status.Foreground, Theme.Muted),
                "console settings: ClearFeedback restores idle status text");

            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            string missingPath = Path.Combine(Path.GetTempPath(), "NUCFix.Missing." + Guid.NewGuid().ToString("N") + ".json");
            object origFullscreen = null, origHotkey = null, origResident = null;
            bool origNumLock = SystemNumLock.IsOn();
            try
            {
                using (RegistryKey prefs = Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
                {
                    if (prefs != null)
                    {
                        origFullscreen = prefs.GetValue("OsdShowInFullscreen");
                        origHotkey = prefs.GetValue("HotkeyEnabled");
                        origResident = prefs.GetValue("UiResident");
                    }
                }

                MainWindow invalidWin = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false, "control", missingPath, null);
                CallWindow(invalidWin, "OnRestoreDefaults");
                ConsoleSettingsPage invalidPage = (ConsoleSettingsPage)typeof(MainWindow)
                    .GetField("_appSettingsPageStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(invalidWin);
                TextBlock invalidStatus = FindControlById<TextBlock>(invalidPage.Root, "AppSettingsStatus");
                Check(report, ref failures, invalidStatus != null
                    && invalidStatus.Text.StartsWith("默认配置不可用：", StringComparison.Ordinal)
                    && ReferenceEquals(invalidStatus.Foreground, Theme.Red),
                    "console settings: invalid defaults error surfaces inline in red");

                SettingsPage.WriteFullscreenFlag(true);
                SettingsPage.WriteHotkeyEnabledFlag(true);
                UiResidency.Write(true);

                MainWindow win = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);
                DeferredWriteClient deferred = new DeferredWriteClient();
                win.SetWriteClientForTest(deferred);
                win.SetProfileSettleMsForTest(0);
                win.SetConfirmPrompt(delegate(string title, string body, string confirmText, string cancelText) { return true; });
                CallWindow(win, "OnSnapshot", DefaultsSnapshot(), false, false);
                CallWindow(win, "OpenAppSettings");
                ConsoleSettingsPage appPage = (ConsoleSettingsPage)typeof(MainWindow)
                    .GetField("_appSettingsPageStore", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(win);
                TextBlock appStatus = FindControlById<TextBlock>(appPage.Root, "AppSettingsStatus");

                CallWindow(win, "OnRestoreDefaults");
                Check(report, ref failures, !appPage.ExitButton.IsEnabled && !appPage.RestoreButton.IsEnabled
                    && appStatus != null && appStatus.Text.StartsWith("正在恢复 1/", StringComparison.Ordinal),
                    "console settings: in-flight restore disables exit and displays item progress");

                deferred.CompleteNext(false, true, false, "timeout");
                Check(report, ref failures, SettingsPage.ReadFullscreenFlag()
                    && MainWindow.ReadHotkeyFlag()
                    && UiResidency.Enabled
                    && SystemNumLock.IsOn() == origNumLock,
                    "defaults: zero-confirmed stopped restore preserves local preferences");
                Check(report, ref failures, appPage.ExitButton.IsEnabled && appPage.RestoreButton.IsEnabled
                    && appStatus != null
                    && appStatus.Text.IndexOf("恢复结果：0 成功", StringComparison.Ordinal) >= 0
                    && appStatus.Text.IndexOf("写入超时", StringComparison.Ordinal) >= 0
                    && ReferenceEquals(appStatus.Foreground, Theme.Red),
                    "console settings: zero-confirmed timeout feedback persists after FinishWriteSequence Refresh");

                CallWindow(win, "OpenAppSettings");
                Check(report, ref failures, appStatus != null
                    && appStatus.Text == "外观与启动设置点击即生效"
                    && ReferenceEquals(appStatus.Foreground, Theme.Muted),
                    "console settings: reopening settings page when idle clears previous restore feedback");
            }
            finally
            {
                RestoreDefaultsLocals(origFullscreen, origHotkey, origResident, origNumLock);
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private sealed class DeferredWriteClient : IWriteClient
        {
            private Action<WriteReply> _pending;
            private string _item = "";
            private string _value = "";
            private int _id;

            public bool Refresh()
            {
                return true;
            }

            public bool SendSet(string item, string value, int timeoutMs, Action<WriteReply> onReply)
            {
                _id++;
                _item = item;
                _value = value;
                _pending = onReply;
                return true;
            }

            public void CompleteNext(bool confirmed, bool timedOut, bool disconnected, string error)
            {
                Action<WriteReply> cb = _pending;
                _pending = null;
                if (cb == null) return;
                WriteReply reply = new WriteReply();
                reply.Id = _id;
                reply.Item = _item;
                reply.Requested = _value;
                reply.Observed = confirmed ? _value : "";
                reply.Confirmed = confirmed;
                reply.TimedOut = timedOut;
                reply.Disconnected = disconnected;
                reply.Error = error ?? "";
                cb(reply);
            }
        }

        private static void RestoreDefaultsLocals(object fullscreen, object hotkey, object resident, bool numLock)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\NUCFix", true))
            {
                if (key != null)
                {
                    RestoreRegValue(key, "OsdShowInFullscreen", fullscreen);
                    RestoreRegValue(key, "HotkeyEnabled", hotkey);
                    RestoreRegValue(key, "UiResident", resident);
                }
            }
            bool empty = false;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\NUCFix"))
            {
                empty = key != null && key.ValueCount == 0 && key.SubKeyCount == 0;
            }
            if (empty) Registry.CurrentUser.DeleteSubKey(@"Software\NUCFix", false);
            if (SystemNumLock.IsOn() != numLock) SystemNumLock.Set(numLock);
        }

        private static void RestoreRegValue(RegistryKey key, string name, object original)
        {
            if (original == null) key.DeleteValue(name, false);
            else key.SetValue(name, original);
        }

        private static void MessageEventTest(StringBuilder report, ref int failures)
        {
            string dumpPath = Path.Combine(Path.GetTempPath(), "NUCFix.UiSelftest." + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                MainWindow window = new MainWindow("NUCFix.UiSelftest.Unused", 1000, dumpPath, false);

                CallWindow(window, "OnPhase", "watching", "");
                Dictionary<string, object> dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "lastMessage") == "已连接控制服务" &&
                    UiState.GetString(dump, "lastMessageLevel") == "Ok",
                    "messages: a watching phase is reported");

                CallWindow(window, "OnPhase", "busy", "");
                dump = ReadDump(dumpPath);
                int busyCount = UiState.GetInt(dump, "messageCount");
                Check(report, ref failures, UiState.GetString(dump, "lastMessage").IndexOf("正忙", StringComparison.Ordinal) >= 0 &&
                    UiState.GetString(dump, "lastMessageLevel") == "Wait",
                    "messages: a busy phase is reported");
                CallWindow(window, "OnPhase", "connecting", "");
                CallWindow(window, "OnPhase", "busy", "");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetInt(dump, "messageCount") == busyCount,
                    "messages: a busy retry does not repeat the bar");

                Dictionary<string, object> snapshot = Snapshot(true, true, "");
                snapshot["lastReadUtc"] = "2026-01-01T00:00:00Z";
                Dictionary<string, object> lastWrite = new Dictionary<string, object>();
                lastWrite["item"] = "profile";
                lastWrite["requested"] = "Balanced";
                lastWrite["observed"] = "Balanced";
                lastWrite["confirmed"] = true;
                lastWrite["error"] = "";
                lastWrite["atUtc"] = "2026-01-01T00:00:01Z";
                snapshot["lastWrite"] = lastWrite;
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetInt(dump, "messageCount") == busyCount,
                    "messages: the first lastWrite is a baseline, not a replay");

                lastWrite["atUtc"] = "2026-01-01T00:00:02Z";
                lastWrite["item"] = "whisperMode";
                lastWrite["requested"] = "Quieter";
                lastWrite["observed"] = "Quieter";
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetInt(dump, "messageCount") == busyCount + 1 &&
                    UiState.GetString(dump, "lastMessage").IndexOf("已确认", StringComparison.Ordinal) >= 0 &&
                    UiState.GetString(dump, "lastMessage").IndexOf("更低噪声", StringComparison.Ordinal) >= 0 &&
                    UiState.GetString(dump, "lastMessageLevel") == "Ok",
                    "messages: a new confirmed write is reported");

                int confirmedCount = UiState.GetInt(dump, "messageCount");
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetInt(dump, "messageCount") == confirmedCount,
                    "messages: the same write timestamp is not repeated");

                lastWrite["atUtc"] = "2026-01-01T00:00:03Z";
                lastWrite["item"] = "benchmarkMode";
                lastWrite["requested"] = "true";
                lastWrite["observed"] = "false";
                lastWrite["confirmed"] = false;
                lastWrite["error"] = "readback mismatch";
                CallWindow(window, "OnSnapshot", snapshot, false, false);
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "lastMessage").IndexOf("回读不一致", StringComparison.Ordinal) >= 0 &&
                    UiState.GetString(dump, "lastMessageLevel") == "Error",
                    "messages: a failed write is localized");

                CallWindow(window, "OnPhase", "disconnected", "EndpointNotFoundException");
                dump = ReadDump(dumpPath);
                Check(report, ref failures, UiState.GetString(dump, "lastMessage").IndexOf("设备服务不可达", StringComparison.Ordinal) >= 0 &&
                    UiState.GetString(dump, "lastMessageLevel") == "Error",
                    "messages: a disconnect is reported with a friendly reason");
            }
            finally
            {
                try { File.Delete(dumpPath); } catch { }
            }
        }

        private sealed class GuardedWriteClient : IWriteClient
        {
            public bool BenchmarkOn;
            public int GuardedFailures;
            public readonly List<KeyValuePair<string, string>> Requests =
                new List<KeyValuePair<string, string>>();

            public bool Refresh()
            {
                return true;
            }

            public bool SendSet(string item, string value, int timeoutMs, Action<WriteReply> onReply)
            {
                Requests.Add(new KeyValuePair<string, string>(item, value));
                WriteReply reply = new WriteReply();
                reply.Id = Requests.Count;
                reply.Item = item;
                reply.Requested = value;

                // Mirrors PerformanceControls.Validate: these items require benchmark mode off.
                string error = "";
                if (BenchmarkOn && (item == "profile" || item == "passiveCooling"
                    || item == "whisperMode" || item == "whisperFps" || item == "profileConfig"
                    || item == "cpuPower" || item == "gpuPower" || item == "fanCurve"))
                {
                    error = "benchmark mode is on";
                    GuardedFailures++;
                }

                reply.Error = error;
                reply.Confirmed = error.Length == 0;
                reply.Observed = reply.Confirmed ? value : "Performance";
                if (item == "benchmarkMode") BenchmarkOn = value == "true";
                if (onReply != null) onReply(reply);
                return true;
            }
        }

        private sealed class FakeWriteClient : IWriteClient
        {
            public bool Confirm = true;
            public string Error = "";
            public bool Timeout = false;
            public bool Disconnected = false;
            public readonly List<KeyValuePair<string, string>> Requests = new List<KeyValuePair<string, string>>();

            public bool Refresh()
            {
                return true;
            }

            public bool SendSet(string item, string value, int timeoutMs, Action<WriteReply> onReply)
            {
                Requests.Add(new KeyValuePair<string, string>(item, value));
                WriteReply reply = new WriteReply();
                reply.Id = Requests.Count;
                reply.Item = item;
                reply.Requested = value;
                reply.Observed = Confirm && !Timeout && !Disconnected ? value : "";
                reply.Confirmed = Confirm && !Timeout && !Disconnected;
                reply.Error = Error;
                reply.TimedOut = Timeout;
                reply.Disconnected = Disconnected;
                if (onReply != null) onReply(reply);
                return true;
            }
        }

        private static Dictionary<string, object> DefaultsSnapshot()
        {
            Dictionary<string, object> snapshot = Snapshot(true, true, "");
            snapshot["features"] = "WhisperMode,CpuPowerMode,BatteryChargeLimit,GpuPowerMode,FanPowerMode,KeyWinLock,KeyFnLock,KeyOSD,DisplaySettings,KeyboardLedIndividualKeyControl,LightbarSingleColor";
            snapshot["featureCount"] = 11;
            snapshot["catalog"] = DefaultsCatalog();
            snapshot["lastReadUtc"] = "2026-01-01T00:00:00Z";
            snapshot["profile"] = "BatterySaver";
            snapshot["benchmarkMode"] = false;
            snapshot["benchmarkModeKnown"] = true;
            snapshot["passiveCooling"] = false;
            snapshot["passiveCoolingKnown"] = true;
            snapshot["whisperMode"] = "Off";
            snapshot["whisperFps"] = 0;
            snapshot["batteryMode"] = "AcMode";
            snapshot["batteryCharge"] = 80;
            snapshot["profiles"] = DefaultProfiles();
            snapshot["cpuPowerKnown"] = true;
            snapshot["gpuPowerKnown"] = true;
            snapshot["cpuPowerDefaults"] = new List<object>
            {
                WallEntry("Performance", "pl1", 65, "pl2", 90),
                WallEntry("Balanced", "pl1", 45, "pl2", 65),
                WallEntry("BatterySaver", "pl1", 30, "pl2", 60),
                WallEntry("Benchmark", "pl1", 100, "pl2", 110)
            };
            snapshot["gpuPowerDefaults"] = new List<object>
            {
                WallEntry("Performance", "tgp", 25, "db", 20),
                WallEntry("Balanced", "tgp", 0, "db", 20),
                WallEntry("BatterySaver", "tgp", 0, "db", 0),
                WallEntry("Benchmark", "tgp", 45, "db", 20)
            };
            snapshot["fanCurveKnown"] = true;
            snapshot["fanCurveBaseline"] = RealCurveTables();
            return snapshot;
        }

        private static Dictionary<string, object> WallEntry(string mode, string keyA, int a, string keyB, int b)
        {
            Dictionary<string, object> entry = new Dictionary<string, object>();
            entry["mode"] = mode;
            entry[keyA] = a;
            entry[keyB] = b;
            return entry;
        }

        private static List<object> DefaultProfiles()
        {
            List<object> profiles = new List<object>();
            profiles.Add(ProfileMap("Performance", 1, 1, 1, 1));
            profiles.Add(ProfileMap("Balanced", 2, 1, 2, 1));
            profiles.Add(ProfileMap("BatterySaver", 3, 1, 3, 1));
            return profiles;
        }

        private static Dictionary<string, object> ProfileMap(string index, int acCpu, int acFan, int dcCpu, int dcFan)
        {
            Dictionary<string, object> ac = new Dictionary<string, object>();
            ac["cpuMode"] = acCpu;
            ac["dGpuMode"] = acCpu;
            ac["fanMode"] = acFan;
            Dictionary<string, object> dc = new Dictionary<string, object>();
            dc["cpuMode"] = dcCpu;
            dc["dGpuMode"] = dcCpu;
            dc["fanMode"] = dcFan;
            Dictionary<string, object> profile = new Dictionary<string, object>();
            profile["index"] = index;
            profile["ac"] = ac;
            profile["dc"] = dc;
            return profile;
        }

        private static Dictionary<string, object> FanSnapshot()
        {
            Dictionary<string, object> snapshot = DefaultsSnapshot();
            snapshot["features"] = "WhisperMode,CpuPowerMode,BatteryChargeLimit,FanPowerMode";
            snapshot["featureCount"] = 4;
            snapshot["catalog"] = FanCatalog();
            snapshot["powerKnown"] = true;
            snapshot["powerPluggedIn"] = true;
            snapshot["fanCurveDefaultsKnown"] = true;
            snapshot["fanCurveDefaults"] = FanCurveDefaults();
            snapshot["fanCurveKnown"] = true;
            snapshot["fanCurveBaselineKnown"] = true;
            snapshot["fanCurve"] = FanCurveTables(false);
            snapshot["fanCurveBaseline"] = FanCurveTables(false);
            Dictionary<string, object> fan = new Dictionary<string, object>();
            fan["ageMs"] = 1200;
            fan["fields"] = new Dictionary<string, object> { { "CpuFanSpeed", "2400" }, { "GpuFanSpeed", "0" } };
            snapshot["metrics"] = new Dictionary<string, object> { { "Fan", fan } };
            return snapshot;
        }

        private static Dictionary<string, object> FanCatalog()
        {
            List<object> groups = new List<object>();
            groups.Add(FakeCatalogGroup("fan", new object[]
            {
                FakeCatalogItem("fanPower", "FanPowerMode", true)
            }));
            Dictionary<string, object> catalog = new Dictionary<string, object>();
            catalog["groups"] = groups;
            return catalog;
        }

        private static List<object> FanCurveDefaults()
        {
            List<object> tables = new List<object>();
            foreach (int mode in new int[] { 1, 2, 3 })
            {
                foreach (string type in new string[] { "Cpu", "Gpu" })
                {
                    foreach (bool ac in new bool[] { true, false })
                    {
                        List<object> up = new List<object>();
                        List<object> down = new List<object>();
                        List<object> duty = new List<object>();
                        for (int i = 0; i < 16; i++)
                        {
                            up.Add(i < 9 ? 70 + i : 255);
                            down.Add(i < 9 ? 40 + i : 255);
                            duty.Add(i < 9 ? 40 + i * 20 : 200);
                        }
                        Dictionary<string, object> table = new Dictionary<string, object>();
                        table["mode"] = mode;
                        table["type"] = type;
                        table["ac"] = ac;
                        table["up"] = up;
                        table["down"] = down;
                        table["duty"] = duty;
                        tables.Add(table);
                    }
                }
            }
            return tables;
        }

        private static List<object> FanCurveTables(bool custom)
        {
            List<object> tables = new List<object>();
            foreach (int mode in new int[] { 1, 2, 3 })
            {
                foreach (string type in new string[] { "Cpu", "Gpu" })
                {
                    List<object> up = new List<object>();
                    List<object> down = new List<object>();
                    List<object> duty = new List<object>();
                    for (int i = 0; i < 16; i++)
                    {
                        up.Add(i < 9 ? 70 + i : 255);
                        down.Add(i < 9 ? 40 + i : 255);
                        duty.Add(i < 9 ? 40 + i * 20 : 200);
                    }
                    Dictionary<string, object> table = new Dictionary<string, object>();
                    table["mode"] = mode;
                    table["type"] = type;
                    table["custom"] = custom;
                    table["up"] = up;
                    table["down"] = down;
                    table["duty"] = duty;
                    tables.Add(table);
                }
            }
            return tables;
        }

        // Mirrors the machine's mode 1 CPU factory table: the transition row 8 carries duty 180,
        // so the last editable point (row 7) must not be capped by it.
        private static List<object> RealCurveTables()
        {
            int[] up = { 70, 72, 75, 78, 81, 84, 87, 89, 255, 255, 255, 255, 255, 255, 255, 255 };
            int[] down = { 0, 40, 73, 76, 79, 82, 85, 87, 89, 255, 255, 255, 255, 255, 255, 255 };
            int[] duty = { 0, 40, 40, 60, 90, 120, 140, 160, 180, 200, 200, 200, 200, 200, 200, 200 };
            List<object> tables = new List<object>();
            foreach (int mode in new int[] { 1, 2, 3 })
            {
                foreach (string type in new string[] { "Cpu", "Gpu" })
                {
                    List<object> upList = new List<object>();
                    List<object> downList = new List<object>();
                    List<object> dutyList = new List<object>();
                    for (int i = 0; i < 16; i++)
                    {
                        upList.Add(up[i]);
                        downList.Add(down[i]);
                        dutyList.Add(duty[i]);
                    }
                    Dictionary<string, object> table = new Dictionary<string, object>();
                    table["mode"] = mode;
                    table["type"] = type;
                    table["custom"] = false;
                    table["up"] = upList;
                    table["down"] = downList;
                    table["duty"] = dutyList;
                    tables.Add(table);
                }
            }
            return tables;
        }

        private static string FanCurveText()
        {
            StringBuilder text = new StringBuilder("Performance|Cpu|");
            for (int i = 0; i < 16; i++)
            {
                if (i > 0) text.Append(';');
                text.Append((i < 9 ? 70 + i : 255).ToString())
                    .Append('/').Append((i < 9 ? 40 + i : 255).ToString())
                    .Append('/').Append((i < 9 ? 40 + i * 20 : 200).ToString());
            }
            return text.ToString();
        }

        private static Dictionary<string, object> DefaultsCatalog()
        {
            List<object> groups = new List<object>();
            groups.Add(FakeCatalogGroup("performance", new object[]
            {
                FakeCatalogItem("profile", "", true),
                FakeCatalogItem("benchmarkMode", "", true),
                FakeCatalogItem("passiveCooling", "", true),
                FakeCatalogItem("whisperMode", "WhisperMode", true),
                FakeCatalogItem("whisperFps", "WhisperMode", true),
                FakeCatalogItem("profileConfig", "CpuPowerMode", true),
                FakeCatalogItem("cpuPower", "CpuPowerMode", true),
                FakeCatalogItem("gpuPower", "GpuPowerMode", true)
            }));
            groups.Add(FakeCatalogGroup("fan", new object[]
            {
                FakeCatalogItem("fanPower", "FanPowerMode", true)
            }));
            groups.Add(FakeCatalogGroup("shortcuts", new object[]
            {
                FakeCatalogItem("keyWinLock", "KeyWinLock", true),
                FakeCatalogItem("keyFnLock", "KeyFnLock", true),
                FakeCatalogItem("keyTouchpadLock", "", true),
                FakeCatalogItem("keyOsd", "KeyOSD", true)
            }));
            groups.Add(FakeCatalogGroup("display", new object[]
            {
                FakeCatalogItem("displayMode", "DisplaySettings", true),
                FakeCatalogItem("displaySettings", "DisplaySettings", true),
                FakeCatalogItem("vendorConsole", "", true)
            }));
            groups.Add(FakeCatalogGroup("lighting", new object[]
            {
                FakeCatalogItem("keyboardLed", "KeyboardLedIndividualKeyControl", true),
                FakeCatalogItem("lightbarSingleColor", "LightbarSingleColor", true)
            }));
            groups.Add(FakeCatalogGroup("battery", new object[]
            {
                FakeCatalogItem("batteryMode", "", true),
                FakeCatalogItem("batteryChargeLimit", "BatteryChargeLimit", true)
            }));

            Dictionary<string, object> catalog = new Dictionary<string, object>();
            catalog["groups"] = groups;
            return catalog;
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
