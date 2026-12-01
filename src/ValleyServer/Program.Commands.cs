#pragma warning disable SYSLIB0050

using System;
using System.Linq;
using StardewValley;

namespace HeadlessServer
{
    partial class Program
    {
        private static readonly ServerCommandRegistry CommandRegistry = new ServerCommandRegistry();

        private static void RegisterBuiltInCommands(HeadlessGameServer gameServer)
        {
            CommandRegistry.Register(new ServerCommand(
                name: "help",
                usage: "help",
                description: "List the available console commands.",
                handler: _ => CommandRegistry.PrintHelp()));

            CommandRegistry.Register(new ServerCommand(
                name: "status",
                usage: "status",
                description: "Print current date, time, money, and connected players.",
                handler: _ => PrintStatus(gameServer),
                aliases: new[] { "players", "list" }));

            CommandRegistry.Register(new ServerCommand(
                name: "saves",
                usage: "saves",
                description: "List worlds in the configured saves directory and the active world.",
                handler: _ => PrintSaves()));

            CommandRegistry.Register(new ServerCommand(
                name: "save",
                usage: "save",
                description: "Write the world save now and report its path.",
                handler: _ =>
                {
                    Log.Info("Commands", "Saving world...");
                    if (SaveManager.WriteWorldSave())
                        Log.Info("Commands", $"Save finished: {SaveManager.CurrentSaveFilePath}");
                    else
                        Log.Error("Commands", "Save failed; see the Save entries above.");
                }));

            CommandRegistry.Register(new ServerCommand(
                name: "world",
                usage: "world",
                description: "Print object/terrain/building/furniture counts of the farm and cabins.",
                handler: _ => WorldManager.LogWorldSnapshot("command", force: true)));

            CommandRegistry.Register(new ServerCommand(
                name: "resync",
                usage: "resync",
                description: "Re-send full AlwaysActive location roots to every connected player.",
                handler: _ => gameServer.ResyncAlwaysActiveLocationsToAllPeers("command")));

            CommandRegistry.Register(new ServerCommand(
                name: "setdate",
                usage: "setdate <spring|summer|fall|winter> <1-28> [time]",
                description: "Set world season, day of month, and optional time (e.g. setdate spring 13 900).",
                handler: SetWorldDate));

            CommandRegistry.Register(new ServerCommand(
                name: "loglevel",
                usage: "loglevel [level]",
                description: "Show or change the console log level (trace, debug, info, warn, error).",
                handler: SetLogLevel,
                aliases: new[] { "log" }));

            CommandRegistry.Register(new ServerCommand(
                name: "stop",
                usage: "stop",
                description: "Save the world, disconnect clients cleanly, and exit.",
                handler: _ => RequestGracefulShutdown("the stop command"),
                aliases: new[] { "shutdown", "quit" }));
        }

        private static void SetWorldDate(string[] args)
        {
            if (args.Length < 2 ||
                !Enum.TryParse(args[0], ignoreCase: true, out Season season) ||
                !int.TryParse(args[1], out int day) ||
                day < 1 || day > 28)
            {
                Log.Warn("Commands", "Usage: setdate <spring|summer|fall|winter> <1-28> [600-2500]");
                return;
            }

            int time = Game1.timeOfDay;
            if (args.Length >= 3)
            {
                if (!int.TryParse(args[2], out time) || time < 600 || time > 2500)
                {
                    Log.Warn("Commands", "Invalid time; expected 600..2500 (e.g. 900 for 09:00).");
                    return;
                }
            }

            Game1.season = season;
            Game1.dayOfMonth = day;
            Game1.timeOfDay = time;
            HeadlessEventCoordinator.SyncForCurrentDay();
            Game1.netWorldState.Value.UpdateFromGame1();
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            Log.Info("Commands", $"Date updated -> {Calendar()}" +
                (HeadlessEventCoordinator.IsFestivalDay ? $" [Festival: {HeadlessEventCoordinator.TodaysFestivalName}]" : ""));
        }

        private static void SetLogLevel(string[] args)
        {
            if (args.Length == 0)
            {
                Log.Info("Log", $"Current log level: {Log.MinimumLevel.ToString().ToLowerInvariant()}");
                return;
            }

            if (!Log.TryParseLevel(args[0], out LogLevel level))
            {
                Log.Warn("Log", $"Unknown log level '{args[0]}'. Use trace, debug, info, warn, error, fatal or off.");
                return;
            }

            Log.MinimumLevel = level;
            // Report at a level that is always visible, regardless of the new threshold.
            Terminal.WriteLine("  " + Style.Paint("Log level set to ", Style.Gray) + Style.Paint(level.ToString().ToLowerInvariant(), Style.Bold, Style.Cyan));
        }

