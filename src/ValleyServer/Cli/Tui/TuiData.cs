using System;
using System.Collections.Generic;
using System.Globalization;
using StardewValley;

namespace HeadlessServer.Cli.Tui
{
    /// <summary>
    /// Immutable view of the live server for the dashboard. Only the simulation thread
    /// creates snapshots; the render thread never touches game or network state.
    /// </summary>
    internal static class TuiData
    {
        internal sealed class PlayerRow
        {
            public string Name { get; init; } = "";
            public long Id { get; init; }
            public string Location { get; init; } = "";
            public int TileX { get; init; }
            public int TileY { get; init; }
            public float Ping { get; init; }
        }

        internal sealed class Snapshot
        {
            public string World { get; init; } = "";
            public string Calendar { get; init; } = "";
            public string Weather { get; init; } = "";
            public int Online { get; init; }
            public int MaxPlayers { get; init; }
            public long Money { get; init; }
            public string Uptime { get; init; } = "";
            public bool Festival { get; init; }
            public string? FestivalName { get; init; }
            public IReadOnlyList<PlayerRow> Players { get; init; } = Array.Empty<PlayerRow>();

            public static Snapshot Empty { get; } = new Snapshot();
        }

        public static long StartedAtMs { get; set; }

        public static Snapshot Capture(HeadlessGameServer server)
        {
            var players = new List<PlayerRow>();
            foreach (KeyValuePair<long, Lidgren.Network.NetConnection> pair in server.ActivePeers)
            {
                Game1.otherFarmers.TryGetValue(pair.Key, out Farmer? farmer);
                players.Add(new PlayerRow
                {
                    Name = string.IsNullOrWhiteSpace(farmer?.Name) ? $"#{pair.Key}" : farmer!.Name,
                    Id = pair.Key,
                    Location = farmer?.currentLocation?.NameOrUniqueName ?? "?",
                    TileX = (int)(farmer?.Tile.X ?? 0),
                    TileY = (int)(farmer?.Tile.Y ?? 0),
                    Ping = server.getPingToClient(pair.Key)
                });
            }

            players.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            TimeSpan uptime = StartedAtMs == 0
                ? TimeSpan.Zero
                : TimeSpan.FromMilliseconds(Environment.TickCount64 - StartedAtMs);

            return new Snapshot
            {
                World = SaveManager.ActiveWorldFolder,
                Calendar = Calendar(),
                Weather = Weather(),
                Online = server.ActivePeerCount,
                MaxPlayers = ServerConfig.Current.World.MaxFarmhands,
                Money = Game1.player?.team?.money.Value ?? 0,
                Uptime = $"{(int)uptime.TotalHours:00}:{uptime.Minutes:00}:{uptime.Seconds:00}",
                Festival = HeadlessEventCoordinator.IsFestivalDay,
                FestivalName = HeadlessEventCoordinator.TodaysFestivalName,
                Players = players
            };
        }

        private static string Calendar()
        {
            string season = string.IsNullOrEmpty(Game1.currentSeason)
                ? "?"
                : char.ToUpperInvariant(Game1.currentSeason[0]) + Game1.currentSeason[1..];
            int time = Game1.timeOfDay;
            return $"Y{Game1.year} {season} {Game1.dayOfMonth}, {time / 100:00}:{time % 100:00}";
        }

        private static string Weather()
        {
            if (Game1.isRaining)
                return Game1.isLightning ? "雷雨" : "雨";
            if (Game1.isSnowing)
                return "雪";
            return "晴";
        }

        public static string FormatMoney(long money) => money.ToString("N0", CultureInfo.InvariantCulture);
    }
}
