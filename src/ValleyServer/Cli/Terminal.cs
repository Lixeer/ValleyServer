using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace HeadlessServer.Cli
{
    /// <summary>
    /// Destination for console lines. The full-screen TUI installs one so every existing
    /// <c>Terminal.WriteLine</c> caller is captured into a panel instead of tearing through
    /// the alternate screen.
    /// </summary>
    public interface IConsoleSink
    {
        void WriteLine(string text);
    }

    /// <summary>
    /// Owns the process console: colour capability detection, a single output lock, and the
    /// optional live input prompt pinned to the bottom line.
    ///
    /// Every write goes through <see cref="WriteLine"/> so that log lines produced by any thread
    /// never tear through each other or through the text the operator is typing.
    /// </summary>
    public static class Terminal
    {
        private static readonly object sync = new object();
        private static bool initialized;

        // Live prompt state; guarded by sync.
        private static bool promptVisible;
        private static string promptLabel = "";
        private static readonly StringBuilder promptBuffer = new StringBuilder();

        /// <summary>True when ANSI escape sequences are emitted.</summary>
        public static bool UseColor { get; private set; }

        /// <summary>True when stdout is a real terminal (not redirected to a file or pipe).</summary>
        public static bool IsInteractive { get; private set; }

        /// <summary>Lock shared by every component that writes to the console.</summary>
        internal static object Sync => sync;

        /// <summary>
        /// When set (the TUI installs one), every line is diverted there instead of stdout.
        /// Prompt handling is suspended too: the TUI owns the whole screen.
        /// </summary>
        public static IConsoleSink? Sink { get; set; }

        /// <summary>
        /// Detects colour support once. Colour is disabled by <c>--no-color</c>, the
        /// <c>NO_COLOR</c> convention, redirected output, or a console without VT support.
        /// <c>--color</c> / <c>FORCE_COLOR</c> force it on (useful under service managers that capture ANSI).
        /// </summary>
        public static void Initialize(string[] args)
        {
            if (initialized)
                return;
            initialized = true;

            try { Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false); }
            catch { /* Some hosts refuse encoding changes; keep the default. */ }

            IsInteractive = !Console.IsOutputRedirected;

            bool forceOff = HasFlag(args, "--no-color") || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
            bool forceOn = HasFlag(args, "--color") || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FORCE_COLOR"));

            if (forceOff)
                UseColor = false;
            else if (forceOn)
            {
                TryEnableVirtualTerminal();
                UseColor = true;
            }
            else
                UseColor = IsInteractive && !IsDumbTerminal() && TryEnableVirtualTerminal();
        }

        /// <summary>Writes one line, temporarily lifting the live prompt out of the way.</summary>
        public static void WriteLine(string text = "")
        {
            IConsoleSink? sink = Sink;
            if (sink != null)
            {
                sink.WriteLine(text);
                return;
            }

            lock (sync)
            {
                ClearPromptLine();
                Console.Out.Write(text);
                Console.Out.Write('\n');
                DrawPromptLine();
                Console.Out.Flush();
            }
        }

        /// <summary>Writes text without a trailing newline (only safe while no live prompt is shown).</summary>
        public static void Write(string text)
        {
            IConsoleSink? sink = Sink;
            if (sink != null)
            {
                sink.WriteLine(text);
                return;
            }

            lock (sync)
            {
                Console.Out.Write(text);
                Console.Out.Flush();
            }
        }

        // ---------------------------------------------------------------- live prompt

        /// <summary>Whether the bottom-line live prompt can be used in this console.</summary>
        public static bool SupportsLivePrompt => UseColor && IsInteractive && !Console.IsInputRedirected;

        internal static void ShowPrompt(string label)
        {
            lock (sync)
            {
                promptLabel = label;
                promptVisible = true;
                DrawPromptLine();
                Console.Out.Flush();
            }
        }

        /// <summary>Removes the live prompt permanently (used on shutdown).</summary>
        public static void HidePrompt()
        {
            lock (sync)
            {
                if (!promptVisible)
                    return;
                ClearPromptLine();
                promptVisible = false;
                Console.Out.Flush();
            }
        }

        /// <summary>Runs <paramref name="edit"/> on the input buffer under the output lock and redraws.</summary>
        internal static void EditPrompt(Action<StringBuilder> edit)
        {
            lock (sync)
            {
                edit(promptBuffer);
                if (promptVisible)
                {
                    ClearPromptLine();
                    DrawPromptLine();
                    Console.Out.Flush();
                }
            }
        }

        /// <summary>Takes the typed line, echoes it into the scrollback, and resets the prompt.</summary>
        internal static string SubmitPrompt()
        {
            lock (sync)
            {
                string line = promptBuffer.ToString();
                promptBuffer.Clear();
                ClearPromptLine();
                if (line.Trim().Length > 0)
                    Console.Out.Write(promptLabel + Style.Paint(line, Style.Bold) + "\n");
                DrawPromptLine();
                Console.Out.Flush();
                return line;
            }
        }

        private static void ClearPromptLine()
        {
            if (promptVisible)
                Console.Out.Write("\r\u001b[2K");
        }

        private static void DrawPromptLine()
        {
            if (!promptVisible)
                return;

            // Keep the prompt on a single physical row: show only the tail that fits.
            int width = SafeWindowWidth();
            int room = Math.Max(8, width - Style.VisibleWidth(promptLabel) - 2);
            string text = promptBuffer.ToString();
            int start = text.Length;
            int used = 0;
            while (start > 0)
            {
                int w = Style.CharWidth(text[start - 1]);
                if (used + w > room)
                    break;
                used += w;
                start--;
            }

            string visible = start > 0 ? "…" + text[start..] : text;
            Console.Out.Write(promptLabel + visible);
        }

        private static int SafeWindowWidth()
        {
            try
            {
                int w = Console.WindowWidth;
                return w > 0 ? w : 120;
            }
            catch
            {
                return 120;
            }
        }

        // ---------------------------------------------------------------- capability detection

        private static bool HasFlag(string[] args, string flag)
        {
            foreach (string a in args)
            {
                if (string.Equals(a, flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool IsDumbTerminal() =>
            string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase);

        private const int StdOutputHandle = -11;
        private const uint EnableVirtualTerminalProcessing = 0x0004;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

        private static bool TryEnableVirtualTerminal()
        {
            if (!OperatingSystem.IsWindows())
                return true; // POSIX terminals understand ANSI natively.

            try
            {
                IntPtr handle = GetStdHandle(StdOutputHandle);
                if (handle == IntPtr.Zero || handle == new IntPtr(-1))
                    return false;
                if (!GetConsoleMode(handle, out uint mode))
                    return false;
                if ((mode & EnableVirtualTerminalProcessing) != 0)
                    return true;
                return SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
            }
            catch
            {
                return false;
            }
        }
    }
}
