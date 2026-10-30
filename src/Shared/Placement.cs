using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

internal sealed class PlacementResult
{
    public bool Replaced;
    public bool BackupCreated;
    public bool BackupReused;
    public bool BackupSkipped;
    public string BackupPath;
    public string BackupSha256;
    public string Note;

    public PlacementResult()
    {
        BackupPath = "";
        BackupSha256 = "";
        Note = "";
    }
}

/// 目录项落位与 T1 同名备份的唯一实现，Patcher 与 Installer 共用同一份源文件。
/// 目标文件与驱动存储副本可能共享硬链接，因此只做「替换目录项」，绝不原地写。
internal static class FilePlacement
{
    public const string BackupSuffix = ".bak";

    public static string BackupPathFor(string target)
    {
        return target + BackupSuffix;
    }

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

    public static bool SameHash(string left, string right)
    {
        return !string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right) &&
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// 受管 .bak 的判定：候选路径等于 <基名>.bak，且其字节与基名文件的基线哈希一致。
    /// 这样 verify/prune 不需要额外状态文件也能识别补丁落位产生的备份。
    public static bool IsManagedBackup(string candidate, string basePath, string expectedSha256)
    {
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(basePath) || string.IsNullOrEmpty(expectedSha256))
        {
            return false;
        }
        if (!candidate.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string stem = candidate.Substring(0, candidate.Length - BackupSuffix.Length);
        if (!string.Equals(stem, basePath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (!File.Exists(candidate))
        {
            return false;
        }
        return SameHash(Sha256(candidate), expectedSha256);
    }

    /// 用 temp 替换 target 的目录项；createBackup 时按 expectedOriginalSha256 生成或复用 target+".bak"。
    /// 仅在 target 当前字节等于 expectedOriginalSha256 时新建备份；已存在且哈希不符时拒绝覆盖（D5）。
    public static PlacementResult Replace(string temp, string target, string expectedOriginalSha256,
        bool createBackup, bool ignoreMetadataErrors)
    {
        if (createBackup && string.IsNullOrEmpty(expectedOriginalSha256))
        {
            throw new InvalidOperationException("managed backup needs the expected original hash: " + target);
        }

        if (!File.Exists(target))
        {
            File.Move(temp, target);
            PlacementResult moved = new PlacementResult();
            moved.Replaced = true;
            if (createBackup)
            {
                moved.BackupSkipped = true;
                moved.Note = "target did not exist";
            }
            return moved;
        }

        string bak = BackupPathFor(target);
        bool targetIsOriginal = !string.IsNullOrEmpty(expectedOriginalSha256) &&
            SameHash(Sha256(target), expectedOriginalSha256);

        if (createBackup && File.Exists(bak))
        {
            string bakHash = Sha256(bak);
            if (SameHash(bakHash, expectedOriginalSha256))
            {
                File.Replace(temp, target, null, ignoreMetadataErrors);
                PlacementResult reused = new PlacementResult();
                reused.Replaced = true;
                reused.BackupReused = true;
                reused.BackupPath = bak;
                reused.BackupSha256 = bakHash;
                return reused;
            }

            // 现有 .bak 不是原厂字节：可能是唯一降级源，覆盖或绕行都不安全
            throw new InvalidOperationException(
                "existing .bak does not match the original hash; refusing to overwrite " + bak);
        }

        if (createBackup && targetIsOriginal)
        {
            // ReplaceFile's own backup keeps the original file entry, including a protected
            // DACL that Administrators cannot delete; the installer would then be unable to
            // clean the .bak on uninstall. A copy inherits the directory ACL and stays
            // deletable, and copying to a temp name first keeps creation atomic.
            string tempBak = bak + ".nucfix.tmp";
            File.Copy(target, tempBak, true);
            string tempHash = Sha256(tempBak);
            if (!SameHash(tempHash, expectedOriginalSha256))
            {
                File.Delete(tempBak);
                throw new InvalidOperationException("managed .bak copy hash mismatch: " + tempBak);
            }
            File.Move(tempBak, bak);

            PlacementResult created = new PlacementResult();
            created.BackupCreated = true;
            created.BackupPath = bak;
            created.BackupSha256 = tempHash;
            File.Replace(temp, target, null, ignoreMetadataErrors);
            created.Replaced = true;
            return created;
        }

        File.Replace(temp, target, null, ignoreMetadataErrors);
        PlacementResult plain = new PlacementResult();
        plain.Replaced = true;
        if (createBackup)
        {
            plain.BackupSkipped = true;
            plain.Note = "target is not the original; no .bak created";
        }
        return plain;
    }

    /// 降级还原：把 .bak 的目录项换到 target 上，.bak 随之消失（消费即清理）。
    public static void ConsumeBackup(string backup, string target)
    {
        if (File.Exists(target))
        {
            File.Replace(backup, target, null);
        }
        else
        {
            string dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.Move(backup, target);
        }
    }

    /// 只删除受管备份（哈希等于原厂哈希）。不符的 .bak 保留并给出原因，交调用方报告。
    public static bool TryDeleteManagedBackup(string target, string expectedOriginalSha256, out string keptReason)
    {
        keptReason = "";
        string bak = BackupPathFor(target);
        if (!File.Exists(bak))
        {
            return false;
        }
        if (!SameHash(Sha256(bak), expectedOriginalSha256))
        {
            keptReason = "existing .bak does not match the original hash; kept " + bak;
            return false;
        }
        try
        {
            File.Delete(bak);
        }
        catch (Exception ex)
        {
            keptReason = "could not delete " + bak + ": " + ex.GetType().Name + " " + ex.Message;
            return false;
        }
        keptReason = "deleted " + bak;
        return true;
    }
}
