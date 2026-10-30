using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace NUCFix.Installer
{
    internal sealed class PatchSpecFile
    {
        public string Version { get; set; }
        public string OriginalSha256 { get; set; }
        public int ExpectedSites { get; set; }
    }

    internal static class PatcherRunner
    {
        public static string PatcherPath(string payloadDir)
        {
            return Path.Combine(payloadDir, "NUCFix.Patcher.exe");
        }

        public static void RequirePatcher(string payloadDir)
        {
            string path = PatcherPath(payloadDir);
            if (!File.Exists(path)) throw new FileNotFoundException("patcher not found", path);
            string cecil = Path.Combine(payloadDir, "Mono.Cecil.dll");
            if (!File.Exists(cecil)) throw new FileNotFoundException("Mono.Cecil.dll not found", cecil);
        }

        public static PatchSpecFile LoadSpec(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("patch spec not found", path);
            PatchSpecFile spec = new JavaScriptSerializer().Deserialize<PatchSpecFile>(
                File.ReadAllText(path, Encoding.UTF8));
            if (spec == null || string.IsNullOrEmpty(spec.OriginalSha256))
                throw new InvalidDataException("patch spec is invalid");
            return spec;
        }

        public static ProcessResult Snapshot(string payloadDir, string backupDir, int timeoutMs)
        {
            return ProcessControl.Run(PatcherPath(payloadDir),
                "snapshot --out \"" + backupDir + "\"", timeoutMs);
        }

        public static ProcessResult Patch(string payloadDir, string live, string staged, string spec, int timeoutMs)
        {
            return ProcessControl.Run(PatcherPath(payloadDir),
                "patch --in \"" + live + "\" --to \"" + staged + "\" --spec \"" + spec + "\"", timeoutMs);
        }

        public static ProcessResult Restore(string payloadDir, string manifest, int timeoutMs)
        {
            return ProcessControl.Run(PatcherPath(payloadDir),
                "restore --manifest \"" + manifest + "\"", timeoutMs);
        }

        public static ProcessResult RestoreDegraded(string payloadDir, string manifest, string target,
            string originalSha256, int timeoutMs)
        {
            StringBuilder arguments = new StringBuilder("restore --degraded");
            if (!string.IsNullOrEmpty(manifest) && File.Exists(manifest))
            {
                arguments.Append(" --manifest \"").Append(manifest).Append("\"");
            }
            arguments.Append(" --target \"").Append(target).Append("\"");
            arguments.Append(" --original-sha256 ").Append(originalSha256);
            return ProcessControl.Run(PatcherPath(payloadDir), arguments.ToString(), timeoutMs);
        }

        public static ProcessResult Place(string payloadDir, string staged, string target, string spec, int timeoutMs)
        {
            return ProcessControl.Run(PatcherPath(payloadDir),
                "place --in \"" + staged + "\" --to \"" + target + "\" --spec \"" + spec + "\"", timeoutMs);
        }

        public static ProcessResult Verify(string payloadDir, string manifest, int timeoutMs)
        {
            return ProcessControl.Run(PatcherPath(payloadDir),
                "verify --manifest \"" + manifest + "\"", timeoutMs);
        }
    }
}
