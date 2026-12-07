using System;
using System.Globalization;
using System.Management;
using Microsoft.Win32;

namespace NUCFix.Ui
{
    // Device and OS identity shown in the header. Queried once; every source falls back to empty
    // so a missing WMI class or registry value never blocks startup.
    internal static class SystemInfo
    {
        public static readonly string Model = Query("Win32_ComputerSystem", "Model");

        public static readonly string ProductTitle =
            "Intel® NUC X15 Laptop Kit" + (Model.Length > 0 ? " · " + Model : "");

        public static readonly string WindowsDisplay = BuildWindowsDisplay();

        private static string Query(string wmiClass, string property)
        {
            try
            {
                using (ManagementObjectSearcher searcher =
                    new ManagementObjectSearcher("SELECT " + property + " FROM " + wmiClass))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject item in results)
                    {
                        object value = item[property];
                        if (value != null) return value.ToString().Trim();
                    }
                }
            }
            catch
            {
            }
            return "";
        }

        private static string BuildWindowsDisplay()
        {
            string caption = Query("Win32_OperatingSystem", "Caption");
            if (caption.StartsWith("Microsoft ", StringComparison.Ordinal))
                caption = caption.Substring("Microsoft ".Length);

            string version = "";
            string build = "";
            string ubr = "";
            string productName = "";
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        version = key.GetValue("DisplayVersion") as string;
                        if (string.IsNullOrEmpty(version)) version = key.GetValue("ReleaseId") as string;
                        build = key.GetValue("CurrentBuildNumber") as string;
                        if (string.IsNullOrEmpty(build)) build = key.GetValue("CurrentBuild") as string;
                        object rawUbr = key.GetValue("UBR");
                        if (rawUbr is int) ubr = ((int)rawUbr).ToString(CultureInfo.InvariantCulture);
                        productName = key.GetValue("ProductName") as string;
                    }
                }
            }
            catch
            {
            }
            if (caption.Length == 0) caption = productName ?? "";

            string text = caption;
            if (!string.IsNullOrEmpty(version)) text += (text.Length > 0 ? " " : "") + version;
            if (!string.IsNullOrEmpty(build))
            {
                string buildText = build + (ubr.Length > 0 ? "." + ubr : "");
                text += (text.Length > 0 ? " " : "") + buildText;
            }
            return text;
        }
    }
}