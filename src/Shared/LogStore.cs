using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

/// 统一日志落点、UTF-8 编码、跨进程互斥与基于世代备份的轮转逻辑。
internal static class LogStore
{
    public const int DefaultBackups = 3;

    public static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    public static string DirectoryPath
    {
        get
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"NUCFix\logs");
        }
    }

    public static string FormatTimestamp(DateTime localNow)
    {
        return localNow.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
    }

    public static Mutex TryCreateMutex(string globalName, string localFallbackName)
    {
        try { return new Mutex(false, globalName); }
        catch
        {
            if (string.IsNullOrEmpty(localFallbackName)) return null;
            try { return new Mutex(false, localFallbackName); }
            catch { return null; }
        }
    }

    public static bool TakeMutex(Mutex mutex, int timeoutMs)
    {
        if (mutex == null) return false;
        try { return mutex.WaitOne(timeoutMs); }
        catch (AbandonedMutexException)
        {
            // Ownership is granted along with the exception; not releasing it would
            // starve every later log write in this process.
            return true;
        }
        catch { return false; }
    }

    public static void ReleaseMutex(Mutex mutex, bool taken)
    {
        if (!taken || mutex == null) return;
        try { mutex.ReleaseMutex(); } catch { }
    }

    // Highest generation first, each step deleting its own target and failing alone:
    // one locked file must not block the rest of the chain, or the active log would grow
    // unbounded across runs while rotation silently never happens.
    public static void ShiftGenerations(string path, int maxBackups)
    {
        string prefix = path + ".bak";
        for (int i = maxBackups; i >= 1; i--)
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

    public static void RotateForNewRun(string path, int maxBackups)
    {
        FileInfo info = new FileInfo(path);
        // An empty or missing file must not evict a real generation for nothing.
        if (!info.Exists || info.Length == 0) return;
        ShiftGenerations(path, maxBackups);
    }

    public static bool RotateIfOver(string path, long incomingBytes, long maxBytes, int maxBackups)
    {
        FileInfo info = new FileInfo(path);
        if (!info.Exists || info.Length == 0) return false;
        if (info.Length + incomingBytes < maxBytes) return false;
        ShiftGenerations(path, maxBackups);
        return true;
    }

    public static void AppendLine(string directory, string fileName, string line, long maxBytes, int maxBackups, Mutex sharedMutex)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName);
        int bytes = Utf8NoBom.GetByteCount(line) + Environment.NewLine.Length;

        bool taken = TakeMutex(sharedMutex, 1000);
        try
        {
            if (maxBytes > 0) RotateIfOver(path, bytes, maxBytes, maxBackups);
            File.AppendAllText(path, line + Environment.NewLine, Utf8NoBom);
        }
        finally
        {
            ReleaseMutex(sharedMutex, taken);
        }
    }
}
