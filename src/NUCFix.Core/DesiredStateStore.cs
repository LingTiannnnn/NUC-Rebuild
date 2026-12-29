using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using IntelSDK;

namespace NUCFix.Core
{
    internal sealed class DesiredState
    {
        public readonly Dictionary<string, string> Items = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> Memory = new Dictionary<string, string>(StringComparer.Ordinal);
        public string SavedUtc = "";
    }

    internal static class ReplayItems
    {
        public const string ProfileConfigPrefix = "profileConfig.";
        public const string DisplayModeConfigPrefix = "displayModeConfig.";
        public const string CpuPowerPrefix = "cpuPower.";
        public const string GpuPowerPrefix = "gpuPower.";
        public const string FanCurvePrefix = "fanCurve.";

        // Replay order is fixed: power walls first, because applying a profileConfig re-applies
        // the active profile and the patched service reads the wall blob during that write; then
        // configurations, then the active profile, then the settings that a profile application
        // can reset. Key locks follow because they are independent of the profile and also belong
        // to the cross-process desired state; the display mode is independent in the same way.
        // Keyboard lighting is last: the switch goes first so an off state can suppress the
        // color/brightness items. The lightbar follows the keyboard; it has no separate switch,
        // so an extinguished color is replayed as the color 0|0|0 and needs no suppression rule.
        public static readonly string[] Order =
        {
            "cpuPower.Performance", "cpuPower.Balanced", "cpuPower.BatterySaver", "cpuPower.Benchmark",
            "gpuPower.Performance", "gpuPower.Balanced", "gpuPower.BatterySaver", "gpuPower.Benchmark",
            "fanCurve.Performance.Cpu", "fanCurve.Performance.Gpu",
            "fanCurve.Standard.Cpu", "fanCurve.Standard.Gpu",
            "fanCurve.Quiet.Cpu", "fanCurve.Quiet.Gpu",
            "profileConfig.Performance", "profileConfig.Balanced", "profileConfig.BatterySaver",
            "profile", "passiveCooling", "whisperMode", "whisperFps", "keyWinLock", "keyFnLock", "keyTouchpadLock",
            "keyOsd", "displayMode", "displayModeManagement",
            "displayModeConfig.Standard", "displayModeConfig.Gaming", "displayModeConfig.Video",
            "displayModeConfig.Reading", "displayModeConfig.Custom",
            "keyboardLedsEnabled", "keyboardColor", "keyboardBrightnessAc",
            "keyboardBrightnessDc", "keyboardIdleTimerAc", "keyboardIdleTimerDc",
            "lightbarColorAc", "lightbarColorDc", "lightbarEffectAc", "lightbarEffectDc",
            "lightbarBreathing", "lightbarIdleTimerAc", "lightbarIdleTimerDc"
        };

        public static string BaseItem(string key)
        {
            if (key != null && key.StartsWith(ProfileConfigPrefix, StringComparison.Ordinal))
                return "profileConfig";
            if (key != null && key.StartsWith(DisplayModeConfigPrefix, StringComparison.Ordinal))
                return "displayModeConfig";
            if (key != null && key.StartsWith(CpuPowerPrefix, StringComparison.Ordinal))
                return "cpuPower";
            if (key != null && key.StartsWith(GpuPowerPrefix, StringComparison.Ordinal))
                return "gpuPower";
            if (key != null && key.StartsWith(FanCurvePrefix, StringComparison.Ordinal))
                return "fanCurve";
            return key;
        }

