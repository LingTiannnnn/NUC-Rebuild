using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace NUCFix.Installer
{
    internal static class InstallerLog
    {
        private const int Backups = 3;

        // Every install, uninstall and rollback process starts with a fresh installer.log: the
        // previous file becomes bak1, older generations shift down, and only the newest three
        // are kept. Dry runs, usage errors, status and selftest never reach this, so checks
        // cannot evict run history.
        public static void RotateForNewRun()
        {
            try
            {
                string path = Path.Combine(InstallerOptions.CommonData, "NUCFix", "logs", "installer.log");
                FileInfo info = new FileInfo(path);
                // An empty or missing file must not evict a real generation for nothing.
                if (!info.Exists || info.Length == 0) return;
                ShiftGenerations(path);
            }
            catch
            {
            }
        }

        public static void Write(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + message;
            Console.WriteLine(line);
            try
            {
                string directory = Path.Combine(InstallerOptions.CommonData, "NUCFix", "logs");
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "installer.log"), line + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        // Highest generation first, each step deleting its own target and failing alone: one
        // locked file must not block the rest of the chain.
        private static void ShiftGenerations(string path)
        {
            string prefix = path + ".bak";
            for (int i = Backups; i >= 1; i--)
            {
                try
                {
                    string from = i == 1 ? path : prefix + (i - 1);
                    if (!File.Exists(from)) continue;
                    string to = prefix + i;
                    if (File.Exists(to)) File.Delete(to);
                    File.Move(from, to);
                }
                catch
                {
                }
            }
        }
    }
}
