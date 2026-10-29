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

    public Manifest()
    {
        Schema = 2;
        Complete = true;
        IncompleteReasons = new List<string>();
        Files = new List<FileEntry>();
        Hardlinks = new List<HardlinkEntry>();
        Registry = new List<RegistryExport>();
        Drivers = new List<DriverExport>();
        Startup = new List<StartupEntry>();
    }
}
