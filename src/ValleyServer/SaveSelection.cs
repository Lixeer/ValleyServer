#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace HeadlessServer
{
    /// <summary>
    /// Startup-time world selection backed by the server's configured <c>Paths.SavesDirectory</c>.
    /// </summary>
    public static class SaveSelection
    {
        public const string NewWorldChoice = "new";

        public sealed class SaveInfo
        {
            public string FolderName { get; init; } = "";
            public string DataFile { get; init; } = "";
            public DateTime WrittenUtc { get; init; }
            public string FarmName { get; init; } = "";
            public string HostName { get; init; } = "";
            public long GameId { get; init; }
            public int Year { get; init; }
            public string Season { get; init; } = "";
            public int DayOfMonth { get; init; }
            public long SizeBytes { get; init; }

            public string Calendar => Year > 0 ? $"第{Year}年{SeasonName(Season)}{DayOfMonth}日" : "";

            private static string SeasonName(string season) => season switch
            {
                "spring" => "春",
                "summer" => "夏",
                "fall" => "秋",
                "winter" => "冬",
                _ => season
            };

            public string Describe() =>
                $"{FolderName}  {FarmName} - {HostName}  {Calendar}  {WrittenUtc.ToLocalTime():yyyy-MM-dd HH:mm}  {SizeBytes / 1024} KB";
        }

        public static List<SaveInfo> ListSaves()
        {
            var saves = new List<SaveInfo>();
            try
            {
                string root = ServerConfig.Current.Paths.ResolveSavesRoot();
                if (!Directory.Exists(root))
                    return saves;

                foreach (string dir in Directory.GetDirectories(root))
                {
                    string folderName = Path.GetFileName(dir);
                    string dataFile = Path.Combine(dir, folderName);
                    if (!File.Exists(dataFile))
                        continue;

                    saves.Add(ReadInfo(dir, folderName, dataFile));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Save] Could not list saves: {ex.Message}");
            }

            return saves.OrderByDescending(s => s.WrittenUtc).ToList();
        }

        private static SaveInfo ReadInfo(string dir, string folderName, string dataFile)
        {
            string farmName = "";
            long gameId = 0;
            int split = folderName.LastIndexOf('_');
            if (split > 0 && long.TryParse(folderName[(split + 1)..], out long parsedId))
            {
                gameId = parsedId;
                farmName = folderName[..split];
            }

            var info = new SaveInfo
            {
                FolderName = folderName,
                DataFile = dataFile,
                WrittenUtc = File.GetLastWriteTimeUtc(dataFile),
                SizeBytes = new FileInfo(dataFile).Length,
                GameId = gameId,
                FarmName = farmName
            };

            try
            {
                string infoPath = Path.Combine(dir, "SaveGameInfo");
                if (File.Exists(infoPath))
                {
                    var meta = ReadMetadata(infoPath);
                    return new SaveInfo
                    {
                        FolderName = info.FolderName,
                        DataFile = info.DataFile,
                        WrittenUtc = info.WrittenUtc,
                        SizeBytes = info.SizeBytes,
                        GameId = info.GameId,
                        FarmName = meta.FarmName ?? info.FarmName,
                        HostName = meta.Name ?? "",
                        Year = meta.Year,
                        Season = meta.Season ?? "",
                        DayOfMonth = meta.DayOfMonth
                    };
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Save][WARN] Could not read SaveGameInfo for {folderName}: {ex.Message}");
            }

            return info;
        }

        private readonly record struct Metadata(string? FarmName, string? Name, int Year, string? Season, int DayOfMonth);

        private static Metadata ReadMetadata(string infoPath)
        {
            var doc = new XmlDocument();
            doc.Load(infoPath);
            XmlElement? root = doc.DocumentElement;

            string? Text(string name) => root?.SelectSingleNode($"*[local-name()='{name}']")?.InnerText;
            int Number(string name) => int.TryParse(Text(name), out int v) ? v : 0;

            int seasonIndex = Number("seasonForSaveGame");
            string? seasonName = seasonIndex is >= 0 and < 4
                ? new[] { "spring", "summer", "fall", "winter" }[seasonIndex]
                : null;

            return new Metadata(Text("farmName"), Text("name"), Number("yearForSaveGame"), seasonName, Number("dayOfMonthForSaveGame"));
        }

        public static void Resolve(ServerConfig config, bool canPrompt)
        {
            var saves = ListSaves();
            string configured = (config.Paths.WorldSave ?? "").Trim();

            string? fromArgs = FindSaveArgument();
            if (fromArgs != null)
            {
                Apply(config, fromArgs, saves, "the --save argument");
                return;
            }

            bool hasUsableConfigured =
                configured.Equals(NewWorldChoice, StringComparison.OrdinalIgnoreCase)
                || saves.Any(s => string.Equals(s.FolderName, configured, StringComparison.OrdinalIgnoreCase));

            if (!config.Paths.AskForWorldOnStartup)
            {
                Apply(config, configured.Length == 0 ? NewWorldChoice : configured, saves, "config.json (AskForWorldOnStartup=false)");
                return;
            }

            if (!canPrompt)
            {
                Apply(config, hasUsableConfigured ? configured : (saves.FirstOrDefault()?.FolderName ?? NewWorldChoice), saves, "config.json (non-interactive)");
                return;
            }

            PrintSaves(saves, configured);
            string? choice = Prompt(saves, configured);
            Apply(config, choice ?? (hasUsableConfigured ? configured : NewWorldChoice), saves, "startup prompt");
        }

        private static void Apply(ServerConfig config, string choice, List<SaveInfo> saves, string source)
        {
            choice = (choice ?? "").Trim();

            if (choice.Equals(NewWorldChoice, StringComparison.OrdinalIgnoreCase))
            {
                config.Paths.WorldSave = NewWorldChoice;
                Console.WriteLine($"[Save] Starting a NEW world (chosen by {source}).");
            }
            else
            {
                SaveInfo? match = saves.FirstOrDefault(s => string.Equals(s.FolderName, choice, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    config.Paths.WorldSave = match.FolderName;
                    Console.WriteLine($"[Save] Selected world '{match.FolderName}' ({match.Calendar}) from {source}.");
                }
                else
                {
                    SaveInfo? newest = saves.FirstOrDefault();
                    if (newest != null)
                    {
                        config.Paths.WorldSave = newest.FolderName;
                        Console.WriteLine($"[Save][WARN] '{choice}' not found ({source}); falling back to newest save '{newest.FolderName}'.");
                    }
                    else
                    {
                        config.Paths.WorldSave = NewWorldChoice;
                        Console.WriteLine($"[Save] No existing saves in {config.Paths.ResolveSavesRoot()}; starting a new world.");
                    }
                }
            }

            ConfigLoader.Save();
        }

        private static string? FindSaveArgument()
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i].Equals("--save", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        return args[i + 1];
                    if (args[i].StartsWith("--save=", StringComparison.OrdinalIgnoreCase))
                        return args[i]["--save=".Length..];
                }
            }
            catch { }
            return null;
        }

        private static void PrintSaves(List<SaveInfo> saves, string configured)
        {
            Console.WriteLine();
            Console.WriteLine("========== 选择世界 ==========");
            Console.WriteLine($"  存档目录：{ServerConfig.Current.Paths.ResolveSavesRoot()}");
            if (saves.Count == 0)
            {
                Console.WriteLine("  当前存档目录还没有世界。");
            }
            else
            {
                for (int i = 0; i < saves.Count; i++)
                {
                    string marker = string.Equals(saves[i].FolderName, configured, StringComparison.OrdinalIgnoreCase) ? "  <= 上次选择" : "";
                    Console.WriteLine($"  [{i + 1}] {saves[i].Describe()}{marker}");
                }
            }
            Console.WriteLine("  [n] 新建世界");
            Console.WriteLine("  直接回车 = 使用上次选择；也可输入序号或完整存档目录名。");
            Console.WriteLine("==============================");
        }

        private static string? Prompt(List<SaveInfo> saves, string configured)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                Console.Write("请选择世界 > ");
                string? line;
                try { line = Console.ReadLine(); }
                catch { return null; }

                if (line == null)
                    return null;

                string text = line.Trim();
                if (text.Length == 0)
                    return configured.Length > 0 ? configured : saves.FirstOrDefault()?.FolderName ?? NewWorldChoice;

                if (text.Equals("n", StringComparison.OrdinalIgnoreCase)
                    || text.Equals(NewWorldChoice, StringComparison.OrdinalIgnoreCase)
                    || text is "新建" or "0")
                    return NewWorldChoice;

                if (int.TryParse(text, out int index) && index >= 1 && index <= saves.Count)
                    return saves[index - 1].FolderName;

                SaveInfo? byName = saves.FirstOrDefault(s => string.Equals(s.FolderName, text, StringComparison.OrdinalIgnoreCase));
                if (byName != null)
                    return byName.FolderName;

                if (saves.Count == 0)
                    return text;

                Console.WriteLine($"  无效输入：{text}（请输入序号、n，或直接回车）");
            }

            return null;
        }
    }
}
