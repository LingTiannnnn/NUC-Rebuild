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

        private readonly object _gate = new object();
        private readonly bool _console;
        private readonly string _path;
        private readonly Mutex _sharedFile;
        private long _written;

        public Logger(bool console)
        {
            _console = console;

            // Two Core processes can share core.log (console run plus service, or a probe
            // instance). Serialize appends and rotation across processes when allowed.
            try { _sharedFile = new Mutex(false, @"Global\NUCFix.Core.log"); }
            catch { _sharedFile = null; }

            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NUCFix\\logs");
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
                if (_path != null)
                {
                    bool taken = TakeSharedFile();
                    try
                    {
                        int bytes = Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
                        if (_written + bytes >= MaxBytes)
                        {
                            Rotate(_path);
                            _written = 0;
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
        }

        private bool TakeSharedFile()
        {
            if (_sharedFile == null) return false;
            try { return _sharedFile.WaitOne(1000); }
            catch { return false; }
        }

        private void ReleaseSharedFile(bool taken)
        {
            if (!taken) return;
            try { _sharedFile.ReleaseMutex(); } catch { }
        }

        private static void Rotate(string path)
        {
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length < MaxBytes) return;

                string previous = path + ".1";
                if (File.Exists(previous)) File.Delete(previous);
                File.Move(path, previous);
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
