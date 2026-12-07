using System;
using System.IO;

/// 厂商色彩组件的名字与落位。Core、Patcher、Installer 与托盘共用同一份源文件。
/// 只放无依赖的路径知识，哈希守卫留在 ConsoleComponent。
internal static class ConsoleNames
{
    public const string EnabledName = "UniwillConsole.exe";
    public const string BlockedName = "1UniwillConsole.bak";
    public const string ProcessName = "UniwillConsole";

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
}
