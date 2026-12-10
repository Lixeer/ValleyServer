using System;
using System.Globalization;
using System.Text;

namespace HeadlessServer.Cli
{
    /// <summary>Severity of a log entry, from most to least verbose.</summary>
    public enum LogLevel
    {
        Trace = 0,
        Debug = 1,
        Info = 2,
        Warn = 3,
        Error = 4,
        Fatal = 5,
        Off = 6
    }

    /// <summary>One rendered entry, published for the TUI's log panel.</summary>
    public sealed class LogEntryEventArgs : EventArgs
    {
        public LogEntryEventArgs(LogLevel level, string category, DateTime timestamp, string text)
        {
            Level = level;
            Category = category;
            Timestamp = timestamp;
            Text = text;
        }

        public LogLevel Level { get; }
        public string Category { get; }
        public DateTime Timestamp { get; }

        /// <summary>Fully rendered entry (ANSI colours, possibly multi-line).</summary>
        public string Text { get; }
    }

    /// <summary>
    /// Structured, coloured, level-filtered console logger.
    ///
    /// Layout of one entry:
    /// <code>
    /// 21:45:01.123  INFO   Config      Loaded configuration from E:\...\config.json
    /// </code>
    /// Continuation lines (multi-line messages, exception stack traces) are indented to the
    /// message column so the timestamp / level / category gutter stays clean.
    /// </summary>
    public static class Log
    {
        private const int CategoryWidth = 10;
        private static readonly int GutterWidth = "HH:mm:ss.fff".Length + 2 + 5 + 2 + CategoryWidth + 1;

        private static readonly string[] CategoryPalette =
        {
            Style.Cyan, Style.Magenta, Style.Blue, Style.BrightCyan,
            Style.BrightMagenta, Style.BrightBlue, Style.Green, Style.BrightGreen
        };

        /// <summary>Entries below this level are discarded.</summary>
        public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

        /// <summary>True once the level was fixed by a command-line flag or environment variable.</summary>
        public static bool LevelLockedByOverride { get; private set; }

        public static bool IsEnabled(LogLevel level) => level >= MinimumLevel && level != LogLevel.Off;

        /// <summary>
        /// Raised for every entry accepted by the filter. The TUI subscribes; plain console
        /// mode ignores it and renders through <see cref="Terminal"/> as before.
        /// </summary>
        public static event Action<LogEntryEventArgs>? EntryWritten;

        public static void Trace(string category, string message) => Write(LogLevel.Trace, category, message);
        public static void Debug(string category, string message) => Write(LogLevel.Debug, category, message);
        public static void Info(string category, string message) => Write(LogLevel.Info, category, message);
        public static void Warn(string category, string message, Exception? exception = null) => Write(LogLevel.Warn, category, message, exception);
        public static void Error(string category, string message, Exception? exception = null) => Write(LogLevel.Error, category, message, exception);
        public static void Fatal(string category, string message, Exception? exception = null) => Write(LogLevel.Fatal, category, message, exception);

        /// <summary>Writes one entry if <paramref name="level"/> passes the filter.</summary>
        public static void Write(LogLevel level, string category, string message, Exception? exception = null)
        {
            if (!IsEnabled(level))
                return;

            DateTime now = DateTime.Now;
            string timestamp = now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
            var sb = new StringBuilder(128);
            sb.Append(Style.Paint(timestamp, Style.Gray)).Append("  ");
            sb.Append(LevelBadge(level)).Append("  ");
            sb.Append(Style.Paint(category.PadRight(CategoryWidth), CategoryColor(category))).Append(' ');

            string body = exception == null ? message : $"{message}: {exception.Message}";
            string[] lines = body.Replace("\r\n", "\n").Split('\n');
            string indent = new string(' ', GutterWidth);

            sb.Append(PaintMessage(level, lines[0]));
            for (int i = 1; i < lines.Length; i++)
                sb.Append('\n').Append(indent).Append(PaintMessage(level, lines[i]));

            if (exception != null)
            {
                string type = exception.GetType().FullName ?? exception.GetType().Name;
                sb.Append('\n').Append(indent).Append(Style.Paint(type, Style.Gray));
                if (!string.IsNullOrEmpty(exception.StackTrace))
                {
                    foreach (string frame in exception.StackTrace.Replace("\r\n", "\n").Split('\n'))
                        sb.Append('\n').Append(indent).Append(Style.Paint(frame.TrimEnd(), Style.Gray));
                }
                for (Exception? inner = exception.InnerException; inner != null; inner = inner.InnerException)
                {
                    sb.Append('\n').Append(indent)
                      .Append(Style.Paint($"---> {inner.GetType().Name}: {inner.Message}", Style.Gray));
                }
            }

            string text = sb.ToString();
            if (Terminal.Sink != null)
            {
                EntryWritten?.Invoke(new LogEntryEventArgs(level, category, now, text));
                return;
            }

            Terminal.WriteLine(text);
        }

