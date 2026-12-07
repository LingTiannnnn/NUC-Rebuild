using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace NUCFix.Tray
{
    internal static class TraySelfTest
    {
        private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64 };

        public static int Run()
        {
            List<string> lines = new List<string>();
            int failures = 0;

            CheckMapping(lines, ref failures);
            CheckIcon(lines, ref failures, "NUCFix.Tray.logo-black");
            CheckIcon(lines, ref failures, "NUCFix.Tray.logo-white");

            bool light = TrayTheme.SystemUsesLight();
            lines.Add("theme: systemUsesLight=" + light + " resource=" + TrayTheme.ResourceName(light));

            string text = string.Join(Environment.NewLine, lines.ToArray());
            try
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "nucfix-tray-selftest.txt"), text);
            }
            catch
            {
            }
            Console.WriteLine(text);
            return failures == 0 ? 0 : 1;
        }

        private static void CheckMapping(List<string> lines, ref int failures)
        {
            bool ok = TrayTheme.ResourceName(true) == "NUCFix.Tray.logo-black"
                && TrayTheme.ResourceName(false) == "NUCFix.Tray.logo-white";
            Record(lines, ref failures, ok, "mapping: light taskbar -> black tile, dark -> white tile");
        }

        private static void CheckIcon(List<string> lines, ref int failures, string name)
        {
            foreach (int size in Sizes)
            {
                Stream stream = null;
                try
                {
                    stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
                    if (stream == null)
                    {
                        Record(lines, ref failures, false, name + " " + size + "px: resource missing");
                        continue;
                    }

                    bool ok;
                    using (Icon icon = new Icon(stream, new Size(size, size)))
                    {
                        ok = icon.Width == size && icon.Height == size;
                        using (Bitmap bitmap = icon.ToBitmap())
                            ok = ok && bitmap.Width == size && bitmap.Height == size;
                    }
                    Record(lines, ref failures, ok, name + " " + size + "px: load");
                }
                catch (Exception ex)
                {
                    Record(lines, ref failures, false, name + " " + size + "px: " + ex.GetType().Name);
                }
                finally
                {
                    if (stream != null) stream.Dispose();
                }
            }
        }

        private static void Record(List<string> lines, ref int failures, bool ok, string what)
        {
            if (!ok) failures++;
            lines.Add((ok ? "pass: " : "fail: ") + what);
        }
    }
}
