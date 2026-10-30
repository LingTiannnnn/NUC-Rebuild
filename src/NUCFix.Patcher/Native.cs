using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

internal sealed class ProcessResult
{
    public int ExitCode;
    public string Output;
    public string Error;

    public string Combined
    {
        get { return (Output + " " + Error).Trim(); }
    }
}

internal static class Native
{
    public static readonly Encoding OemEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);

    public static string Sha256(string path)
    {
        using (SHA256 sha = SHA256.Create())
        using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            byte[] hash = sha.ComputeHash(fs);
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
            {
                sb.Append(b.ToString("x2"));
            }
            return sb.ToString();
        }
    }

    public static ProcessResult Run(string fileName, string arguments)
    {
        ProcessResult result = new ProcessResult();
        ProcessStartInfo psi = new ProcessStartInfo(fileName, arguments);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = OemEncoding;
        psi.StandardErrorEncoding = OemEncoding;

        using (Process p = Process.Start(psi))
        {
            result.Output = p.StandardOutput.ReadToEnd();
            result.Error = p.StandardError.ReadToEnd();
            p.WaitForExit();
            result.ExitCode = p.ExitCode;
        }
        return result;
    }

    public static string ToHex(byte[] data)
    {
        if (data == null)
        {
            return null;
        }
        StringBuilder sb = new StringBuilder(data.Length * 2);
        foreach (byte b in data)
        {
            sb.Append(b.ToString("x2"));
        }
        return sb.ToString();
    }

    public static string WindowsDirectory
    {
        get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows); }
    }

    public static string ServiceDirectory
    {
        get { return Path.Combine(WindowsDirectory, "System32", "UniwillService"); }
    }

    public static string PackageDirectory
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "UniwillService"); }
    }

    public static RegistryKey OpenKey(RegistryHive hive, string subKey)
    {
        RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        return baseKey.OpenSubKey(subKey, false);
    }

    public static object ReadValue(string hiveName, string subKey, string name)
    {
        RegistryHive hive = hiveName == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
        using (RegistryKey key = OpenKey(hive, subKey))
        {
            if (key == null)
            {
                return null;
            }
            return key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
    }

    public static int ReadInt(string hiveName, string subKey, string name, int fallback)
    {
        object v = ReadValue(hiveName, subKey, name);
        if (v == null)
        {
            return fallback;
        }
        return Convert.ToInt32(v, CultureInfo.InvariantCulture);
    }

    public static string ReadString(string hiveName, string subKey, string name)
    {
        object v = ReadValue(hiveName, subKey, name);
        if (v == null)
        {
            return null;
        }
        string[] multi = v as string[];
        if (multi != null)
        {
            return string.Join(";", multi);
        }
        return Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    public static string[] EnumerateValueNames(string hiveName, string subKey)
    {
        RegistryHive hive = hiveName == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
        using (RegistryKey key = OpenKey(hive, subKey))
        {
            if (key == null)
            {
                return new string[0];
            }
            return key.GetValueNames();
        }
    }

    public static string[] EnumerateSubKeyNames(string hiveName, string subKey)
    {
        RegistryHive hive = hiveName == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
        using (RegistryKey key = OpenKey(hive, subKey))
        {
            if (key == null)
            {
                return new string[0];
            }
            return key.GetSubKeyNames();
        }
    }
}
