using System.Collections.Generic;

namespace NUCFix.Core
{
    internal static class CapabilityCatalog
    {
        public static readonly string[] TakenOverItems = new string[]
        {
            "profile", "benchmarkMode", "passiveCooling", "whisperMode", "whisperFps",
            "profileConfig", "fanPower", "keyboardLed", "lightbarSingleColor", "keyWinLock", "keyFnLock",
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
                Item("cpuPower", "CpuPowerMode", false),
                Item("dGpuPower", "dGpuPoewrMode", false)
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
                Item("lightbarMultiColor", "LightbarMultiColor", false),
                Item("chassisLed", "ChassisLed", false)
            }));

            groups.Add(Group("shortcuts", new object[]
            {
                Item("keyWinLock", "KeyWinLock", true),
                Item("keyFnLock", "KeyFnLock", true),
                Item("keyOsd", "KeyOSD", true)
            }));

            groups.Add(Group("display", new object[]
            {
                Item("displayMode", "DisplaySettings", true),
                Item("displaySettings", "DisplaySettings", true),
                Item("vendorConsole", "", true)
            }));

            // batteryChargeRate and keyNumPad are gone, not deferred: the vendor never declares
            // FeatureType 21 and has no charge-rate operation on any endpoint, and NumPad lock is
            // forwarded to the console endpoint, which has no client on this machine.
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
