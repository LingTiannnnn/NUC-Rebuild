using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace NUCFix.Setup
{
    internal enum SetupAction
    {
        Install,
        Upgrade,
        Uninstall,
        Rollback
    }

    internal sealed class SetupRunResult
    {
        public int ExitCode;
        public string LastErrorLine = "";
        public bool Degraded;
        public bool RolledBack;
    }

    internal static class SetupRunner
    {
        public static bool MapStage(SetupAction action, string stage, out string label, out int percent)
        {
            label = "";
            percent = 0;
            if (string.IsNullOrEmpty(stage)) return false;

            bool isUpgrade = action == SetupAction.Upgrade;
            if (stage == "upgrade-uninstall")
            {
                label = "正在准备卸载旧版本...";
                percent = 5;
                return true;
            }
            if (stage == "uninstall-stop")
            {
                label = "正在停止旧服务与进程...";
                percent = isUpgrade ? 15 : 20;
                return true;
            }
            if (stage == "uninstall-restore")
            {
                label = "正在还原原厂驱动服务...";
                percent = isUpgrade ? 28 : 50;
                return true;
            }
            if (stage == "uninstall-cleanup")
            {
                label = "正在清理程序文件与注册表项...";
                percent = isUpgrade ? 38 : 75;
                return true;
            }
            if (stage == "uninstall-verify")
            {
                label = "正在校验卸载后系统基线...";
                percent = isUpgrade ? 44 : 92;
                return true;
            }
            if (stage == "upgrade-install")
            {
                label = "旧版本已移除，准备安装新版本...";
                percent = 48;
                return true;
            }

            if (stage == "preflight")
            {
                label = "正在检查系统环境与驱动版本...";
                percent = isUpgrade ? 52 : 10;
                return true;
            }
            if (stage == "snapshot")
            {
                label = "正在创建原厂基线快照...";
                percent = isUpgrade ? 58 : 20;
                return true;
            }
            if (stage == "vendor-stopped")
            {
                label = "正在停止原厂服务...";
                percent = isUpgrade ? 63 : 30;
                return true;
            }
            if (stage == "patched")
            {
                label = "正在应用驱动服务补丁...";
                percent = isUpgrade ? 70 : 44;
                return true;
            }
            if (stage == "files")
            {
                label = "正在部署程序文件与卸载入口...";
                percent = isUpgrade ? 76 : 56;
                return true;
            }
            if (stage == "service")
            {
                label = "正在注册后台控制服务...";
                percent = isUpgrade ? 81 : 66;
                return true;
            }
            if (stage == "startup")
            {
                label = "正在接管原厂自启动项...";
                percent = isUpgrade ? 85 : 74;
                return true;
            }
            if (stage == "vendor-started")
            {
                label = "正在启动修补后的驱动服务...";
                percent = isUpgrade ? 89 : 82;
                return true;
            }
            if (stage == "core-started")
            {
                label = "正在启动后台控制服务...";
                percent = isUpgrade ? 93 : 89;
                return true;
            }
            if (stage == "verified")
            {
                label = "正在执行安装后健康校验...";
                percent = isUpgrade ? 97 : 95;
                return true;
            }
            if (stage == "installed")
            {
                label = "安装完成";
                percent = 100;
                return true;
            }
            return false;
        }

        public static string ExtractStageToken(string line)
        {
            if (string.IsNullOrEmpty(line)) return "";
            int idx = line.IndexOf("stage=", StringComparison.Ordinal);
            if (idx < 0) return "";
            int start = idx + 6;
            int end = start;
            while (end < line.Length && !char.IsWhiteSpace(line[end]) && line[end] != ';')
                end++;
            if (end <= start) return "";
            return line.Substring(start, end - start);
        }

        public static string BuildArguments(SetupAction action, string payloadDir, string selfExePath, bool keepConfig)
        {
            string payload = Path.GetFullPath(payloadDir).TrimEnd('\\');
            string selfExe = string.IsNullOrEmpty(selfExePath) ? "" : Path.GetFullPath(selfExePath).TrimEnd('\\');

            if (action == SetupAction.Install)
                return "install --payload \"" + payload + "\" --uninstaller \"" + selfExe + "\" --no-start-ui";
            if (action == SetupAction.Upgrade)
                return "upgrade --payload \"" + payload + "\" --uninstaller \"" + selfExe + "\" --no-start-ui "
                    + (keepConfig ? "--keep-config" : "--clear-config");
            if (action == SetupAction.Uninstall)
                return "uninstall --payload \"" + payload + "\"";
            return "rollback --payload \"" + payload + "\"";
        }

        public static void RunAsync(SetupAction action, string selfExePath, bool keepConfig,
            Action<string> onLog, Action<string, int> onProgress, Action<SetupRunResult> onComplete)
        {
            Thread worker = new Thread(delegate()
            {
                SetupRunResult result = new SetupRunResult();
                string payloadDir = null;
                try
                {
                    bool uninstallOnly = action == SetupAction.Uninstall || action == SetupAction.Rollback;
                    onProgress("正在解压安装载荷...", 4);
                    payloadDir = PayloadExtractor.ExtractToTemp(uninstallOnly);
                    onLog("已解压临时载荷: " + payloadDir);

                    string installerExe = Path.Combine(payloadDir, "NUCFix.Installer.exe");
                    string arguments = BuildArguments(action, payloadDir, selfExePath, keepConfig);
                    onLog("执行: NUCFix.Installer.exe " + arguments);

                    ProcessStartInfo info = new ProcessStartInfo(installerExe, arguments);
                    info.UseShellExecute = false;
                    info.CreateNoWindow = true;
                    info.RedirectStandardOutput = true;
                    info.RedirectStandardError = true;
                    info.StandardOutputEncoding = new UTF8Encoding(false);
                    info.StandardErrorEncoding = new UTF8Encoding(false);
                    info.WorkingDirectory = payloadDir;

                    object sync = new object();
                    using (Process process = new Process())
                    {
                        process.StartInfo = info;
                        DataReceivedEventHandler handler = delegate(object sender, DataReceivedEventArgs e)
                        {
                            if (string.IsNullOrEmpty(e.Data)) return;
                            string line = e.Data;
                            lock (sync)
                            {
                                string stage = ExtractStageToken(line);
                                string label;
                                int percent;
                                if (MapStage(action, stage, out label, out percent))
                                    onProgress(label, percent);

                                if (line.IndexOf("DEGRADED", StringComparison.OrdinalIgnoreCase) >= 0)
                                    result.Degraded = true;
                                if (line.IndexOf("rollback complete", StringComparison.OrdinalIgnoreCase) >= 0)
                                    result.RolledBack = true;
                                if (line.IndexOf("failed:", StringComparison.OrdinalIgnoreCase) >= 0
                                    || line.IndexOf("refused:", StringComparison.OrdinalIgnoreCase) >= 0
                                    || line.IndexOf("aborted:", StringComparison.OrdinalIgnoreCase) >= 0
                                    || line.IndexOf("unhandled:", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    result.LastErrorLine = line;
                                }
                            }
                            onLog(line);
                        };
                        process.OutputDataReceived += handler;
                        process.ErrorDataReceived += handler;

                        process.Start();
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                        process.WaitForExit();
                        result.ExitCode = process.ExitCode;
                    }
                }
                catch (Exception ex)
                {
                    result.ExitCode = 1;
                    result.LastErrorLine = ex.GetType().Name + ": " + ex.Message;
                    onLog("执行异常: " + result.LastErrorLine);
                }
                finally
                {
                    PayloadExtractor.TryDeleteDirectory(payloadDir);
                }

                onComplete(result);
            });
            worker.IsBackground = true;
            worker.Start();
        }
    }
}