        public static bool IsReplayableKey(string key)
        {
            if (key == null) return false;
            if (key.StartsWith(ProfileConfigPrefix, StringComparison.Ordinal))
            {
                string name = key.Substring(ProfileConfigPrefix.Length);
                return name == "Performance" || name == "Balanced" || name == "BatterySaver";
            }
            if (key.StartsWith(DisplayModeConfigPrefix, StringComparison.Ordinal))
            {
                return PerformanceControls.IsDisplayModeName(key.Substring(DisplayModeConfigPrefix.Length));
            }
            if (key.StartsWith(CpuPowerPrefix, StringComparison.Ordinal))
            {
                return PowerWallState.IsModeName(key.Substring(CpuPowerPrefix.Length));
            }
            if (key.StartsWith(GpuPowerPrefix, StringComparison.Ordinal))
            {
                return PowerWallState.IsModeName(key.Substring(GpuPowerPrefix.Length));
            }
            if (key.StartsWith(FanCurvePrefix, StringComparison.Ordinal))
            {
                string[] parts = key.Substring(FanCurvePrefix.Length).Split('.');
                if (parts.Length != 2) return false;
                bool cpu;
                return FanCurveState.IsModeName(parts[0]) && FanCurveState.TryParseType(parts[1], out cpu);
            }
            return key == "profile" || key == "passiveCooling"
                || key == "whisperMode" || key == "whisperFps"
                || key == "keyWinLock" || key == "keyFnLock" || key == "keyTouchpadLock" || key == "keyOsd"
                || key == "displayMode" || key == "displayModeManagement"
                || key == "keyboardLedsEnabled"
                || key == "keyboardColor" || key == "keyboardBrightnessAc"
                || key == "keyboardBrightnessDc" || key == "keyboardIdleTimerAc"
                || key == "keyboardIdleTimerDc"
                || key == "lightbarColorAc" || key == "lightbarColorDc"
                || key == "lightbarEffectAc" || key == "lightbarEffectDc"
                || key == "lightbarBreathing" || key == "lightbarIdleTimerAc"
                || key == "lightbarIdleTimerDc";
        }

        // Maps a confirmed console write to the key used by the persisted replay set.
        // Key locks and the display mode also enter the cross-process desired state;
        // benchmark mode stays transient and the battery pair is replayed by the vendor
        // service from its registry. The console component is absent on purpose: its file
        // name already is the persistent state, so replaying it would rename on every boot.
        public static bool TryKeyFor(string item, string canonical, out string key)
        {
            key = null;
            if (!PerformanceControls.IsKnownItem(item)) return false;

            if (item == "profileConfig")
            {
                if (string.IsNullOrEmpty(canonical)) return false;
                string[] parts = canonical.Split('|');
                if (parts.Length != 5) return false;
                if (parts[0] != "Performance" && parts[0] != "Balanced" && parts[0] != "BatterySaver") return false;
                key = ProfileConfigPrefix + parts[0];
                return true;
            }

            if (item == "cpuPower")
            {
                PowerWallValue wall;
                if (!PowerWallState.TryParse(canonical, out wall)) return false;
                key = CpuPowerPrefix + wall.Mode;
                return true;
            }

            if (item == "gpuPower")
            {
                GpuPowerWallValue wall;
                if (!GpuPowerWallState.TryParse(canonical, out wall)) return false;
                key = GpuPowerPrefix + wall.Mode;
                return true;
            }

            if (item == "fanCurve")
            {
                FanCurveValue curve;
                if (!FanCurveState.TryParse(canonical, out curve)) return false;
                key = FanCurvePrefix + curve.Mode + "." + curve.Type;
                return true;
            }

            if (item == "displayModeConfig")
            {
                string normalized;
                string error;
                if (!PerformanceControls.TryCanonicalize(item, canonical, out normalized, out error)) return false;
                key = DisplayModeConfigPrefix + normalized.Split('|')[0];
                return true;
            }

            if (item == "profile" || item == "passiveCooling"
                || item == "whisperMode" || item == "whisperFps"
                || item == "keyWinLock" || item == "keyFnLock" || item == "keyTouchpadLock" || item == "keyOsd"
                || item == "displayMode" || item == "displayModeManagement"
                || item == "keyboardLedsEnabled"
                || item == "keyboardColor" || item == "keyboardBrightnessAc"
                || item == "keyboardBrightnessDc" || item == "keyboardIdleTimerAc"
                || item == "keyboardIdleTimerDc"
                || item == "lightbarColorAc" || item == "lightbarColorDc"
                || item == "lightbarEffectAc" || item == "lightbarEffectDc"
                || item == "lightbarBreathing" || item == "lightbarIdleTimerAc"
                || item == "lightbarIdleTimerDc")
            {
                key = item;
                return true;
            }

            return false;
        }

