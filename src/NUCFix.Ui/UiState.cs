using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace NUCFix.Ui
{
    internal enum StatusLevel
    {
        Ok,
        Wait,
        Error
    }

    // Snapshot semantics belong to Core; this only classifies what the UI shows.
    internal static class UiState
    {
        public static string StatusText(Dictionary<string, object> snapshot, string pipePhase)
        {
            if (pipePhase == "timeout") return "服务连接超时";
            if (pipePhase == "busy") return "控制服务正忙，稍后重试";
            if (pipePhase == "connecting") return snapshot == null ? "正在连接控制服务…" : "正在重新连接控制服务…";
            if (pipePhase == "disconnected") return "控制服务未连接，重试中";
            if (snapshot == null) return "正在加载监控数据…";

            bool connected = GetBool(snapshot, "connected");
            bool ever = GetBool(snapshot, "everConnected");
            string error = GetString(snapshot, "lastError");
            if (connected) return "服务已连接";

            string friendly = FriendlyError(error);
            if (!ever) return friendly.Length == 0 ? "正在读取设备状态…" : friendly;
            return "设备连接中断，重试中";
        }

        // A message without an event is a request response; an ok:false one is request-level
        // and must not be treated like a lost connection.
        public static bool IsRequestError(Dictionary<string, object> message)
        {
            if (message == null) return true;
            if (GetString(message, "event").Length > 0) return false;
            return !GetBool(message, "ok");
        }

        public static string FriendlyError(string error)
        {
            if (string.IsNullOrEmpty(error)) return "";
            if (error == "EndpointNotFoundException") return "设备服务不可达";
            if (error == "TimeoutException") return "设备服务响应超时";
            if (error == "CommunicationException") return "设备服务通信中断";
            if (error == "ObjectDisposedException") return "设备服务连接已关闭";
            if (error == "backend connection lost") return "设备连接已断开";
            if (error == "channel faulted") return "设备服务连接异常";
            if (error == "channel closed") return "设备服务连接已关闭";
            if (error == "send-failed") return "控制服务未连接";
            if (error.StartsWith("busy:", StringComparison.Ordinal)) return "控制服务正忙，稍后重试";
            if (error.StartsWith("refresh partial:", StringComparison.Ordinal)) return "部分状态读取失败";
            return "设备服务异常";
        }

        public static StatusLevel Level(Dictionary<string, object> snapshot, string pipePhase)
        {
            if (pipePhase == "timeout") return StatusLevel.Error;
            if (pipePhase == "busy" || pipePhase == "connecting" || pipePhase == "disconnected") return StatusLevel.Wait;
            if (snapshot == null) return StatusLevel.Wait;
            if (GetBool(snapshot, "connected")) return StatusLevel.Ok;
            if (!GetBool(snapshot, "everConnected") && GetString(snapshot, "lastError").Length == 0) return StatusLevel.Wait;
            return StatusLevel.Error;
        }

        public static string Field(Dictionary<string, object> snapshot, string key)
        {
            if (snapshot == null) return "—";
            object value;
            if (!snapshot.TryGetValue(key, out value) || value == null) return "—";
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(text) || string.Equals(text, "Unknown", StringComparison.OrdinalIgnoreCase))
            {
                return "—";
            }
            return text;
        }

        public static string FooterText(DateTime lastReadUtc, int snapshots)
        {
            return FooterText(lastReadUtc, snapshots, DateTime.MinValue);
        }

        public static string FooterText(DateTime lastReadUtc, int snapshots, DateTime connectedSince)
        {
            string stamp = lastReadUtc == DateTime.MinValue
                ? "上次读取 —"
                : "上次读取 " + lastReadUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            string text = stamp + " · 快照 " + snapshots.ToString(CultureInfo.InvariantCulture) + " 条";
            if (connectedSince != DateTime.MinValue)
            {
                text += " · 已连接 " + FormatDuration(DateTime.Now - connectedSince);
            }
            return text;
        }

        public static string FormatDuration(TimeSpan span)
        {
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;
            if (span.TotalSeconds < 60) return ((int)span.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " 秒";
            if (span.TotalMinutes < 60) return ((int)span.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " 分钟";
            if (span.TotalHours < 24) return ((int)span.TotalHours).ToString(CultureInfo.InvariantCulture) + " 小时";
            return ((int)span.TotalDays).ToString(CultureInfo.InvariantCulture) + " 天";
        }

        public static DateTime ParseUtc(Dictionary<string, object> snapshot, string key)
        {
            string text = GetString(snapshot, key);
            DateTime parsed;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed))
            {
                return parsed.ToLocalTime();
            }
            return DateTime.MinValue;
        }

        // Priority: request error > device error > stale refresh notice > none. A device
        // error is real state, so it must outrank the "nothing new was read" notice.
        public static string ErrorPrimary(string requestError, bool stale, string lastError, bool hasReadHistory, DateTime lastRefreshUtc)
        {
            string stamp = lastRefreshUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(requestError))
            {
                return "上次刷新失败（" + stamp + "）：" + FriendlyError(requestError);
            }
            if (!string.IsNullOrEmpty(lastError)) return FriendlyError(lastError);
            if (stale)
            {
                return hasReadHistory
                    ? "上次刷新未读取设备（" + stamp + "），显示上次读取的数据"
                    : "上次刷新未读取设备（" + stamp + "），也没有可用的历史数据";
            }
            return "—";
        }

        public static string ErrorSource(string requestError, bool stale, string lastError)
        {
            if (!string.IsNullOrEmpty(requestError)) return "request";
            if (!string.IsNullOrEmpty(lastError)) return "backend";
            if (stale) return "stale";
            return "none";
        }

        public static string ErrorDetail(string requestError, string lastError)
        {
            if (!string.IsNullOrEmpty(requestError)) return requestError;
            return lastError ?? "";
        }

        public static string BoolText(bool value, bool known)
        {
            if (!known) return "—";
            return value ? "开" : "关";
        }

        public static string ProfileText(string value)
        {
            switch (value)
            {
                case "Performance": return "性能";
                case "Balanced": return "平衡";
                case "BatterySaver": return "省电";
                default: return "—";
            }
        }

        public static string BatteryModeText(string value)
        {
            switch (value)
            {
                case "AcMode": return "100%";
                case "Custom": return "自定义";
                case "BestBattery": return "65%";
                default: return "—";
            }
        }

        public static string WhisperModeText(string value)
        {
            switch (value)
            {
                case "Off": return "关闭";
                case "Quieter": return "更低噪声";
                case "Quiet": return "低噪声";
                case "Balanced": return "平衡";
                default: return "—";
            }
        }

        public static string WhisperFpsText(string value)
        {
            if (value == "60" || value == "45" || value == "30") return value + " 帧";
            return "—";
        }

        public static string DisplayModeText(string value)
        {
            switch (value)
            {
                case "Standard": return "标准";
                case "Gaming": return "游戏";
                case "Video": return "视频";
                case "Reading": return "阅读";
                case "Custom": return "自定义";
                default: return "—";
            }
        }

        public static string IdleTimerText(string value)
        {
            switch (value)
            {
                case "0": return "不超时";
                case "5": return "5 秒";
                case "30": return "30 秒";
                case "60": return "1 分钟";
                case "300": return "5 分钟";
                case "1800": return "30 分钟";
                default:
                    if (string.IsNullOrEmpty(value)) return "—";
                    return value + " 秒（非预设）";
            }
        }

        public static string RestoreText(Dictionary<string, object> snapshot)
        {
            Dictionary<string, object> restore = GetMap(snapshot, "restore");
            if (restore == null) return "—";

            string state = GetString(restore, "state");
            int total = GetInt(restore, "total");
            if (state == "none") return "无需恢复";
            if (state == "waiting")
            {
                return GetString(restore, "error") == "old console is running"
                    ? "等待旧控制台退出"
                    : "等待稳定";
            }
            if (state == "replaying")
                return "正在恢复 " + GetInt(restore, "done").ToString(CultureInfo.InvariantCulture)
                    + "/" + total.ToString(CultureInfo.InvariantCulture);
            if (state == "complete") return "已完成";
            if (state == "partial")
            {
                string text = "部分失败 " + GetInt(restore, "failed").ToString(CultureInfo.InvariantCulture)
                    + "/" + total.ToString(CultureInfo.InvariantCulture);
                string error = GetString(restore, "error");
                if (error.Length != 0) text += " · " + RestoreErrorText(error);
                return text;
            }
            return "—";
        }

        public static string RestoreErrorText(string error)
        {
            switch (error)
            {
                case "benchmark mode is on": return "狂暴模式开启";
                case "readback mismatch": return "回读不一致";
                case "readback timeout": return "回读超时";
                case "whisper mode is off": return "Whisper 未开启";
                case "not connected": return "设备连接中断";
                default: return error;
            }
        }

        public static string FanModeText(int value)
        {
            switch (value)
            {
                case 1: return "性能";
                case 2: return "标准";
                case 3: return "静音";
                default: return "—";
            }
        }

        // The EC duty range is 0-200; the curve page shows it as a percentage and keeps the
        // odd raw step visible as a half percent instead of rounding it away.
        public static string DutyPercentText(int duty)
        {
            if (duty < 0) duty = 0;
            if (duty > 200) duty = 200;
            int whole = duty / 2;
            return (duty % 2 == 0 ? whole.ToString(CultureInfo.InvariantCulture)
                : whole.ToString(CultureInfo.InvariantCulture) + ".5") + "%";
        }

        public static string PowerModeText(int value)
        {
            switch (value)
            {
                case 1: return "性能";
                case 2: return "平衡";
                case 3: return "省电";
                default: return "—";
            }
        }

        public static string ProfileConfigLabel(string value)
        {
            string[] parts = value == null ? new string[0] : value.Split('|');
            if (parts.Length != 5) return value ?? "";
            int acCpu, acFan, dcCpu, dcFan;
            if (!int.TryParse(parts[1], out acCpu) || !int.TryParse(parts[2], out acFan)
                || !int.TryParse(parts[3], out dcCpu) || !int.TryParse(parts[4], out dcFan))
                return value;
            return ProfileText(parts[0]) + " · 外接 " + PowerModeText(acCpu) + "/" + FanModeText(acFan)
                + " · 电池 " + PowerModeText(dcCpu) + "/" + FanModeText(dcFan);
        }

        // The wall row summarizes all four modes at once, so the live value is already display
        // text and the labeler only passes it through.
        public static string CpuPowerLabel(string value)
        {
            return value ?? "";
        }

        public static string PowerWallModeText(string value)
        {
            switch (value)
            {
                case "Performance": return "性能";
                case "Balanced": return "平衡";
                case "BatterySaver": return "省电";
                case "Benchmark": return "狂暴";
                default: return "—";
            }
        }

        // EC 1860 stores cTGP as an offset above the card's base TGP, but users think in the
        // resulting wattage. Summary and factory lines always show base+offset, so 0 reads as 80 W;
        // the slider readout keeps "关闭" because there 0 is the off notch, not a wattage.
        public const int GpuBaseWatts = 80;

        public static string TgpNumber(int ctgp)
        {
            return (ctgp + GpuBaseWatts).ToString(CultureInfo.InvariantCulture);
        }

        public static string TgpDisplay(int ctgp)
        {
            return ctgp == 0 ? "关闭" : (ctgp + GpuBaseWatts).ToString(CultureInfo.InvariantCulture) + " W";
        }

        public static string DbDisplay(int db)
        {
            return db == 0 ? "关闭" : db.ToString(CultureInfo.InvariantCulture) + " W";
        }

        // One line per mode, peak first: CPU shows PL1 only, GPU shows TGP only (in watts, not offset).
        public static string PowerWallSummary(Dictionary<string, object> snapshot)
        {
            if (snapshot == null || !GetBool(snapshot, "cpuPowerKnown") || !GetBool(snapshot, "gpuPowerKnown"))
                return "";
            Dictionary<string, Dictionary<string, object>> cpu = EntriesByMode(snapshot, "cpuPower");
            Dictionary<string, Dictionary<string, object>> gpu = EntriesByMode(snapshot, "gpuPower");
            if (cpu.Count == 0 || gpu.Count == 0) return "";

            string[] order = { "Benchmark", "Performance", "Balanced", "BatterySaver" };
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < order.Length; i++)
            {
                Dictionary<string, object> cpuEntry;
                Dictionary<string, object> gpuEntry;
                if (!cpu.TryGetValue(order[i], out cpuEntry) || !gpu.TryGetValue(order[i], out gpuEntry)) continue;
                if (text.Length > 0) text.Append('\n');
                text.Append(PowerWallModeText(order[i]))
                    .Append(" CPU:").Append(ValueText(cpuEntry, "pl1"))
                    .Append(" GPU:").Append(TgpNumber(ValueInt(gpuEntry, "tgp")));
            }
            return text.ToString();
        }

        private static Dictionary<string, Dictionary<string, object>> EntriesByMode(
            Dictionary<string, object> snapshot, string field)
        {
            Dictionary<string, Dictionary<string, object>> map =
                new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            object value;
            if (!snapshot.TryGetValue(field, out value)) return map;
            IList list = value as IList;
            if (list == null) return map;
            for (int i = 0; i < list.Count; i++)
            {
                Dictionary<string, object> entry = list[i] as Dictionary<string, object>;
                if (entry == null) continue;
                string mode = Convert.ToString(entry.ContainsKey("mode") ? entry["mode"] : "");
                if (mode.Length > 0) map[mode] = entry;
            }
            return map;
        }

        private static int ValueInt(Dictionary<string, object> entry, string key)
        {
            object value;
            if (!entry.TryGetValue(key, out value) || value == null) return 0;
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        private static string ValueText(Dictionary<string, object> entry, string key)
        {
            object value;
            if (!entry.TryGetValue(key, out value) || value == null) return "—";
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        public static string DisplayConfigLabel(string value)
        {
            string[] parts = value == null ? new string[0] : value.Split('|');
            if (parts.Length != 8) return value ?? "";
            return DisplayModeText(parts[0]) + " · 亮度 " + parts[1] + "/" + parts[2]
                + " · 对比度 " + parts[3] + " · 色温 " + parts[4] + "K · RGB "
                + parts[5] + "/" + parts[6] + "/" + parts[7];
        }

        public static string MessageText(string phase, string detail)
        {
            switch (phase)
            {
                case "connecting": return "正在连接控制服务…";
                case "watching": return "已连接控制服务";
                case "busy": return "控制服务正忙，稍后重试";
                case "disconnected":
                    return string.IsNullOrEmpty(detail) ? "控制服务断开，重试中" : "控制服务断开：" + FriendlyDetail(detail);
                case "request-error":
                    return string.IsNullOrEmpty(detail) ? "刷新请求失败" : "刷新请求失败：" + FriendlyDetail(detail);
                default: return "";
            }
        }

        public static string ItemText(string item)
        {
            switch (item)
            {
                case "profile": return "性能配置";
                case "profileConfig": return "性能配置";
                case "fanCurve": return "风扇曲线";
                case "benchmarkMode": return "狂暴模式";
                case "profileNext": return "下一档位";
                case "benchmarkToggle": return "狂暴模式开关";
                case "passiveCooling": return "被动散热";
                case "whisperMode": return "NVIDIA Whisper Mode";
                case "whisperFps": return "Whisper 目标帧率";
                case "batteryMode": return "充电上限";
                case "batteryChargeLimit": return "自定义充电上限";
                case "keyWinLock": return "Windows 键";
                case "keyFnLock": return "Fn 锁定";
                case "keyTouchpadLock": return "触控板切换键";
                case "numLock": return "数字键盘";
                case "keyOsd": return "屏显提示（OSD）";
                case "displayMode": return "显示模式";
                case "displayModeConfig": return "显示色彩";
                case "displayModeRecover": return "恢复出厂色彩";
                case "displayModeManagement": return "显示色彩管理";
                case "vendorConsole": return "厂商色彩组件";
                case "keyboardLedsEnabled": return "键盘背光";
                case "keyboardColor": return "单区颜色";
                case "keyboardBrightnessAc": return "外接电源亮度";
                case "keyboardBrightnessDc": return "电池亮度";
                case "keyboardIdleTimerAc": return "外接电源空闲熄灭";
                case "keyboardIdleTimerDc": return "电池空闲熄灭";
                default: return item;
            }
        }

        public static string ItemValueText(string item, string value)
        {
            switch (item)
            {
                case "profile": return DisplayOrRaw(ProfileText(value), value);
                case "profileConfig": return ProfileConfigLabel(value);
                case "whisperMode": return DisplayOrRaw(WhisperModeText(value), value);
                case "whisperFps": return WhisperFpsText(value);
                case "batteryMode": return DisplayOrRaw(BatteryModeText(value), value);
                case "batteryChargeLimit": return value + "%";
                case "displayMode": return DisplayOrRaw(DisplayModeText(value), value);
                case "displayModeConfig": return DisplayConfigLabel(value);
                case "displayModeRecover": return DisplayOrRaw(DisplayModeText(value), value);
                case "keyboardColor": return "#" + value;
                case "keyboardBrightnessAc":
                case "keyboardBrightnessDc": return value + "%";
                case "keyboardIdleTimerAc":
                case "keyboardIdleTimerDc": return IdleTimerText(value);
                case "benchmarkMode":
                case "passiveCooling":
                case "keyFnLock":
                case "numLock":
                case "keyOsd":
                case "keyboardLedsEnabled":
                case "displayModeManagement":
                    if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return "开";
                    if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return "关";
                    return value;
                case "keyWinLock":
                case "keyTouchpadLock":
                    // Enable-switch semantics: vendor lock=true means 关.
                    if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return "关";
                    if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return "开";
                    return value;
                case "vendorConsole":
                    if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return "启用";
                    if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return "屏蔽";
                    return value;
                default: return value;
            }
        }

        // The vendor may scale a keyboard color in its profile. Messages show the user's
        // request for that item; every other item keeps the observed readback.
        public static string WriteValueText(string item, string requested, string observed)
        {
            if (item == "keyboardColor") return ItemValueText(item, requested);
            return ItemValueText(item, string.IsNullOrEmpty(observed) ? requested : observed);
        }

        public static string WriteErrorText(string error)
        {
            if (string.IsNullOrEmpty(error)) return "未知错误";
            if (error.StartsWith("unknown item: ", StringComparison.Ordinal))
            {
                return "未知项目（" + error.Substring(14) + "）";
            }
            if (error.StartsWith("invalid value: ", StringComparison.Ordinal))
            {
                return "无效值（" + error.Substring(15) + "）";
            }

            switch (error)
            {
                case "readback mismatch": return "回读不一致";
                case "readback timeout": return "回读超时";
                case "write abandoned": return "写入超时已放弃";
                case "not connected": return "控制服务未连接";
                case "write timeout": return "写入超时";
                case "benchmark mode is on": return "狂暴模式已开启，请先关闭";
                case "whisper mode is on": return "NVIDIA Whisper Mode 已开启，请先关闭";
                case "whisper mode is off": return "NVIDIA Whisper Mode 未开启";
                case "passive cooling is on": return "被动散热已开启，请先关闭";
                case "battery mode is not custom": return "充电上限未设为自定义";
                case "KeyStateNotFoundException": return "设备未报告该按键状态";
                case "DisplayModeNotFoundException": return "设备未提供该显示模式";
                case "display mode not found": return "设备未提供该显示模式";
                case "KeyboardLightingNotFoundException": return "设备未提供键盘背光状态";
                case "ConsoleProcessDidNotExitException": return "厂商色彩组件进程未结束";
                case "VendorConsoleRenameException": return "厂商色彩组件改名被拒绝：名字或哈希不符";
                case "TimeoutException": return "设备服务响应超时";
                default: return error;
            }
        }

        private static string FriendlyDetail(string detail)
        {
            if (string.IsNullOrEmpty(detail)) return "未知原因";
            string friendly = FriendlyError(detail);
            return friendly == "设备服务异常" ? detail : friendly;
        }

        private static string DisplayOrRaw(string display, string raw)
        {
            return display == "—" ? raw : display;
        }

        public static string MetricsText(Dictionary<string, object> snapshot)
        {
            if (snapshot == null) return "暂无指标";
            object metricsValue;
            if (!snapshot.TryGetValue("metrics", out metricsValue)) return "暂无指标";
            Dictionary<string, object> metrics = metricsValue as Dictionary<string, object>;
            if (metrics == null || metrics.Count == 0) return "暂无指标";

            List<string> names = new List<string>(metrics.Keys);
            names.Sort(StringComparer.Ordinal);
            StringBuilder text = new StringBuilder();
            foreach (string name in names)
            {
                Dictionary<string, object> entry = metrics[name] as Dictionary<string, object>;
                if (entry == null) continue;
                if (text.Length > 0) text.AppendLine();
                text.Append(name);
                text.Append("   ").Append(FormatAge(GetLong(entry, "ageMs")));

                object fieldsValue;
                if (!entry.TryGetValue("fields", out fieldsValue)) continue;
                Dictionary<string, object> fields = fieldsValue as Dictionary<string, object>;
                if (fields == null) continue;
                List<string> keys = new List<string>(fields.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string key in keys)
                {
                    text.AppendLine();
                    text.Append("    ").Append(key).Append(" = ").Append(Convert.ToString(fields[key], CultureInfo.InvariantCulture));
                }
            }
            return text.Length == 0 ? "暂无指标" : text.ToString();
        }

        // The first rendered value proves the Core shape is fields-wrapped, not just that
        // metric names exist.
        public static string FirstMetricValue(Dictionary<string, object> snapshot)
        {
            if (snapshot == null) return "";
            object metricsValue;
            if (!snapshot.TryGetValue("metrics", out metricsValue)) return "";
            Dictionary<string, object> metrics = metricsValue as Dictionary<string, object>;
            if (metrics == null) return "";

            List<string> names = new List<string>(metrics.Keys);
            names.Sort(StringComparer.Ordinal);
            foreach (string name in names)
            {
                Dictionary<string, object> entry = metrics[name] as Dictionary<string, object>;
                if (entry == null) continue;
                object fieldsValue;
                if (!entry.TryGetValue("fields", out fieldsValue)) continue;
                Dictionary<string, object> fields = fieldsValue as Dictionary<string, object>;
                if (fields == null) continue;

                List<string> keys = new List<string>(fields.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string key in keys)
                {
                    string text = Convert.ToString(fields[key], CultureInfo.InvariantCulture);
                    if (!string.IsNullOrEmpty(text)) return text;
                }
            }
            return "";
        }

        public static int MetricCount(Dictionary<string, object> snapshot)
        {
            if (snapshot == null) return 0;
            object value;
            if (!snapshot.TryGetValue("metrics", out value)) return 0;
            Dictionary<string, object> metrics = value as Dictionary<string, object>;
            return metrics == null ? 0 : metrics.Count;
        }

        public static string FormatAge(long milliseconds)
        {
            if (milliseconds < 0) return "未知";
            if (milliseconds < 1500) return "刚刚";
            if (milliseconds < 60000) return (milliseconds / 1000) + " 秒前";
            if (milliseconds < 3600000) return (milliseconds / 60000) + " 分钟前";
            return (milliseconds / 3600000) + " 小时前";
        }

        // StopMonitoring is a vendor-wide switch, so another client can stop the push while the
        // WCF channel stays healthy. lastReadUtc keeps advancing and cannot signal this; the
        // newest channel age can, because the periodic channels push about every two seconds.
        public static string MetricsStaleNote(Dictionary<string, object> snapshot)
        {
            if (snapshot == null) return "";
            object metricsValue;
            if (!snapshot.TryGetValue("metrics", out metricsValue)) return "";
            Dictionary<string, object> metrics = metricsValue as Dictionary<string, object>;
            if (metrics == null || metrics.Count == 0) return "";

            long newest = long.MaxValue;
            foreach (KeyValuePair<string, object> pair in metrics)
            {
                Dictionary<string, object> entry = pair.Value as Dictionary<string, object>;
                if (entry == null) continue;
                long age = GetLong(entry, "ageMs");
                if (age >= 0 && age < newest) newest = age;
            }
            if (newest == long.MaxValue || newest <= 10000) return "";
            return "监控推送已停止，最新数据 " + FormatAge(newest)
                + "；控制服务正在尝试恢复。厂商的监控开关是全局的，其它客户端停止监控会一并打断本机推送。";
        }

        // Hardware telemetry renders the raw fields Core already pushes; the UI only adds a
        // unit when the vendor string does not carry one itself.
        public static Dictionary<string, string> MetricFields(Dictionary<string, object> snapshot, string channel)
        {
            Dictionary<string, object> metrics = GetMap(snapshot, "metrics");
            Dictionary<string, object> entry = GetMap(metrics, channel);
            Dictionary<string, string> fields = GetStringMap(entry, "fields");
            return fields != null && fields.Count > 0 ? fields : null;
        }

        // dGpu carries the full set while dGpu_basic repeats only usage and temperature.
        public static Dictionary<string, string> MergedGpuFields(Dictionary<string, object> snapshot)
        {
            Dictionary<string, string> dgpu = MetricFields(snapshot, "dGpu");
            Dictionary<string, string> basic = MetricFields(snapshot, "dGpu_basic");
            if (dgpu == null) return basic;
            if (basic == null) return dgpu;

            Dictionary<string, string> merged = new Dictionary<string, string>(dgpu, StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in basic)
            {
                string existing;
                if (!merged.TryGetValue(pair.Key, out existing) || UnknownValue(existing)) merged[pair.Key] = pair.Value;
            }
            return merged;
        }

        public static long NewestMetricAgeMs(Dictionary<string, object> snapshot)
        {
            Dictionary<string, object> metrics = GetMap(snapshot, "metrics");
            if (metrics == null) return -1;
            long newest = long.MaxValue;
            foreach (KeyValuePair<string, object> pair in metrics)
            {
                Dictionary<string, object> entry = pair.Value as Dictionary<string, object>;
                if (entry == null) continue;
                long age = GetLong(entry, "ageMs");
                if (age >= 0 && age < newest) newest = age;
            }
            return newest == long.MaxValue ? -1 : newest;
        }

        public static string FieldText(Dictionary<string, string> fields, string key, string unit)
        {
            string raw;
            if (fields == null || !fields.TryGetValue(key, out raw)) return "—";
            raw = (raw ?? "").Trim();
            if (UnknownValue(raw)) return "—";

            decimal number;
            if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out number)) return raw;
            if (string.IsNullOrEmpty(unit)) return raw;
            return unit == "%" ? raw + "%" : raw + " " + unit;
        }

        public static string BatteryStateText(Dictionary<string, string> fields)
        {
            string raw;
            if (fields == null || !fields.TryGetValue("Abnormal", out raw)) return "—";
            raw = (raw ?? "").Trim();
            if (UnknownValue(raw)) return "—";
            return raw == "0" ? "正常" : "异常";
        }

        public static string PowerText(Dictionary<string, object> snapshot)
        {
            if (!GetBool(snapshot, "powerKnown")) return "—";
            return GetBool(snapshot, "powerPluggedIn") ? "外接电源" : "电池";
        }

        private static bool UnknownValue(string raw)
        {
            return string.IsNullOrEmpty(raw) || string.Equals(raw, "Unknown", StringComparison.OrdinalIgnoreCase);
        }

        public static bool GetBool(Dictionary<string, object> values, string key)
        {
            object value;
            if (values == null || !values.TryGetValue(key, out value) || value == null) return false;
            try { return Convert.ToBoolean(value, CultureInfo.InvariantCulture); }
            catch { return false; }
        }

        public static int GetInt(Dictionary<string, object> values, string key)
        {
            object value;
            if (values == null || !values.TryGetValue(key, out value) || value == null) return 0;
            try { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        public static long GetLong(Dictionary<string, object> values, string key)
        {
            object value;
            if (values == null || !values.TryGetValue(key, out value) || value == null) return 0;
            try { return Convert.ToInt64(value, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        public static string GetString(Dictionary<string, object> values, string key)
        {
            object value;
            if (values == null || !values.TryGetValue(key, out value) || value == null) return "";
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }

        public static Dictionary<string, object> GetMap(Dictionary<string, object> values, string key)
        {
            object value;
            if (values == null || !values.TryGetValue(key, out value)) return null;
            return value as Dictionary<string, object>;
        }

        // JSON snapshots use Dictionary<string,object> while the self-test builds
        // Dictionary<string,string>; both must be readable without changing the Core shape.
        public static Dictionary<string, string> GetStringMap(Dictionary<string, object> values, string key)
        {
            object value;
            if (values == null || !values.TryGetValue(key, out value)) return null;
            return ToStringMap(value);
        }

        private static Dictionary<string, string> ToStringMap(object value)
        {
            IDictionary dictionary = value as IDictionary;
            if (dictionary == null) return null;
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (DictionaryEntry entry in dictionary)
            {
                string name = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                if (name == null) continue;
                result[name] = Convert.ToString(entry.Value, CultureInfo.InvariantCulture) ?? "";
            }
            return result;
        }

        // The console displays the user's confirmed color request, never the vendor-scaled
        // profile value. Desired wins; after a Core restart the saved replay value is next.
        public static string KeyboardColorRequested(Dictionary<string, object> snapshot)
        {
            Dictionary<string, string> desired = GetStringMap(snapshot, "desired");
            string color;
            if (desired != null && desired.TryGetValue("keyboardColor", out color))
            {
                string canonical = ControlSpec.CanonicalColor(color);
                if (canonical != null) return canonical;
            }

            Dictionary<string, object> restore = GetMap(snapshot, "restore");
            if (restore != null)
            {
                object itemsValue;
                if (restore.TryGetValue("items", out itemsValue))
                {
                    IList items = itemsValue as IList;
                    if (items != null)
                    {
                        foreach (object entry in items)
                        {
                            IDictionary item = entry as IDictionary;
                            if (item == null) continue;
                            string key = Convert.ToString(item["key"], CultureInfo.InvariantCulture);
                            if (key != "keyboardColor") continue;
                            string value = Convert.ToString(item["value"], CultureInfo.InvariantCulture);
                            string canonical = ControlSpec.CanonicalColor(value);
                            if (canonical != null) return canonical;
                        }
                    }
                }
            }
            return "";
        }
    }
}
