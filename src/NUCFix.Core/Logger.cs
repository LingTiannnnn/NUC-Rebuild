using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace NUCFix.Core
{
    internal sealed class Logger
    {
        private const long MaxBytes = 4L * 1024 * 1024;
        private const int Backups = 3;

        // One mutex per machine: service and console probes append to the same core.log.
        private static readonly Mutex SharedFile = CreateSharedFile();

        private readonly object _gate = new object();
        private readonly bool _console;
        private readonly string _path;
        private long _written;

        public Logger(bool console)
        {
            _console = console;

            try
            {
                string dir = LogDirectory();
                Directory.CreateDirectory(dir);
                _path = Path.Combine(dir, "core.log");

                bool taken = TakeSharedFile();
                try
                {
                    Rotate(_path);
                    FileInfo info = new FileInfo(_path);
                    _written = info.Exists ? info.Length : 0;
                }
                finally
                {
                    ReleaseSharedFile(taken);
                }
            }
            catch
            {
                _path = null;
            }
        }

        // Every real run (service or console) starts a fresh core.log: the previous file
        // becomes bak1, older generations shift down, and only the newest three are kept.
        // --selftest never reaches this, so in-process checks cannot evict run history.
        public static void RotateForNewRun()
        {
            try
            {
                RotateForNewRun(LogDirectory());
            }
            catch
            {
            }
        }

        internal static void RotateForNewRun(string dir)
        {
            string path = Path.Combine(dir, "core.log");
            FileInfo info = new FileInfo(path);
            // An empty or missing file must not evict a real generation for nothing.
            if (!info.Exists || info.Length == 0) return;

            bool taken = TakeSharedFile();
            try
            {
                // The file may have been rotated or removed while we waited for the mutex.
                info.Refresh();
                if (!info.Exists || info.Length == 0) return;
                ShiftGenerations(path);
            }
            finally
            {
                ReleaseSharedFile(taken);
            }
        }

        public void Write(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + message;
            lock (_gate)
            {
                if (_console)
                {
                    // A truncated stdout pipe must not take the caller down with it.
                    try { Console.WriteLine(line); }
                    catch { }
                }
                if (_path == null) return;

                bool taken = TakeSharedFile();
                try
                {
                    int bytes = Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;

                    // The cached length can lag behind a second process that already rotated
                    // the shared file. Re-read only at the boundary so the cap stays exact
                    // without one metadata call per line.
                    if (_written + bytes >= MaxBytes)
                    {
                        long actual = _written;
                        try
                        {
                            FileInfo info = new FileInfo(_path);
                            if (info.Exists) actual = info.Length;
                        }
                        catch
                        {
                        }
                        if (actual + bytes >= MaxBytes)
                        {
                            ShiftGenerations(_path);
                            actual = 0;
                        }
                        _written = actual;
                    }

                    File.AppendAllText(_path, line + Environment.NewLine);
                    _written += bytes;
                }
                catch
                {
                }
                finally
                {
                    ReleaseSharedFile(taken);
                }
            }
        }

        private static Mutex CreateSharedFile()
        {
            try { return new Mutex(false, @"Global\NUCFix.Core.log"); }
            catch { return null; }
        }

        private static string LogDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "NUCFix\\logs");
        }

        private static bool TakeSharedFile()
        {
            if (SharedFile == null) return false;
            try { return SharedFile.WaitOne(1000); }
            catch (AbandonedMutexException)
            {
                // Ownership is granted along with the exception; not releasing it would
                // starve every later log write in this process.
                return true;
            }
            catch { return false; }
        }

        private static void ReleaseSharedFile(bool taken)
        {
            if (!taken) return;
            try { SharedFile.ReleaseMutex(); } catch { }
        }

        // Highest generation first, each step deleting its own target and failing alone:
        // one locked file must not block the rest of the chain, or core.log would grow
        // unbounded across runs while rotation silently never happens.
        internal static void ShiftGenerations(string path)
        {
            string prefix = path + ".bak";
            for (int i = Backups; i >= 1; i--)
            {
                try
                {
                    string from = i == 1 ? path : prefix + (i - 1);
                    if (!File.Exists(from)) continue;
                    string to = prefix + i;
                    if (File.Exists(to)) File.Delete(to);
                    File.Move(from, to);
                }
                catch
                {
                }
            }
        }

        private static void Rotate(string path)
        {
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length < MaxBytes) return;
                ShiftGenerations(path);
            }
            catch
            {
            }
        }

        public void Error(string context, Exception ex)
        {
            Write("ERROR " + context + ": " + ex.GetType().Name + ": " + ex.Message);
        }
    }
}
