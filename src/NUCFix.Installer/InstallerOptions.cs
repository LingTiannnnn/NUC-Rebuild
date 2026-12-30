using System;
using System.IO;

namespace NUCFix.Installer
{
    internal sealed class InstallerOptions
    {
        public string Command = "";
        public string PayloadDir = "";
        public string InstallDir = "";
        public string StatePath = "";
        public string BackupRoot = "";
        public string SpecPath = "";
        public string FailAt = "";
        public string UninstallerSource = "";
        public bool StartUi = true;
        public bool DryRun;
        public bool KeepConfig;
        public bool Relocated;
        public int ParentPid;

        public static string CommonData
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); }
        }

        public static string DefaultStatePath
        {
            get { return Path.Combine(CommonData, "NUCFix", "installer-state.json"); }
        }

        public static string DefaultBackupRoot
        {
            get { return Path.Combine(CommonData, "NUCFix", "backups"); }
        }

        public static string DefaultInstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NUCFix"); }
        }

        public string PayloadFile(string name)
        {
            return Path.Combine(PayloadDir, name);
        }
    }
}
