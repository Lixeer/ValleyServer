#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;
using StardewValley.Network;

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
                name: "backup",
                usage: "backup [tag]",
                description: "Save the active world and create a compressed backup archive immediately.",
                handler: BackupCommand));

            CommandRegistry.Register(new ServerCommand(
                name: "backups",
                usage: "backups [world]",
                description: "List compressed backup archives for the active (or specified) world.",
                handler: ListBackupsCommand));

            CommandRegistry.Register(new ServerCommand(
                name: "restore",
                usage: "restore <#index|filename> [--confirm]",
                description: "Restore a backup archive for the active world (takes a pre-restore snapshot and stops without overwriting).",
                handler: RestoreBackupCommand));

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
                name: "setweather",
                usage: "setweather <sun|rain|storm|wind|snow|greenrain>",
                description: "Change today's active Valley weather and broadcast it to connected players.",
                handler: SetWorldWeather,
                aliases: new[] { "weather" }));

            CommandRegistry.Register(new ServerCommand(
                name: "give",
                usage: "give <player|@a|@p> <item> [amount] [quality]",
                description: "Give items by ID or Chinese/English name (e.g. give @a 避雷针 5, give Alice (O)787 10).",
                handler: args => GiveItemsCommand(gameServer, args)));

            CommandRegistry.Register(new ServerCommand(
                name: "searchitem",
                usage: "searchitem <keyword>",
                description: "Search item IDs by Chinese or English name (e.g. searchitem 电池).",
                handler: SearchItemsCommand,
                aliases: new[] { "items", "itemsearch" }));

            CommandRegistry.Register(new ServerCommand(
                name: "money",
                usage: "money [+amount|-amount|amount]",
                description: "Show, add (+N), subtract (-N), or set team gold (e.g. money +10000, money 50000).",
                handler: MoneyCommand,
                aliases: new[] { "gold" }));

            CommandRegistry.Register(new ServerCommand(
                name: "buildperm",
                usage: "buildperm [on|owned|off]",
                description: "Show or set farmhand building move permission (default: on).",
                handler: BuildPermCommand));

            CommandRegistry.Register(new ServerCommand(
                name: "demolish",
                usage: "demolish [list|<#index>|<x,y>] [--force]",
                description: "List farm buildings or demolish a building from the server console.",
                handler: DemolishCommand,
                aliases: new[] { "buildings" }));

            CommandRegistry.Register(new ServerCommand(
                name: "smapi",
                usage: "smapi <message> | smapi @<player> <message> | smapi peers",
                description: "Send a SMAPI ModMessage from 'vls.core' to connected SMAPI clients, or inspect SMAPI peers.",
                handler: args => SmapiMessageCommand(gameServer, args),
                aliases: new[] { "modmsg", "vlsmsg" }));

            CommandRegistry.Register(new ServerCommand(
                name: "broadcast",
                usage: "broadcast <message> | broadcast @<player> <message>",
                description: "Send a vanilla HUD global notification to all (or one) connected players (works on mobile/vanilla without SMAPI).",
                handler: args => BroadcastHudCommand(gameServer, args),
                aliases: new[] { "bc", "announce", "hud" }));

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
                Log.Warn("Commands", "Usage: setdate <spring|summer|fall|winter> <1-28> [600-2600]");
                return;
            }

            int time = Game1.timeOfDay;
            if (args.Length >= 3)
            {
                if (!int.TryParse(args[2], out time) || time < 600 || time > 2600 || time % 100 >= 60)
                {
                    Log.Warn("Commands", "Invalid time; expected 600..2600 with minutes 00..59 (e.g. 900 for 09:00, 2550 for 01:50 AM).");
                    return;
                }
            }

            Game1.season = season;
            Game1.dayOfMonth = day;
            Game1.timeOfDay = time;
            SimulationLoop.ResetClockAccumulator();
            WorldManager.SyncWeatherForCurrentDate();
            HeadlessEventCoordinator.SyncForCurrentDay();
            Game1.netWorldState.Value.UpdateFromGame1();
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            Log.Info("Commands", $"Date updated -> {Calendar()} [Weather: {WorldManager.DescribeCurrentWeather()}]" +
                (HeadlessEventCoordinator.IsFestivalDay ? $" [Festival: {HeadlessEventCoordinator.TodaysFestivalName}]" : ""));
        }

        private static void SetWorldWeather(string[] args)
        {
            if (args.Length == 0)
            {
                Log.Info("Commands", $"Current weather: {WorldManager.DescribeCurrentWeather()} (tomorrow: {Game1.weatherForTomorrow ?? "Sun"})");
                return;
            }

            if (!WorldManager.TryParseWeatherId(args[0], out string weatherId))
            {
                Log.Warn("Commands", "Usage: setweather <sun|rain|storm|wind|snow|greenrain>");
                return;
            }

            WorldManager.ApplyWeatherById(weatherId);
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            Log.Info("Commands", $"Weather updated -> {WorldManager.DescribeCurrentWeather()}");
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
            ConsoleUi.Field("Weather", WorldManager.DescribeCurrentWeather());
            if (HeadlessEventCoordinator.IsFestivalDay)
            {
                ConsoleUi.Field("Festival", Style.Paint(
                    $"{HeadlessEventCoordinator.TodaysFestivalName} ({Game1.whereIsTodaysFest} {HeadlessEventCoordinator.FestivalStartTime:0000}-{HeadlessEventCoordinator.FestivalEndTime:0000})",
                    Style.BrightGreen));
            }
            ConsoleUi.Field("Money", Style.Paint($"{Game1.player?.team?.money.Value ?? 0:N0}g", Style.BrightYellow));
            ConsoleUi.Field("BuildPerm", BuildingPermissionManager.FormatPermission(Game1.player?.team?.farmhandsCanMoveBuildings.Value ?? FarmerTeam.RemoteBuildingPermissions.Off));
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

        private static void GiveItemsCommand(HeadlessGameServer gameServer, string[] args)
        {
            if (args.Length < 2)
            {
                Log.Warn("Commands", "Usage: give <player|@a|@p> <item> [amount] [0|1|2|4|silver|gold|iridium]");
                return;
            }

            List<Farmer> targets = ResolveTargetFarmers(gameServer, args[0]);
            if (targets.Count == 0)
            {
                Log.Warn("Commands", gameServer.ActivePeerCount == 0
                    ? "No players are currently online."
                    : $"No online player matched '{args[0]}'. Use 'status' to view online players, or '@a' for everyone.");
                return;
            }

            int amount = 1;
            int quality = 0;
            int itemEndExclusive = args.Length;

            if (args.Length >= 4 &&
                TryParseItemQuality(args[^1], out int parsedQuality) &&
                int.TryParse(args[^2], out int parsedAmtWithQual) &&
                parsedAmtWithQual > 0)
            {
                quality = parsedQuality;
                amount = parsedAmtWithQual;
                itemEndExclusive = args.Length - 2;
            }
            else if (args.Length >= 3 &&
                     int.TryParse(args[^1], out int parsedAmt) &&
                     parsedAmt > 0)
            {
                amount = parsedAmt;
                itemEndExclusive = args.Length - 1;
            }

            string itemQuery = string.Join(" ", args[1..itemEndExclusive]);
            if (!ItemSearchCatalog.TryResolveItem(itemQuery, out CatalogItemEntry? entry) || entry == null)
            {
                Log.Warn("Commands", $"Unknown item '{itemQuery}'. Try 'searchitem <keyword>' to look up item IDs.");
                return;
            }

            Item? probe = ItemRegistry.Create(entry.QualifiedItemId, 1, quality, allowNull: true);
            if (probe == null)
            {
                Log.Warn("Commands", $"Failed to instantiate item '{entry.QualifiedItemId}'.");
                return;
            }

            int maxStack = Math.Max(1, probe.maximumStackSize());
            int cappedAmount = maxStack == 1
                ? Math.Clamp(amount, 1, 36)
                : Math.Clamp(amount, 1, 9999);

            foreach (Farmer target in targets)
            {
                GameLocation loc = target.currentLocation
                    ?? Game1.getLocationFromName(target.homeLocation.Value)
                    ?? Game1.getFarm();
                Vector2 dropPixel = target.getStandingPosition();

                int remaining = cappedAmount;
                while (remaining > 0)
                {
                    int chunk = Math.Min(remaining, maxStack);
                    Item stackItem = ItemRegistry.Create(entry.QualifiedItemId, chunk, quality);
                    var debris = new Debris(stackItem, dropPixel, dropPixel)
                    {
                        chunksMoveTowardPlayer = true
                    };
                    debris.player.Value = target;
                    loc.debris.Add(debris);
                    remaining -= chunk;
                }
            }

            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            string recipientLabel = string.Join(", ", targets.Select(t => t.Name));
            string qualityTag = quality > 0 ? $" (Q={quality})" : "";
            Log.Info("Commands", $"Gave {cappedAmount}x {ItemSearchCatalog.FormatLabel(entry)}{qualityTag} -> {recipientLabel}");
        }

        private static void SearchItemsCommand(string[] args)
        {
            if (args.Length == 0)
            {
                Log.Warn("Commands", "Usage: searchitem <keyword> (e.g. searchitem 避雷针, searchitem sword)");
                return;
            }

            string keyword = string.Join(" ", args);
            IReadOnlyList<CatalogItemEntry> matches = ItemSearchCatalog.Search(keyword, limit: 15);
            if (matches.Count == 0)
            {
                Log.Info("Commands", $"No items matched '{keyword}'.");
                return;
            }

            ConsoleUi.Heading("Items", $"({matches.Count} match{(matches.Count == 1 ? "" : "es")} for '{keyword}')");
            ConsoleUi.Table(
                new[] { "ID", "Chinese", "English" },
                matches.Select(m => (IReadOnlyList<string>)new[]
                {
                    Style.Paint(m.QualifiedItemId, Style.Cyan),
                    string.IsNullOrEmpty(m.ChineseName) ? "-" : Style.Paint(m.ChineseName, Style.BrightWhite),
                    Style.Paint(m.EnglishName, Style.Gray)
                }).ToList());
            ConsoleUi.Line();
        }

        private static void MoneyCommand(string[] args)
        {
            FarmerTeam? team = Game1.player?.team;
            if (team == null)
                return;

            if (args.Length == 0)
            {
                Log.Info("Commands", $"Current team money: {team.money.Value:N0}g");
                return;
            }

            string op = args[0].Trim();
            int value;
            bool isDelta;

            if (op.Equals("add", StringComparison.OrdinalIgnoreCase) && args.Length >= 2 && int.TryParse(args[1], out value))
            {
                isDelta = true;
            }
            else if (op.Equals("set", StringComparison.OrdinalIgnoreCase) && args.Length >= 2 && int.TryParse(args[1], out value))
            {
                isDelta = false;
            }
            else if ((op.StartsWith('+') || op.StartsWith('-')) && int.TryParse(op, out value))
            {
                isDelta = true;
            }
            else if (int.TryParse(op, out value))
            {
                isDelta = false;
            }
            else
            {
                Log.Warn("Commands", "Usage: money [+amount|-amount|amount] (e.g. money +10000, money 50000)");
                return;
            }

            int before = team.money.Value;
            team.money.Value = isDelta
                ? Math.Max(0, before + value)
                : Math.Max(0, value);

            if (team.useSeparateWallets.Value)
            {
                foreach (Farmer f in Game1.otherFarmers.Values)
                {
                    if (isDelta)
                        team.AddIndividualMoney(f, value);
                    else
                        team.SetIndividualMoney(f, Math.Max(0, value));
                }
            }

            GameInternals.Multiplayer.UpdateLate(forceSync: true);
            Log.Info("Commands", $"Team money updated: {before:N0}g -> {team.money.Value:N0}g");
        }

        private static List<Farmer> ResolveTargetFarmers(HeadlessGameServer gameServer, string selector)
        {
            var online = new List<Farmer>();
            foreach (long peerId in gameServer.ActivePeers.Keys)
            {
                if (Game1.otherFarmers.TryGetValue(peerId, out Farmer? f) && f != null)
                    online.Add(f);
            }

            if (online.Count == 0)
                return online;

            string sel = selector.Trim();
            if (sel is "@a" or "*" or "all")
                return online;

            if (sel is "@p")
                return new List<Farmer> { online[0] };

            if (sel is "@r")
                return new List<Farmer> { online[Random.Shared.Next(online.Count)] };

            if (long.TryParse(sel, out long exactId))
            {
                Farmer? byId = online.FirstOrDefault(f => f.UniqueMultiplayerID == exactId);
                if (byId != null)
                    return new List<Farmer> { byId };
            }

            Farmer? exactName = online.FirstOrDefault(f => string.Equals(f.Name, sel, StringComparison.OrdinalIgnoreCase));
            if (exactName != null)
                return new List<Farmer> { exactName };

            Farmer? prefixName = online.FirstOrDefault(f => (f.Name ?? "").StartsWith(sel, StringComparison.OrdinalIgnoreCase));
            return prefixName != null ? new List<Farmer> { prefixName } : new List<Farmer>();
        }

        private static bool TryParseItemQuality(string raw, out int quality)
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "0":
                case "normal":
                case "普通":
                    quality = 0;
                    return true;
                case "1":
                case "silver":
                case "银":
                    quality = 1;
                    return true;
                case "2":
                case "gold":
                case "金":
                    quality = 2;
                    return true;
                case "4":
                case "iridium":
                case "铱":
                    quality = 4;
                    return true;
                default:
                    quality = 0;
                    return false;
            }
        }

        private static void BuildPermCommand(string[] args)
        {
            if (Game1.player?.team == null)
                return;

            if (args.Length == 0)
            {
                Log.Info("Commands", $"Current building permission: {BuildingPermissionManager.FormatPermission(Game1.player.team.farmhandsCanMoveBuildings.Value)}");
                return;
            }

            if (!BuildingPermissionManager.TryParsePermission(args[0], out var mode))
            {
                Log.Warn("Commands", "Usage: buildperm <on|owned|off>");
                return;
            }

            BuildingPermissionManager.SetPermission(mode);
            Log.Info("Commands", $"Building permission updated -> {BuildingPermissionManager.FormatPermission(mode)}");
        }

        private static void DemolishCommand(string[] args)
        {
            Farm? farm = Game1.getFarm();
            if (farm == null)
                return;

            if (args.Length == 0 || args[0].Equals("list", StringComparison.OrdinalIgnoreCase))
            {
                var list = farm.buildings.ToList();
                ConsoleUi.Heading("Farm Buildings", $"({list.Count})");
                if (list.Count == 0)
                {
                    ConsoleUi.Hint("(no buildings on Farm)");
                }
                else
                {
                    ConsoleUi.Table(
                        new[] { "#", "Type", "Name", "Tile", "Owner" },
                        list.Select((b, idx) =>
                        {
                            string owner = "-";
                            if (b.GetIndoors() is Cabin c && c.HasOwner && c.owner != null && c.owner.isCustomized.Value)
                                owner = $"{c.owner.Name} ({c.OwnerId})";
                            else if (b.owner.Value != 0)
                                owner = Game1.GetPlayer(b.owner.Value)?.Name ?? b.owner.Value.ToString();

                            return (IReadOnlyList<string>)new[]
                            {
                                Style.Paint($"#{idx + 1}", Style.Cyan),
                                b.buildingType.Value ?? "?",
                                Style.Paint(BuildingPermissionManager.GetBuildingDisplayName(b), Style.BrightWhite),
                                $"{b.tileX.Value},{b.tileY.Value}",
                                Style.Paint(owner, Style.Gray)
                            };
                        }).ToList());
                }
                ConsoleUi.Line();
                return;
            }

            bool forceCabin = args.Any(a => a.Equals("--force", StringComparison.OrdinalIgnoreCase));
            string selector = string.Join(" ", args.Where(a => !a.Equals("--force", StringComparison.OrdinalIgnoreCase)));
            if (!BuildingPermissionManager.TrySelectBuilding(farm, selector, out Building? target, out string err) || target == null)
            {
                Log.Warn("Commands", err);
                return;
            }

            if (!BuildingPermissionManager.TryDemolishBuildingAuthoritatively(
                    farm,
                    target,
                    allowCustomizedCabin: forceCabin,
                    out string summary,
                    out string? demolishErr))
            {
                Log.Warn("Commands", $"Cannot demolish: {demolishErr}");
                return;
            }

            Log.Info("Commands", $"Demolished building: {summary}");
        }

        private static void SmapiMessageCommand(HeadlessGameServer gameServer, string[] args)
        {
            if (args.Length == 0)
            {
                Log.Warn("Commands", "Usage: smapi <message> | smapi @<player> <message> | smapi peers");
                return;
            }

            if (args.Length == 1 && args[0].Equals("peers", StringComparison.OrdinalIgnoreCase))
            {
                var online = Game1.otherFarmers.Values
                    .Where(f => f != null && f.UniqueMultiplayerID != Game1.player.UniqueMultiplayerID)
                    .ToList();
                if (online.Count == 0)
                {
                    Log.Info("SMAPI", "No players currently connected.");
                    return;
                }

                ConsoleUi.Heading("Connected Players (SMAPI Bridge)", $"({online.Count})");
                foreach (Farmer farmer in online)
                {
                    if (SmapiBridge.TryGetPeerContext(farmer.UniqueMultiplayerID, out var ctx) && ctx != null)
                    {
                        ConsoleUi.Line($"  {farmer.Name} ({farmer.UniqueMultiplayerID})  SMAPI {ctx.ApiVersion}  mods={ctx.ModIds.Length}");
                    }
                    else
                    {
                        ConsoleUi.Line($"  {farmer.Name} ({farmer.UniqueMultiplayerID})  vanilla (no SMAPI)");
                    }
                }
                ConsoleUi.Line();
                return;
            }

            List<long>? targetIds = null;
            int msgStartIdx = 0;

            if (args[0].StartsWith("@", StringComparison.Ordinal) &&
                !args[0].Equals("@a", StringComparison.OrdinalIgnoreCase))
            {
                string targetName = args[0][1..];
                if (args.Length < 2 || string.IsNullOrWhiteSpace(targetName))
                {
                    Log.Warn("Commands", "Usage: smapi @<player> <message>");
                    return;
                }

                Farmer? matched = Game1.otherFarmers.Values.FirstOrDefault(f =>
                    f != null &&
                    f.UniqueMultiplayerID != Game1.player.UniqueMultiplayerID &&
                    (string.Equals(f.Name, targetName, StringComparison.OrdinalIgnoreCase) ||
                     f.UniqueMultiplayerID.ToString().Equals(targetName, StringComparison.Ordinal)));

                if (matched == null)
                {
                    Log.Warn("SMAPI", $"Online player '{targetName}' not found.");
                    return;
                }

                if (!SmapiBridge.HasSmapi(matched.UniqueMultiplayerID))
                {
                    Log.Warn("SMAPI", $"Player '{matched.Name}' is connected with vanilla Stardew Valley (no SMAPI); cannot send ModMessage.");
                    return;
                }

                targetIds = new List<long> { matched.UniqueMultiplayerID };
                msgStartIdx = 1;
            }
            else if (args[0].Equals("@a", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Length < 2)
                {
                    Log.Warn("Commands", "Usage: smapi @a <message>");
                    return;
                }
                msgStartIdx = 1;
            }

            string text = string.Join(" ", args[msgStartIdx..]).Trim();
            if (string.IsNullOrEmpty(text))
            {
                Log.Warn("Commands", "Message content cannot be empty.");
                return;
            }

            var payload = new SmapiBridge.ServerMessagePayload(text, DateTime.UtcNow);
            List<string> delivered = SmapiBridge.SendModMessage(
                gameServer,
                messageType: "ServerMessage",
                data: payload,
                toModIds: null,
                toPlayerIds: targetIds);

            if (delivered.Count == 0)
            {
                Log.Warn("SMAPI", $"No connected SMAPI clients received the message (active SMAPI peers={SmapiBridge.GetActivePeers().Count}).");
                return;
            }

            Log.Info("SMAPI", $"Sent 'ServerMessage' from '{SmapiBridge.ServerModId}' to {delivered.Count} SMAPI client(s) [{string.Join(", ", delivered)}]: {text}");
        }

        private static void BackupCommand(string[] args)
        {
            string tag = args.Length > 0 ? string.Join("-", args) : "manual";
            Log.Info("Backup", "Saving world before creating backup...");
            if (!SaveManager.WriteWorldSave())
            {
                Log.Error("Backup", "Backup aborted because saving the world failed.");
                return;
            }

            string worldFolder = SaveManager.CurrentSaveFolderName;
            if (!BackupManager.CreateBackupFromDisk(worldFolder, tag, out string? archivePath, out string? error))
            {
                Log.Error("Backup", $"Backup failed: {error}");
                return;
            }

            Log.Info("Backup", $"Backup ready: {archivePath}");
        }

        private static void ListBackupsCommand(string[] args)
        {
            string worldFolder = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0])
                ? args[0].Trim()
                : (!string.IsNullOrWhiteSpace(SaveManager.ActiveWorldFolder)
                    ? SaveManager.ActiveWorldFolder
                    : SaveManager.CurrentSaveFolderName);

            List<BackupManager.BackupEntry> entries = BackupManager.ListBackups(worldFolder);
            ConsoleUi.Heading($"Backups for '{worldFolder}'", $"({entries.Count})");
            if (entries.Count == 0)
            {
                ConsoleUi.Hint($"No backups found under {ServerConfig.Current.Backup.ResolveBackupsRoot()}. Run 'backup' to create one.");
                ConsoleUi.Line();
                return;
            }

            ConsoleUi.Table(
                new[] { "#", "Archive", "Size", "Created" },
                entries.Select(e => (IReadOnlyList<string>)new[]
                {
                    Style.Paint($"#{e.Index}", Style.Cyan),
                    Style.Paint(e.FileName, Style.BrightWhite),
                    $"{Math.Max(1, e.SizeBytes / 1024)} KB",
                    Style.Paint(e.CreatedLocal.ToString("yyyy-MM-dd HH:mm:ss"), Style.Gray)
                }).ToList());
            ConsoleUi.Line();
        }

        private static void RestoreBackupCommand(string[] args)
        {
            if (args.Length == 0)
            {
                Log.Warn("Backup", "Usage: restore <#index|filename> [--confirm]");
                return;
            }

            bool confirmed = args.Any(a => a.Equals("--confirm", StringComparison.OrdinalIgnoreCase));
            string selector = string.Join(" ", args.Where(a => !a.Equals("--confirm", StringComparison.OrdinalIgnoreCase))).Trim();
            string worldFolder = !string.IsNullOrWhiteSpace(SaveManager.ActiveWorldFolder)
                ? SaveManager.ActiveWorldFolder
                : SaveManager.CurrentSaveFolderName;

            if (!BackupManager.TryResolveBackup(worldFolder, selector, out BackupManager.BackupEntry? entry, out string resolveErr) || entry == null)
            {
                Log.Warn("Backup", resolveErr);
                return;
            }

            if (!confirmed)
            {
                Log.Warn("Backup", $"About to restore '{worldFolder}' from #{entry.Index} '{entry.FileName}' ({entry.CreatedLocal:yyyy-MM-dd HH:mm:ss}).");
                Log.Warn("Backup", "A safety 'pre-restore' backup will be created first, then the server will stop WITHOUT saving current in-memory state.");
                Log.Warn("Backup", $"Run 'restore #{entry.Index} --confirm' to proceed.");
                return;
            }

            if (!BackupManager.RestoreBackup(worldFolder, entry, out string? restoreErr))
            {
                Log.Error("Backup", $"Restore failed: {restoreErr}");
                return;
            }

            Log.Info("Backup", "Restore complete. Stopping server (skipping in-memory save) so the restored save loads on next start...");
            RequestGracefulShutdown("backup restore", skipSave: true);
        }

        private static void BroadcastHudCommand(HeadlessGameServer gameServer, string[] args)
        {
            if (args.Length == 0)
            {
                Log.Warn("Commands", "Usage: broadcast <message> | broadcast @<player> <message>");
                return;
            }

            List<Farmer> targets;
            int msgStartIdx = 0;

            if (args[0].StartsWith("@", StringComparison.Ordinal) &&
                !args[0].Equals("@a", StringComparison.OrdinalIgnoreCase))
            {
                string targetName = args[0][1..];
                if (args.Length < 2 || string.IsNullOrWhiteSpace(targetName))
                {
                    Log.Warn("Commands", "Usage: broadcast @<player> <message>");
                    return;
                }

                Farmer? matched = Game1.otherFarmers.Values.FirstOrDefault(f =>
                    f != null &&
                    f.UniqueMultiplayerID != Game1.player.UniqueMultiplayerID &&
                    gameServer.ActivePeers.ContainsKey(f.UniqueMultiplayerID) &&
                    (string.Equals(f.Name, targetName, StringComparison.OrdinalIgnoreCase) ||
                     f.UniqueMultiplayerID.ToString().Equals(targetName, StringComparison.Ordinal)));

                if (matched == null)
                {
                    Log.Warn("Broadcast", $"Online player '{targetName}' not found.");
                    return;
                }

                targets = new List<Farmer> { matched };
                msgStartIdx = 1;
            }
            else
            {
                if (args[0].Equals("@a", StringComparison.OrdinalIgnoreCase))
                {
                    if (args.Length < 2)
                    {
                        Log.Warn("Commands", "Usage: broadcast @a <message>");
                        return;
                    }
                    msgStartIdx = 1;
                }

                targets = Game1.otherFarmers.Values
                    .Where(f => f != null &&
                                f.UniqueMultiplayerID != Game1.player.UniqueMultiplayerID &&
                                gameServer.ActivePeers.ContainsKey(f.UniqueMultiplayerID))
                    .ToList();
            }

            string text = string.Join(" ", args[msgStartIdx..]).Trim();
            if (string.IsNullOrEmpty(text))
            {
                Log.Warn("Commands", "Broadcast message cannot be empty.");
                return;
            }

            if (targets.Count == 0)
            {
                Log.Warn("Broadcast", "No online players to broadcast to.");
                return;
            }

            // Vanilla Stardew Valley globalMessage (MessageId 21):
            // Client reads: translationKey (string), onlyShowIfEmpty (bool), locationName (string),
            // subCount (int), substitutions[0..subCount-1] (string), then calls
            // Game1.showGlobalMessage(Game1.content.LoadString(translationKey, substitutions)).
            // LocalizedContentManager.parseStringPath requires a valid "Asset:Key" path.
            // "Strings\\UI:Chat_UserNotificationMessageFormat" resolves to "> {0}" in every vanilla locale.
            var outgoing = new OutgoingMessage(
                MessageIds.GlobalMessage,
                Game1.player,
                @"Strings\UI:Chat_UserNotificationMessageFormat",
                false,
                string.Empty,
                1,
                text);

            var delivered = new List<string>(targets.Count);
            foreach (Farmer target in targets)
            {
                gameServer.sendMessage(target.UniqueMultiplayerID, outgoing);
                delivered.Add(string.IsNullOrWhiteSpace(target.Name)
                    ? target.UniqueMultiplayerID.ToString()
                    : target.Name);
            }

            Log.Info("Broadcast", $"Sent vanilla HUD globalMessage (id={MessageIds.GlobalMessage}) to {delivered.Count} player(s) [{string.Join(", ", delivered)}]: {text}");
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
