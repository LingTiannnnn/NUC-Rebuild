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
            "profileConfig", "cpuPower", "gpuPower", "fanCurve", "keyWinLock", "keyFnLock", "keyTouchpadLock", "keyOsd", "displayMode", "vendorConsole",
            "displayModeConfig", "displayModeRecover", "displayModeManagement",
            "batteryMode", "batteryChargeLimit",
            "keyboardLedsEnabled", "keyboardColor", "keyboardBrightnessAc", "keyboardBrightnessDc",
            "keyboardIdleTimerAc", "keyboardIdleTimerDc",
            "lightbarColorAc", "lightbarColorDc", "lightbarEffectAc", "lightbarEffectDc",
            "lightbarBreathing", "lightbarIdleTimerAc", "lightbarIdleTimerDc",
            "lightbarEnabled", "lightbarResetAc", "lightbarResetDc",
            "profileNext", "benchmarkToggle"
        };

        // Hotkey commands carry no target value: the target is computed from live state at apply
        // time. Writes are serialized on the single worker thread, so the computed target can be
        // handed to the readback comparison without a lock.
        private static string _commandTarget = "";

        // Diagnostic for the hotkey path: the decision Apply made, logged with the write result.
        public static string LastCommandNote = "";

        public static bool IsCommandItem(string item)
        {
            return item == "profileNext" || item == "benchmarkToggle";
        }

        public static bool IsTriggerItem(string item)
        {
            return item == "lightbarResetAc" || item == "lightbarResetDc";
        }

        private static ProfileIndex NextProfile(ProfileIndex current)
        {
            if (current == ProfileIndex.Performance) return ProfileIndex.Balanced;
            if (current == ProfileIndex.Balanced) return ProfileIndex.BatterySaver;
            return ProfileIndex.Performance;
        }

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

            if (IsCommandItem(item))
            {
                bool trigger;
                if (raw is bool) trigger = (bool)raw;
                else
                {
                    string text = raw as string;
                    if (text == null || !bool.TryParse(text, out trigger) || !trigger)
                    {
                        error = "invalid value: " + ShortValue(raw);
                        return false;
                    }
                }
                canonical = "true";
                return true;
            }

            if (IsTriggerItem(item))
            {
                bool trigger;
                if (raw is bool) trigger = (bool)raw;
                else
                {
                    string text = raw as string;
                    if (text == null || !bool.TryParse(text, out trigger))
                    {
                        error = "invalid value: " + ShortValue(raw);
                        return false;
                    }
                }
                if (!trigger)
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = "true";
                return true;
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

            if (item == "lightbarColorAc" || item == "lightbarColorDc")
            {
                string text = raw as string;
                int r, g, b;
                if (text == null || !LightbarLighting.TryParseLevels(text, out r, out g, out b))
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = LightbarLighting.FormatLevels(r, g, b);
                return true;
            }

            if (item == "lightbarEffectAc" || item == "lightbarEffectDc")
            {
                string text = raw as string;
                LightBarEffect effect;
                if (text == null || !LightbarLighting.TryParseEffect(text, out effect))
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = LightbarLighting.FormatEffect(effect);
                return true;
            }

            if (item == "lightbarIdleTimerAc" || item == "lightbarIdleTimerDc")
            {
                int seconds;
                if (!TryInt(raw, out seconds) || seconds < 0 || seconds > LightbarLighting.MaxIdleSeconds)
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

            if (item == "cpuPower")
            {
                string text = raw as string;
                PowerWallValue wall;
                if (text == null || !PowerWallState.TryParse(text, out wall))
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = PowerWallState.Format(wall);
                return true;
            }

            if (item == "gpuPower")
            {
                string text = raw as string;
                GpuPowerWallValue wall;
                if (text == null || !GpuPowerWallState.TryParse(text, out wall))
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = GpuPowerWallState.Format(wall);
                return true;
            }

            if (item == "fanCurve")
            {
                string text = raw as string;
                FanCurveValue curve;
                if (text == null || !FanCurveState.TryParse(text, out curve))
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = FanCurveState.Format(curve);
                return true;
            }

            if (item == "displayModeConfig")
            {
                string text = raw as string;
                DisplayMode config;
                if (text == null || !TryParseDisplayModeConfig(text, out config))
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = FormatDisplayModeConfig(config);
                return true;
            }

            if (item == "displayModeRecover")
            {
                string text = raw as string;
                if (text == null || !IsDisplayModeName(text))
                {
                    error = "invalid value: " + ShortValue(raw);
                    return false;
                }
                canonical = text;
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
                || item == "lightbarBreathing" || item == "lightbarEnabled"
                || item == "keyOsd" || item == "vendorConsole"
                || item == "displayModeManagement"
                || IsKeyLockItem(item);
        }

        private static bool IsKeyLockItem(string item)
        {
            return item == "keyWinLock" || item == "keyFnLock" || item == "keyTouchpadLock";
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
            if (IsCommandItem(item)) return observed == _commandTarget;
            if (IsTriggerItem(item)) return observed == "true";
            if (item == "keyboardColor")
            {
                if (observed == requested) return true;
                RGB color;
                return KeyboardLighting.TryParseColor(requested, out color)
                    && observed == KeyboardLighting.FormatColor(KeyboardLighting.ProjectColor(color));
            }
            return observed == requested;
        }

        // A confirmed composite write (master switch, side reset) or a color write that
        // preserves the side effect must persist every field it actually changed. The list is
        // read back after the write so the caller stores observed values, not intentions.
        public static List<KeyValuePair<string, string>> ImpliedDesired(
            UniwillClient client, string item, string canonical)
        {
            List<KeyValuePair<string, string>> pairs = new List<KeyValuePair<string, string>>();
            if (item == "lightbarColorAc" || item == "lightbarColorDc")
            {
                LightbarProfile profile = client.ReadLightbarProfile();
                if (profile == null || profile.AcSetting == null || profile.DcSetting == null) return pairs;
                bool ac = item == "lightbarColorAc";
                pairs.Add(new KeyValuePair<string, string>(item, canonical));
                pairs.Add(new KeyValuePair<string, string>(
                    ac ? "lightbarEffectAc" : "lightbarEffectDc",
                    LightbarLighting.FormatEffect((ac ? profile.AcSetting : profile.DcSetting).Effect)));
                return pairs;
            }

            if (item == "lightbarEnabled")
            {
                LightbarProfile profile = client.ReadLightbarProfile();
                if (profile == null || profile.AcSetting == null || profile.DcSetting == null) return pairs;
                AddProfilePairs(pairs, profile);
                return pairs;
            }

            if (item == "lightbarResetAc" || item == "lightbarResetDc")
            {
                LightbarProfile profile = client.ReadLightbarProfile();
                if (profile == null || profile.AcSetting == null || profile.DcSetting == null) return pairs;
                bool ac = item == "lightbarResetAc";
                if (ac)
                {
                    pairs.Add(new KeyValuePair<string, string>("lightbarColorAc", LightbarLighting.FormatLevels(profile.AcSetting)));
                    pairs.Add(new KeyValuePair<string, string>("lightbarEffectAc", LightbarLighting.FormatEffect(profile.AcSetting.Effect)));
                    pairs.Add(new KeyValuePair<string, string>("lightbarBreathing", profile.BreathingEnable ? "true" : "false"));
                }
                else
                {
                    pairs.Add(new KeyValuePair<string, string>("lightbarColorDc", LightbarLighting.FormatLevels(profile.DcSetting)));
                    pairs.Add(new KeyValuePair<string, string>("lightbarEffectDc", LightbarLighting.FormatEffect(profile.DcSetting.Effect)));
                }
                Tuple<int, int> timers = client.ReadLightbarIdleTimers();
                if (timers != null)
                    pairs.Add(new KeyValuePair<string, string>(
                        ac ? "lightbarIdleTimerAc" : "lightbarIdleTimerDc",
                        (ac ? timers.Item1 : timers.Item2).ToString(CultureInfo.InvariantCulture)));
                return pairs;
            }

            return pairs;
        }

        private static void AddProfilePairs(List<KeyValuePair<string, string>> pairs, LightbarProfile profile)
        {
            pairs.Add(new KeyValuePair<string, string>("lightbarColorAc", LightbarLighting.FormatLevels(profile.AcSetting)));
            pairs.Add(new KeyValuePair<string, string>("lightbarEffectAc", LightbarLighting.FormatEffect(profile.AcSetting.Effect)));
            pairs.Add(new KeyValuePair<string, string>("lightbarColorDc", LightbarLighting.FormatLevels(profile.DcSetting)));
            pairs.Add(new KeyValuePair<string, string>("lightbarEffectDc", LightbarLighting.FormatEffect(profile.DcSetting.Effect)));
            pairs.Add(new KeyValuePair<string, string>("lightbarBreathing", profile.BreathingEnable ? "true" : "false"));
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

            if (item == "displayMode" || item == "displayModeConfig" || item == "displayModeRecover")
            {
                // The vendor service addresses modes by index, so only a saved mode can be
                // selected or edited. RecoverDisplayMode dereferences a missing index without
                // a null check, so the index must be validated before any write reaches it.
                string name = canonical;
                if (item == "displayModeConfig")
                {
                    DisplayMode config;
                    if (!TryParseDisplayModeConfig(canonical, out config)) return "display mode not found";
                    name = config.Type.ToString();
                }
                DisplayModeType target;
                if (!TryParseDisplayMode(name, out target)) return "display mode not found";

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

            // profileNext exits benchmark itself, mirroring the vendor performance key.
            if (item == "profileNext") return "";

            if (item == "benchmarkToggle")
            {
                PerformanceState toggle = client.ReadPerformanceState();
                if (!toggle.BenchmarkMode)
                {
                    if (toggle.PassiveCooling) return "passive cooling is on";
                    if (client.ReadWhisperMode() != WhisperModeType.Off) return "whisper mode is on";
                }
                return "";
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

            if (item == "cpuPower")
            {
                // Whisper writes its own hardcoded pairs straight to EC and bypasses the mode
                // cache, so a commit here could never take effect. Benchmark owns Mode 4 only;
                // the other three rows cannot be re-applied while it holds the hardware.
                if (client.ReadWhisperMode() != WhisperModeType.Off) return "whisper mode is on";
                PowerWallValue wall;
                if (!PowerWallState.TryParse(canonical, out wall)) return "invalid power wall";
                if (client.ReadPerformanceState().BenchmarkMode && wall.Mode != "Benchmark")
                    return "benchmark mode is on";
                return "";
            }

            if (item == "gpuPower")
            {
                // Whisper force-zeroes TGP and Dynamic Boost with constant arguments the patch
                // cannot reach, and benchmark owns Mode 4 - same exclusions as the CPU walls.
                if (client.ReadWhisperMode() != WhisperModeType.Off) return "whisper mode is on";
                GpuPowerWallValue wall;
                if (!GpuPowerWallState.TryParse(canonical, out wall)) return "invalid power wall";
                if (client.ReadPerformanceState().BenchmarkMode && wall.Mode != "Benchmark")
                    return "benchmark mode is on";
                return "";
            }

            if (item == "fanCurve")
            {
                // Whisper pushes its own table and benchmark re-applies Mode 4; a custom curve
                // could not be re-applied in either state, so both are refused while active.
                if (client.ReadWhisperMode() != WhisperModeType.Off) return "whisper mode is on";
                if (client.ReadPerformanceState().BenchmarkMode) return "benchmark mode is on";
                FanCurveValue curve;
                if (!FanCurveState.TryParse(canonical, out curve)) return "invalid fan curve";
                FanCurveTable baseline = client.GetFanCurveBaseline(curve.Table.Mode, curve.Table.Cpu);
                if (baseline == null) return "fan curve baseline unavailable";
                return FanCurveState.Validate(curve, baseline);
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
            if (item == "profileNext")
            {
                PerformanceState state = client.ReadPerformanceState();
                if (state.BenchmarkMode) client.ApplyBenchmark(false);
                WhisperModeType whisper = client.ReadWhisperMode();
                if (whisper != WhisperModeType.Off)
                {
                    // The vendor key releases the override through an internal two-parameter
                    // overload that this contract does not expose; here we can only set the
                    // reported type back to Off. The retained profile is then re-applied so the
                    // hardware has a definite setting either way.
                    client.SetWhisperMode(WhisperModeType.Off);
                    _commandTarget = state.SelectedProfileIndex.ToString();
                    LastCommandNote = "benchmark=" + state.BenchmarkMode + " whisper=" + whisper
                        + " released retained=" + state.SelectedProfileIndex;
                    client.ApplyProfile(state.SelectedProfileIndex);
                    // The vendor fires no WhisperModeTypeNotification for a WCF write, so the
                    // cache would keep showing the old type until the next unrelated read. This
                    // read pushes the released state into the cache (UniwillClient.ReadWhisperMode
                    // writes it through), so the console row follows the first press.
                    client.ReadWhisperMode();
                    return;
                }
                ProfileIndex target = NextProfile(state.SelectedProfileIndex);
                LastCommandNote = "benchmark=" + state.BenchmarkMode + " whisper=" + whisper
                    + " retained=" + state.SelectedProfileIndex + " target=" + target;
                _commandTarget = target.ToString();
                client.ApplyProfile(target);
                return;
            }

            if (item == "benchmarkToggle")
            {
                bool on = !client.ReadPerformanceState().BenchmarkMode;
                _commandTarget = on ? "true" : "false";
                client.ApplyBenchmark(on);
                return;
            }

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

            if (item == "cpuPower")
            {
                PowerWallValue wall;
                if (!PowerWallState.TryParse(canonical, out wall)) throw new PowerWallCommitException();
                if (!PowerWallState.TryWrite(wall.Mode, wall.Pl1, wall.Pl2)) throw new PowerWallCommitException();
                client.ReadPowerWalls();
                // The patched service reads the blob on every wall write, so re-applying the
                // active path is what carries the new value to EC now instead of at the next
                // switch. Benchmark re-applies Mode 4; Whisper was already refused by Guard.
                PerformanceState state = client.ReadPerformanceState();
                if (state.BenchmarkMode) client.ApplyBenchmark(true);
                else client.ApplyProfile(state.SelectedProfileIndex);
                return;
            }

            if (item == "gpuPower")
            {
                GpuPowerWallValue wall;
                if (!GpuPowerWallState.TryParse(canonical, out wall)) throw new PowerWallCommitException();
                if (!GpuPowerWallState.TryWrite(wall.Mode, wall.Tgp, wall.Db)) throw new PowerWallCommitException();
                client.ReadGpuPowerWalls();
                PerformanceState state = client.ReadPerformanceState();
                if (state.BenchmarkMode) client.ApplyBenchmark(true);
                else client.ApplyProfile(state.SelectedProfileIndex);
                return;
            }

            if (item == "fanCurve")
            {
                FanCurveValue curve;
                if (!FanCurveState.TryParse(canonical, out curve)) throw new FanCurveCommitException();
                if (!FanCurveState.TryWriteTable(curve)) throw new FanCurveCommitException();
                client.ReadFanCurves();
                // The patched service reads the blob on every apply, so re-applying the active
                // path is what carries the table to EC now instead of at the next switch.
                // Benchmark and Whisper were already refused by Guard.
                PerformanceState state = client.ReadPerformanceState();
                client.ApplyProfile(state.SelectedProfileIndex);
                return;
            }

            if (item == "keyWinLock")
            {
                // The vendor WinKey state is an enable flag (true = Win key usable), the
                // opposite of our lock semantics; invert at the boundary, not in the UI.
                client.EnableKey(KeyType.WinKey, canonical != "true");
                return;
            }

            if (item == "keyFnLock")
            {
                client.EnableKey(KeyType.FnKey, canonical == "true");
                return;
            }

            if (item == "keyTouchpadLock")
            {
                // EC bit3 disables the touchpad's double-tap toggle key; it is already a
                // disable flag, so lock semantics pass through without inversion.
                client.EnableKey(KeyType.DisableTouchPadToggle, canonical == "true");
                return;
            }

            if (item == "keyOsd")
            {
                client.SetOsdEnabled(canonical == "true");
                return;
            }

            if (item == "vendorConsole")
            {
                VendorConsole.Apply(canonical == "true");
                return;
            }

            if (item == "displayMode")
            {
                client.SetDisplayModeType(canonical);
                return;
            }

            if (item == "displayModeConfig")
            {
                DisplayMode config;
                if (!TryParseDisplayModeConfig(canonical, out config)) throw new DisplayModeNotFoundException();
                DisplayMode saved = FindSavedMode(client, config.Type);
                if (saved == null) throw new DisplayModeNotFoundException();
                // Read-modify-write: keep the vendor's real Index and Type, replace only the
                // seven color fields. The type ordinal is not the stored index.
                saved.BrightnessAC = config.BrightnessAC;
                saved.BrightnessDC = config.BrightnessDC;
                saved.Contrast = config.Contrast;
                saved.ColorTemp = config.ColorTemp;
                saved.Red = config.Red;
                saved.Green = config.Green;
                saved.Blue = config.Blue;
                client.UpdateDisplayMode(saved);
                return;
            }

            if (item == "displayModeRecover")
            {
                DisplayModeType target;
                if (!TryParseDisplayMode(canonical, out target)) throw new DisplayModeNotFoundException();
                DisplayMode saved = FindSavedMode(client, target);
                if (saved == null) throw new DisplayModeNotFoundException();
                client.RecoverDisplayMode(saved.Index);
                return;
            }

            if (item == "displayModeManagement")
            {
                client.SetDisplayModeManagement(canonical == "true");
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

            if (item == "lightbarColorAc" || item == "lightbarColorDc")
            {
                int r, g, b;
                if (!LightbarLighting.TryParseLevels(canonical, out r, out g, out b))
                    throw new LightbarProfileNotFoundException();
                client.ApplyLightbarColor(item == "lightbarColorAc", r, g, b);
                return;
            }

            if (item == "lightbarEffectAc" || item == "lightbarEffectDc")
            {
                LightBarEffect effect;
                if (!LightbarLighting.TryParseEffect(canonical, out effect))
                    throw new LightbarProfileNotFoundException();
                client.ApplyLightbarEffect(item == "lightbarEffectAc", effect);
                return;
            }

            if (item == "lightbarEnabled")
            {
                client.ApplyLightbarEnabled(canonical == "true");
                return;
            }

            if (item == "lightbarResetAc" || item == "lightbarResetDc")
            {
                client.ApplyLightbarReset(item == "lightbarResetAc");
                return;
            }

            if (item == "lightbarBreathing")
            {
                client.ApplyLightbarBreathing(canonical == "true");
                return;
            }

            if (item == "lightbarIdleTimerAc" || item == "lightbarIdleTimerDc")
            {
                client.SetLightbarIdleTimer(int.Parse(canonical, CultureInfo.InvariantCulture),
                    item == "lightbarIdleTimerAc");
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
            if (item == "profileNext") return client.ReadPerformanceState().SelectedProfileIndex.ToString();
            if (item == "benchmarkToggle") return client.ReadPerformanceState().BenchmarkMode ? "true" : "false";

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

            if (item == "cpuPower")
            {
                PowerWallValue requested;
                if (!PowerWallState.TryParse(canonical, out requested)) return "";
                int pl1, pl2;
                if (!PowerWallState.TryRead(requested.Mode, out pl1, out pl2)) return "";
                return PowerWallState.Format(new PowerWallValue { Mode = requested.Mode, Pl1 = pl1, Pl2 = pl2 });
            }

            if (item == "gpuPower")
            {
                GpuPowerWallValue requested;
                if (!GpuPowerWallState.TryParse(canonical, out requested)) return "";
                int tgp, db;
                if (!GpuPowerWallState.TryRead(requested.Mode, out tgp, out db)) return "";
                return GpuPowerWallState.Format(new GpuPowerWallValue { Mode = requested.Mode, Tgp = tgp, Db = db });
            }

            if (item == "fanCurve")
            {
                FanCurveValue requested;
                if (!FanCurveState.TryParse(canonical, out requested)) return "";
                FanCurveTable table = client.ReadFanCurveTable(requested.Table.Mode, requested.Table.Cpu);
                return table == null ? "" : FanCurveState.Format(requested.Mode, table);
            }

            if (item == "keyWinLock") return client.ReadKeyState(KeyType.WinKey) ? "false" : "true";
            if (item == "keyFnLock") return client.ReadKeyState(KeyType.FnKey) ? "true" : "false";
            if (item == "keyTouchpadLock") return client.ReadKeyState(KeyType.DisableTouchPadToggle) ? "true" : "false";

            if (item == "keyOsd")
            {
                bool osd;
                return client.TryReadOsdEnabled(out osd) ? (osd ? "true" : "false") : "";
            }

            if (item == "vendorConsole")
            {
                bool console;
                return client.TryReadVendorConsole(out console) ? (console ? "true" : "false") : "";
            }

            if (item == "displayMode") return client.ReadDisplayMode();

            if (item == "displayModeConfig")
            {
                DisplayMode config;
                if (!TryParseDisplayModeConfig(canonical, out config)) return "";
                DisplayMode saved = FindSavedMode(client, config.Type);
                return saved == null ? "" : FormatDisplayModeConfig(saved);
            }

            if (item == "displayModeRecover")
            {
                // Recover is confirmed when the saved table and the vendor's registry copy of
                // the same index agree on all seven fields; the callback is not involved.
                DisplayModeType target;
                if (!TryParseDisplayMode(canonical, out target)) return "";
                DisplayMode saved = FindSavedMode(client, target);
                if (saved == null) return "";
                DisplayColorValues registry;
                if (!DisplayColorState.TryReadMode(saved.Index, out registry)) return "";
                if (saved.BrightnessAC != registry.BrightnessAc || saved.BrightnessDC != registry.BrightnessDc ||
                    (int)saved.Contrast != registry.Contrast || saved.ColorTemp != registry.ColorTemp ||
                    saved.Red != registry.Red || saved.Green != registry.Green || saved.Blue != registry.Blue)
                    return "";
                return canonical;
            }

            if (item == "displayModeManagement")
            {
                bool management;
                return client.TryReadDisplayManagement(out management) ? (management ? "true" : "false") : "";
            }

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

            if (item == "lightbarColorAc" || item == "lightbarColorDc"
                || item == "lightbarEffectAc" || item == "lightbarEffectDc"
                || item == "lightbarBreathing" || item == "lightbarEnabled")
            {
                LightbarProfile profile = client.ReadLightbarProfile();
                if (profile == null || profile.AcSetting == null || profile.DcSetting == null)
                    throw new LightbarProfileNotFoundException();
                if (item == "lightbarBreathing") return profile.BreathingEnable ? "true" : "false";
                if (item == "lightbarEnabled")
                {
                    bool anyOn = !LightbarLighting.IsExtinguished(profile.AcSetting)
                        || !LightbarLighting.IsExtinguished(profile.DcSetting);
                    return anyOn ? "true" : "false";
                }
                if (item == "lightbarEffectAc" || item == "lightbarEffectDc")
                    return LightbarLighting.FormatEffect(
                        (item == "lightbarEffectAc" ? profile.AcSetting : profile.DcSetting).Effect);
                return LightbarLighting.FormatLevels(item == "lightbarColorAc" ? profile.AcSetting : profile.DcSetting);
            }

            if (item == "lightbarResetAc" || item == "lightbarResetDc")
            {
                LightbarProfile profile = client.ReadLightbarProfile();
                if (profile == null || profile.AcSetting == null || profile.DcSetting == null)
                    throw new LightbarProfileNotFoundException();
                Tuple<int, int> timers = client.ReadLightbarIdleTimers();
                if (timers == null) return "";
                bool ac = item == "lightbarResetAc";
                LightbarSetting setting = ac ? profile.AcSetting : profile.DcSetting;
                bool defaultColor = ac
                    ? setting.Effect == LightbarLighting.DefaultAcEffect
                        && setting.R_Brightness == LightbarLighting.DefaultAcR
                        && setting.G_Brightness == LightbarLighting.DefaultAcG
                        && setting.B_Brightness == LightbarLighting.DefaultAcB
                    : setting.Effect == LightbarLighting.DefaultDcEffect
                        && setting.R_Brightness == LightbarLighting.DefaultDcR
                        && setting.G_Brightness == LightbarLighting.DefaultDcG
                        && setting.B_Brightness == LightbarLighting.DefaultDcB;
                bool defaultTimer = ac
                    ? timers.Item1 == LightbarLighting.DefaultIdleAcSeconds
                    : timers.Item2 == LightbarLighting.DefaultIdleDcSeconds;
                bool breathingOk = !ac || !profile.BreathingEnable;
                return defaultColor && defaultTimer && breathingOk ? "true" : "";
            }

            if (item == "lightbarIdleTimerAc" || item == "lightbarIdleTimerDc")
            {
                Tuple<int, int> timers = client.ReadLightbarIdleTimers();
                return (item == "lightbarIdleTimerAc" ? timers.Item1 : timers.Item2)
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

        // The wall lives in the registry the patched service reads; a failed commit means the
        // value never reached the channel, so the write must not be confirmed.
        private sealed class PowerWallCommitException : Exception { }

        private sealed class FanCurveCommitException : Exception { }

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

        // The color-temperature slider range is a product decision, not a vendor contract:
        // the vendor stores 3000-12000 unchanged. 4000-10000 step 100 covers its 5000/6500 defaults.
        public const int ColorTempMin = 4000;
        public const int ColorTempMax = 10000;
        public const int ColorTempStep = 100;

        private static bool TryParseDisplayModeConfig(string text, out DisplayMode config)
        {
            config = null;
            if (string.IsNullOrEmpty(text)) return false;

            string[] parts = text.Split('|');
            if (parts.Length != 8) return false;

            DisplayModeType type;
            if (!TryParseDisplayMode(parts[0], out type)) return false;

            int ac, dc, contrast, temp, red, green, blue;
            if (!TryRange(parts[1], 0, 100, out ac) || !TryRange(parts[2], 0, 100, out dc)
                || !TryRange(parts[3], 0, 100, out contrast)
                || !TryRange(parts[4], ColorTempMin, ColorTempMax, out temp)
                || (temp - ColorTempMin) % ColorTempStep != 0
                || !TryRange(parts[5], 0, 255, out red)
                || !TryRange(parts[6], 0, 255, out green)
                || !TryRange(parts[7], 0, 255, out blue))
                return false;

            config = new DisplayMode();
            config.Type = type;
            config.BrightnessAC = ac;
            config.BrightnessDC = dc;
            config.Contrast = contrast;
            config.ColorTemp = temp;
            config.Red = red;
            config.Green = green;
            config.Blue = blue;
            return true;
        }

        private static string FormatDisplayModeConfig(DisplayMode config)
        {
            return config.Type.ToString() + "|" + config.BrightnessAC.ToString(CultureInfo.InvariantCulture)
                + "|" + config.BrightnessDC.ToString(CultureInfo.InvariantCulture)
                + "|" + ((int)config.Contrast).ToString(CultureInfo.InvariantCulture)
                + "|" + config.ColorTemp.ToString(CultureInfo.InvariantCulture)
                + "|" + config.Red.ToString(CultureInfo.InvariantCulture)
                + "|" + config.Green.ToString(CultureInfo.InvariantCulture)
                + "|" + config.Blue.ToString(CultureInfo.InvariantCulture);
        }

        private static bool TryRange(string text, int min, int max, out int value)
        {
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return false;
            return value >= min && value <= max;
        }

        private static DisplayMode FindSavedMode(UniwillClient client, DisplayModeType type)
        {
            List<DisplayMode> modes = client.ReadDisplayModes();
            if (modes == null) return null;
            foreach (DisplayMode mode in modes)
            {
                if (mode != null && mode.Type == type) return mode;
            }
            return null;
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
