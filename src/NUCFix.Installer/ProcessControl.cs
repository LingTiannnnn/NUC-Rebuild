using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NUCFix.Installer
{
    internal sealed class ProcessResult
    {
        public int ExitCode;
        public string Output;
    }

    internal static class ProcessControl
    {
        public static bool IsRunning(string name)
        {
            Process[] processes = Process.GetProcessesByName(name);
            bool running = processes.Length > 0;
            foreach (Process process in processes) process.Dispose();
            return running;
        }

        public static int Count(string name)
        {
            Process[] processes = Process.GetProcessesByName(name);
            int count = processes.Length;
            foreach (Process process in processes) process.Dispose();
            return count;
        }

        public static void StopByName(string name, int timeoutMs)
        {
            foreach (Process process in Process.GetProcessesByName(name))
            {
                try
                {
                    if (!process.HasExited) process.Kill();
                    process.WaitForExit(timeoutMs);
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
                finally
                {
                    process.Dispose();
                }
            }

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (!IsRunning(name)) return;
                Thread.Sleep(200);
            }
            throw new TimeoutException("process did not exit: " + name);
        }

        public static void WaitForExit(string name, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (!IsRunning(name)) return;
                Thread.Sleep(200);
            }
            throw new TimeoutException("process did not exit: " + name);
        }

        public static ProcessResult Run(string executable, string arguments, int timeoutMs)
        {
            ProcessStartInfo info = new ProcessStartInfo(executable, arguments);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = new UTF8Encoding(false);
            info.StandardErrorEncoding = new UTF8Encoding(false);

            using (Process process = new Process())
            {
                process.StartInfo = info;
                process.Start();
                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(timeoutMs))
                {
                    try { process.Kill(); } catch { }
                    throw new TimeoutException("process timed out: " + executable);
                }
                Task.WaitAll(stdout, stderr);

                ProcessResult result = new ProcessResult();
                result.ExitCode = process.ExitCode;
                result.Output = stdout.Result;
                if (!string.IsNullOrEmpty(stderr.Result))
                    result.Output += (result.Output.Length == 0 ? "" : Environment.NewLine) + stderr.Result;
                return result;
            }
        }

        public static void StartViaExplorer(string path)
        {
            // Launch through the interactive shell so the UI does not inherit the elevated
            // installer token.
            ProcessStartInfo info = new ProcessStartInfo("explorer.exe", "\"" + path + "\"");
            info.UseShellExecute = true;
            Process.Start(info);
        }
    }
}
