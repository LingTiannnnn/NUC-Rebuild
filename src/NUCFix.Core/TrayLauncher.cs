using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace NUCFix.Core
{
    // Session 0 has no desktop, so the icon lives in a tiny per-user process that this
    // launcher starts into the active console session. A kill-on-close job ties the icon's
    // lifetime to this Core process.
    internal sealed class TrayLauncher : IDisposable
    {
        private const string TrayExeName = "NUCFix.Tray.exe";

        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x2000;
        private const uint ProcessSetQuota = 0x0100;
        private const uint ProcessTerminate = 0x0001;
        private const uint CreateUnicodeEnvironment = 0x00000400;
        private const uint MaximumAllowed = 0x02000000;

        private const int WtsUserName = 5;
        private const int WtsConnectState = 8;
        private const int WtsActive = 0;

        private const int SecurityImpersonation = 2;
        private const int TokenPrimary = 1;
        private const int TickIntervalSeconds = 5;
        private const int FailureCooldownSeconds = 5;

        private readonly Logger _log;
        private readonly string _exePath;
        private readonly string _trayPipeName;
        private readonly object _gate = new object();
        private readonly Dictionary<int, int> _pids = new Dictionary<int, int>();
        private readonly HashSet<int> _pending = new HashSet<int>();
        private readonly HashSet<int> _recheck = new HashSet<int>();
        private readonly Dictionary<int, DateTime> _failedAt = new Dictionary<int, DateTime>();
        private DateTime _lastTickUtc = DateTime.MinValue;
        private IntPtr _job;
        private bool _missingLogged;
        private bool _disposed;

        public TrayLauncher(Logger log, string trayPipeName)
        {
            _log = log;
            _trayPipeName = trayPipeName ?? "";
            _exePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, TrayExeName);

            _job = NativeMethods.CreateJobObject(IntPtr.Zero, null);
            if (_job == IntPtr.Zero)
            {
                _log.Write("tray: job create failed error=" + Marshal.GetLastWin32Error());
                return;
            }

            JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
            int length = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(info, buffer, false);
                if (!NativeMethods.SetInformationJobObject(_job,
                        JobObjectExtendedLimitInformation, buffer, (uint)length))
                {
                    _log.Write("tray: job limit failed error=" + Marshal.GetLastWin32Error());
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public void StartFromCurrentContext()
        {
            if (Environment.UserInteractive)
            {
                DirectLaunch(Process.GetCurrentProcess().SessionId);
                return;
            }
            Ensure(unchecked((int)NativeMethods.WTSGetActiveConsoleSessionId()));
        }

        public void Ensure(int sessionId)
        {
            Ensure(sessionId, false);
        }

        public void Ensure(int sessionId, bool force)
        {
            if (sessionId <= 0) return;

            lock (_gate)
            {
                if (_disposed) return;

                int pid;
                if (_pids.TryGetValue(sessionId, out pid) && IsAlive(pid)) return;
                if (_pending.Contains(sessionId))
                {
                    if (force) _recheck.Add(sessionId);
                    return;
                }

                DateTime failedAt;
                bool hasFailure = _failedAt.TryGetValue(sessionId, out failedAt);
                if (ShouldSkipForCooldown(force, hasFailure, failedAt, DateTime.UtcNow)) return;

                _failedAt.Remove(sessionId);
                _recheck.Remove(sessionId);
                _pending.Add(sessionId);
            }

            ThreadPool.QueueUserWorkItem(delegate { LaunchWithRetry(sessionId); });
        }

        public void Tick()
        {
            if (Environment.UserInteractive) return;

            DateTime now = DateTime.UtcNow;
            lock (_gate)
            {
                if (_disposed) return;
                if (_lastTickUtc != DateTime.MinValue
                    && (now - _lastTickUtc).TotalSeconds < TickIntervalSeconds)
                {
                    return;
                }
                _lastTickUtc = now;
            }

            int sessionId = unchecked((int)NativeMethods.WTSGetActiveConsoleSessionId());
            if (sessionId <= 0) return;

            lock (_gate)
            {
                if (_disposed) return;
                int pid;
                if (_pids.TryGetValue(sessionId, out pid) && IsAlive(pid)) return;
                if (_pending.Contains(sessionId)) return;
            }

            if (!HasActiveInteractiveUser(sessionId)) return;
            Ensure(sessionId, false);
        }

        internal static bool ShouldSkipForCooldown(
            bool force, bool hasFailure, DateTime failedAtUtc, DateTime nowUtc)
        {
            if (force || !hasFailure) return false;
            return (nowUtc - failedAtUtc).TotalSeconds < FailureCooldownSeconds;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }

            IntPtr job = _job;
            _job = IntPtr.Zero;
            if (job != IntPtr.Zero) NativeMethods.CloseHandle(job);
        }

        // One source for both launch paths: console and service must hand the tray the same
        // pipe name, or the panel would silently show unknown values in service mode.
        internal static string BuildArguments(string trayPipeName)
        {
            return "--tray-pipe \"" + (trayPipeName ?? "") + "\"";
        }

        internal static string BuildCommandLine(string exePath, string trayPipeName)
        {
            return "\"" + exePath + "\" " + BuildArguments(trayPipeName);
        }

        private void DirectLaunch(int sessionId)
        {
            if (!File.Exists(_exePath))
            {
                LogMissing();
                return;
            }

            try
            {
                ProcessStartInfo info = new ProcessStartInfo(_exePath);
                info.UseShellExecute = false;
                info.Arguments = BuildArguments(_trayPipeName);
                info.WorkingDirectory = Path.GetDirectoryName(_exePath);
                info.CreateNoWindow = true;
                using (Process process = Process.Start(info))
                {
                    if (process == null)
                    {
                        _log.Write("tray: Process.Start returned null");
                        return;
                    }
                    AssignToJob(process.Id);
                    lock (_gate) _pids[sessionId] = process.Id;
                    _log.Write("tray: started pid=" + process.Id + " session=" + sessionId
                        + " args=" + info.Arguments);
                }
            }
            catch (Exception ex)
            {
                _log.Error("tray direct launch", ex);
            }
        }

        private void LaunchWithRetry(int sessionId)
        {
            string error = "not attempted";
            try
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(1000);
                    if (_disposed) return;

                    int pid;
                    if (TryLaunchInSession(sessionId, out pid, out error))
                    {
                        AssignToJob(pid);
                        lock (_gate)
                        {
                            _pids[sessionId] = pid;
                            _pending.Remove(sessionId);
                            _recheck.Remove(sessionId);
                            _failedAt.Remove(sessionId);
                        }
                        _log.Write("tray: started pid=" + pid + " session=" + sessionId);
                        return;
                    }
                }

                bool recheck = false;
                lock (_gate)
                {
                    _pending.Remove(sessionId);
                    if (_recheck.Remove(sessionId) && !_disposed)
                    {
                        _pending.Add(sessionId);
                        recheck = true;
                    }
                    else
                    {
                        _failedAt[sessionId] = DateTime.UtcNow;
                    }
                }
                if (recheck)
                {
                    ThreadPool.QueueUserWorkItem(delegate { LaunchWithRetry(sessionId); });
                    return;
                }
                _log.Write("tray: launch failed session=" + sessionId + " error=" + error);
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    _pending.Remove(sessionId);
                    _recheck.Remove(sessionId);
                }
                _log.Error("tray launch", ex);
            }
        }

        private bool HasActiveInteractiveUser(int sessionId)
        {
            string error;
            string user = QueryString(sessionId, WtsUserName, out error);
            if (error != null || string.IsNullOrEmpty(user)) return false;

            int state = QueryInt32(sessionId, WtsConnectState, out error);
            return error == null && state == WtsActive;
        }

        private bool TryLaunchInSession(int sessionId, out int pid, out string error)
        {
            pid = 0;
            error = null;

            string user = QueryString(sessionId, WtsUserName, out error);
            if (error != null) return false;
            if (string.IsNullOrEmpty(user))
            {
                error = "no interactive user";
                return false;
            }

            int state = QueryInt32(sessionId, WtsConnectState, out error);
            if (error != null) return false;
            if (state != WtsActive)
            {
                error = "session state=" + state;
                return false;
            }

            if (!File.Exists(_exePath))
            {
                LogMissing();
                error = "tray host missing";
                return false;
            }

            IntPtr userToken = IntPtr.Zero;
            IntPtr primary = IntPtr.Zero;
            IntPtr environment = IntPtr.Zero;
            try
            {
                if (!NativeMethods.WTSQueryUserToken((uint)sessionId, out userToken))
                {
                    error = "WTSQueryUserToken error=" + Marshal.GetLastWin32Error();
                    return false;
                }
                if (!NativeMethods.DuplicateTokenEx(userToken, MaximumAllowed, IntPtr.Zero,
                        SecurityImpersonation, TokenPrimary, out primary))
                {
                    error = "DuplicateTokenEx error=" + Marshal.GetLastWin32Error();
                    return false;
                }
                if (!NativeMethods.CreateEnvironmentBlock(out environment, primary, false))
                {
                    error = "CreateEnvironmentBlock error=" + Marshal.GetLastWin32Error();
                    return false;
                }

                STARTUPINFO startup = new STARTUPINFO();
                startup.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                startup.lpDesktop = "winsta0\\default";

                PROCESS_INFORMATION process;
                string command = BuildCommandLine(_exePath, _trayPipeName);
                _log.Write("tray: command=" + command);
                if (!NativeMethods.CreateProcessAsUser(primary, null, command, IntPtr.Zero,
                        IntPtr.Zero, false, CreateUnicodeEnvironment, environment,
                        Path.GetDirectoryName(_exePath), ref startup, out process))
                {
                    error = "CreateProcessAsUser error=" + Marshal.GetLastWin32Error();
                    return false;
                }

                NativeMethods.CloseHandle(process.hThread);
                NativeMethods.CloseHandle(process.hProcess);
                pid = unchecked((int)process.dwProcessId);
                return true;
            }
            finally
            {
                if (environment != IntPtr.Zero) NativeMethods.DestroyEnvironmentBlock(environment);
                if (primary != IntPtr.Zero) NativeMethods.CloseHandle(primary);
                if (userToken != IntPtr.Zero) NativeMethods.CloseHandle(userToken);
            }
        }

        private string QueryString(int sessionId, int infoClass, out string error)
        {
            error = null;
            IntPtr buffer;
            int bytes;
            if (!NativeMethods.WTSQuerySessionInformation(IntPtr.Zero, sessionId, infoClass,
                    out buffer, out bytes))
            {
                error = "WTSQuerySessionInformation(" + infoClass + ") error="
                    + Marshal.GetLastWin32Error();
                return null;
            }

            try
            {
                return bytes > 2 ? Marshal.PtrToStringUni(buffer) : "";
            }
            finally
            {
                NativeMethods.WTSFreeMemory(buffer);
            }
        }

        private int QueryInt32(int sessionId, int infoClass, out string error)
        {
            error = null;
            IntPtr buffer;
            int bytes;
            if (!NativeMethods.WTSQuerySessionInformation(IntPtr.Zero, sessionId, infoClass,
                    out buffer, out bytes))
            {
                error = "WTSQuerySessionInformation(" + infoClass + ") error="
                    + Marshal.GetLastWin32Error();
                return -1;
            }

            try
            {
                return bytes >= 4 ? Marshal.ReadInt32(buffer) : -1;
            }
            finally
            {
                NativeMethods.WTSFreeMemory(buffer);
            }
        }

        private void AssignToJob(int pid)
        {
            if (_job == IntPtr.Zero) return;

            IntPtr process = NativeMethods.OpenProcess(ProcessSetQuota | ProcessTerminate, false, pid);
            if (process == IntPtr.Zero)
            {
                _log.Write("tray: job open failed pid=" + pid + " error="
                    + Marshal.GetLastWin32Error());
                return;
            }

            try
            {
                if (!NativeMethods.AssignProcessToJobObject(_job, process))
                {
                    _log.Write("tray: job assign failed pid=" + pid + " error="
                        + Marshal.GetLastWin32Error());
                }
            }
            finally
            {
                NativeMethods.CloseHandle(process);
            }
        }

        private static bool IsAlive(int pid)
        {
            try
            {
                using (Process process = Process.GetProcessById(pid))
                    return !process.HasExited;
            }
            catch
            {
                return false;
            }
        }

        private void LogMissing()
        {
            lock (_gate)
            {
                if (_missingLogged) return;
                _missingLogged = true;
            }
            _log.Write("tray: " + _exePath + " is missing");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        private static class NativeMethods
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr CreateJobObject(IntPtr attributes, string name);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool SetInformationJobObject(IntPtr job, int infoClass,
                IntPtr info, uint length);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool CloseHandle(IntPtr handle);

            [DllImport("kernel32.dll")]
            public static extern uint WTSGetActiveConsoleSessionId();

            [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId,
                int infoClass, out IntPtr buffer, out int bytes);

            [DllImport("wtsapi32.dll")]
            public static extern void WTSFreeMemory(IntPtr memory);

            [DllImport("wtsapi32.dll", SetLastError = true)]
            public static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

            [DllImport("advapi32.dll", SetLastError = true)]
            public static extern bool DuplicateTokenEx(IntPtr existing, uint access,
                IntPtr attributes, int impersonationLevel, int tokenType, out IntPtr token);

            [DllImport("userenv.dll", SetLastError = true)]
            public static extern bool CreateEnvironmentBlock(out IntPtr environment,
                IntPtr token, bool inherit);

            [DllImport("userenv.dll", SetLastError = true)]
            public static extern bool DestroyEnvironmentBlock(IntPtr environment);

            [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool CreateProcessAsUser(IntPtr token, string application,
                string commandLine, IntPtr processAttributes, IntPtr threadAttributes,
                bool inheritHandles, uint creationFlags, IntPtr environment,
                string currentDirectory, ref STARTUPINFO startup, out PROCESS_INFORMATION process);
        }
    }
}