        public static bool IsReplayableValue(string key, string value)
        {
            if (!IsReplayableKey(key) || value == null) return false;
            string item = BaseItem(key);
            string canonical;
            string error;
            if (!PerformanceControls.TryCanonicalize(item, value, out canonical, out error)) return false;
            if (canonical != value) return false;
            if (item == "profileConfig" || item == "cpuPower" || item == "gpuPower" || item == "fanCurve")
            {
                string expected;
                if (!TryKeyFor(item, canonical, out expected)) return false;
                if (expected != key) return false;
            }
            return true;
        }
    }

    internal sealed class DesiredStateStore
    {
        public const int Version = 4;

        private readonly string _path;
        private readonly Logger _log;

        public DesiredStateStore(string path, Logger log)
        {
            _path = path;
            _log = log;
        }

        public string Path
        {
            get { return _path; }
        }

        private static bool IsLightbarMemoryValue(string key, string value)
        {
            if (string.IsNullOrEmpty(key) || value == null) return false;
            int r, g, b;
            LightBarEffect effect;
            if (key == "lightbarLastColorAc" || key == "lightbarLastColorDc"
                || key == "lightbarMasterColorAc" || key == "lightbarMasterColorDc")
                return LightbarLighting.TryParseLevels(value, out r, out g, out b);
            if (key == "lightbarLastEffectAc" || key == "lightbarLastEffectDc"
                || key == "lightbarMasterEffectAc" || key == "lightbarMasterEffectDc")
                return LightbarLighting.TryParseEffect(value, out effect);
            if (key == "lightbarMasterBreathing")
                return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
            // The idle cut is transient, but it is a persistent hardware write: remembering it is
            // what lets a restart put the captured side back instead of leaving the bar dark.
            if (key == "lightbarIdleCutColor")
                return LightbarLighting.TryParseLevels(value, out r, out g, out b);
            if (key == "lightbarIdleCutEffect")
                return LightbarLighting.TryParseEffect(value, out effect);
            if (key == "lightbarIdleCutSide")
                return string.Equals(value, "ac", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "dc", StringComparison.OrdinalIgnoreCase);
            return false;
        }

