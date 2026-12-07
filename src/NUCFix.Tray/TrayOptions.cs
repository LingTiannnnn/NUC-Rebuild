using System;

namespace NUCFix.Tray
{
    internal sealed class TrayOptions
    {
        public const string DefaultStatusPipe = "NUCFix.Status.v1";

        public string StatusPipeName = DefaultStatusPipe;

        public static TrayOptions Parse(string[] args)
        {
            TrayOptions options = new TrayOptions();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] != "--status-pipe" || i + 1 >= args.Length) continue;
                string name = args[++i];
                options.StatusPipeName = IsSafePipeName(name) ? name : "";
            }
            return options;
        }

        // The name travels through a command line, so anything that could break quoting is
        // refused instead of being handed to the pipe API.
        public static bool IsSafePipeName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 200) return false;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool safe = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
                if (!safe) return false;
            }
            return true;
        }
    }
}
