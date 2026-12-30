using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace NUCFix.Installer
{
    internal static class Preflight
    {
        private const string VendorService = "UniwillService";
        private const string CoreService = "NUCFixCore";
        private const string DeviceId = @"ACPI\INOU0000\0";

        private static readonly string[] PayloadFiles =
        {
            "NUCFix.Core.exe",
            "NUCFix.Contracts.dll",
            "NUCFix.Ui.exe",
            "NUCFix.Osd.exe",
            "NUCFix.Tray.exe",
            "console-defaults.json",
            "NUCFix.Patcher.exe",
            "Mono.Cecil.dll"
        };

        public static string Run(InstallerOptions options)
        {
            StringBuilder notes = new StringBuilder();

            if (!IsAdministrator()) throw new InvalidOperationException("installer needs elevation");
            if (!Environment.Is64BitOperatingSystem) throw new InvalidOperationException("x64 Windows is required");

            int build = ReadWindowsBuild();
            if (build < 19041)
                throw new InvalidOperationException("Windows build " + build + " is older than 19041");
            notes.Append("windowsBuild=").Append(build).Append("; ");

            CheckPaths(options);
            CheckPendingReboot();
            CheckDevice(notes);
            CheckVendorService(options, notes, true);
            CheckPayload(options, notes);
            CheckExisting(options);

            if (ProcessControl.IsRunning("NucSoftwareStudio"))
                throw new InvalidOperationException("the old NucSoftwareStudio console is running; close it first");

            StartupBackup startup = RegistryStartup.Capture();
            notes.Append("nssRun=").Append(startup.RunPresent ? "present" : "absent").Append("; ");

            NssTaskBackup task = NssStartupTask.Detect();
            string taskState = !task.PackageInstalled
                ? "absent"
                : (!task.Found ? "missing-state" : NssStartupTask.StateText(task.State, task.StatePresent));
            notes.Append("nssTask=").Append(taskState).Append("; ");
            if (task.PackageInstalled && task.Found && task.StatePresent && task.State == 4)
                throw new InvalidOperationException("NSS startup task is enabled by policy; disable it in Windows settings");

            notes.Append(NssPackage.Describe(NssPackage.Detect()));
            CheckSecureBoot(notes);
            return notes.ToString();
        }

        public static string RunForUpgrade(InstallerOptions options, InstallerState state)
        {
            StringBuilder notes = new StringBuilder();

            if (!IsAdministrator()) throw new InvalidOperationException("installer needs elevation");
            if (!Environment.Is64BitOperatingSystem) throw new InvalidOperationException("x64 Windows is required");

            int build = ReadWindowsBuild();
            if (build < 19041)
                throw new InvalidOperationException("Windows build " + build + " is older than 19041");
            notes.Append("windowsBuild=").Append(build).Append("; ");

            CheckPaths(options);
            CheckPendingReboot();
            CheckDevice(notes);
            CheckVendorService(options, notes, false);
            CheckPayload(options, notes);

            if (ProcessControl.IsRunning("NucSoftwareStudio"))
                throw new InvalidOperationException("the old NucSoftwareStudio console is running; close it first");

            if (state == null || string.IsNullOrEmpty(state.ManifestPath) || !File.Exists(state.ManifestPath))
                throw new FileNotFoundException("backup manifest is missing; cannot upgrade safely without T0 baseline",
                    state == null ? "" : state.ManifestPath);

            notes.Append("manifest=present; ");
            return notes.ToString();
        }

        private static int ReadWindowsBuild()
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                if (key == null) throw new InvalidOperationException("Windows version key is missing");
                string text = Convert.ToString(key.GetValue("CurrentBuildNumber", null));
                int build;
                if (!int.TryParse(text, out build) || build <= 0)
                    throw new InvalidOperationException("Windows build number is invalid: " + text);
                return build;
            }
        }

        private static void CheckPaths(InstallerOptions options)
        {
            string install = Path.GetFullPath(options.InstallDir);
            string programFiles = Path.GetFullPath(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)).TrimEnd('\\') + "\\";
            if (!install.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("install directory must be under Program Files: " + install);

            string backup = Path.GetFullPath(options.BackupRoot);
            string backupRoot = Path.GetFullPath(
                Path.Combine(InstallerOptions.CommonData, "NUCFix")).TrimEnd('\\') + "\\";
            if (!backup.StartsWith(backupRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("backup root must be under ProgramData\\NUCFix: " + backup);

            if (!string.Equals(Path.GetFullPath(options.StatePath),
                Path.GetFullPath(InstallerOptions.DefaultStatePath), StringComparison.OrdinalIgnoreCase))
            {
                // A custom state path is allowed for tests, but it must not point at system files.
                if (!Path.GetFullPath(options.StatePath).StartsWith(backupRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("state path is outside ProgramData\\NUCFix: " + options.StatePath);
            }
        }

        private static void CheckPendingReboot()
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
            {
                if (key != null) throw new InvalidOperationException("a Windows update is waiting for a reboot");
            }
        }

        private sealed class DeviceInfo
        {
            public bool Found;
            public string Status = "";
            public string Name = "";
        }

        private static DeviceInfo ReadDevice()
        {
            DeviceInfo info = new DeviceInfo();
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                "SELECT DeviceID, Status, Name FROM Win32_PnPEntity"))
            using (ManagementObjectCollection results = searcher.Get())
            {
                foreach (ManagementObject item in results)
                {
                    using (item)
                    {
                        object id = item["DeviceID"];
                        if (id == null || !string.Equals(Convert.ToString(id), DeviceId,
                            StringComparison.OrdinalIgnoreCase)) continue;
                        info.Found = true;
                        info.Status = Convert.ToString(item["Status"]);
                        info.Name = Convert.ToString(item["Name"]);
                        break;
                    }
                }
            }
            return info;
        }

        public static void RequireDeviceOk()
        {
            DeviceInfo info = ReadDevice();
            if (!info.Found) throw new InvalidOperationException("device not found: " + DeviceId);
            if (!string.Equals(info.Status, "OK", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("device is not OK: " + info.Status);
        }

        private static void CheckDevice(StringBuilder notes)
        {
            RequireDeviceOk();
            DeviceInfo info = ReadDevice();
            notes.Append("device=").Append(info.Name).Append("; ");
        }

        private static void CheckVendorService(InstallerOptions options, StringBuilder notes, bool requireOriginalHash)
        {
            if (!ServiceControl.Exists(VendorService))
                throw new InvalidOperationException("UniwillService is not registered");

            string state = ServiceControl.QueryState(VendorService);
            notes.Append("service=").Append(state).Append("; ");

            string expected = Path.Combine(Environment.SystemDirectory,
                "UniwillService", "UniwillService.exe");
            string imagePath = ReadServiceImagePath();
            if (string.IsNullOrEmpty(imagePath))
                throw new InvalidOperationException("UniwillService ImagePath is missing");

            string normalized = NormalizeImagePath(imagePath);
            if (!string.Equals(normalized, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("UniwillService path mismatch: " + normalized);
            if (!File.Exists(expected)) throw new FileNotFoundException("service binary not found", expected);

            string driverVersion = ReadExtensionDriverVersion();
            if (!string.Equals(driverVersion, "1.0.3.11", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("extension driver version is not 1.0.3.11: " + driverVersion);
            string binaryVersion = FileVersionInfo.GetVersionInfo(expected).FileVersion;

            PatchSpecFile spec = PatcherRunner.LoadSpec(options.SpecPath);
            if (!string.Equals(spec.Version, "1.0.3.11", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("patch spec version is not 1.0.3.11: " + spec.Version);
            if (requireOriginalHash)
            {
                string hash = Hashing.Sha256(expected);
                if (!Hashing.Equals(hash, spec.OriginalSha256))
                    throw new InvalidOperationException("service binary is not the original: " + hash);
            }

            notes.Append("driver=").Append(driverVersion).Append("; binary=").Append(binaryVersion).Append("; ");
        }

        private static string ReadExtensionDriverVersion()
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "UniwillService", "UniwillService", "UniwillService.inf");
            if (!File.Exists(path))
                throw new FileNotFoundException("extension INF not found", path);

            foreach (string line in File.ReadAllLines(path))
            {
                string text = line.Trim();
                if (!text.StartsWith("DriverVer", StringComparison.OrdinalIgnoreCase)) continue;
                int comma = text.IndexOf(',');
                if (comma < 0 || comma + 1 >= text.Length) continue;
                return text.Substring(comma + 1).Trim();
            }
            throw new InvalidOperationException("extension INF has no DriverVer");
        }

        private static string ReadServiceImagePath()
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\UniwillService"))
            {
                if (key == null) return null;
                return Convert.ToString(key.GetValue("ImagePath", null));
            }
        }

        private static string NormalizeImagePath(string path)
        {
            string text = path.Trim();
            if (text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"')
                text = text.Substring(1, text.Length - 2);
            text = Environment.ExpandEnvironmentVariables(text);
            if (text.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
                text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    text.Substring(@"\SystemRoot\".Length));
            return Path.GetFullPath(text);
        }

        private static void CheckPayload(InstallerOptions options, StringBuilder notes)
        {
            if (!Directory.Exists(options.PayloadDir))
                throw new DirectoryNotFoundException("payload directory not found: " + options.PayloadDir);

            foreach (string file in PayloadFiles)
            {
                string path = options.PayloadFile(file);
                if (!File.Exists(path)) throw new FileNotFoundException("payload file missing", path);
            }

            if (!File.Exists(options.SpecPath))
                throw new FileNotFoundException("patch spec missing", options.SpecPath);

            if (!string.IsNullOrEmpty(options.UninstallerSource) && !File.Exists(options.UninstallerSource))
                throw new FileNotFoundException("uninstaller source missing", options.UninstallerSource);

            PatcherRunner.RequirePatcher(options.PayloadDir);
            PatchSpecFile spec = PatcherRunner.LoadSpec(options.SpecPath);
            if (string.IsNullOrEmpty(spec.Version) || spec.ExpectedSites <= 0)
                throw new InvalidOperationException("patch spec is incomplete");
            notes.Append("spec=").Append(spec.Version).Append("; ");
        }

        private static void CheckExisting(InstallerOptions options)
        {
            if (ServiceControl.Exists(CoreService))
                throw new InvalidOperationException("NUCFixCore is already installed; uninstall it first");
            if (Directory.Exists(options.InstallDir))
                throw new InvalidOperationException("install directory already exists: " + options.InstallDir);
            if (File.Exists(options.StatePath))
                throw new InvalidOperationException("installer state already exists: " + options.StatePath);
        }

        private static void CheckSecureBoot(StringBuilder notes)
        {
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
            {
                object value = key == null ? null : key.GetValue("UEFISecureBootEnabled");
                notes.Append("secureBoot=").Append(value == null ? "unknown" : Convert.ToString(value)).Append("; ");
            }
        }

        public static bool IsAdministrator()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }
    }
}
