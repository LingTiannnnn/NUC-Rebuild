using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;

// Dumps DataContractSerializer XML for contract DTOs loaded from a given assembly.
// Used to prove the cloned contract assembly produces the same wire shape as the vendor DTOs.
internal static class Program
{
    private static readonly string[] TypeNames =
    {
        "IntelSDK.SystemMonitorData",
        "IntelSDK.KeyboardLedProfile",
        "IntelSDK.LightbarProfile",
        "IntelSDK.KeyState",
        "IntelSDK.PerformanceProfile",
        "IntelSDK.PerformanceState",
        "IntelSDK.FanCurveSetting",
        "IntelSDK.DisplayMode",
        "IntelSDK.Feature"
    };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length < 1)
        {
            Console.WriteLine("usage: ContractDump <assembly> [typeName]");
            return 2;
        }

        Assembly asm = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        string[] names = args.Length > 1 ? new string[] { args[1] } : TypeNames;

        foreach (string name in names)
        {
            Type t = asm.GetType(name, false);
            if (t == null)
            {
                Console.WriteLine(name + ": MISSING");
                continue;
            }

            object value = Fill(t, 0);
            DataContractSerializer dcs = new DataContractSerializer(t);
            StringBuilder sb = new StringBuilder();
            using (XmlWriter w = XmlWriter.Create(sb, new XmlWriterSettings { OmitXmlDeclaration = true, Indent = false }))
            {
                dcs.WriteObject(w, value);
            }
            Console.WriteLine("## " + name);
            Console.WriteLine(sb.ToString());
        }

        return 0;
    }

    private static object Fill(Type t, int depth)
    {
        if (t == typeof(string)) return "s";
        if (t == typeof(bool)) return true;
        if (t == typeof(byte)) return (byte)7;
        if (t == typeof(int)) return 42;
        if (t == typeof(uint)) return 42u;
        if (t == typeof(float)) return 1.5f;
        if (t.IsEnum)
        {
            Array v = Enum.GetValues(t);
            return v.GetValue(v.Length - 1);
        }
        if (t.IsArray)
        {
            Type e = t.GetElementType();
            Array arr = Array.CreateInstance(e, 1);
            arr.SetValue(Fill(e, depth + 1), 0);
            return arr;
        }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
        {
            Type e = t.GetGenericArguments()[0];
            IList list = (IList)Activator.CreateInstance(t);
            list.Add(Fill(e, depth + 1));
            return list;
        }
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            Type k = t.GetGenericArguments()[0];
            Type v = t.GetGenericArguments()[1];
            IDictionary dict = (IDictionary)Activator.CreateInstance(t);
            dict.Add(Fill(k, depth + 1), Fill(v, depth + 1));
            return dict;
        }
        if (depth > 6) return null;

        object o = Activator.CreateInstance(t);
        foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            f.SetValue(o, Fill(f.FieldType, depth + 1));
        }
        foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetSetMethod() != null) p.SetValue(o, Fill(p.PropertyType, depth + 1), null);
        }
        return o;
    }
}
