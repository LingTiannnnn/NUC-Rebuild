using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NUCFix.Installer
{
    internal static class UiProbe
    {
        public static string Verify(string installDir, int timeoutMs)
        {
            string ui = Path.Combine(installDir, "NUCFix.Ui.exe");
            if (!File.Exists(ui)) throw new FileNotFoundException("ui not found", ui);

            string dump = Path.Combine(Path.GetTempPath(),
                "nucfix-install-ui-" + Guid.NewGuid().ToString("N") + ".json");

            Process process = null;
            try
            {
                ProcessStartInfo info = new ProcessStartInfo(ui,
                    "--dump-state \"" + dump + "\" --page control");
                info.UseShellExecute = false;
                info.WorkingDirectory = installDir;
                process = Process.Start(info);

                DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                string last = "dump not written";
                while (DateTime.UtcNow < deadline)
                {
                    if (process.HasExited)
                        throw new InvalidOperationException("ui exited early: " + process.ExitCode);

                    Dictionary<string, object> state = ReadDump(dump);
                    if (state != null)
                    {
                        string phase = GetString(state, "phase");
                        bool connected = GetBool(state, "connected");
                        if (phase == "watching" && connected)
                        {
                            if (GetString(state, "page") != "control")
                                throw new InvalidOperationException("ui did not stay on the control page");
                            if (GetInt(state, "tiles") != 6)
                                throw new InvalidOperationException("ui tile count is not 6");
                            if (GetInt(state, "catalogItems") != 24 || GetInt(state, "catalogTakenOver") != 13)
                                throw new InvalidOperationException("ui catalog is not 24/13");
                            return "phase=watching tiles=6 catalog=24/13";
                        }
                        last = "phase=" + phase + " connected=" + connected;
                    }
                    Thread.Sleep(200);
                }
                throw new TimeoutException("ui did not report a healthy dump: " + last);
            }
            finally
            {
                if (process != null)
                {
                    try
                    {
                        if (!process.HasExited)
                        {
                            process.CloseMainWindow();
                            if (!process.WaitForExit(5000))
                            {
                                process.Kill();
                                process.WaitForExit(3000);
                            }
                        }
                    }
                    catch
                    {
                        try { process.Kill(); } catch { }
                    }
                    process.Dispose();
                }
                try { if (File.Exists(dump)) File.Delete(dump); } catch { }
            }
        }

        private static Dictionary<string, object> ReadDump(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                return new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
            }
            catch
            {
                return null;
            }
        }

        private static string GetString(Dictionary<string, object> values, string key)
        {
            object value;
            if (values == null || !values.TryGetValue(key, out value) || value == null) return "";
            return Convert.ToString(value);
        }

        private static bool GetBool(Dictionary<string, object> values, string key)
        {
            object value;
            if (values == null || !values.TryGetValue(key, out value) || value == null) return false;
            try { return Convert.ToBoolean(value); } catch { return false; }
        }

        private static int GetInt(Dictionary<string, object> values, string key)
        {
            object value;
            if (values == null || !values.TryGetValue(key, out value) || value == null) return 0;
            try { return Convert.ToInt32(value); } catch { return 0; }
        }
    }
}
