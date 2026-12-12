#pragma warning disable SYSLIB0050

using System;
using System.IO;
using System.Text.Json.Serialization;

namespace HeadlessServer
{
    /// <summary>
    /// Layered, file-backed configuration for the headless dedicated server.
    /// Values are read from <c>config.json</c> beside the executable by <see cref="ConfigLoader"/>.
    /// </summary>
    public sealed class ServerConfig
    {
        public static ServerConfig Current { get; internal set; } = new ServerConfig();

        public NetworkSection Network { get; set; } = new NetworkSection();
        public WorldSection World { get; set; } = new WorldSection();
        public SimulationSection Simulation { get; set; } = new SimulationSection();
        public PathsSection Paths { get; set; } = new PathsSection();
        public LoggingSection Logging { get; set; } = new LoggingSection();
        public BackupSection Backup { get; set; } = new BackupSection();

        public sealed class BackupSection
        {
            /// <summary>Master switch for automatic compressed world backups.</summary>
            public bool Enabled { get; set; } = true;

            /// <summary>
            /// Directory holding compressed backup archives (<c>backups/&lt;WorldFolder&gt;/*.zip</c>).
            /// Relative paths resolve beside the executable. Overridable via <c>VALLEY_BACKUPS_PATH</c>.
            /// </summary>
            public string Directory { get; set; } = "backups";

            /// <summary>Whether to automatically create a backup archive after each overnight save.</summary>
            public bool AutoBackupOnOvernight { get; set; } = true;

            /// <summary>Whether to automatically create a backup archive after saving during graceful shutdown.</summary>
            public bool AutoBackupOnShutdown { get; set; } = true;

            /// <summary>Maximum number of zip archives retained per world (<c>0</c> keeps all).</summary>
            public int MaxBackupsPerWorld { get; set; } = 14;

            public string ResolveBackupsRoot()
            {
                string dir = string.IsNullOrWhiteSpace(Directory) ? "backups" : Directory.Trim();
                return Path.IsPathRooted(dir)
                    ? Path.GetFullPath(dir)
                    : Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dir));
            }
        }

        public sealed class LoggingSection
        {
            /// <summary>
            /// Lowest severity written to the console and log file: Trace, Debug, Info, Warn, Error, Fatal or Off.
            /// <c>--log-level</c>, <c>--verbose</c>, <c>--quiet</c> and <c>VALLEY_LOG_LEVEL</c> take precedence.
            /// </summary>
            public string MinimumLevel { get; set; } = "Info";

            /// <summary>
            /// Whether to mirror all log entries as plain text (without ANSI color codes)
            /// into daily files under <see cref="LogsDirectory"/> (<c>valleyserver-YYYY-MM-DD.log</c>).
            /// </summary>
            public bool EnableFileLogging { get; set; } = true;

            /// <summary>
            /// Directory holding daily plain-text log files. Relative paths resolve beside the executable.
            /// Overridable via <c>VALLEY_LOGS_PATH</c>.
            /// </summary>
            public string LogsDirectory { get; set; } = "logs";

            /// <summary>
            /// Number of days to retain daily log files (<c>0</c> disables automatic deletion).
            /// </summary>
            public int RetentionDays { get; set; } = 14;

            public string ResolveLogsRoot()
            {
                string dir = string.IsNullOrWhiteSpace(LogsDirectory) ? "logs" : LogsDirectory.Trim();
                return Path.IsPathRooted(dir)
                    ? Path.GetFullPath(dir)
                    : Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dir));
            }
        }

        public sealed class NetworkSection
        {
            public int Port { get; set; } = 24642;
            public int MaxConnections { get; set; } = 16;
            public float ConnectionTimeoutSeconds { get; set; } = 30f;
            public float PingIntervalSeconds { get; set; } = 5f;
            public int MaximumTransmissionUnit { get; set; } = 1200;
        }

        public sealed class WorldSection
        {
            public int FarmType { get; set; } = 0;
            public string FarmName { get; set; } = "HeadlessFarm";
            public string HostName { get; set; } = "Host";
            public ulong Seed { get; set; } = 0;
            public int StartingCabins { get; set; } = 4;
            public bool CabinsSeparate { get; set; } = false;
            public int MaxFarmhands { get; set; } = 4;
            public int StarterParsnipSeeds { get; set; } = 15;
            public string BuildingPermission { get; set; } = "On";
            public string BundleType { get; set; } = "Default";
        }

        public sealed class SimulationSection
        {
            public int MillisecondsPerTenMinutes { get; set; } = 7000;
            public int PassoutGraceMilliseconds { get; set; } = 10000;
            public int PassoutKickTimeoutMilliseconds { get; set; } = 15000;
        }

        public sealed class PathsSection
        {
            /// <summary>
            /// Directory holding the game Content assets. Empty auto-detects;
            /// <c>VALLEY_CONTENT_PATH</c> takes precedence.
            /// </summary>
            public string ContentPath { get; set; } = "";

            /// <summary>
            /// Directory holding native Stardew Valley save folders (<c>&lt;FarmName&gt;_&lt;GameId&gt;</c>).
            /// Relative paths resolve beside the server executable. Overridable via <c>VALLEY_SAVES_PATH</c>.
            /// </summary>
            public string SavesDirectory { get; set; } = "saves";

            /// <summary>
            /// Legacy property alias kept so existing <c>config.json</c> files deserialize cleanly.
            /// </summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? SaveDirectory { get; set; }

            /// <summary>
            /// Save folder name under <see cref="SavesDirectory"/> to load on startup,
            /// <c>new</c> for a fresh world, or empty for the newest save.
            /// </summary>
            public string WorldSave { get; set; } = "";

            /// <summary>
            /// Whether to ask which world to load when running with an interactive console.
            /// </summary>
            public bool AskForWorldOnStartup { get; set; } = true;

            public string ResolveSavesRoot()
            {
                string dir = string.IsNullOrWhiteSpace(SavesDirectory) ? "saves" : SavesDirectory.Trim();
                return Path.IsPathRooted(dir)
                    ? Path.GetFullPath(dir)
                    : Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dir));
            }
        }
    }
}