        public DesiredState Load(out string error)
        {
            error = "";
            DesiredState state = new DesiredState();

            try
            {
                // A failed replace can leave the previous file deleted with only the temp
                // written; reading it back is the difference between a stale value and none.
                string source = _path;
                if (!File.Exists(source))
                {
                    source = _path + ".tmp";
                    if (!File.Exists(source)) return state;
                }

                string text = File.ReadAllText(source, Encoding.UTF8);
                Dictionary<string, object> root = new JavaScriptSerializer().DeserializeObject(text)
                    as Dictionary<string, object>;
                if (root == null) throw new InvalidDataException("root is not an object");

                object versionValue;
                if (!root.TryGetValue("version", out versionValue)) throw new InvalidDataException("version is missing");
                int version = Convert.ToInt32(versionValue, CultureInfo.InvariantCulture);
                if (version < 1 || version > Version)
                {
                    error = "unsupported state version: " + version.ToString(CultureInfo.InvariantCulture);
                    return state;
                }

                object savedValue;
                if (root.TryGetValue("savedUtc", out savedValue) && savedValue != null)
                    state.SavedUtc = Convert.ToString(savedValue, CultureInfo.InvariantCulture);

                object itemsValue;
                if (!root.TryGetValue("items", out itemsValue)) throw new InvalidDataException("items is missing");
                IList items = itemsValue as IList;
                if (items == null) throw new InvalidDataException("items is not an array");

                foreach (object entry in items)
                {
                    Dictionary<string, object> item = entry as Dictionary<string, object>;
                    if (item == null) throw new InvalidDataException("item is not an object");

                    object keyValue;
                    object valueValue;
                    if (!item.TryGetValue("key", out keyValue) || !item.TryGetValue("value", out valueValue))
                        throw new InvalidDataException("item key or value is missing");

                    string key = Convert.ToString(keyValue, CultureInfo.InvariantCulture);
                    string value = Convert.ToString(valueValue, CultureInfo.InvariantCulture);
                    if (!ReplayItems.IsReplayableValue(key, value))
                        throw new InvalidDataException("item is not replayable: " + (key ?? "") + "=" + (value ?? ""));

                    state.Items[key] = value;
                }

                object memoryValue;
                if (root.TryGetValue("memory", out memoryValue) && memoryValue != null)
                {
                    Dictionary<string, object> memory = memoryValue as Dictionary<string, object>;
                    if (memory != null)
                    {
                        foreach (KeyValuePair<string, object> entry in memory)
                        {
                            string memoryKey = entry.Key;
                            string memoryText = Convert.ToString(entry.Value, CultureInfo.InvariantCulture);
                            if (IsLightbarMemoryValue(memoryKey, memoryText))
                                state.Memory[memoryKey] = memoryText;
                            else
                                _log.Write("state memory skipped: " + (memoryKey ?? ""));
                        }
                    }
                }

                // Version 1 stored the P5.3 pre-compensated color, which equalled the live
                // profile color. Under the new "respect vendor scaling" semantics replaying
                // that value would dim a warm color again. Drop only warm legacy colors; the
                // hardware keeps the current color and the console shows "—" until the user
                // chooses again. Cool colors and every other item survive the migration.
                if (version == 1)
                {
                    string legacyColor;
                    RGB color;
                    if (state.Items.TryGetValue("keyboardColor", out legacyColor)
                        && KeyboardLighting.TryParseColor(legacyColor, out color)
                        && KeyboardLighting.IsWarmColor(color))
                    {
                        state.Items.Remove("keyboardColor");
                    }
                }

                // Versions 1-3 wrote colors with the old "force Monocolor" rule. Persist that
                // rule explicitly so an upgrade does not replay a color under a vendor Rainbow
                // effect that the old build would have cleared.
                if (version <= 3)
                {
                    if (state.Items.ContainsKey("lightbarColorAc") && !state.Items.ContainsKey("lightbarEffectAc"))
                        state.Items["lightbarEffectAc"] = "Monocolor";
                    if (state.Items.ContainsKey("lightbarColorDc") && !state.Items.ContainsKey("lightbarEffectDc"))
                        state.Items["lightbarEffectDc"] = "Monocolor";
                }

                return state;
            }
            catch (Exception ex)
            {
                if (error.Length == 0) error = "state file is invalid: " + ex.GetType().Name;
                state.Items.Clear();
                state.SavedUtc = "";
                return state;
            }
        }

        public bool Save(DesiredState state, out string error)
        {
            error = "";
            string temp = _path + ".tmp";

            try
            {
                Dictionary<string, object> root = new Dictionary<string, object>();
                root["version"] = Version;
                root["savedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

                ArrayList items = new ArrayList();
                foreach (string key in ReplayItems.Order)
                {
                    string value;
                    if (!state.Items.TryGetValue(key, out value)) continue;
                    if (!ReplayItems.IsReplayableValue(key, value)) continue;
                    Dictionary<string, object> item = new Dictionary<string, object>();
                    item["key"] = key;
                    item["value"] = value;
                    items.Add(item);
                }
                root["items"] = items;

                Dictionary<string, object> memory = new Dictionary<string, object>();
                foreach (KeyValuePair<string, string> entry in state.Memory)
                {
                    if (IsLightbarMemoryValue(entry.Key, entry.Value))
                        memory[entry.Key] = entry.Value;
                }
                if (memory.Count > 0) root["memory"] = memory;

                string json = new JavaScriptSerializer().Serialize(root);
                string directory = System.IO.Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                using (FileStream stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }

                if (File.Exists(_path))
                {
                    try
                    {
                        File.Replace(temp, _path, null, true);
                    }
                    catch (IOException)
                    {
                        File.Delete(_path);
                        File.Move(temp, _path);
                    }
                }
                else
                {
                    File.Move(temp, _path);
                }

                state.SavedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name;
                // The temp file stays: it may be the only copy left when the move failed.
                if (_log != null) _log.Write("desired state save failed: " + error);
                return false;
            }
        }
    }
}
