using System;
using System.IO;

/// 厂商色彩组件的落位知识，Core、Patcher 与 Installer 共用同一份源文件。
/// 该文件与 DriverStore 副本共享硬链接，所以只替换目录项名，绝不原地写字节。
internal static class ConsoleComponent
{
    public const string EnabledName = "UniwillConsole.exe";
    public const string BlockedName = "1UniwillConsole.bak";
    public const string OriginalSha256 = "8a3f98d0476e2bec9461b8f147592a9024ae7dc012b8fee7c2bea72611bb841a";

    public static string InstallDirectory
    {
        get { return Path.Combine(Environment.SystemDirectory, "UniwillService"); }
    }

    public static string EnabledPath
    {
        get { return Path.Combine(InstallDirectory, EnabledName); }
    }

    public static string BlockedPath
    {
        get { return Path.Combine(InstallDirectory, BlockedName); }
    }

    public static bool EnabledPresent
    {
        get { return File.Exists(EnabledPath); }
    }

    public static bool BlockedPresent
    {
        get { return File.Exists(BlockedPath); }
    }

    /// 两个名字恰好一个在位才是确定态；都在位或都不在位为未知，绝不猜成启用。
    public static bool TryReadEnabled(out bool enabled)
    {
        enabled = false;
        bool present = EnabledPresent;
        if (present == BlockedPresent) return false;
        enabled = present;
        return true;
    }

    public static bool IsOriginal(string path)
    {
        try
        {
            return File.Exists(path) &&
                FilePlacement.SameHash(FilePlacement.Sha256(path), OriginalSha256);
        }
        catch
        {
            return false;
        }
    }

    /// T0 可能采集到启用名或屏蔽名，两个方向都要认。必须限定同一目录：
    /// 厂商包目录下也有同名 UniwillConsole.exe，那不是改名对。
    public static bool IsRenamePair(string manifestPath)
    {
        if (string.IsNullOrEmpty(manifestPath)) return false;
        if (!string.Equals(Path.GetDirectoryName(manifestPath), InstallDirectory, StringComparison.OrdinalIgnoreCase))
            return false;
        string name = Path.GetFileName(manifestPath);
        return string.Equals(name, BlockedName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, EnabledName, StringComparison.OrdinalIgnoreCase);
    }

    /// 改名对里的另一个名字；不是改名对时返回 null。
    public static string CounterpartPath(string path)
    {
        if (!IsRenamePair(path)) return null;
        return string.Equals(Path.GetFileName(path), EnabledName, StringComparison.OrdinalIgnoreCase)
            ? BlockedPath : EnabledPath;
    }

    public static bool Block(out string error)
    {
        return Rename(EnabledPath, BlockedPath, out error);
    }

    public static bool Enable(out string error)
    {
        return Rename(BlockedPath, EnabledPath, out error);
    }

    private static bool Rename(string from, string to, out string error)
    {
        error = "";
        try
        {
            if (!File.Exists(from)) { error = "source missing"; return false; }
            if (File.Exists(to)) { error = "target already exists"; return false; }
            // 哈希守卫在改名之前：不符就拒绝，避免把无关文件改成厂商组件名。
            if (!IsOriginal(from)) { error = "source is not the vendor original"; return false; }

            File.Move(from, to);

            if (!File.Exists(to) || File.Exists(from)) { error = "rename did not land"; return false; }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            return false;
        }
    }
}