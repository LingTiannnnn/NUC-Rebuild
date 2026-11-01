using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using IntelSDK;

namespace NUCFix.Core
{
    internal sealed class WriteResult
    {
        public string Item;
        public string Requested;
        public string Observed;
        public bool Confirmed;
        public string Error;
        public long ElapsedMs;
        public System.Collections.Generic.Dictionary<string, object> Snapshot;
    }

    // The vendor service returns key states as a list; a missing entry means the read cannot
    // confirm a key lock. The UI maps this type name to a localized message.
    internal sealed class KeyStateNotFoundException : Exception { }

    // The vendor service stores display modes by index; a mode the catalog does not know
    // cannot be selected. The UI maps this type name to a localized message.
    internal sealed class DisplayModeNotFoundException : Exception { }

    // The keyboard LED profile has no color (for example a per-key effect); a single-color
    // readback cannot be produced. The UI maps this type name to a localized message.
    internal sealed class KeyboardLightingNotFoundException : Exception { }

    // The only write surface reachable from the pipe: item name -> one setter and one getter.
    // Anything outside this catalog is rejected before the queue, so the UI cannot name an
    // arbitrary WCF operation. The order matches the capability catalog group order.
    internal static class PerformanceControls
    {
        public static readonly string[] KnownItems =
        {
            "profile", "benchmarkMode", "passiveCooling", "whisperMode", "whisperFps",
            "profileConfig", "keyWinLock", "keyFnLock", "displayMode", "batteryMode", "batteryChargeLimit",
            "keyboardLedsEnabled", "keyboardColor", "keyboardBrightnessAc", "keyboardBrightnessDc",
            "keyboardIdleTimerAc", "keyboardIdleTimerDc"
        };

        // Display mode types are matched by enum name in both directions so the pipe payload
        // stays readable and never depends on the vendor's numeric indices.
        public static readonly string[] DisplayModeNames =
        {
            "Standard", "Gaming", "Video", "Reading", "Custom"
        };

        public static bool TryCanonicalize(string item, object raw, out string canonical, out string error)
        {
            canonical = null;
            error = null;

            if (!IsKnownItem(item))
            {
                error = "unknown item: " + ShortValue(item);
                return false;
            }

            if (IsBoolItem(item))
            {
                bool value;
                if (raw is bool)
                {
                    value = (bool)raw;
                }
                else
                {
                    string text = raw as string;
                    if (text == null || !bool.TryParse(text, out value))
                    {
                        error = "invalid value: " + ShortValue(raw);
                        return false;
                    }
                }

                canonical = value ? "true" : "false";
                return true;
            }

            if (item == "whisperFps")
            {
                int fps;
                if (!TryInt(raw, out fps) || (fps != 60 && fps != 45 && fps != 30))
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = fps.ToString(CultureInfo.InvariantCulture);
                return true;
            }

            if (item == "batteryChargeLimit")
            {
                int level;
                if (!TryInt(raw, out level) || level < 50 || level > 100 || level % 10 != 0)
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = level.ToString(CultureInfo.InvariantCulture);
                return true;
            }

            if (item == "keyboardColor")
            {
                string text = raw as string;
                RGB color;
                if (text == null || !KeyboardLighting.TryParseColor(text, out color))
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = KeyboardLighting.FormatColor(color);
                return true;
            }

            if (item == "keyboardBrightnessAc" || item == "keyboardBrightnessDc")
            {
                int level;
                if (!TryInt(raw, out level) || level < 0 || level > 100)
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = level.ToString(CultureInfo.InvariantCulture);
                return true;
            }

            if (item == "keyboardIdleTimerAc" || item == "keyboardIdleTimerDc")
            {
                int seconds;
                if (!TryInt(raw, out seconds) || seconds < 0 || seconds > 86400)
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = seconds.ToString(CultureInfo.InvariantCulture);
                return true;
            }

            if (item == "profileConfig")
            {
                string text = raw as string;
                ProfileConfigValue config;
                if (text == null || !TryParseProfileConfig(text, out config))
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = FormatProfileConfig(config);
                return true;
            }

            string name = raw as string;
            if (name == null || !IsEnumName(item, name))
            {
                error = "invalid value: " + ShortValue(raw);
                return false;
            }

            canonical = name;
            return true;
        }

        public static bool IsKnownItem(string item)
        {
            for (int i = 0; i < KnownItems.Length; i++)
            {
                if (KnownItems[i] == item) return true;
            }
            return false;
        }

        public static bool IsDisplayModeName(string name)
        {
            for (int i = 0; i < DisplayModeNames.Length; i++)
            {
                if (DisplayModeNames[i] == name) return true;
            }
            return false;
        }

