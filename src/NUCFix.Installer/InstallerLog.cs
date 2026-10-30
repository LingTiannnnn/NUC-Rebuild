using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace NUCFix.Installer
{
    internal static class InstallerLog
    {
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
    }
}
