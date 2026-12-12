using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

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

    /// <summary>
    /// Structured, coloured, level-filtered console logger with synchronized plain-text
    /// daily file logging (<c>logs/valleyserver-YYYY-MM-DD.log</c>, no ANSI escape codes).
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
        private const string LogFilePrefix = "valleyserver-";
        private const string LogFileExtension = ".log";
        private static readonly int GutterWidth = "HH:mm:ss.fff".Length + 2 + 5 + 2 + CategoryWidth + 1;
        private static readonly int FileGutterWidth = "yyyy-MM-dd HH:mm:ss.fff".Length + 2 + 5 + 2 + CategoryWidth + 1;
        private static readonly Regex AnsiEscapeRegex = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        private static readonly object FileLock = new();
        private static bool _fileLoggingEnabled;
        private static string _logsDirectory = "";
        private static int _retentionDays = 14;
        private static DateTime _currentFileDate = DateTime.MinValue;
        private static StreamWriter? _fileWriter;
        private static string? _currentLogFilePath;

        private static readonly string[] CategoryPalette =
        {
            Style.Cyan, Style.Magenta, Style.Blue, Style.BrightCyan,
            Style.BrightMagenta, Style.BrightBlue, Style.Green, Style.BrightGreen
        };

        /// <summary>Entries below this level are discarded.</summary>
        public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

        /// <summary>True once the level was fixed by a command-line flag or environment variable.</summary>
        public static bool LevelLockedByOverride { get; private set; }

        /// <summary>Absolute path of the currently active daily log file, or null if file logging is disabled.</summary>
        public static string? CurrentLogFilePath
        {
            get { lock (FileLock) return _currentLogFilePath; }
        }

        public static bool IsEnabled(LogLevel level) => level >= MinimumLevel && level != LogLevel.Off;

        public static void Trace(string category, string message) => Write(LogLevel.Trace, category, message);
        public static void Debug(string category, string message) => Write(LogLevel.Debug, category, message);
        public static void Info(string category, string message) => Write(LogLevel.Info, category, message);
        public static void Warn(string category, string message, Exception? exception = null) => Write(LogLevel.Warn, category, message, exception);
        public static void Error(string category, string message, Exception? exception = null) => Write(LogLevel.Error, category, message, exception);
        public static void Fatal(string category, string message, Exception? exception = null) => Write(LogLevel.Fatal, category, message, exception);

        /// <summary>
        /// Configures daily plain-text file logging (<c>logs/valleyserver-YYYY-MM-DD.log</c>).
        /// </summary>
        public static void ConfigureFileLogging(bool enabled, string directory, int retentionDays = 14)
        {
            lock (FileLock)
            {
                CloseFileWriterLocked();

                _fileLoggingEnabled = enabled;
                _logsDirectory = string.IsNullOrWhiteSpace(directory)
                    ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs")
                    : Path.GetFullPath(directory);
                _retentionDays = Math.Max(0, retentionDays);
                _currentFileDate = DateTime.MinValue;
                _currentLogFilePath = null;

                if (_fileLoggingEnabled)
                {
                    EnsureFileWriterLocked(DateTime.Now);
                }
            }
        }

        /// <summary>Flushes and closes the active daily log file.</summary>
        public static void Shutdown()
        {
            lock (FileLock)
            {
                CloseFileWriterLocked();
            }
        }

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

            Terminal.WriteLine(sb.ToString());
            WritePlainToFile(now, level, category, lines, exception);
        }

        private static void WritePlainToFile(
            DateTime now,
            LogLevel level,
            string category,
            string[] lines,
            Exception? exception)
        {
            if (!_fileLoggingEnabled)
                return;

            string plainTimestamp = now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            string indent = new string(' ', FileGutterWidth);
            var pb = new StringBuilder(160);
            pb.Append(plainTimestamp).Append("  ");
            pb.Append(PlainLevelBadge(level)).Append("  ");
            pb.Append(StripAnsi(category).PadRight(CategoryWidth)).Append(' ');
            pb.Append(StripAnsi(lines[0]));

            for (int i = 1; i < lines.Length; i++)
                pb.Append(Environment.NewLine).Append(indent).Append(StripAnsi(lines[i]));

            if (exception != null)
            {
                string type = exception.GetType().FullName ?? exception.GetType().Name;
                pb.Append(Environment.NewLine).Append(indent).Append(type);
                if (!string.IsNullOrEmpty(exception.StackTrace))
                {
                    foreach (string frame in exception.StackTrace.Replace("\r\n", "\n").Split('\n'))
                        pb.Append(Environment.NewLine).Append(indent).Append(frame.TrimEnd());
                }
                for (Exception? inner = exception.InnerException; inner != null; inner = inner.InnerException)
                {
                    pb.Append(Environment.NewLine).Append(indent)
                      .Append($"---> {inner.GetType().Name}: {StripAnsi(inner.Message)}");
                }
            }

            lock (FileLock)
            {
                if (!_fileLoggingEnabled)
                    return;

                try
                {
                    EnsureFileWriterLocked(now);
                    _fileWriter?.WriteLine(pb.ToString());
                }
                catch
                {
                    // Never let disk I/O errors disrupt the server simulation loop.
                }
            }
        }

        private static void EnsureFileWriterLocked(DateTime now)
        {
            if (_fileWriter != null && _currentFileDate == now.Date)
                return;

            CloseFileWriterLocked();

            try
            {
                Directory.CreateDirectory(_logsDirectory);
                string fileName = $"{LogFilePrefix}{now:yyyy-MM-dd}{LogFileExtension}";
                string fullPath = Path.Combine(_logsDirectory, fileName);
                var stream = new FileStream(fullPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _fileWriter = new StreamWriter(stream, Utf8NoBom) { AutoFlush = true };
                _currentFileDate = now.Date;
                _currentLogFilePath = fullPath;

                PruneExpiredLogFilesLocked(now.Date);
            }
            catch
            {
                _fileWriter = null;
                _currentLogFilePath = null;
            }
        }

        private static void PruneExpiredLogFilesLocked(DateTime today)
        {
            if (_retentionDays <= 0 || !Directory.Exists(_logsDirectory))
                return;

            DateTime cutoff = today.AddDays(-_retentionDays);
            try
            {
                foreach (string file in Directory.GetFiles(_logsDirectory, $"{LogFilePrefix}*{LogFileExtension}"))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (!name.StartsWith(LogFilePrefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string datePart = name[LogFilePrefix.Length..];
                    if (DateTime.TryParseExact(datePart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime fileDate) &&
                        fileDate < cutoff)
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            catch
            {
            }
        }

        private static void CloseFileWriterLocked()
        {
            if (_fileWriter == null)
                return;

            try
            {
                _fileWriter.Flush();
                _fileWriter.Dispose();
            }
            catch
            {
            }
            finally
            {
                _fileWriter = null;
            }
        }

        private static string StripAnsi(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('\x1B') < 0)
                return text;
            return AnsiEscapeRegex.Replace(text, string.Empty);
        }

        private static string PlainLevelBadge(LogLevel level) => level switch
        {
            LogLevel.Trace => "TRACE",
            LogLevel.Debug => "DEBUG",
            LogLevel.Info => "INFO ",
            LogLevel.Warn => "WARN ",
            LogLevel.Error => "ERROR",
            LogLevel.Fatal => "FATAL",
            _ => level.ToString().ToUpperInvariant().PadRight(5)
        };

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