        public static bool TryParseDisplayMode(string name, out DisplayModeType type)
        {
            type = DisplayModeType.Standard;
            if (name == "Standard") { type = DisplayModeType.Standard; return true; }
            if (name == "Gaming") { type = DisplayModeType.Gaming; return true; }
            if (name == "Video") { type = DisplayModeType.Video; return true; }
            if (name == "Reading") { type = DisplayModeType.Reading; return true; }
            if (name == "Custom") { type = DisplayModeType.Custom; return true; }
            return false;
        }

        public static bool IsBoolItem(string item)
        {
            return item == "benchmarkMode" || item == "passiveCooling" || item == "keyboardLedsEnabled"
                || IsKeyLockItem(item);
        }

        private static bool IsKeyLockItem(string item)
        {
            return item == "keyWinLock" || item == "keyFnLock";
        }

        // The vendor service debounces a repeated write of the same key (~800 ms observed),
        // so two applies of one key lock item must stay a full second apart.
        public static int ApplyGapMs(string item)
        {
            return IsKeyLockItem(item) ? 1000 : 0;
        }

        // The vendor scales warm keyboard colors while applying a profile. A readback is
        // confirmed when it is either the exact request (already satisfied/no-op) or the
        // vendor's one-shot projection of it; every other item stays strictly equal.
        public static bool MatchesReadback(string item, string requested, string observed)
        {
            if (requested == null || observed == null) return false;
            if (item == "keyboardColor")
            {
                if (observed == requested) return true;
                RGB color;
                return KeyboardLighting.TryParseColor(requested, out color)
                    && observed == KeyboardLighting.FormatColor(KeyboardLighting.ProjectColor(color));
            }
            return observed == requested;
        }

        // Re-sending a color that the profile already holds (either the request itself or the
        // vendor projection) would scale warm colors again and darken them.
        public static bool ShouldSkipApply(string item, string requested, string live)
        {
            return item == "keyboardColor" && !string.IsNullOrEmpty(live)
                && MatchesReadback(item, requested, live);
        }

        // Disabled is the inverse of passiveCooling; keep the single inversion here.
        public static bool PassiveDisabled(string enabled)
        {
            return enabled != "true";
        }

        // Reads state on the worker thread before a write. The vendor service accepts most
        // conflicting writes silently, so the console enforces exclusivity at this boundary.
        public static string Guard(UniwillClient client, string item, string canonical)
        {
            // Key locks are independent of the performance profile; no exclusivity applies.
            if (IsKeyLockItem(item)) return "";

            if (item == "displayMode")
            {
                // The vendor service addresses modes by index, so only a saved mode can be
                // selected; the type name is matched against the current saved list.
                DisplayModeType target;
                if (!TryParseDisplayMode(canonical, out target)) return "display mode not found";

                List<DisplayMode> modes = client.ReadDisplayModes();
                if (modes != null)
                {
                    foreach (DisplayMode mode in modes)
                    {
                        if (mode != null && mode.Type == target) return "";
                    }
                }
                return "display mode not found";
            }

            if (item == "batteryChargeLimit")
            {
                // Preset modes are bound to their EC threshold by the vendor service; a level
                // write here would replace that threshold and break the preset binding.
                return client.ReadBatteryMode() == BatteryMode.Custom ? "" : "battery mode is not custom";
            }

            if (item == "benchmarkMode")
            {
                if (canonical == "true")
                {
                    PerformanceState state = client.ReadPerformanceState();
                    if (state.PassiveCooling) return "passive cooling is on";
                    if (client.ReadWhisperMode() != WhisperModeType.Off) return "whisper mode is on";
                }
                return "";
            }

            if (item == "profile" || item == "passiveCooling" || item == "whisperMode"
                || item == "whisperFps" || item == "profileConfig")
            {
                PerformanceState state = client.ReadPerformanceState();
                if (state.BenchmarkMode) return "benchmark mode is on";
                if (item == "whisperFps" && client.ReadWhisperMode() == WhisperModeType.Off)
                    return "whisper mode is off";
            }

            return "";
        }

