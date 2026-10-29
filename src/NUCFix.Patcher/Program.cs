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
        bool dryRun = false;
        bool prune = false;
        bool stopService = false;
        bool startService = false;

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
            return PatchCommand.Run(input, output, spec);
        }

        if (command == "restore")
        {
            string path = manifestPath == null ? Path.Combine(outDir, "manifest.json") : manifestPath;
            return RestoreCommand.Run(path, dryRun, prune, stopService, startService);
        }

        if (command == "rewrite")
        {
            if (input == null || output == null)
            {
                Console.WriteLine("rewrite requires --in <assembly> --to <assembly>");
                return 2;
            }
            return PatchCommand.Rewrite(input, output);
        }

        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("NUCFix.Patcher " + ToolVersion);
        Console.WriteLine();
        Console.WriteLine("usage:");
        Console.WriteLine("  NUCFix.Patcher snapshot [--out <dir>]      capture baseline (default: baseline)");
        Console.WriteLine("  NUCFix.Patcher verify   [--manifest <path>] compare current state with baseline");
        Console.WriteLine("  NUCFix.Patcher patch    --in <asm> [--to <out>] [--spec <json>]");
        Console.WriteLine("  NUCFix.Patcher restore  [--manifest <path>] [--dry-run] [--prune]");
        Console.WriteLine("                          [--stop-service] [--start-service]");
        Console.WriteLine();
        Console.WriteLine("snapshot writes: manifest.json, files/, registry/, drivers/");
        Console.WriteLine("exit: 0 ok, 1 drift/nothing patched, 2 usage/error, 3 incomplete snapshot");
    }
}