        private static string Calendar() =>
            $"Y{Game1.year} {Capitalize(Game1.currentSeason)} {Game1.dayOfMonth}, {Game1.timeOfDay / 100:00}:{Game1.timeOfDay % 100:00}";

        private static string Capitalize(string? s) =>
            string.IsNullOrEmpty(s) ? "?" : char.ToUpperInvariant(s[0]) + s[1..];

        private static void PrintStatus(HeadlessGameServer gameServer)
        {
            ConsoleUi.Heading("Status");
            ConsoleUi.Field("World", Style.Paint(SaveManager.ActiveWorldFolder, Style.BrightWhite));
            ConsoleUi.Field("Date", Calendar());
            if (HeadlessEventCoordinator.IsFestivalDay)
            {
                ConsoleUi.Field("Festival", Style.Paint(
                    $"{HeadlessEventCoordinator.TodaysFestivalName} ({Game1.whereIsTodaysFest} {HeadlessEventCoordinator.FestivalStartTime:0000}-{HeadlessEventCoordinator.FestivalEndTime:0000})",
                    Style.BrightGreen));
            }
            ConsoleUi.Field("Money", Style.Paint($"{Game1.player?.team?.money.Value ?? 0:N0}g", Style.BrightYellow));
            ConsoleUi.Field("Players", $"{gameServer.ActivePeerCount} / {ServerConfig.Current.World.MaxFarmhands}");

            if (gameServer.ActivePeerCount > 0)
            {
                ConsoleUi.Line();
                var rows = new List<IReadOnlyList<string>>();
                foreach (var kvp in gameServer.ActivePeers)
                {
                    Game1.otherFarmers.TryGetValue(kvp.Key, out Farmer? f);
                    rows.Add(new[]
                    {
                        Style.Paint(f?.Name ?? "?", Style.Bold),
                        f?.currentLocation?.NameOrUniqueName ?? "?",
                        $"{(int)((f?.Position.X ?? 0) / 64f)},{(int)((f?.Position.Y ?? 0) / 64f)}",
                        Style.Paint(kvp.Value.RemoteEndPoint?.ToString() ?? "?", Style.Gray),
                        Style.Paint(kvp.Key.ToString(), Style.Gray)
                    });
                }
                ConsoleUi.Table(new[] { "Name", "Location", "Tile", "Endpoint", "ID" }, rows);
            }
            ConsoleUi.Line();
        }

        private static void PrintSaves()
        {
            var saves = SaveSelection.ListSaves();
            ConsoleUi.Heading("Saves", $"({saves.Count})");
            ConsoleUi.Field("Directory", ServerConfig.Current.Paths.ResolveSavesRoot());
            ConsoleUi.Line();

            if (saves.Count == 0)
            {
                ConsoleUi.Hint("(no saves yet)");
            }
            else
            {
                ConsoleUi.Table(SaveSelection.TableHeaders, saves.Select((s, i) =>
                {
                    bool active = string.Equals(s.FolderName, SaveManager.ActiveWorldFolder, StringComparison.OrdinalIgnoreCase);
                    return SaveSelection.TableRow(s, i + 1, active ? Style.Paint("● active", Style.BrightGreen) : "");
                }).ToList());
            }
            ConsoleUi.Line();
        }

        internal static void PumpConsoleCommands()
        {
            ConsoleCommandReader.Drain(line =>
            {
                string[] tokens = ServerCommandRegistry.Tokenize(line);
                if (tokens.Length == 0)
                    return;

                ServerCommand? command = CommandRegistry.Find(tokens[0]);
                if (command == null)
                {
                    Log.Warn("Commands", $"Unknown command '{tokens[0]}'. Type 'help' for the list.");
                    return;
                }

                string[] arguments = tokens.Length > 1 ? tokens[1..] : Array.Empty<string>();
                try
                {
                    command.Handler(arguments);
                }
                catch (Exception ex)
                {
                    Log.Error("Commands", $"'{command.Name}' failed", ex);
                }
            });
        }
    }
}