        // ---------------------------------------------------------------- level configuration

        /// <summary>
        /// Applies <c>--log-level &lt;level&gt;</c>, <c>--verbose</c>/<c>-v</c>, <c>--quiet</c>/<c>-q</c>,
        /// or <c>VALLEY_LOG_LEVEL</c>. Any of these wins over <c>config.json</c>.
        /// </summary>
        public static void ConfigureFromArgs(string[] args)
        {
            string? requested = Environment.GetEnvironmentVariable("VALLEY_LOG_LEVEL");

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a.Equals("--log-level", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    requested = args[i + 1];
                else if (a.StartsWith("--log-level=", StringComparison.OrdinalIgnoreCase))
                    requested = a["--log-level=".Length..];
                else if (a.Equals("--verbose", StringComparison.OrdinalIgnoreCase) || a == "-v")
                    requested = "debug";
                else if (a.Equals("--quiet", StringComparison.OrdinalIgnoreCase) || a == "-q")
                    requested = "warn";
            }

            if (string.IsNullOrWhiteSpace(requested))
                return;

            if (TryParseLevel(requested, out LogLevel level))
            {
                MinimumLevel = level;
                LevelLockedByOverride = true;
            }
            else
            {
                Warn("Log", $"Unknown log level '{requested}'; expected trace, debug, info, warn, error, fatal or off.");
            }
        }

        /// <summary>Applies the level from <c>config.json</c> unless an override already fixed it.</summary>
        public static void ConfigureFromConfig(string? configured)
        {
            if (LevelLockedByOverride || string.IsNullOrWhiteSpace(configured))
                return;

            if (TryParseLevel(configured, out LogLevel level))
                MinimumLevel = level;
            else
                Warn("Config", $"Logging.MinimumLevel '{configured}' is not a valid level; keeping {MinimumLevel}.");
        }

        public static bool TryParseLevel(string? text, out LogLevel level)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "trace": case "verbose": case "all": level = LogLevel.Trace; return true;
                case "debug": level = LogLevel.Debug; return true;
                case "info": case "information": level = LogLevel.Info; return true;
                case "warn": case "warning": level = LogLevel.Warn; return true;
                case "error": level = LogLevel.Error; return true;
                case "fatal": case "critical": level = LogLevel.Fatal; return true;
                case "off": case "none": level = LogLevel.Off; return true;
                default: level = LogLevel.Info; return false;
            }
        }

        // ---------------------------------------------------------------- rendering

        private static string LevelBadge(LogLevel level) => level switch
        {
            LogLevel.Trace => Style.Paint("TRACE", Style.Gray),
            LogLevel.Debug => Style.Paint("DEBUG", Style.Blue),
            LogLevel.Info => Style.Paint("INFO ", Style.Bold, Style.Green),
            LogLevel.Warn => Style.Paint("WARN ", Style.Bold, Style.Yellow),
            LogLevel.Error => Style.Paint("ERROR", Style.Bold, Style.Red),
            LogLevel.Fatal => Style.Paint("FATAL", Style.Bold, Style.BrightWhite, Style.OnRed),
            _ => level.ToString().ToUpperInvariant().PadRight(5)
        };

        private static string PaintMessage(LogLevel level, string text) => level switch
        {
            LogLevel.Trace => Style.Paint(text, Style.Gray),
            LogLevel.Debug => Style.Paint(text, Style.Gray),
            LogLevel.Warn => Style.Paint(text, Style.Yellow),
            LogLevel.Error => Style.Paint(text, Style.BrightRed),
            LogLevel.Fatal => Style.Paint(text, Style.Bold, Style.BrightRed),
            _ => text
        };

        /// <summary>Stable per-category colour (FNV-1a hash, so it never changes between runs).</summary>
        private static string CategoryColor(string category)
        {
            uint hash = 2166136261;
            foreach (char c in category)
            {
                hash ^= c;
                hash *= 16777619;
            }
            return CategoryPalette[hash % (uint)CategoryPalette.Length];
        }
    }
}
