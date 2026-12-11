using System;
using System.Collections;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace NUCFix.Tray
{
    internal sealed class TrayDeviceState
    {
        public bool Answered;
        public TrayRow Profile;
        public TrayRow Fan;
        public TrayRow Passive;
        public TrayRow Charge;

        // Keyboard idle monitor inputs; -1 means the timer was not read.
        public bool KeyboardKnown;
        public bool KeyboardOn;
        public bool PowerKnown;
        public bool PluggedIn;
        public int IdleAc = -1;
        public int IdleDc = -1;

        public static TrayDeviceState Unknown
        {
            get
            {
                TrayDeviceState state = new TrayDeviceState();
                state.Profile = TrayRow.Unknown;
                state.Fan = TrayRow.Unknown;
                state.Passive = TrayRow.Unknown;
                state.Charge = TrayRow.Unknown;
                return state;
            }
        }
    }

    // Config pushed by Core's status-pipe watch: one target's switch, idle timers and write counter.
    internal sealed class TrayIdleTarget
    {
        public bool Known;
        public bool On;
        public bool TimersKnown;
        public int IdleAc = -1;
        public int IdleDc = -1;
        // Incremented by Core after every write to this target that reaches the vendor. -1 means
        // the frame predates the field or the value is unusable.
        public int LightSeq = -1;
    }

    // The full watch frame: both idle targets plus the takeover decision. An old frame parses as
    // "everything unknown", which never arms a clock.
    internal sealed class TrayIdleConfig
    {
        public TrayIdleTarget Keyboard = new TrayIdleTarget();
        public TrayIdleTarget Lightbar = new TrayIdleTarget();
        public bool TakeoverKnown;
        public bool Takeover;
    }

    internal static class StatusSnapshot
    {
        public static TrayDeviceState Parse(string json)
        {
            try
            {
                Dictionary<string, object> response =
                    new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
                return From(response);
            }
            catch
            {
                return TrayDeviceState.Unknown;
            }
        }

        // The watch's config frame: switches, idle timers and the takeover decision, no full snapshot.
        // Missing or mistyped fields stay unknown so the idle monitor never arms on a partial frame.
        public static TrayIdleConfig ParseConfig(string json)
        {
            try
            {
                Dictionary<string, object> frame =
                    new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
                if (frame == null) return null;
                TrayIdleConfig config = new TrayIdleConfig();

                config.Keyboard.Known = Bool(frame, "keyboardLedsEnabledKnown") == true;
                config.Keyboard.On = Bool(frame, "keyboardLedsEnabled") == true;
                config.Keyboard.TimersKnown = Bool(frame, "keyboardIdleTimerKnown") == true;
                if (config.Keyboard.TimersKnown)
                {
                    config.Keyboard.IdleAc = Int(frame, "keyboardIdleTimerAc", -1);
                    config.Keyboard.IdleDc = Int(frame, "keyboardIdleTimerDc", -1);
                }
                config.Keyboard.LightSeq = Int(frame, "keyboardLightSeq", -1);

                config.Lightbar.Known = Bool(frame, "lightbarProfileKnown") == true;
                config.Lightbar.On = Bool(frame, "lightbarSwitchEnabled") == true;
                config.Lightbar.TimersKnown = Bool(frame, "lightbarIdleTimerKnown") == true;
                if (config.Lightbar.TimersKnown)
                {
                    config.Lightbar.IdleAc = Int(frame, "lightbarIdleTimerAc", -1);
                    config.Lightbar.IdleDc = Int(frame, "lightbarIdleTimerDc", -1);
                }
                config.Lightbar.LightSeq = Int(frame, "lightbarLightSeq", -1);

                bool consoleKnown = Bool(frame, "vendorConsoleKnown") == true;
                bool consoleEnabled = Bool(frame, "vendorConsoleEnabled") == true;
                config.TakeoverKnown = consoleKnown;
                config.Takeover = consoleKnown && !consoleEnabled;
                return config;
            }
            catch
            {
                return null;
            }
        }

        // The tray reads the same cached snapshot the main pipe serves; every field is optional
        // and a missing or mistyped value stays unknown.
        public static TrayDeviceState From(Dictionary<string, object> response)
        {
            if (response == null) return TrayDeviceState.Unknown;
            bool? ok = Bool(response, "ok");
            if (ok != true) return TrayDeviceState.Unknown;

            object rawSnapshot;
            if (!response.TryGetValue("snapshot", out rawSnapshot)) return TrayDeviceState.Unknown;
            Dictionary<string, object> snapshot = rawSnapshot as Dictionary<string, object>;
            if (snapshot == null) return TrayDeviceState.Unknown;

            // The pipe answered even when the device side never connected; the backend half
            // still needs that fact to report Core as running.
            TrayDeviceState state = new TrayDeviceState();
            state.Answered = true;
            state.Profile = TrayRow.Unknown;
            state.Fan = TrayRow.Unknown;
            state.Passive = TrayRow.Unknown;
            state.Charge = TrayRow.Unknown;

            bool? connected = Bool(snapshot, "connected");
            bool? everConnected = Bool(snapshot, "everConnected");
            if (connected == false && everConnected != true) return state;

            bool benchmarkKnown = Bool(snapshot, "benchmarkModeKnown") == true;
            bool benchmark = Bool(snapshot, "benchmarkMode") == true;
            bool passiveKnown = Bool(snapshot, "passiveCoolingKnown") == true;
            bool passive = Bool(snapshot, "passiveCooling") == true;
            bool powerKnown = Bool(snapshot, "powerKnown") == true;
            bool pluggedIn = Bool(snapshot, "powerPluggedIn") == true;
            string profile = String(snapshot, "profile");
            string batteryMode = String(snapshot, "batteryMode");
            int charge = Int(snapshot, "batteryCharge", -1);

            int fanMode = powerKnown ? FindFanMode(snapshot, profile, pluggedIn) : -1;

            state.Profile = TrayStatusText.Profile(profile, benchmark, benchmarkKnown);
            state.Fan = TrayStatusText.Fan(benchmark, benchmarkKnown, powerKnown, fanMode);
            state.Passive = TrayStatusText.Passive(passiveKnown, passive);
            state.Charge = TrayStatusText.Charge(batteryMode, charge);

            state.PowerKnown = powerKnown;
            state.PluggedIn = pluggedIn;
            state.KeyboardKnown = Bool(snapshot, "keyboardLedsEnabledKnown") == true;
            state.KeyboardOn = Bool(snapshot, "keyboardLedsEnabled") == true;
            if (Bool(snapshot, "keyboardIdleTimerKnown") == true)
            {
                state.IdleAc = Int(snapshot, "keyboardIdleTimerAc", -1);
                state.IdleDc = Int(snapshot, "keyboardIdleTimerDc", -1);
            }
            return state;
        }

        private static int FindFanMode(Dictionary<string, object> snapshot, string profile, bool pluggedIn)
        {
            if (string.IsNullOrEmpty(profile)) return -1;
            object rawProfiles;
            if (!snapshot.TryGetValue("profiles", out rawProfiles)) return -1;
            IList profiles = rawProfiles as IList;
            if (profiles == null) return -1;

            foreach (object item in profiles)
            {
                Dictionary<string, object> entry = item as Dictionary<string, object>;
                if (entry == null) continue;
                if (String(entry, "index") != profile) continue;

                object rawSide;
                if (!entry.TryGetValue(pluggedIn ? "ac" : "dc", out rawSide)) return -1;
                Dictionary<string, object> side = rawSide as Dictionary<string, object>;
                if (side == null) return -1;
                return Int(side, "fanMode", -1);
            }
            return -1;
        }

        private static bool? Bool(Dictionary<string, object> map, string key)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || !(value is bool)) return null;
            return (bool)value;
        }

        private static string String(Dictionary<string, object> map, string key)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value)) return null;
            return value as string;
        }

        private static int Int(Dictionary<string, object> map, string key, int fallback)
        {
            object value;
            if (map == null || !map.TryGetValue(key, out value) || value == null) return fallback;
            try
            {
                return Convert.ToInt32(value);
            }
            catch
            {
                return fallback;
            }
        }
    }
}