        public static void Apply(UniwillClient client, string item, string canonical)
        {
            if (item == "profile")
            {
                client.ApplyProfile(ParseProfile(canonical));
                return;
            }

            if (item == "benchmarkMode")
            {
                client.ApplyBenchmark(canonical == "true");
                return;
            }

            if (item == "passiveCooling")
            {
                client.DisablePassiveCooling(PassiveDisabled(canonical));
                return;
            }

            if (item == "whisperMode")
            {
                client.SetWhisperMode(ParseWhisper(canonical));
                return;
            }

            if (item == "whisperFps")
            {
                client.SetWhisperFps(int.Parse(canonical, CultureInfo.InvariantCulture));
                return;
            }

            if (item == "profileConfig")
            {
                ProfileConfigValue config;
                if (!TryParseProfileConfig(canonical, out config)) throw new ProfileConfigInvalidException();
                PerformanceState state = client.ReadPerformanceState();
                client.UpdateProfile(config.Index, Mode(config.AcCpu, config.AcFan), Mode(config.DcCpu, config.DcFan));
                if (state.SelectedProfileIndex == config.Index) client.ApplyProfile(config.Index);
                return;
            }

            if (item == "keyWinLock")
            {
                client.EnableKey(KeyType.WinKey, canonical == "true");
                return;
            }

            if (item == "keyFnLock")
            {
                client.EnableKey(KeyType.FnKey, canonical == "true");
                return;
            }

            if (item == "displayMode")
            {
                client.SetDisplayModeType(canonical);
                return;
            }

            if (item == "keyboardLedsEnabled")
            {
                client.EnableKeyboardLeds(canonical == "true");
                return;
            }

            if (item == "keyboardColor")
            {
                RGB color;
                if (!KeyboardLighting.TryParseColor(canonical, out color)) throw new KeyboardLightingNotFoundException();
                client.ApplyKeyboardLightingColor(color);
                return;
            }

            if (item == "keyboardBrightnessAc")
            {
                client.SetKeyboardBrightness(int.Parse(canonical, CultureInfo.InvariantCulture), true);
                return;
            }

            if (item == "keyboardBrightnessDc")
            {
                client.SetKeyboardBrightness(int.Parse(canonical, CultureInfo.InvariantCulture), false);
                return;
            }

            if (item == "keyboardIdleTimerAc")
            {
                client.SetKeyboardIdleTimer(int.Parse(canonical, CultureInfo.InvariantCulture), true);
                return;
            }

            if (item == "keyboardIdleTimerDc")
            {
                client.SetKeyboardIdleTimer(int.Parse(canonical, CultureInfo.InvariantCulture), false);
                return;
            }

            if (item == "batteryMode")
            {
                client.SetBatteryMode(ParseBattery(canonical));
                return;
            }

            client.SetBatteryCharge(int.Parse(canonical, CultureInfo.InvariantCulture));
        }

        public static string Read(UniwillClient client, string item, string canonical)
        {
            if (item == "profile" || item == "benchmarkMode" || item == "passiveCooling")
            {
                PerformanceState state = client.ReadPerformanceState();
                if (item == "profile") return state.SelectedProfileIndex.ToString();
                if (item == "benchmarkMode") return state.BenchmarkMode ? "true" : "false";
                return state.PassiveCooling ? "true" : "false";
            }

            if (item == "whisperMode") return client.ReadWhisperMode().ToString();
            if (item == "whisperFps") return client.ReadWhisperFps().ToString(CultureInfo.InvariantCulture);

            if (item == "profileConfig")
            {
                ProfileConfigValue requested;
                if (!TryParseProfileConfig(client.ReadProfiles(), canonical, out requested))
                    throw new ProfileNotFoundException();
                return FormatProfileConfig(requested);
            }

            if (item == "keyWinLock") return client.ReadKeyState(KeyType.WinKey) ? "true" : "false";
            if (item == "keyFnLock") return client.ReadKeyState(KeyType.FnKey) ? "true" : "false";

            if (item == "displayMode") return client.ReadDisplayMode();

            if (item == "keyboardLedsEnabled")
            {
                bool enabled;
                return client.TryReadKeyboardLedsEnabled(out enabled) ? (enabled ? "true" : "false") : "";
            }

            if (item == "keyboardColor")
            {
                KeyboardLedProfile profile = client.ReadKeyboardProfile();
                if (profile == null || profile.Color == null || profile.Color.Length == 0)
                    throw new KeyboardLightingNotFoundException();
                return KeyboardLighting.FormatColor(profile.Color[0]);
            }

            if (item == "keyboardBrightnessAc" || item == "keyboardBrightnessDc")
            {
                Tuple<int, int> brightness = client.ReadKeyboardBrightness();
                return (item == "keyboardBrightnessAc" ? brightness.Item1 : brightness.Item2)
                    .ToString(CultureInfo.InvariantCulture);
            }

            if (item == "keyboardIdleTimerAc" || item == "keyboardIdleTimerDc")
            {
                Tuple<int, int> timers = client.ReadKeyboardIdleTimers();
                return (item == "keyboardIdleTimerAc" ? timers.Item1 : timers.Item2)
                    .ToString(CultureInfo.InvariantCulture);
            }

            if (item == "batteryMode") return client.ReadBatteryMode().ToString();
            return client.ReadBatteryCharge().ToString(CultureInfo.InvariantCulture);
        }

