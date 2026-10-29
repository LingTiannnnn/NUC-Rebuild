using System;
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
            if (pipePhase == "busy") return "控制服务正忙，稍后重试";
            if (pipePhase == "connecting") return snapshot == null ? "正在连接控制服务…" : "正在重新连接控制服务…";
            if (pipePhase == "disconnected") return "控制服务未连接，重试中";
            if (snapshot == null) return "正在加载监控数据…";

            bool connected = GetBool(snapshot, "connected");
            bool ever = GetBool(snapshot, "everConnected");
            string error = GetString(snapshot, "lastError");
            if (connected) return "运行中";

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
            string stamp = lastReadUtc == DateTime.MinValue
                ? "上次读取 —"
                : "上次读取 " + lastReadUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            return stamp + " · 快照 " + snapshots.ToString(CultureInfo.InvariantCulture) + " 条";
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
                case "Performance": return "高性能";
                case "Balanced": return "均衡";
                case "BatterySaver": return "省电";
                default: return "—";
            }
        }

        public static string BatteryModeText(string value)
        {
            switch (value)
            {
                case "AcMode": return "交流电";
                case "Custom": return "自定义";
                case "BestBattery": return "最佳续航";
                default: return "—";
            }
        }

        public static string WhisperModeText(string value)
        {
            switch (value)
            {
                case "Off": return "关闭";
                case "Quieter": return "更安静";
                case "Quiet": return "安静";
                case "Balanced": return "均衡";
                default: return "—";
            }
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
    }
}
