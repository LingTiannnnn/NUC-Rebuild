using System.Collections.Generic;

namespace NUCFix.Core
{
    internal static class CapabilityCatalog
    {
        public static readonly string[] TakenOverItems = new string[]
        {
            "profile", "benchmarkMode", "passiveCooling", "whisperMode", "whisperFps",
            "profileConfig", "fanPower", "keyboardLed", "keyWinLock", "keyFnLock", "displayMode",
            "batteryMode", "batteryChargeLimit"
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
                Item("lightbarSingleColor", "LightbarSingleColor", false),
                Item("lightbarMultiColor", "LightbarMultiColor", false),
                Item("chassisLed", "ChassisLed", false)
            }));

            groups.Add(Group("shortcuts", new object[]
            {
                Item("keyWinLock", "KeyWinLock", true),
                Item("keyFnLock", "KeyFnLock", true),
                Item("keyNumPad", "KeyNumPad", false),
                Item("keyOSD", "KeyOSD", false)
            }));

            groups.Add(Group("display", new object[]
            {
                Item("displayMode", "DisplaySettings", true),
                Item("displaySettings", "DisplaySettings", false)
            }));

            groups.Add(Group("battery", new object[]
            {
                Item("batteryMode", "", true),
                Item("batteryChargeLimit", "BatteryChargeLimit", true),
                Item("batteryChargeRate", "BatteryChargeRate", false)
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
