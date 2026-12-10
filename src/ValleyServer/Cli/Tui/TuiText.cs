using System;
using System.Text;

namespace HeadlessServer.Cli.Tui
{
    /// <summary>
    /// Width-aware helpers for terminal rows. All measurements use <see cref="Style.VisibleWidth"/>
    /// so ANSI colours and East Asian wide characters are accounted for.
    /// </summary>
    internal static class TuiText
    {
        /// <summary>Replaces tabs and drops control characters that would move the cursor.</summary>
        public static string Sanitize(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";

            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == '\t')
                    sb.Append("    ");
                else if (c == '\r')
                    continue;
                else if (c == '\u001b')
                    sb.Append(c);
                else if (char.IsControl(c))
                    continue;
                else
                    sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Truncates to <paramref name="maxWidth"/> terminal columns, appending an ellipsis
        /// when content is dropped. SGR sequences are preserved and reset afterwards.
        /// </summary>
        public static string Truncate(string text, int maxWidth)
        {
            if (maxWidth <= 0)
                return "";
            if (Style.VisibleWidth(text) <= maxWidth)
                return text;

            var sb = new StringBuilder(text.Length);
            int width = 0;
            bool sawColour = false;

            for (int i = 0; i < text.Length;)
            {
                char c = text[i];

                // Copy SGR sequences verbatim so colour survives the cut.
                if (c == '\u001b' && i + 1 < text.Length && text[i + 1] == '[')
                {
                    int j = i + 2;
                    while (j < text.Length && (char.IsDigit(text[j]) || text[j] == ';'))
                        j++;
                    if (j < text.Length && text[j] == 'm')
                    {
                        sb.Append(text, i, j - i + 1);
                        sawColour = true;
                        i = j + 1;
                        continue;
                    }
                }

                int charWidth = Style.CharWidth(c);
                if (width + charWidth > maxWidth - 1)
                {
                    sb.Append('…');
                    if (sawColour)
                        sb.Append(Style.Reset);
                    return sb.ToString();
                }

                sb.Append(c);
                width += charWidth;
                i++;
            }

            if (sawColour)
                sb.Append(Style.Reset);
            return sb.ToString();
        }

        /// <summary>Pads to exactly <paramref name="width"/> visible columns.</summary>
        public static string Pad(string text, int width)
        {
            int missing = width - Style.VisibleWidth(text);
            return missing > 0 ? text + new string(' ', missing) : text;
        }

        /// <summary>Truncates and pads, producing one fixed-width row.</summary>
        public static string Fit(string text, int width) => Pad(Truncate(Sanitize(text), width), width);
    }
}
