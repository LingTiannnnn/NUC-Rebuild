using System;
using System.Collections.Generic;

public sealed class MachineInfo
{
    public string Host { get; set; }
    public string Os { get; set; }
    public string Version { get; set; }
    public string Arch { get; set; }
}

public sealed class ServiceInfo
{
    public string Name { get; set; }
    public string DisplayName { get; set; }
    public string ImagePath { get; set; }
    public int Start { get; set; }
    public int Type { get; set; }
    public int ErrorControl { get; set; }
    public string Account { get; set; }
    public string Description { get; set; }
    public string Owners { get; set; }
    public string FailureActionsHex { get; set; }
    public int FailureActionsOnNonCrashFailures { get; set; }
    public int DelayedAutoStart { get; set; }
    public string State { get; set; }
}

public sealed class FileEntry
{
    public string Path { get; set; }
    public long Size { get; set; }
    public string Sha256 { get; set; }
    public string Backup { get; set; }
}

public sealed class HardlinkEntry
{
    public string Path { get; set; }
    public List<string> Targets { get; set; }
}

public sealed class RegistryExport
{
    public string Key { get; set; }
    public string File { get; set; }
    public string Result { get; set; }
}

public sealed class DriverExport
{
    public string OriginalInf { get; set; }
    public string PublishedInf { get; set; }
    public string Directory { get; set; }
    public string Result { get; set; }
}

public sealed class StartupEntry
{
    public string Hive { get; set; }
    public string Key { get; set; }
    public string Name { get; set; }
    public string Value { get; set; }
    public string ApprovedHex { get; set; }
}

/// NSS 主程序是 WindowsApps MSIX 包，二进制不在备份范围内；这里只记录身份与边界。
public sealed class NssInfo
{
    public string PackageName { get; set; }
    public string PackageFullName { get; set; }
    public string Version { get; set; }
    public string Publisher { get; set; }
    public string PackageRoot { get; set; }
    public string EntryPoint { get; set; }
    public bool Installed { get; set; }
    public bool Healthy { get; set; }
    public string HealthNote { get; set; }
    public bool BinaryBackedUp { get; set; }
    public string BackupScope { get; set; }

    public NssInfo()
    {
        PackageName = "";
        PackageFullName = "";
        Version = "";
        Publisher = "";
        PackageRoot = "";
        EntryPoint = "";
        HealthNote = "";
        BackupScope = "";
    }
}

/// 启动项采集范围：只记本项目会改动的开机自启值，第三方自启不进基线也不参与还原。
/// 采集、校验与 .reg 过滤共用这一个判定，避免三处口径分叉。
public static class StartupScope
{
    private static readonly string[] Markers = new string[] { "Uniwill", "NucSoftwareStudio" };

    public static bool IsTrackedName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name.StartsWith("Nss", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (string marker in Markers)
        {
            if (name.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }
}

public sealed class Manifest
{
    public int Schema { get; set; }
    public string ToolVersion { get; set; }
    public string CapturedAt { get; set; }
    public bool Complete { get; set; }
    public List<string> IncompleteReasons { get; set; }
    public MachineInfo Machine { get; set; }
    public ServiceInfo Service { get; set; }
    public List<FileEntry> Files { get; set; }
    public List<HardlinkEntry> Hardlinks { get; set; }
    public List<RegistryExport> Registry { get; set; }
    public List<DriverExport> Drivers { get; set; }
    public List<StartupEntry> Startup { get; set; }
    public NssInfo Nss { get; set; }

    public Manifest()
    {
        Schema = 3;
        Complete = true;
        IncompleteReasons = new List<string>();
        Files = new List<FileEntry>();
        Hardlinks = new List<HardlinkEntry>();
        Registry = new List<RegistryExport>();
        Drivers = new List<DriverExport>();
        Startup = new List<StartupEntry>();
    }
}
