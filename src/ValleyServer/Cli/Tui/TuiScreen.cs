using System;
using System.Collections.Generic;
using System.Text;

namespace HeadlessServer.Cli.Tui
{
    /// <summary>
    /// Alternate-screen frame buffer. Rows are compared with the previous frame and only
    /// changed ones are rewritten, so a 12.5 Hz refresh does not flicker or scroll.
    /// </summary>
    internal sealed class TuiScreen
    {
        private const string EnterAlternateScreen = "\u001b[?1049h";
        private const string LeaveAlternateScreen = "\u001b[?1049l";
        private const string HideCursor = "\u001b[?25l";
        private const string ShowCursor = "\u001b[?25h";
        private const string DisableWrap = "\u001b[?7l";
        private const string EnableWrap = "\u001b[?7h";
        private const string EnableMouse = "\u001b[?1000h\u001b[?1006h";
        private const string DisableMouse = "\u001b[?1000l\u001b[?1006l";

        private readonly List<string> previous = new();
        private bool entered;

        public int Width { get; private set; } = 120;
        public int Height { get; private set; } = 30;

        public void Enter()
        {
            if (entered)
                return;

            entered = true;
            var sb = new StringBuilder();
            sb.Append(EnterAlternateScreen);
            sb.Append(HideCursor);
            sb.Append(DisableWrap);
            sb.Append("\u001b[2J\u001b[H");
            if (!Console.IsInputRedirected)
                sb.Append(EnableMouse);
            Write(sb.ToString());

            Measure();
            previous.Clear();
        }

        public void Exit()
        {
            if (!entered)
                return;

            entered = false;
            var sb = new StringBuilder();
            sb.Append(Style.Reset);
            sb.Append(DisableMouse);
            sb.Append(EnableWrap);
            sb.Append(ShowCursor);
            sb.Append(LeaveAlternateScreen);
            Write(sb.ToString());
        }

        /// <summary>Re-reads the terminal size. Returns true when it changed.</summary>
        public bool Measure()
        {
            int width;
            int height;
            try
            {
                width = Console.WindowWidth;
                height = Console.WindowHeight;
            }
            catch
            {
                width = 120;
                height = 30;
            }

            if (width <= 0)
                width = 120;
            if (height <= 0)
                height = 30;

            // The dashboard needs room for its three zones; clamp instead of drawing nonsense.
            width = Math.Max(width, 50);
            height = Math.Max(height, 14);

            bool changed = width != Width || height != Height;
            Width = width;
            Height = height;
            if (changed)
                Clear();
            return changed;
        }

        public void Clear()
        {
            previous.Clear();
            Write("\u001b[2J\u001b[H");
        }

        public void Invalidate() => previous.Clear();

        /// <summary>
        /// Writes one frame. <paramref name="rows"/> shorter than the screen is padded with
        /// blank rows; every row is trimmed/padded to exactly <see cref="Width"/> columns.
        /// </summary>
        public void Render(IReadOnlyList<string> rows, int cursorRow, int cursorColumn, bool showCursor)
        {
            while (previous.Count < Height)
                previous.Add("");

            var sb = new StringBuilder(rows.Count * (Width + 16));
            for (int y = 0; y < Height; y++)
            {
                string row = y < rows.Count ? rows[y] ?? "" : "";
                string fitted = TuiText.Fit(row, Width);
                if (previous[y] == fitted)
                    continue;

                sb.Append("\u001b[").Append(y + 1).Append(";1H");
                sb.Append(Style.Reset).Append(fitted);
                previous[y] = fitted;
            }

            if (showCursor)
            {
                int row = Math.Clamp(cursorRow, 0, Height - 1);
                int column = Math.Clamp(cursorColumn, 0, Width - 1);
                sb.Append("\u001b[").Append(row + 1).Append(';').Append(column + 1).Append('H').Append(ShowCursor);
            }
            else
            {
                sb.Append(HideCursor);
            }

            if (sb.Length > 0)
                Write(sb.ToString());
        }

        private static void Write(string text)
        {
            try
            {
                Console.Out.Write(text);
                Console.Out.Flush();
            }
            catch
            {
                // The console disappeared (window closed, service stop). The input loop will
                // notice EOF and the shutdown path restores what it can.
            }
        }
    }
}
