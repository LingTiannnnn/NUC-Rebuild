using System;

namespace NUCFix.Osd
{
    internal struct OsdSeg
    {
        public string Text;
        public string Color;
        public bool Bold;

        public OsdSeg(string text, string color, bool bold)
        {
            Text = text;
            Color = color;
            Bold = bold;
        }
    }

    // Colouring is a rendering concern, so OsdCodes keeps owning the wording and this layer
    // only decides which characters carry a state colour. Matching is on the finished text:
    // the three profile names are coloured whole, everything else only on its trailing state
    // word, so a prefix like "Win 键" stays white.
    internal static class OsdText
    {
        public const string On = "#6AC7E5";
        public const string Off = "#E74856";
        public const string Eco = "#00B260";
        public const string Plain = "#FFFFFF";

        private static readonly string[] OnWords = { "已解锁", "已连接", "已开启", "开" };
        private static readonly string[] OffWords = { "已锁定", "已断开", "已关闭", "关" };

        public static OsdSeg[] Segment(string text)
        {
            if (string.IsNullOrEmpty(text)) return new OsdSeg[0];

            if (text == "高性能") return Whole(text, On);
            if (text == "均衡") return Whole(text, Plain);
            if (text == "省电") return Whole(text, Eco);
            if (text == "狂暴模式") return new OsdSeg[] { new OsdSeg(text, Off, true) };

            int cut = StateWordLength(text);
            if (cut > 0 && cut < text.Length)
            {
                string head = text.Substring(0, text.Length - cut);
                string word = text.Substring(text.Length - cut);
                return new OsdSeg[]
                {
                    new OsdSeg(head, Plain, false),
                    new OsdSeg(word, IsOnWord(word) ? On : Off, false)
                };
            }

            return new OsdSeg[] { new OsdSeg(text, Plain, false) };
        }

        public static string Join(OsdSeg[] segments)
        {
            if (segments == null || segments.Length == 0) return "";
            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            foreach (OsdSeg segment in segments) builder.Append(segment.Text);
            return builder.ToString();
        }

        private static OsdSeg[] Whole(string text, string color)
        {
            return new OsdSeg[] { new OsdSeg(text, color, true) };
        }

        private static bool IsOnWord(string word)
        {
            foreach (string candidate in OnWords) if (candidate == word) return true;
            return false;
        }

        // Longest suffix wins so "已锁定" is not split into "已锁" + "定".
        private static int StateWordLength(string text)
        {
            int best = 0;
            foreach (string word in OnWords)
                if (word.Length > best && text.EndsWith(word, StringComparison.Ordinal)) best = word.Length;
            foreach (string word in OffWords)
                if (word.Length > best && text.EndsWith(word, StringComparison.Ordinal)) best = word.Length;
            return best;
        }
    }
}