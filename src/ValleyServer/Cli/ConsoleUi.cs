using System;
using System.Collections.Generic;
using System.Linq;

namespace HeadlessServer.Cli
{
    /// <summary>
    /// Presentation helpers for operator-facing command output (help, status, saves, ...).
    /// Unlike <see cref="Log"/>, these lines carry no timestamp/level gutter: they are
    /// direct answers to something the operator typed.
    /// </summary>
    public static class ConsoleUi
    {
        private const string Indent = "  ";

        /// <summary>Section title, e.g. <c>── Players (2) ─────────</c>.</summary>
        public static void Heading(string title, string? detail = null)
        {
            string text = Style.Paint(title, Style.Bold, Style.BrightWhite);
            if (!string.IsNullOrEmpty(detail))
                text += " " + Style.Paint(detail, Style.Gray);

            int ruleLength = Math.Max(4, 56 - Style.VisibleWidth(text));
            Terminal.WriteLine();
            Terminal.WriteLine(Indent + Style.Paint("── ", Style.Gray) + text + " " + Style.Paint(new string('─', ruleLength), Style.Gray));
        }

        /// <summary>Aligned <c>key  value</c> line.</summary>
        public static void Field(string key, string value, int keyWidth = 12) =>
            Terminal.WriteLine(Indent + "  " + Style.Paint(key.PadRight(keyWidth), Style.Gray) + value);

        /// <summary>Plain indented line.</summary>
        public static void Line(string text = "") => Terminal.WriteLine(text.Length == 0 ? "" : Indent + "  " + text);

        /// <summary>Muted hint line.</summary>
        public static void Hint(string text) => Terminal.WriteLine(Indent + "  " + Style.Paint(text, Style.Gray));

        /// <summary>
        /// Column-aligned table. Cells may already contain colour codes; widths are measured on visible text.
        /// </summary>
        public static void Table(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
        {
            int columns = headers.Count;
            var widths = new int[columns];
            for (int c = 0; c < columns; c++)
            {
                widths[c] = Style.VisibleWidth(headers[c]);
                foreach (var row in rows)
                {
                    if (c < row.Count)
                        widths[c] = Math.Max(widths[c], Style.VisibleWidth(row[c]));
                }
            }

            string Render(IReadOnlyList<string> cells, bool header)
            {
                var parts = new List<string>(columns);
                for (int c = 0; c < columns; c++)
                {
                    string cell = c < cells.Count ? cells[c] : "";
                    if (header)
                        cell = Style.Paint(cell, Style.Gray, Style.Underline);
                    parts.Add(c == columns - 1 ? cell : Style.PadVisible(cell, widths[c]));
                }
                return Indent + "  " + string.Join("   ", parts).TrimEnd();
            }

            Terminal.WriteLine(Render(headers, header: true));
            foreach (var row in rows)
                Terminal.WriteLine(Render(row, header: false));
        }

        /// <summary>Rounded frame around <paramref name="rows"/>.</summary>
        public static void Box(IReadOnlyList<string> rows, string borderColor)
        {
            int inner = rows.Count == 0 ? 0 : rows.Max(Style.VisibleWidth);
            string horizontal = new string('─', inner + 4);

            Terminal.WriteLine();
            Terminal.WriteLine(Indent + Style.Paint("╭" + horizontal + "╮", borderColor));
            foreach (string row in rows)
            {
                Terminal.WriteLine(Indent + Style.Paint("│", borderColor) + "  " + Style.PadVisible(row, inner) + "  " + Style.Paint("│", borderColor));
            }
            Terminal.WriteLine(Indent + Style.Paint("╰" + horizontal + "╯", borderColor));
            Terminal.WriteLine();
        }
    }
}
