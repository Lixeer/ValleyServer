#pragma warning disable SYSLIB0050

using System;
using System.IO;
using System.Text.Json;

namespace HeadlessServer
{
    public static class ConfigLoader
    {
        public const string FileName = "config.json";

        private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        public static string ConfigPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName);

        public static ServerConfig Load(string[] args)
        {
            ServerConfig config = LoadOrCreate(ConfigPath);
            ApplyEnvironmentOverrides(config);
            ApplyCommandLineOverrides(config, args);
            Normalize(config);
            Validate(config);
            ServerConfig.Current = config;
            Log.ConfigureFromConfig(config.Logging.MinimumLevel);
            Log.ConfigureFileLogging(
                config.Logging.EnableFileLogging,
                config.Logging.ResolveLogsRoot(),
                config.Logging.RetentionDays);
            LogEffectiveConfig(config);
            return config;
        }

        public static bool Save()
        {
            try
            {
                File.WriteAllText(ConfigPath, JsonSerializer.Serialize(ServerConfig.Current, WriteOptions));
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Config", $"Could not write {ConfigPath}: {ex.Message}");
                return false;
            }
        }

        private static ServerConfig LoadOrCreate(string path)
        {
            if (!File.Exists(path))
            {
                var defaults = new ServerConfig();
                try
                {
                    File.WriteAllText(path, JsonSerializer.Serialize(defaults, WriteOptions));
                    Log.Info("Config", $"Wrote default configuration to {path}");
                }
                catch (Exception ex)
                {
                    Log.Warn("Config", $"Could not write default configuration to {path}: {ex.Message}");
                }
                return defaults;
            }

            try
            {
                string json = File.ReadAllText(path);
                ServerConfig? loaded = JsonSerializer.Deserialize<ServerConfig>(json, ReadOptions);
                if (loaded == null)
                {
                    Log.Warn("Config", $"{path} contained no configuration object; using defaults.");
                    return new ServerConfig();
                }
                Log.Info("Config", $"Loaded configuration from {path}");
                return loaded;
            }
            catch (Exception ex)
            {
                Log.Error("Config", $"Failed to read {path}: {ex.Message}");
                Log.Warn("Config", "Using built-in defaults; fix the file and restart to apply it.");
                return new ServerConfig();
            }
        }

        private static void ApplyEnvironmentOverrides(ServerConfig config)
        {
            string? contentPath = Environment.GetEnvironmentVariable("VALLEY_CONTENT_PATH");
            if (!string.IsNullOrWhiteSpace(contentPath))
                config.Paths.ContentPath = contentPath!;

            string? savesPath = Environment.GetEnvironmentVariable("VALLEY_SAVES_PATH");
            if (!string.IsNullOrWhiteSpace(savesPath))
                config.Paths.SavesDirectory = savesPath!;

            string? logsPath = Environment.GetEnvironmentVariable("VALLEY_LOGS_PATH");
            if (!string.IsNullOrWhiteSpace(logsPath))
                config.Logging.LogsDirectory = logsPath!;

            string? backupsPath = Environment.GetEnvironmentVariable("VALLEY_BACKUPS_PATH");
            if (!string.IsNullOrWhiteSpace(backupsPath))
                config.Backup.Directory = backupsPath!;
        }

