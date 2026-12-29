using System;
using System.IO;

namespace NUCFix.Installer
{
    internal static class InstallerLog
    {
        private const long MaxBytes = 1L * 1024 * 1024;
        private const int Backups = LogStore.DefaultBackups;

        // Every install, uninstall and rollback process starts with a fresh installer.log: the
        // previous file becomes bak1, older generations shift down, and only the newest three
        // are kept. Dry runs, usage errors, status and selftest never reach this, so checks
        // cannot evict run history.
        public static void RotateForNewRun()
        {
            try
            {
                string path = Path.Combine(InstallerOptions.CommonData, "NUCFix", "logs", "installer.log");
                LogStore.RotateForNewRun(path, Backups);
            }
            catch
            {
            }
        }

        public static void Write(string message)
        {
            string line = LogStore.FormatTimestamp(DateTime.Now) + " " + message;
            Console.WriteLine(line);
            try
            {
                string directory = Path.Combine(InstallerOptions.CommonData, "NUCFix", "logs");
                LogStore.AppendLine(directory, "installer.log", line, MaxBytes, Backups, null);
            }
            catch
            {
            }
        }
    }
}
