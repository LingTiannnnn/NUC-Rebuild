using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace NUCFix.Core
{
    internal sealed class ConsoleProcessDidNotExitException : Exception
    {
        public ConsoleProcessDidNotExitException() : base("console process did not exit") { }
    }

    internal sealed class VendorConsoleRenameException : Exception
    {
        public VendorConsoleRenameException(string reason) : base(reason) { }
    }

    /// 厂商色彩组件的开关面：只改目录项名，绝不写字节，也不接受任何外部路径。
    /// 启用方向只改名——厂商服务要等下次启动或会话切换才会把它拉进用户会话。
    internal static class VendorConsole
    {
        private const int KillBudgetMs = 2000;
        private const int PollMs = 100;
        private static readonly string ProcessName =
            Path.GetFileNameWithoutExtension(ConsoleComponent.EnabledName);

        public static bool Running
        {
            get { return CountMatching() > 0; }
        }

        public static void Apply(bool enabled)
        {
            if (enabled)
            {
                Enable();
            }
            else
            {
                Block();
            }
        }

        private static void Enable()
        {
            if (!ConsoleComponent.EnabledPresent || ConsoleComponent.BlockedPresent)
            {
                string error;
                if (!ConsoleComponent.Enable(out error)) throw new VendorConsoleRenameException(error);
            }
            if (!ConsoleComponent.EnabledPresent || ConsoleComponent.BlockedPresent)
            {
                throw new VendorConsoleRenameException("rename did not land");
            }
        }

        private static void Block()
        {
            if (ConsoleComponent.EnabledPresent || !ConsoleComponent.BlockedPresent)
            {
                string error;
                if (!ConsoleComponent.Block(out error)) throw new VendorConsoleRenameException(error);
            }
            StopMatching();
            if (!ConsoleComponent.BlockedPresent || ConsoleComponent.EnabledPresent)
            {
                throw new VendorConsoleRenameException("rename did not land");
            }
            if (Running) throw new ConsoleProcessDidNotExitException();
        }

        private static void StopMatching()
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(KillBudgetMs);
            foreach (Process process in Process.GetProcessesByName(ProcessName))
            {
                try
                {
                    if (!Matches(process)) continue;
                    if (!process.HasExited) process.Kill();
                    int remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                    if (remaining > 0) process.WaitForExit(remaining);
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                finally { process.Dispose(); }
            }

            while (DateTime.UtcNow < deadline)
            {
                if (!Running) return;
                Thread.Sleep(PollMs);
            }
        }

        private static int CountMatching()
        {
            int count = 0;
            foreach (Process process in Process.GetProcessesByName(ProcessName))
            {
                try
                {
                    if (Matches(process)) count++;
                }
                finally { process.Dispose(); }
            }
            return count;
        }

        /// 按映像路径筛选，不只按进程名：同名但不在厂商目录里的进程一律不碰。
        /// 读不到映像路径就不算匹配，宁可漏杀也不误杀。
        private static bool Matches(Process process)
        {
            try
            {
                return string.Equals(process.MainModule.FileName, ConsoleComponent.EnabledPath,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }
    }
}