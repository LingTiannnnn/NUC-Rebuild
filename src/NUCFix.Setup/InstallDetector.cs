using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Text;
using System.Web.Script.Serialization;

namespace NUCFix.Setup
{
    internal enum InstallStatusKind
    {
        NotInstalled,
        Installed,
        PartialOrFailed,
        Degraded,
        Orphaned
    }

    internal sealed class DetectedInstallInfo
    {
        public InstallStatusKind Kind = InstallStatusKind.NotInstalled;
        public string Stage = "";
        public string InstalledVersion = "";
        public string InstallDir = "";
        public string LastError = "";
        public bool OldNssRunning;
        public bool HasDesiredConfig;
        public string StateError = "";
    }

    internal static class InstallDetector
    {
        public static string DefaultInstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NUCFix"); }
        }

        public static string DefaultDataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NUCFix"); }
        }

        public static string DefaultStatePath
        {
            get { return Path.Combine(DefaultDataDir, "installer-state.json"); }
        }

        public static string DefaultLogsDir
        {
            get { return Path.Combine(DefaultDataDir, "logs"); }
        }

        public static string DefaultLogFile
        {
            get { return Path.Combine(DefaultLogsDir, "installer.log"); }
        }

        public static string DefaultDesiredPath
        {
            get { return Path.Combine(DefaultDataDir, "desired.json"); }
        }

        public static InstallStatusKind Classify(bool hasState, string stage, bool degraded,
            bool serviceExists, bool dirExists)
        {
            if (!hasState)
                return (serviceExists || dirExists) ? InstallStatusKind.Orphaned : InstallStatusKind.NotInstalled;

            string normalized = stage ?? "";
            if (degraded || normalized == "uninstalled-degraded" || normalized == "rollback-degraded")
                return InstallStatusKind.Degraded;
            if (normalized == "installed" || normalized == "verified")
                return InstallStatusKind.Installed;
            return InstallStatusKind.PartialOrFailed;
        }

        public static DetectedInstallInfo Detect()
        {
            DetectedInstallInfo info = new DetectedInstallInfo();
            info.InstallDir = DefaultInstallDir;
            info.OldNssRunning = IsProcessRunning("NucSoftwareStudio");
            info.HasDesiredConfig = File.Exists(DefaultDesiredPath);

            bool serviceExists = ServiceExists("NUCFixCore");
            bool dirExists = Directory.Exists(DefaultInstallDir);

            string stateError;
            Dictionary<string, object> state = LoadStateRaw(DefaultStatePath, out stateError);
            info.StateError = stateError;

            if (state != null)
            {
                info.Stage = ReadString(state, "Stage");
                info.InstalledVersion = ReadString(state, "InstalledVersion");
                string stateDir = ReadString(state, "InstallDir");
                if (!string.IsNullOrEmpty(stateDir)) info.InstallDir = stateDir;
                info.LastError = ReadString(state, "LastError");
                bool degraded = ReadBool(state, "Degraded");
                info.Kind = Classify(true, info.Stage, degraded, serviceExists, dirExists);
            }
            else if (!string.IsNullOrEmpty(stateError))
            {
                info.Kind = InstallStatusKind.PartialOrFailed;
                info.LastError = stateError;
            }
            else
            {
                info.Kind = Classify(false, "", false, serviceExists, dirExists);
            }

            return info;
        }

        private static Dictionary<string, object> LoadStateRaw(string path, out string error)
        {
            error = "";
            string source = path;
            if (!File.Exists(source))
            {
                source = path + ".tmp";
                if (!File.Exists(source)) return null;
            }

            try
            {
                string json = File.ReadAllText(source, Encoding.UTF8);
                Dictionary<string, object> map = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
                if (map == null)
                {
                    error = "installer-state.json 无法解析";
                    return null;
                }
                return map;
            }
            catch (Exception ex)
            {
                error = "读取安装状态失败: " + ex.Message;
                return null;
            }
        }

        private static bool ServiceExists(string serviceName)
        {
            try
            {
                using (ServiceController sc = new ServiceController(serviceName))
                {
                    ServiceControllerStatus unused = sc.Status;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool IsProcessRunning(string name)
        {
            try
            {
                Process[] processes = Process.GetProcessesByName(name);
                bool running = processes.Length > 0;
                foreach (Process p in processes) p.Dispose();
                return running;
            }
            catch
            {
                return false;
            }
        }

        private static string ReadString(Dictionary<string, object> map, string key)
        {
            object value;
            if (!map.TryGetValue(key, out value) || value == null) return "";
            return Convert.ToString(value);
        }

        private static bool ReadBool(Dictionary<string, object> map, string key)
        {
            object value;
            if (!map.TryGetValue(key, out value) || value == null) return false;
            try { return Convert.ToBoolean(value); } catch { return false; }
        }
    }
}