        public static string ShortValue(object raw)
        {
            string text = raw == null ? "" : Convert.ToString(raw);
            if (text.Length > 40) text = text.Substring(0, 40);
            return text;
        }

        private static bool IsEnumName(string item, string name)
        {
            if (item == "profile")
            {
                return name == "Performance" || name == "Balanced" || name == "BatterySaver";
            }

            if (item == "whisperMode")
            {
                return name == "Off" || name == "Quieter" || name == "Quiet" || name == "Balanced";
            }

            if (item == "displayMode")
            {
                return IsDisplayModeName(name);
            }

            return name == "AcMode" || name == "Custom" || name == "BestBattery";
        }

        private static ProfileIndex ParseProfile(string name)
        {
            if (name == "Performance") return ProfileIndex.Performance;
            if (name == "Balanced") return ProfileIndex.Balanced;
            return ProfileIndex.BatterySaver;
        }

        private static WhisperModeType ParseWhisper(string name)
        {
            if (name == "Off") return WhisperModeType.Off;
            if (name == "Quieter") return WhisperModeType.Quieter;
            if (name == "Quiet") return WhisperModeType.Quiet;
            return WhisperModeType.Balanced;
        }

        private static BatteryMode ParseBattery(string name)
        {
            if (name == "AcMode") return BatteryMode.AcMode;
            if (name == "Custom") return BatteryMode.Custom;
            return BatteryMode.BestBattery;
        }

        private static PerformanceMode Mode(int cpu, int fan)
        {
            PerformanceMode mode = new PerformanceMode();
            mode.CpuMode = cpu;
            mode.DGpuMode = cpu;
            mode.FanMode = fan;
            return mode;
        }

        private sealed class ProfileConfigValue
        {
            public ProfileIndex Index;
            public int AcCpu;
            public int AcFan;
            public int DcCpu;
            public int DcFan;
        }

        private sealed class ProfileNotFoundException : Exception { }
        private sealed class ProfileConfigInvalidException : Exception { }

        private static bool TryParseProfileConfig(string text, out ProfileConfigValue config)
        {
            config = null;
            if (string.IsNullOrEmpty(text)) return false;

            string[] parts = text.Split('|');
            if (parts.Length != 5) return false;

            ProfileIndex index;
            if (!TryProfileIndex(parts[0], out index)) return false;

            int acCpu, acFan, dcCpu, dcFan;
            if (!TryModeValue(parts[1], out acCpu) || !TryModeValue(parts[2], out acFan)
                || !TryModeValue(parts[3], out dcCpu) || !TryModeValue(parts[4], out dcFan))
                return false;

            if (acCpu == 1 && acFan == 3) return false;
            if (dcCpu == 1 && dcFan == 3) return false;

            config = new ProfileConfigValue();
            config.Index = index;
            config.AcCpu = acCpu;
            config.AcFan = acFan;
            config.DcCpu = dcCpu;
            config.DcFan = dcFan;
            return true;
        }

        private static bool TryParseProfileConfig(PerformanceProfile[] profiles, string canonical, out ProfileConfigValue config)
        {
            config = null;
            ProfileConfigValue requested;
            if (!TryParseProfileConfig(canonical, out requested)) return false;

            for (int i = 0; i < profiles.Length; i++)
            {
                PerformanceProfile profile = profiles[i];
                if (profile == null || profile.Index != requested.Index) continue;
                config = new ProfileConfigValue();
                config.Index = profile.Index;
                config.AcCpu = profile.Ac.CpuMode;
                config.AcFan = profile.Ac.FanMode;
                config.DcCpu = profile.Dc.CpuMode;
                config.DcFan = profile.Dc.FanMode;
                return true;
            }
            return false;
        }

        private static string FormatProfileConfig(ProfileConfigValue config)
        {
            return config.Index.ToString() + "|" + config.AcCpu.ToString(CultureInfo.InvariantCulture)
                + "|" + config.AcFan.ToString(CultureInfo.InvariantCulture)
                + "|" + config.DcCpu.ToString(CultureInfo.InvariantCulture)
                + "|" + config.DcFan.ToString(CultureInfo.InvariantCulture);
        }

