using System;
using System.IO;
using System.Text;

internal static class Program
{
    private const string ToolVersion = "0.1.0";

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        try
        {
            return Dispatch(args);
        }
        catch (Exception ex)
        {
            Console.WriteLine("unhandled : " + ex.GetType().FullName + ": " + ex.Message);
            return 2;
        }
    }

    private static int Dispatch(string[] args)
    {
        if (args.Length == 0 || args[0] == "-h" || args[0] == "--help")
        {
            PrintUsage();
            return 2;
        }

        string command = args[0].ToLowerInvariant();
        string outDir = "baseline";
        string manifestPath = null;
        string input = null;
        string output = null;
        string spec = null;
        string target = null;
        string originalSha256 = null;
        bool dryRun = false;
        bool prune = false;
        bool stopService = false;
        bool startService = false;
        bool degraded = false;
        bool noBackup = false;

        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length)
            {
                outDir = args[++i];
            }
            else if (args[i] == "--manifest" && i + 1 < args.Length)
            {
                manifestPath = args[++i];
            }
            else if (args[i] == "--in" && i + 1 < args.Length)
            {
                input = args[++i];
            }
            else if (args[i] == "--spec" && i + 1 < args.Length)
            {
                spec = args[++i];
            }
            else if (args[i] == "--to" && i + 1 < args.Length)
            {
                output = args[++i];
            }
            else if (args[i] == "--target" && i + 1 < args.Length)
            {
                target = args[++i];
            }
            else if (args[i] == "--original-sha256" && i + 1 < args.Length)
            {
                originalSha256 = args[++i];
            }
            else if (args[i] == "--dry-run")
            {
                dryRun = true;
            }
            else if (args[i] == "--prune")
            {
                prune = true;
            }
            else if (args[i] == "--stop-service")
            {
                stopService = true;
            }
            else if (args[i] == "--start-service")
            {
                startService = true;
            }
            else if (args[i] == "--degraded")
            {
                degraded = true;
            }
            else if (args[i] == "--no-backup")
            {
                noBackup = true;
            }
            else
            {
                Console.WriteLine("unknown argument: " + args[i]);
                return 2;
            }
        }

        if (command == "snapshot")
        {
            return SnapshotCommand.Run(outDir, ToolVersion);
        }

        if (command == "verify")
        {
            string path = manifestPath == null ? Path.Combine(outDir, "manifest.json") : manifestPath;
            return VerifyCommand.Run(path);
        }

        if (command == "patch")
        {
            if (input == null)
            {
                Console.WriteLine("patch requires --in <assembly>");
                return 2;
            }
            if (output == null)
            {
                output = input + ".patched";
            }
            return PatchCommand.Run(input, output, spec, noBackup);
        }

        if (command == "place")
        {
            if (input == null || output == null)
            {
                Console.WriteLine("place requires --in <staged> --to <target>");
                return 2;
            }
            if (!File.Exists(input))
            {
                Console.WriteLine("input not found: " + input);
                return 2;
            }

            string expected = originalSha256;
            if (expected == null && spec != null)
            {
                if (!File.Exists(spec))
                {
                    Console.WriteLine("spec not found: " + spec);
                    return 2;
                }
                PatchSpec loaded = PatchCommand.ReadSpec(spec);
                expected = loaded == null ? null : loaded.OriginalSha256;
            }

            bool createBackup = !noBackup;
            if (createBackup && string.IsNullOrEmpty(expected))
            {
                Console.WriteLine("place needs --spec or --original-sha256 to create a managed .bak, or pass --no-backup");
                return 2;
            }

            try
            {
                PlacementResult placement = FilePlacement.Replace(input, output, expected, createBackup, false);
                Console.WriteLine("place     : " + Path.GetFullPath(output));
                Console.WriteLine("sha256    : " + Native.Sha256(output));
                if (placement.BackupCreated)
                {
                    Console.WriteLine("backup    : " + placement.BackupPath + " sha256 " + placement.BackupSha256);
                }
                else if (placement.BackupReused)
                {
                    Console.WriteLine("backup    : kept existing " + placement.BackupPath);
                }
                else if (createBackup)
                {
                    Console.WriteLine("backup    : skipped (" + placement.Note + ")");
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("refused   : " + ex.Message);
                return 2;
            }
        }

        if (command == "restore")
        {
            string path = manifestPath;
            if (path == null && !(degraded && target != null))
            {
                path = Path.Combine(outDir, "manifest.json");
            }
            return RestoreCommand.Run(path, dryRun, prune, stopService, startService, degraded, target, originalSha256);
        }

        if (command == "rewrite")
        {
            if (input == null || output == null)
            {
                Console.WriteLine("rewrite requires --in <assembly> --to <assembly>");
                return 2;
            }
            return PatchCommand.Rewrite(input, output, originalSha256);
        }

        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("NUCFix.Patcher " + ToolVersion);
        Console.WriteLine();
        Console.WriteLine("usage:");
        Console.WriteLine("  NUCFix.Patcher snapshot [--out <dir>]      capture baseline (default: baseline; refuses an existing manifest)");
        Console.WriteLine("  NUCFix.Patcher verify   [--manifest <path>] compare current state with baseline");
        Console.WriteLine("  NUCFix.Patcher patch    --in <asm> [--to <out>] [--spec <json>] [--no-backup]");
        Console.WriteLine("  NUCFix.Patcher rewrite  --in <asm> --to <asm> [--original-sha256 <hex>]");
        Console.WriteLine("  NUCFix.Patcher place    --in <staged> --to <target> [--spec <json> | --original-sha256 <hex>] [--no-backup]");
        Console.WriteLine("  NUCFix.Patcher restore  [--manifest <path>] [--dry-run] [--prune]");
        Console.WriteLine("                          [--stop-service] [--start-service]");
        Console.WriteLine("  NUCFix.Patcher restore  --degraded [--manifest <path>] [--target <path> --original-sha256 <hex>]");
        Console.WriteLine("                          [--dry-run] [--stop-service] [--start-service]");
        Console.WriteLine();
        Console.WriteLine("snapshot writes: manifest.json, files/, registry/, drivers/");
        Console.WriteLine("patch/place create <target>.bak when the target is the original file");
        Console.WriteLine("exit: 0 ok, 1 drift/nothing patched/mismatch/registry failure, 2 usage/error,");
        Console.WriteLine("      3 incomplete snapshot, 4 degraded restore succeeded (binaries only)");
    }
}
