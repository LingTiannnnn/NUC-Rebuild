using System;
using System.IO.Pipes;
using System.Threading;

namespace NUCFix.Core
{
    // One Core per pipe name. The mutex covers the normal case; the probe covers a pipe name
    // already served by something that is not a Core at all.
    internal sealed class StartupGuard : IDisposable
    {
        private const int AcquireAttempts = 3;
        private const int RetryDelayMs = 500;
        private const int ProbeTimeoutMs = 400;

        private Mutex _mutex;

        public bool TryLock(string pipeName, out string error)
        {
            error = null;

            for (int attempt = 1; attempt <= AcquireAttempts; attempt++)
            {
                try
                {
                    bool created;
                    Mutex mutex = new Mutex(true, @"Global\NUCFix.Core.instance." + SafeName(pipeName), out created);
                    if (created)
                    {
                        _mutex = mutex;
                        return true;
                    }

                    mutex.Dispose();
                    if (attempt == AcquireAttempts)
                    {
                        error = "another NUCFix.Core holds pipe " + pipeName;
                        return false;
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    // Global objects need SeCreateGlobalPrivilege. Without it fall back to a
                    // session-local name; the pipe probe still catches a same-name process.
                    return TryLockLocal(pipeName, out error);
                }
                catch (Exception ex)
                {
                    error = "instance lock failed: " + ex.GetType().Name;
                    return false;
                }

                Thread.Sleep(RetryDelayMs);
            }

            return false;
        }

        private bool TryLockLocal(string pipeName, out string error)
        {
            error = null;
            try
            {
                bool created;
                Mutex mutex = new Mutex(true, @"Local\NUCFix.Core.instance." + SafeName(pipeName), out created);
                if (created)
                {
                    _mutex = mutex;
                    return true;
                }

                mutex.Dispose();
                error = "another NUCFix.Core holds pipe " + pipeName + " in this session";
                return false;
            }
            catch (Exception ex)
            {
                error = "instance lock failed: " + ex.GetType().Name;
                return false;
            }
        }

        public static bool PipeNameInUse(string pipeName, out bool accessDenied)
        {
            accessDenied = false;
            try
            {
                using (NamedPipeClientStream probe = new NamedPipeClientStream(
                    ".", pipeName, PipeDirection.InOut, PipeOptions.None))
                {
                    probe.Connect(ProbeTimeoutMs);
                    return true;
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Denied is not proof of another Core; the instance mutex already covers that.
                // Refusing here would let an unrelated process lock the service out at boot.
                accessDenied = true;
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string SafeName(string pipeName)
        {
            char[] chars = pipeName.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_';
                if (!ok) chars[i] = '_';
            }
            return new string(chars);
        }

        public void Dispose()
        {
            // Never ReleaseMutex: ownership is only a liveness marker, and Stop may run on a
            // different thread than Start (service OnStop).
            Mutex mutex = _mutex;
            _mutex = null;
            if (mutex != null)
            {
                try { mutex.Dispose(); } catch { }
            }
        }
    }
}
