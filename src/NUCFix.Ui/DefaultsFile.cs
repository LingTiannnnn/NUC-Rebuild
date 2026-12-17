using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace NUCFix.Ui
{
    internal sealed class DefaultsEntry
    {
        public readonly string Item;
        public readonly string Value;

        public DefaultsEntry(string item, string value)
        {
            Item = item;
            Value = value;
        }
    }

    internal sealed class DefaultsDocument
    {
        public readonly string Path;
        public readonly bool FileExists;
        public readonly string Error;
        public readonly List<DefaultsEntry> Items;
        public readonly List<string> RecommendedFanCurves;
        public readonly string RecommendedError;
        public readonly List<string> RecommendedCpuPowerWalls;
        public readonly List<string> RecommendedGpuPowerWalls;
        public readonly string RecommendedPowerWallError;

        public DefaultsDocument(string path, bool fileExists, string error, List<DefaultsEntry> items)
            : this(path, fileExists, error, items, null, string.IsNullOrEmpty(error) ? "未配置推荐预设" : error,
                null, null, string.IsNullOrEmpty(error) ? "未配置推荐预设" : error)
        {
        }

        public DefaultsDocument(string path, bool fileExists, string error, List<DefaultsEntry> items,
            List<string> recommendedFanCurves, string recommendedError)
            : this(path, fileExists, error, items, recommendedFanCurves, recommendedError,
                null, null, string.IsNullOrEmpty(error) ? "未配置推荐预设" : error)
        {
        }

        public DefaultsDocument(string path, bool fileExists, string error, List<DefaultsEntry> items,
            List<string> recommendedFanCurves, string recommendedError,
            List<string> recommendedCpuPowerWalls, List<string> recommendedGpuPowerWalls, string recommendedPowerWallError)
        {
            Path = path;
            FileExists = fileExists;
            Error = error ?? "";
            Items = items ?? new List<DefaultsEntry>();
            RecommendedFanCurves = recommendedFanCurves ?? new List<string>();
            RecommendedError = recommendedError ?? "";
            RecommendedCpuPowerWalls = recommendedCpuPowerWalls ?? new List<string>();
            RecommendedGpuPowerWalls = recommendedGpuPowerWalls ?? new List<string>();
            RecommendedPowerWallError = recommendedPowerWallError ?? "";
        }

        public bool IsValid
        {
            get { return Error.Length == 0; }
        }
    }

    internal static class DefaultsFile
    {
        public static string DefaultPath
        {
            get { return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "console-defaults.json"); }
        }

        public static DefaultsDocument Load(string path)
        {
            if (string.IsNullOrEmpty(path)) path = DefaultPath;
            if (!File.Exists(path))
            {
                return new DefaultsDocument(path, false, "默认配置文件不存在", new List<DefaultsEntry>());
            }

            string text;
            try
            {
                text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                return new DefaultsDocument(path, true, "读取失败：" + ex.GetType().Name, new List<DefaultsEntry>());
            }

            Dictionary<string, object> root;
            try
            {
                root = new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
            }
            catch (Exception ex)
            {
                return new DefaultsDocument(path, true, "JSON 解析失败：" + ex.GetType().Name, new List<DefaultsEntry>());
            }
            if (root == null)
            {
                return new DefaultsDocument(path, true, "默认配置不是 JSON 对象", new List<DefaultsEntry>());
            }
            if (UiState.GetInt(root, "version") != 2)
            {
                return new DefaultsDocument(path, true, "默认配置版本不支持", new List<DefaultsEntry>());
            }

            object itemsValue;
            if (!root.TryGetValue("items", out itemsValue))
            {
                return new DefaultsDocument(path, true, "默认配置缺少 items", new List<DefaultsEntry>());
            }
            IList list = itemsValue as IList;
            if (list == null)
            {
                return new DefaultsDocument(path, true, "默认配置 items 不是数组", new List<DefaultsEntry>());
            }

            List<DefaultsEntry> items = new List<DefaultsEntry>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> seenProfiles = new HashSet<string>(StringComparer.Ordinal);
            foreach (object entryValue in list)
            {
                Dictionary<string, object> entry = entryValue as Dictionary<string, object>;
                if (entry == null)
                {
                    return new DefaultsDocument(path, true, "默认配置包含无效条目", items);
                }

                string item = UiState.GetString(entry, "item");
                string value = UiState.GetString(entry, "value");
                if (ControlSpec.FindForDefaults(item) == null)
                {
                    return new DefaultsDocument(path, true, "未知项目：" + item, items);
                }
                string canonical = ControlSpec.CanonicalValue(item, value);
                if (canonical == null)
                {
                    return new DefaultsDocument(path, true, "无效值：" + item + "=" + value, items);
                }
                if (item == "profileConfig")
                {
                    if (!seenProfiles.Add(canonical.Split('|')[0]))
                    {
                        return new DefaultsDocument(path, true, "性能配置重复：" + canonical.Split('|')[0], items);
                    }
                }
                else if (!seen.Add(item))
                {
                    return new DefaultsDocument(path, true, "项目重复：" + item, items);
                }
                items.Add(new DefaultsEntry(item, canonical));
            }

            string[] required = new string[]
            {
                "profile", "benchmarkMode", "passiveCooling", "whisperMode", "whisperFps",
                "batteryMode", "batteryChargeLimit"
            };
            for (int i = 0; i < required.Length; i++)
            {
                if (!seen.Contains(required[i]))
                {
                    return new DefaultsDocument(path, true, "默认配置缺少项目：" + required[i], items);
                }
            }
            if (seenProfiles.Count != 3)
            {
                return new DefaultsDocument(path, true, "默认配置必须覆盖三个性能档位", items);
            }
            List<string> recCurves;
            string recError;
            ParseRecommendedFanCurves(root, out recCurves, out recError);
            List<string> recCpuWalls;
            List<string> recGpuWalls;
            string recWallError;
            ParseRecommendedPowerWalls(root, out recCpuWalls, out recGpuWalls, out recWallError);
            return new DefaultsDocument(path, true, "", items, recCurves, recError,
                recCpuWalls, recGpuWalls, recWallError);
        }

        private static void ParseRecommendedFanCurves(Dictionary<string, object> root,
            out List<string> curves, out string error)
        {
            curves = new List<string>();
            object raw;
            if (!root.TryGetValue("recommendedFanCurves", out raw))
            {
                error = "未配置推荐预设";
                return;
            }
            IList list = raw as IList;
            if (list == null)
            {
                error = "推荐预设不是数组";
                return;
            }

            HashSet<string> seenTypes = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
            {
                string value = list[i] as string;
                if (string.IsNullOrEmpty(value))
                {
                    curves.Clear();
                    error = "推荐预设包含空条目";
                    return;
                }
                string canonical = ControlSpec.CanonicalFanCurve(value);
                if (canonical == null)
                {
                    curves.Clear();
                    error = "推荐预设曲线格式无效";
                    return;
                }
                string[] parts = canonical.Split('|');
                if (parts[0] != "Performance")
                {
                    curves.Clear();
                    error = "推荐预设仅限性能档位";
                    return;
                }
                if (!seenTypes.Add(parts[1]))
                {
                    curves.Clear();
                    error = "推荐预设风扇类型重复：" + parts[1];
                    return;
                }
                curves.Add(canonical);
            }

            if (!seenTypes.Contains("Cpu") || !seenTypes.Contains("Gpu"))
            {
                curves.Clear();
                error = "推荐预设必须包含 CPU 与 GPU 两条曲线";
                return;
            }
            error = "";
        }

        private static void ParseRecommendedPowerWalls(Dictionary<string, object> root,
            out List<string> cpu, out List<string> gpu, out string error)
        {
            cpu = new List<string>();
            gpu = new List<string>();
            object raw;
            if (!root.TryGetValue("recommendedPowerWalls", out raw))
            {
                error = "未配置推荐预设";
                return;
            }
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                error = "推荐预设不是 JSON 对象";
                return;
            }

            if (!ParsePowerWallGroup(map, "cpu", true, cpu, out error)
                || !ParsePowerWallGroup(map, "gpu", false, gpu, out error))
            {
                cpu.Clear();
                gpu.Clear();
                return;
            }
            error = "";
        }

        private static bool ParsePowerWallGroup(Dictionary<string, object> map, string key, bool isCpu,
            List<string> target, out string error)
        {
            object raw;
            if (!map.TryGetValue(key, out raw))
            {
                error = "推荐预设缺少 " + key;
                return false;
            }
            IList list = raw as IList;
            if (list == null)
            {
                error = "推荐预设 " + key + " 不是数组";
                return false;
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
            {
                string value = list[i] as string;
                if (string.IsNullOrEmpty(value))
                {
                    error = "推荐预设包含空条目";
                    return false;
                }
                string canonical = isCpu
                    ? ControlSpec.CanonicalCpuPower(value)
                    : ControlSpec.CanonicalGpuPower(value);
                if (canonical == null)
                {
                    error = "推荐预设功耗墙格式无效";
                    return false;
                }
                string[] parts = canonical.Split('|');
                if (!seen.Add(parts[0]))
                {
                    error = "推荐预设档位重复：" + parts[0];
                    return false;
                }
                if (!isCpu)
                {
                    int tgp = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                    int db = int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
                    if ((parts[0] == "Balanced" && tgp != 0)
                        || (parts[0] == "BatterySaver" && (tgp != 0 || db != 0)))
                    {
                        error = "推荐预设包含厂商固定旋钮的非零值";
                        return false;
                    }
                }
                target.Add(canonical);
            }

            for (int i = 0; i < ControlSpec.PowerWallModes.Length; i++)
            {
                string mode = ControlSpec.PowerWallModes[i];
                if (!seen.Contains(mode))
                {
                    error = "推荐预设缺少档位：" + mode;
                    return false;
                }
            }
            error = "";
            return true;
        }
    }
}
