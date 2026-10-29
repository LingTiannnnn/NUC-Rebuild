using System;
using System.Collections.Generic;
using System.Globalization;
using IntelSDK;

namespace NUCFix.Core
{
    internal sealed class MetricEntry
    {
        public Dictionary<string, string> Fields;
        public DateTime UpdatedUtc;
    }

    internal sealed class StateCache
    {
        private readonly object _gate = new object();

        private bool _connected;
        private bool _everConnected;
        private int _servicePid;
        private int _reconnectCount;
        private string _lastError = "";
        private string _featureTypes = "";
        private int _featureCount = -1;
        private string _profile = "Unknown";
        private bool _benchmark;
        private bool _benchmarkModeKnown;
        private bool _passiveCooling;
        private bool _passiveCoolingKnown;
        private int _batteryCharge = -1;
        private string _batteryMode = "Unknown";
        private string _whisperMode = "Unknown";
        private int _whisperFps = -1;
        private bool _auroraEnabled;
        private bool _auroraEnabledKnown;
        private long _notifications;
        private DateTime _connectedSinceUtc;
        private DateTime _lastReadUtc;
        private readonly Dictionary<string, MetricEntry> _metrics = new Dictionary<string, MetricEntry>();

        private void MarkRead()
        {
            _lastReadUtc = DateTime.UtcNow;
        }

        public void SetConnected(bool connected, int pid)
        {
            lock (_gate)
            {
                if (connected)
                {
                    _everConnected = true;
                    if (!_connected && _connectedSinceUtc != default(DateTime)) _reconnectCount++;
                    _connectedSinceUtc = DateTime.UtcNow;
                    _lastError = "";
                }
                _connected = connected;
                _servicePid = pid;
            }
        }

        public void SetError(string message)
        {
            lock (_gate) _lastError = message ?? "";
        }

        public void SetFeatures(List<Feature> features)
        {
            lock (_gate)
            {
                _featureCount = features.Count;
                List<string> names = new List<string>();
                foreach (Feature f in features) names.Add(f.Type.ToString());
                _featureTypes = string.Join(",", names.ToArray());
                MarkRead();
            }
        }

        public void SetState(PerformanceState state)
        {
            lock (_gate)
            {
                _profile = state.SelectedProfileIndex.ToString();
                _benchmark = state.BenchmarkMode;
                _benchmarkModeKnown = true;
                _passiveCooling = state.PassiveCooling;
                _passiveCoolingKnown = true;
                MarkRead();
            }
        }

        public void SetProfile(ProfileIndex index)
        {
            lock (_gate)
            {
                _profile = index.ToString();
                MarkRead();
            }
        }

        public void SetBenchmark(bool on)
        {
            lock (_gate)
            {
                _benchmark = on;
                _benchmarkModeKnown = true;
                MarkRead();
            }
        }

        public void SetBattery(int charge, BatteryMode mode)
        {
            lock (_gate)
            {
                if (charge >= 0) _batteryCharge = charge;
                _batteryMode = mode.ToString();
                MarkRead();
            }
        }

        public void SetWhisper(WhisperModeType type, int fps)
        {
            lock (_gate)
            {
                _whisperMode = type.ToString();
                _whisperFps = fps;
                MarkRead();
            }
        }

        public void SetWhisperType(WhisperModeType type)
        {
            lock (_gate)
            {
                _whisperMode = type.ToString();
                MarkRead();
            }
        }

        public void SetWhisperFps(int fps)
        {
            lock (_gate)
            {
                _whisperFps = fps;
                MarkRead();
            }
        }

        public void SetAurora(bool enabled)
        {
            lock (_gate)
            {
                _auroraEnabled = enabled;
                _auroraEnabledKnown = true;
                MarkRead();
            }
        }

        public void ApplySysMon(SystemMonitorData data)
        {
            lock (_gate)
            {
                MetricEntry entry = new MetricEntry();
                entry.Fields = data.Data != null
                    ? new Dictionary<string, string>(data.Data)
                    : new Dictionary<string, string>();
                entry.UpdatedUtc = DateTime.UtcNow;
                _metrics[data.DataType.ToString()] = entry;
                _notifications++;
                MarkRead();
            }
        }

        public Dictionary<string, object> Build()
        {
            lock (_gate)
            {
                Dictionary<string, object> snap = new Dictionary<string, object>();
                snap["schema"] = 1;
                snap["timeUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                snap["lastReadUtc"] = _lastReadUtc == default(DateTime)
                    ? ""
                    : _lastReadUtc.ToString("o", CultureInfo.InvariantCulture);
                snap["connected"] = _connected;
                snap["everConnected"] = _everConnected;
                snap["servicePid"] = _servicePid;
                snap["reconnectCount"] = _reconnectCount;
                snap["lastError"] = _lastError;
                snap["connectedSinceUtc"] = !_connected || _connectedSinceUtc == default(DateTime)
                    ? ""
                    : _connectedSinceUtc.ToString("o", CultureInfo.InvariantCulture);
                snap["featureCount"] = _featureCount;
                snap["features"] = _featureTypes;
                snap["profile"] = _profile;
                snap["benchmarkMode"] = _benchmark;
                snap["benchmarkModeKnown"] = _benchmarkModeKnown;
                snap["passiveCooling"] = _passiveCooling;
                snap["passiveCoolingKnown"] = _passiveCoolingKnown;
                snap["batteryCharge"] = _batteryCharge;
                snap["batteryMode"] = _batteryMode;
                snap["whisperMode"] = _whisperMode;
                snap["whisperFps"] = _whisperFps;
                snap["auroraEnabled"] = _auroraEnabled;
                snap["auroraEnabledKnown"] = _auroraEnabledKnown;
                snap["notifications"] = _notifications;

                Dictionary<string, object> metrics = new Dictionary<string, object>();
                DateTime now = DateTime.UtcNow;
                foreach (KeyValuePair<string, MetricEntry> kv in _metrics)
                {
                    Dictionary<string, object> m = new Dictionary<string, object>();
                    m["updatedUtc"] = kv.Value.UpdatedUtc.ToString("o", CultureInfo.InvariantCulture);
                    m["ageMs"] = (long)(now - kv.Value.UpdatedUtc).TotalMilliseconds;
                    m["fields"] = new Dictionary<string, string>(kv.Value.Fields);
                    metrics[kv.Key] = m;
                }
                snap["metrics"] = metrics;
                return snap;
            }
        }
    }
}
