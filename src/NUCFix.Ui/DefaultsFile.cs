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

        public DefaultsDocument(string path, bool fileExists, string error, List<DefaultsEntry> items)
        {
            Path = path;
            FileExists = fileExists;
            Error = error ?? "";
            Items = items ?? new List<DefaultsEntry>();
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
            return new DefaultsDocument(path, true, "", items);
        }
    }
}