        private static bool TryProfileIndex(string text, out ProfileIndex index)
        {
            index = ProfileIndex.Balanced;
            if (text == "Performance") { index = ProfileIndex.Performance; return true; }
            if (text == "Balanced") { index = ProfileIndex.Balanced; return true; }
            if (text == "BatterySaver") { index = ProfileIndex.BatterySaver; return true; }
            return false;
        }

        private static bool TryModeValue(string text, out int value)
        {
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                && value >= 1 && value <= 3;
        }

        private static bool TryInt(object raw, out int value)
        {
            if (raw is int) { value = (int)raw; return true; }
            if (raw is long)
            {
                long longValue = (long)raw;
                if (longValue >= int.MinValue && longValue <= int.MaxValue) { value = (int)longValue; return true; }
                value = 0;
                return false;
            }
            if (raw is double)
            {
                double doubleValue = (double)raw;
                if (doubleValue == Math.Truncate(doubleValue) && doubleValue >= int.MinValue && doubleValue <= int.MaxValue)
                {
                    value = (int)doubleValue;
                    return true;
                }
                value = 0;
                return false;
            }
            string text = raw as string;
            if (text != null) return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            value = 0;
            return false;
        }
    }

    // Tracks the last apply time per key so the single-writer queue can hold back a write
    // that would arrive inside the vendor service's debounce window.
    internal static class WriteGap
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, DateTime> LastApplyUtc =
            new Dictionary<string, DateTime>(StringComparer.Ordinal);

        // Returns false when sleeping out the gap would run past the caller's deadline, so the
        // write is abandoned instead of starting after the caller has been told it timed out.
        public static bool Wait(string key, int gapMs, DateTime deadlineUtc)
        {
            if (string.IsNullOrEmpty(key) || gapMs <= 0) return true;

            int waitMs;
            lock (Gate)
            {
                DateTime last;
                if (!LastApplyUtc.TryGetValue(key, out last)) return true;
                double elapsedMs = (DateTime.UtcNow - last).TotalMilliseconds;
                if (elapsedMs >= gapMs) return true;
                waitMs = (int)Math.Ceiling(gapMs - elapsedMs);
            }

            if (DateTime.UtcNow.AddMilliseconds(waitMs + 500) > deadlineUtc) return false;
            if (waitMs > 0) Thread.Sleep(waitMs);
            return true;
        }

        public static void Mark(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (Gate) LastApplyUtc[key] = DateTime.UtcNow;
        }
    }

    internal static class WriteRunner
    {
        public static WriteResult Run(string item, string requested, Action apply, Func<string> read,
            int pollMs, int windowMs, DateTime bodyDeadlineUtc, int applyGapMs = 0, string gapKey = null,
            Func<string, string, bool> matches = null)
        {
            WriteResult result = new WriteResult();
            result.Item = item;
            result.Requested = requested;
            result.Observed = "";

            if (DateTime.UtcNow >= bodyDeadlineUtc)
            {
                result.Error = "write abandoned";
                return result;
            }

            if (pollMs < 1) pollMs = 1;

            Stopwatch timer = Stopwatch.StartNew();

            if (!WriteGap.Wait(gapKey, applyGapMs, bodyDeadlineUtc))
            {
                result.Error = "write abandoned";
                return result;
            }

            try
            {
                apply();
            }
            catch (Exception ex)
            {
                result.Error = ex.GetType().Name;
                result.ElapsedMs = timer.ElapsedMilliseconds;
                return result;
            }
            finally
            {
                WriteGap.Mark(gapKey);
            }

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(windowMs);
            if (deadline > bodyDeadlineUtc) deadline = bodyDeadlineUtc;

            bool readAny = false;
            while (DateTime.UtcNow <= deadline)
            {
                string observed;
                try
                {
                    observed = read();
                }
                catch (Exception ex)
                {
                    result.Error = ex.GetType().Name;
                    result.ElapsedMs = timer.ElapsedMilliseconds;
                    return result;
                }

                if (observed == null) observed = "";
                if (observed.Length != 0)
                {
                    readAny = true;
                    result.Observed = observed;
                    bool matched = matches == null ? observed == requested : matches(requested, observed);
                    if (matched)
                    {
                        result.Confirmed = true;
                        result.ElapsedMs = timer.ElapsedMilliseconds;
                        return result;
                    }
                }

                if (DateTime.UtcNow.AddMilliseconds(pollMs) > deadline) break;
                Thread.Sleep(pollMs);
            }

            result.Error = readAny ? "readback mismatch" : "readback timeout";
            result.ElapsedMs = timer.ElapsedMilliseconds;
            return result;
        }
    }
}
