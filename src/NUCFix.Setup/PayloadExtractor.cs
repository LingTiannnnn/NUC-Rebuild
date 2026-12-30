using System;
using System.IO;
using System.Reflection;

namespace NUCFix.Setup
{
    internal static class PayloadExtractor
    {
        public const string ResourcePrefix = "NUCFix.Setup.Payload.";

        public static readonly string[] FullPayloadFiles =
        {
            "NUCFix.Installer.exe",
            "NUCFix.Core.exe",
            "NUCFix.Contracts.dll",
            "NUCFix.Ui.exe",
            "NUCFix.Osd.exe",
            "NUCFix.Tray.exe",
            "console-defaults.json",
            "NUCFix.Patcher.exe",
            "Mono.Cecil.dll",
            "uniwillservice-1.0.3.11.json"
        };

        public static readonly string[] UninstallPayloadFiles =
        {
            "NUCFix.Installer.exe",
            "NUCFix.Patcher.exe",
            "Mono.Cecil.dll",
            "uniwillservice-1.0.3.11.json"
        };

        public static bool VerifyEmbeddedResources(out string error)
        {
            error = "";
            Assembly assembly = Assembly.GetExecutingAssembly();
            foreach (string name in FullPayloadFiles)
            {
                string resourceName = ResourcePrefix + name;
                using (Stream stream = assembly.GetManifestResourceStream(resourceName))
                {
                    if (stream == null)
                    {
                        error = "missing embedded resource: " + resourceName;
                        return false;
                    }
                    if (stream.Length <= 0)
                    {
                        error = "empty embedded resource: " + resourceName;
                        return false;
                    }
                }
            }
            return true;
        }

        public static string ExtractToTemp(bool uninstallOnly)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "NUCFix.Setup." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            string[] files = uninstallOnly ? UninstallPayloadFiles : FullPayloadFiles;
            Assembly assembly = Assembly.GetExecutingAssembly();
            byte[] buffer = new byte[65536];

            try
            {
                foreach (string name in files)
                {
                    string resourceName = ResourcePrefix + name;
                    string targetPath = Path.Combine(tempDir, name);
                    using (Stream source = assembly.GetManifestResourceStream(resourceName))
                    {
                        if (source == null)
                            throw new InvalidOperationException("missing embedded payload: " + name);
                        long expected = source.Length;
                        long written = 0;
                        using (FileStream target = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            int read;
                            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                target.Write(buffer, 0, read);
                                written += read;
                            }
                            target.Flush(true);
                        }
                        if (written != expected)
                            throw new IOException("payload byte count mismatch for " + name);
                    }
                }
                return tempDir;
            }
            catch
            {
                TryDeleteDirectory(tempDir);
                throw;
            }
        }

        public static void TryDeleteDirectory(string path)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            try { Directory.Delete(path, true); } catch { }
        }
    }
}
