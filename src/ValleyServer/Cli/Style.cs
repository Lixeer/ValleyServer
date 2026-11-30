using System.Text;
using System.Text.RegularExpressions;

namespace HeadlessServer.Cli
{
    /// <summary>
    /// Tiny ANSI styling helper. Every method degrades to plain text when
    /// <see cref="Terminal.UseColor"/> is false, so callers never need to branch.
    /// </summary>
    public static class Style
    {
        public const string Reset = "\u001b[0m";
        public const string Bold = "\u001b[1m";
        public const string Dim = "\u001b[2m";
        public const string Italic = "\u001b[3m";
        public const string Underline = "\u001b[4m";

        public const string Black = "\u001b[30m";
        public const string Red = "\u001b[31m";
        public const string Green = "\u001b[32m";
        public const string Yellow = "\u001b[33m";
        public const string Blue = "\u001b[34m";
        public const string Magenta = "\u001b[35m";
        public const string Cyan = "\u001b[36m";
        public const string White = "\u001b[37m";
        public const string Gray = "\u001b[90m";
        public const string BrightRed = "\u001b[91m";
        public const string BrightGreen = "\u001b[92m";
        public const string BrightYellow = "\u001b[93m";
        public const string BrightBlue = "\u001b[94m";
        public const string BrightMagenta = "\u001b[95m";
        public const string BrightCyan = "\u001b[96m";
        public const string BrightWhite = "\u001b[97m";

        public const string OnRed = "\u001b[41m";

        private static readonly Regex AnsiPattern = new Regex("\u001b\\[[0-9;]*m", RegexOptions.Compiled);

        /// <summary>Wraps <paramref name="text"/> in the given SGR codes followed by a reset.</summary>
        public static string Paint(string text, params string[] codes)
        {
            if (!Terminal.UseColor || codes.Length == 0 || text.Length == 0)
                return text;
            return string.Concat(codes) + text + Reset;
        }

        /// <summary>24-bit foreground colour (supported by Windows Terminal, conhost 10+, and modern POSIX terminals).</summary>
        public static string Rgb(int r, int g, int b) => $"\u001b[38;2;{r};{g};{b}m";

        /// <summary>Removes ANSI SGR sequences.</summary>
        public static string Strip(string text) => AnsiPattern.Replace(text, "");

        /// <summary>Approximate number of terminal columns <paramref name="text"/> occupies.</summary>
        public static int VisibleWidth(string text)
        {
            int width = 0;
            foreach (char c in Strip(text))
                width += CharWidth(c);
            return width;
        }

        /// <summary>East Asian wide/fullwidth characters take two columns; everything else one.</summary>
        public static int CharWidth(char c)
        {
            if (c < 0x1100)
                return 1;
            if ((c >= 0x1100 && c <= 0x115F) ||
                (c >= 0x2E80 && c <= 0xA4CF) ||
                (c >= 0xAC00 && c <= 0xD7A3) ||
                (c >= 0xF900 && c <= 0xFAFF) ||
                (c >= 0xFE30 && c <= 0xFE4F) ||
                (c >= 0xFF00 && c <= 0xFF60) ||
                (c >= 0xFFE0 && c <= 0xFFE6))
                return 2;
            return 1;
        }

        /// <summary>Pads to a visible width, accounting for ANSI codes and wide characters.</summary>
        public static string PadVisible(string text, int width)
        {
            int pad = width - VisibleWidth(text);
            return pad > 0 ? text + new string(' ', pad) : text;
        }

        /// <summary>Paints each character with a colour interpolated between two RGB stops.</summary>
        public static string Gradient(string text, (int R, int G, int B) from, (int R, int G, int B) to, int span)
        {
            if (!Terminal.UseColor)
                return text;

            var sb = new StringBuilder(text.Length * 20);
            int denom = span <= 1 ? 1 : span - 1;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == ' ')
                {
                    sb.Append(c);
                    continue;
                }
                double t = (double)System.Math.Min(i, denom) / denom;
                int r = (int)(from.R + (to.R - from.R) * t);
                int g = (int)(from.G + (to.G - from.G) * t);
                int b = (int)(from.B + (to.B - from.B) * t);
                sb.Append(Rgb(r, g, b)).Append(c);
            }
            sb.Append(Reset);
            return sb.ToString();
        }
    }
}
