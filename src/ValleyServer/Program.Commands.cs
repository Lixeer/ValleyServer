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
                    Console.WriteLine("[Commands] Saving world...");
                    Console.WriteLine(SaveManager.WriteWorldSave()
                        ? $"[Commands] Save finished: {SaveManager.CurrentSaveFilePath}"
                        : "[Commands][ERROR] Save failed; see [Save] logs above.");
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
                name: "stop",
                usage: "stop",
                description: "Save the world, disconnect clients cleanly, and exit.",
                handler: _ => RequestGracefulShutdown("the stop command"),
                aliases: new[] { "shutdown", "quit" }));
        }

        private static void PrintStatus(HeadlessGameServer gameServer)
        {
            Console.WriteLine($"World: {SaveManager.ActiveWorldFolder} | Y{Game1.year} {Game1.currentSeason} D{Game1.dayOfMonth} {Game1.timeOfDay:D4} | Money: {Game1.player?.team?.money.Value ?? 0}g | Active players: {gameServer.ActivePeerCount}");
            foreach (var kvp in gameServer.ActivePeers)
            {
                Game1.otherFarmers.TryGetValue(kvp.Key, out Farmer? f);
                Console.WriteLine($"  - {f?.Name ?? "?"} (ID={kvp.Key}) @ {f?.currentLocation?.NameOrUniqueName ?? "?"} ({(int)((f?.Position.X ?? 0) / 64f)},{(int)((f?.Position.Y ?? 0) / 64f)}) [{kvp.Value.RemoteEndPoint}]");
            }
        }

        private static void PrintSaves()
        {
            Console.WriteLine($"Saves directory: {ServerConfig.Current.Paths.ResolveSavesRoot()}");
            var saves = SaveSelection.ListSaves();
            if (saves.Count == 0)
            {
                Console.WriteLine("  (none)");
            }
            else
            {
                for (int i = 0; i < saves.Count; i++)
                {
                    string marker = string.Equals(saves[i].FolderName, SaveManager.ActiveWorldFolder, StringComparison.OrdinalIgnoreCase)
                        ? "  <- active"
                        : "";
                    Console.WriteLine($"  [{i + 1}] {saves[i].Describe()}{marker}");
                }
            }
            Console.WriteLine($"  Active run: {SaveManager.ActiveWorldFolder}");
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
                    Console.WriteLine($"[Commands] Unknown command '{tokens[0]}'. Type 'help' for the list.");
                    return;
                }

                string[] arguments = tokens.Length > 1 ? tokens[1..] : Array.Empty<string>();
                try
                {
                    command.Handler(arguments);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Commands] '{command.Name}' failed: {ex}");
                }
            });
        }
    }
}