        private static void ApplyCommandLineOverrides(ServerConfig config, string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    if (int.TryParse(args[i + 1], out int port) && port is >= 1024 and <= 65535)
                        config.Network.Port = port;
                    else
                        Log.Warn("Config", $"Ignoring invalid --port '{args[i + 1]}'; keeping {config.Network.Port}.");
                }
                else if (string.Equals(args[i], "--saves-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    config.Paths.SavesDirectory = args[i + 1];
                }
            }
        }

        private static void Normalize(ServerConfig config)
        {
            config.Network ??= new ServerConfig.NetworkSection();
            config.World ??= new ServerConfig.WorldSection();
            config.Simulation ??= new ServerConfig.SimulationSection();
            config.Paths ??= new ServerConfig.PathsSection();
            config.Logging ??= new ServerConfig.LoggingSection();
            config.Backup ??= new ServerConfig.BackupSection();

            config.World.FarmName = config.World.FarmName?.Trim() ?? "";
            config.World.HostName = config.World.HostName?.Trim() ?? "";
            config.Paths.ContentPath = config.Paths.ContentPath?.Trim() ?? "";
            config.Paths.SavesDirectory = config.Paths.SavesDirectory?.Trim() ?? "";
            config.Paths.SaveDirectory = null; // drop obsolete field on save
        }

        private static void Validate(ServerConfig config)
        {
            ServerConfig.NetworkSection network = config.Network;
            network.Port = RequireRange("Network.Port", network.Port, 1024, 65535, 24642);
            network.MaxConnections = RequireRange("Network.MaxConnections", network.MaxConnections, 1, 1024, 16);
            network.ConnectionTimeoutSeconds = RequireRange("Network.ConnectionTimeoutSeconds", network.ConnectionTimeoutSeconds, 1f, 600f, 30f);
            network.PingIntervalSeconds = RequireRange("Network.PingIntervalSeconds", network.PingIntervalSeconds, 0.5f, 600f, 5f);
            network.MaximumTransmissionUnit = RequireRange("Network.MaximumTransmissionUnit", network.MaximumTransmissionUnit, 512, 65535, 1200);

            ServerConfig.WorldSection world = config.World;
            world.FarmType = RequireRange("World.FarmType", world.FarmType, 0, 6, 0);
            world.FarmName = RequireText("World.FarmName", world.FarmName, "HeadlessFarm");
            world.HostName = RequireText("World.HostName", world.HostName, "Host");
            world.StartingCabins = RequireRange("World.StartingCabins", world.StartingCabins, 0, 32, 4);
            world.MaxFarmhands = RequireRange("World.MaxFarmhands", world.MaxFarmhands, 1, 32, 4);
            world.StarterParsnipSeeds = RequireRange("World.StarterParsnipSeeds", world.StarterParsnipSeeds, 0, 999, 15);

            config.Simulation.MillisecondsPerTenMinutes = RequireRange(
                "Simulation.MillisecondsPerTenMinutes", config.Simulation.MillisecondsPerTenMinutes, 100, 3600000, 7000);

            config.Paths.SavesDirectory = RequireText("Paths.SavesDirectory", config.Paths.SavesDirectory, "saves");
            config.Logging.LogsDirectory = RequireText("Logging.LogsDirectory", config.Logging.LogsDirectory, "logs");
            config.Logging.RetentionDays = RequireRange("Logging.RetentionDays", config.Logging.RetentionDays, 0, 3650, 14);
            config.Backup.Directory = RequireText("Backup.Directory", config.Backup.Directory, "backups");
            config.Backup.MaxBackupsPerWorld = RequireRange("Backup.MaxBackupsPerWorld", config.Backup.MaxBackupsPerWorld, 0, 1000, 14);
        }

        private static int RequireRange(string key, int value, int min, int max, int fallback)
        {
            if (value < min || value > max)
            {
                Log.Warn("Config", $"{key} = {value} is outside [{min}, {max}]; using {fallback}.");
                return fallback;
            }
            return value;
        }

        private static float RequireRange(string key, float value, float min, float max, float fallback)
        {
            if (float.IsNaN(value) || value < min || value > max)
            {
                Log.Warn("Config", $"{key} = {value} is outside [{min}, {max}]; using {fallback}.");
                return fallback;
            }
            return value;
        }

        private static string RequireText(string key, string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                Log.Warn("Config", $"{key} is empty; using \"{fallback}\".");
                return fallback;
            }
            return value;
        }

        private static void LogEffectiveConfig(ServerConfig config)
        {
            ServerConfig.NetworkSection network = config.Network;
            ServerConfig.WorldSection world = config.World;
            string contentPath = string.IsNullOrWhiteSpace(config.Paths.ContentPath) ? "(auto)" : config.Paths.ContentPath;

            Log.Info("Config", "Effective configuration:");
            Log.Info("Config", $"  Network     Port={network.Port} MaxConnections={network.MaxConnections} " +
                              $"Timeout={network.ConnectionTimeoutSeconds}s Ping={network.PingIntervalSeconds}s MTU={network.MaximumTransmissionUnit}");
            Log.Info("Config", $"  World       FarmType={world.FarmType} FarmName={world.FarmName} HostName={world.HostName} " +
                              $"Seed={world.Seed} StartingCabins={world.StartingCabins} MaxFarmhands={world.MaxFarmhands}");
            Log.Info("Config", $"  Simulation  MillisecondsPerTenMinutes={config.Simulation.MillisecondsPerTenMinutes}");
            Log.Info("Config", $"  Paths       ContentPath={contentPath} SavesDirectory={config.Paths.ResolveSavesRoot()}");
            string fileLogStatus = config.Logging.EnableFileLogging
                ? $"{Log.CurrentLogFilePath ?? config.Logging.ResolveLogsRoot()} (retention={config.Logging.RetentionDays}d)"
                : "disabled";
            Log.Info("Config", $"  Logging     MinimumLevel={Log.MinimumLevel}{(Log.LevelLockedByOverride ? " (override)" : "")} File={fileLogStatus}");
            string backupStatus = config.Backup.Enabled
                ? $"{config.Backup.ResolveBackupsRoot()} (overnight={config.Backup.AutoBackupOnOvernight}, shutdown={config.Backup.AutoBackupOnShutdown}, keep={config.Backup.MaxBackupsPerWorld})"
                : "disabled";
            Log.Info("Config", $"  Backup      {backupStatus}");
        }
    }
}
