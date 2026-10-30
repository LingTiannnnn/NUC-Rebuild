using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace NUCFix.Installer
{
    internal sealed class InstallerState
    {
        public int Schema { get; set; }
        public string Stage { get; set; }
        public string InstallDir { get; set; }
        public string BackupDir { get; set; }
        public string ManifestPath { get; set; }
        public string PatchedSha256 { get; set; }
        public string BackupPath { get; set; }
        public string BackupSha256 { get; set; }
        public bool Degraded { get; set; }
        public string DegradedReason { get; set; }
        public string VendorPid { get; set; }
        public bool VendorWasRunning { get; set; }
        public bool NssRunPresent { get; set; }
        public string NssRunValue { get; set; }
        public int NssRunKind { get; set; }
        public bool NssApprovedPresent { get; set; }
        public string NssApprovedHex { get; set; }
        public bool NssTaskPackageInstalled { get; set; }
        public bool NssTaskFound { get; set; }
        public string NssTaskFamily { get; set; }
        public bool NssTaskStatePresent { get; set; }
        public int NssTaskState { get; set; }
        public bool NssTaskCreated { get; set; }
        public bool ShortcutCreated { get; set; }
        public string ShortcutPath { get; set; }
        public string StartedUtc { get; set; }
        public string FinishedUtc { get; set; }
        public string LastError { get; set; }

        public InstallerState()
        {
            Schema = 1;
            Stage = "";
            InstallDir = "";
            BackupDir = "";
            ManifestPath = "";
            PatchedSha256 = "";
            BackupPath = "";
            BackupSha256 = "";
            DegradedReason = "";
            VendorPid = "";
            NssRunValue = "";
            NssRunKind = 1;
            NssApprovedHex = "";
            NssTaskFamily = "";
            ShortcutPath = "";
            StartedUtc = "";
            FinishedUtc = "";
            LastError = "";
        }
    }

    internal static class InstallStateStore
    {
        public static InstallerState Load(string path, out string error)
        {
            error = "";
            if (!File.Exists(path)) return null;

            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                InstallerState state = new JavaScriptSerializer().Deserialize<InstallerState>(text);
                if (state == null) throw new InvalidDataException("root is null");
                if (state.Schema != 1)
                {
                    error = "unsupported installer state schema: " + state.Schema;
                    return null;
                }
                return state;
            }
            catch (Exception ex)
            {
                error = "installer state is invalid: " + ex.GetType().Name;
                return null;
            }
        }

        public static bool Save(string path, InstallerState state, out string error)
        {
            error = "";
            string temp = path + ".tmp";
            try
            {
                string json = new JavaScriptSerializer().Serialize(state);
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                using (FileStream stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }

                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(temp, path, null, true);
                    }
                    catch (IOException)
                    {
                        File.Delete(path);
                        File.Move(temp, path);
                    }
                }
                else
                {
                    File.Move(temp, path);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name;
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                return false;
            }
        }

        public static void Delete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
