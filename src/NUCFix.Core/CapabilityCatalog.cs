using System.Collections.Generic;

namespace NUCFix.Core
{
    internal static class CapabilityCatalog
    {
        public static readonly string[] TakenOverItems = new string[]
        {
            "profile", "benchmarkMode", "passiveCooling", "whisperMode", "whisperFps",
            "profileConfig", "cpuPower", "gpuPower", "fanPower", "keyboardLed", "lightbarSingleColor", "lightbarMultiColor", "keyWinLock", "keyFnLock", "keyTouchpadLock",
            "keyOsd", "displayMode", "displaySettings", "vendorConsole", "batteryMode", "batteryChargeLimit"
        };

        public static Dictionary<string, object> Build()
        {
            List<object> groups = new List<object>();

            groups.Add(Group("performance", new object[]
            {
                Item("profile", "", true),
                Item("benchmarkMode", "", true),
                Item("passiveCooling", "", true),
                Item("whisperMode", "WhisperMode", true),
                Item("whisperFps", "WhisperMode", true),
                Item("profileConfig", "CpuPowerMode", true),
                Item("cpuPower", "CpuPowerMode", true),
                Item("gpuPower", "dGpuPoewrMode", true)
            }));

            groups.Add(Group("fan", new object[]
            {
                Item("fanPower", "FanPowerMode", true)
            }));

            groups.Add(Group("lighting", new object[]
            {
                Item("keyboardLed", "KeyboardLedIndividualKeyControl", true),
                Item("keyboardLedSingleColor", "KeyboardLedSingleColor", false),
                Item("keyboardLedIndividualKeyControl", "KeyboardLedIndividualKeyControl", false),
                Item("lightbarSingleColor", "LightbarSingleColor", true),
                Item("lightbarMultiColor", "LightbarMultiColor", true),
                Item("chassisLed", "ChassisLed", false)
            }));

            // keyNumPad is absent: the vendor accepts EnableKey(NumPad) and confirms it by
            // callback, but the remap area never changes — the vendor's own console switch fails
            // the same way. The remap area follows the system NumLock toggle, which only a
            // process in the user session can read or set, so the UI owns that row locally.
            groups.Add(Group("shortcuts", new object[]
            {
                Item("keyWinLock", "KeyWinLock", true),
                Item("keyFnLock", "KeyFnLock", true),
                Item("keyTouchpadLock", "", true),
                Item("keyOsd", "KeyOSD", true)
            }));

            groups.Add(Group("display", new object[]
            {
                Item("displayMode", "DisplaySettings", true),
                Item("displaySettings", "DisplaySettings", true),
                Item("vendorConsole", "", true)
            }));

            // batteryChargeRate is absent because the vendor never implements it: no FeatureType
            // 21 declaration and no charge-rate operation on any endpoint.
            groups.Add(Group("battery", new object[]
            {
                Item("batteryMode", "", true),
                Item("batteryChargeLimit", "BatteryChargeLimit", true)
            }));

            Dictionary<string, object> catalog = new Dictionary<string, object>();
            catalog["groups"] = groups;
            return catalog;
        }

        private static Dictionary<string, object> Group(string key, object[] items)
        {
            Dictionary<string, object> group = new Dictionary<string, object>();
            group["key"] = key;
            group["items"] = new List<object>(items);
            return group;
        }

        private static Dictionary<string, object> Item(string id, string feature, bool takenOver)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["id"] = id;
            item["feature"] = feature;
            item["takenOver"] = takenOver;
            return item;
        }
    }
}
