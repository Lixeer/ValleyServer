#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Netcode;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;
using StardewValley.Network;
using StardewValley.Objects;
using StardewValley.Pathfinding;
using StardewValley.SaveMigrations;
using StardewValley.TerrainFeatures;
using xTile.Dimensions;

namespace HeadlessServer
{
    /// <summary>
    /// Builds and maintains the authoritative Stardew Valley world state on the dedicated host.
    /// Strictly follows vanilla <c>Game1.loadForNewGame</c> construction ordering so every
    /// <see cref="FarmHouse"/> and <see cref="Cabin"/> receives its full starter furniture,
    /// starter giftbox, wallpaper/flooring, and pre-allocated farmhand slot.
    /// </summary>
    internal static class WorldManager
    {
        private static string? _lastSnapshot;

        public static void InitializeWorld(string selectedWorldFolder)
        {
            ServerConfig.WorldSection worldConfig = ServerConfig.Current.World;

            Game1.whichFarm = worldConfig.FarmType;
            Game1.uniqueIDForThisGame = worldConfig.Seed != 0
                ? worldConfig.Seed
                : (ulong)(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond);
            Game1.season = Season.Spring;
            Game1.dayOfMonth = 1;
            Game1.year = 1;
            Game1.timeOfDay = 600;
            Game1.gameTimeInterval = 0;
            Game1.startingCabins = worldConfig.StartingCabins;
            Game1.cabinsSeparate = worldConfig.CabinsSeparate;
            Game1.random = new Random(unchecked((int)Game1.uniqueIDForThisGame));
            Game1.recentMultiplayerRandom = new Random(unchecked((int)Game1.uniqueIDForThisGame));

            // 1. Construct authoritative Host Farmer BEFORE building locations:
            //    Cabin.CreateFarmhand() and Building construction events access Game1.player.team!
            var host = new Farmer(new FarmerSprite(null), Vector2.Zero, 2, worldConfig.HostName, Farmer.initialTools(), isMale: true)
            {
                UniqueMultiplayerID = 99999999L,
                gameVersion = Game1.version ?? HeadlessRuntime.ProtocolVersion,
                teamRoot = new NetRoot<FarmerTeam>(new FarmerTeam())
            };
            host.farmName.Value = worldConfig.FarmName;
            host.isCustomized.Value = true;
            // CRITICAL: Vanilla starts Day 1 with stats.DaysPlayed = 1 (not 0!), which drives
            // Night 1 farmEvent sync, disconnectDay checks, and all DaysPlayed game queries.
            host.stats.DaysPlayed = 1;
            GameInternals.SetHasDedicatedHost(host.team, true);

            GameInternals.SetLocalPlayer(host);
            Game1.serverHost = new NetFarmerRoot(host);
            Game1.SetSaveName(SaveGame.FilterFileName(worldConfig.FarmName));

            // 2. Canonical location initialization order (matching Game1.loadForNewGame):
            //    (a) Create Farm and register it in Game1.locations FIRST so Game1.getFarm() works!
            //    (b) Call Game1.AddLocations() SECOND so FarmHouse, Greenhouse, Town, Mine, etc. exist!
            //    (c) Call farm.AddDefaultBuildings(load: true) THIRD so Farmhouse links to FarmHouse
            //        and BuildStartingCabins() runs Cabin(map) -> AddStarterGiftBox/AddStarterFurniture
            //        and Cabin.CreateFarmhand() cleanly without NRE!
            Game1.locations.Clear();
            var farm = new Farm("Maps\\" + Farm.getMapNameFromTypeInt(Game1.whichFarm), "Farm");
            Game1.locations.Add(farm);

            Game1.AddLocations();
            Game1.flushLocationLookup();

            if (Game1.getLocationFromName("Town") == null)
            {
                Game1.locations.Add(new Town("Maps\\Town", "Town"));
                Game1.flushLocationLookup();
            }

            foreach (GameLocation loc in Game1.locations)
            {
                loc.AddDefaultBuildings(load: true);
            }
            farm.onNewGame();
            Game1.flushLocationLookup();

            // Apply configured custom starter parsnip count to newly created cabin giftboxes if non-default.
            SyncStarterGiftBoxesWithConfig(farm, worldConfig.StarterParsnipSeeds);

            // 3. Assign canonical NetRoots to every top-level location.
            //    (Building interiors like Cabin live inside Farm.buildings and share Farm.Root!)
            Multiplayer mp = GameInternals.Multiplayer;
            foreach (GameLocation loc in Game1.locations)
            {
                mp.locationRoot(loc);
            }

            // 4. Spawn villagers & populate cross-map NPC pathfinding routes.
            SpawnVillagersAndRoutes();

            // 5. Place the invisible headless host inside FarmHouse (matching retail DedicatedServer)
            //    so it never stands on Farm interfering with Farm.farmers, debris magnet targeting, or monsters.
            GameLocation hostHome = Game1.getLocationFromName("FarmHouse") ?? (GameLocation)farm;
            Point hostSpot = hostHome is FarmHouse mainFarmHouse
                ? mainFarmHouse.GetPlayerBedSpot()
                : GetSafeSpawnPoint(hostHome);
            host.homeLocation.Value = hostHome.NameOrUniqueName;
            host.hidden.Value = true;
            host.currentLocation = hostHome;
            host.Position = new Vector2(hostSpot.X * 64f, hostSpot.Y * 64f);
            Game1.currentLocation = hostHome;

            Game1.multiplayerMode = Game1.multiplayerServer;
            Game1.setGameMode(Game1.playingGameMode);
            Game1.netWorldState.Value.CurrentPlayerLimit = Math.Max(mp.playerLimit, worldConfig.MaxFarmhands);
            Game1.netWorldState.Value.HighestPlayerLimit = Math.Max(Game1.netWorldState.Value.HighestPlayerLimit, worldConfig.MaxFarmhands);
            Game1.netWorldState.Value.UpdateFromGame1();

            // 6. Load existing save if selected; otherwise finalize new world.
            string? saveToLoad = SaveManager.ResolveSaveFileToLoad(selectedWorldFolder);
            if (saveToLoad != null && SaveManager.LoadWorldSave(saveToLoad))
            {
                // SaveManager restored calendar, locations, team, world state, and farmhands.
                EnsureWeatherConsistencyAfterLoad();
            }
            else
            {
                SaveManager.ActiveWorldFolder = SaveManager.CurrentSaveFolderName;
                FinalizeFreshWorldProgression(host, worldConfig);
                Log.Info("World", $"Created fresh world '{SaveManager.ActiveWorldFolder}': " +
                                  $"seed={Game1.uniqueIDForThisGame}, cabins={CountCabins(farm)}, " +
                                  $"bundles={Game1.netWorldState.Value.BundleData.Count}, " +
                                  $"preallocatedFarmhands={Game1.netWorldState.Value.farmhandData.Count()}, " +
                                  $"DaysPlayed={Game1.stats.DaysPlayed}, weather={DescribeCurrentWeather()}.");
            }

            // Ensure there are enough cabins/unclaimed farmhand slots up to configured StartingCabins/MaxFarmhands
            EnsureUnclaimedSlotsForEmptyCabins(farm);
            BuildingPermissionManager.ApplyConfiguredPermission();

            // Load today's villager schedules and initialize festival / weather state for the active day.
            InitializeVillagerSchedulesForToday();
            HeadlessEventCoordinator.SyncForCurrentDay();

            Game1.serverHost.MarkClean();
            Game1.player.teamRoot.MarkClean();
            Game1.netWorldState.MarkClean();

            LogWorldSnapshot("startup", force: true);
        }

        /// <summary>
        /// Ensures every empty cabin on the farm has an unclaimed farmhand registered in
        /// <c>netWorldState.farmhandData</c> (for example if a player built an extra cabin or
        /// deleted a character).
        /// </summary>
        public static void EnsureUnclaimedSlotsForEmptyCabins(Farm? farm = null)
        {
            farm ??= Game1.getFarm();
            if (farm == null)
                return;

            foreach (Building building in farm.buildings)
            {
                if (building.GetIndoors() is Cabin cabin && !cabin.HasOwner)
                {
                    cabin.CreateFarmhand();
                }
            }
        }

        private static void SyncStarterGiftBoxesWithConfig(Farm farm, int parsnipCount)
        {
            if (parsnipCount == 15)
                return;

            foreach (Building building in farm.buildings)
            {
                if (building.GetIndoors() is not Cabin cabin)
                    continue;

                foreach (StardewValley.Object obj in cabin.objects.Values)
                {
                    if (obj is Chest chest && chest.giftbox.Value)
                    {
                        chest.Items.Clear();
                        if (parsnipCount > 0)
                            chest.Items.Add(ItemRegistry.Create("(O)472", parsnipCount));
                    }
                }
            }
        }

        private static void SpawnVillagersAndRoutes()
        {
            try
            {
                Game1.AddNPCs();
                int count = Game1.locations.Sum(l => l?.characters?.Count ?? 0);
                Log.Info("NPC", $"Spawned {count} villager(s) across {Game1.locations.Count} locations.");
            }
            catch (Exception ex)
            {
                Log.Warn("NPC", $"AddNPCs failed: {ex.Message}");
            }

            try
            {
                WarpPathfindingCache.PopulateCache();
            }
            catch (Exception ex)
            {
                Log.Warn("NPC", $"WarpPathfindingCache.PopulateCache failed: {ex.Message}");
            }
        }

        public static void InitializeVillagerSchedulesForToday()
        {
            bool prevNewDay = Game1.newDay;
            try
            {
                Game1.newDay = true;
                foreach (GameLocation loc in Game1.locations)
                {
                    if (loc == null) continue;
                    try { loc.ResetCharacterDialogues(); } catch { }
                }

                foreach (NPC npc in Utility.getAllCharacters())
                {
                    if (npc == null) continue;
                    try
                    {
                        if (npc.IsVillager)
                        {
                            npc.islandScheduleName.Value = null;
                            npc.currentScheduleDelay = 0f;
                        }
                        npc.dayUpdate(Game1.dayOfMonth);
                    }
                    catch { }
                }
            }
            finally
            {
                Game1.newDay = prevNewDay;
            }
        }

        public static Point GetSafeSpawnPoint(GameLocation location)
        {
            try
            {
                Point entry = location is FarmHouse house
                    ? house.getEntryLocation()
                    : GetMainFarmhousePorch(location) ?? new Point(64, 15);

                if (IsWalkableTile(location, entry.X, entry.Y))
                    return entry;

                for (int radius = 1; radius <= 8; radius++)
                {
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        for (int dy = -radius; dy <= radius; dy++)
                        {
                            if (Math.Abs(dx) != radius && Math.Abs(dy) != radius)
                                continue;
                            if (IsWalkableTile(location, entry.X + dx, entry.Y + dy))
                                return new Point(entry.X + dx, entry.Y + dy);
                        }
                    }
                }
            }
            catch { }

            return new Point(64, 15);
        }

        private static Point? GetMainFarmhousePorch(GameLocation location)
        {
            foreach (Building building in location.buildings)
            {
                if (!building.isCabin && building.GetIndoors() is FarmHouse)
                    return building.getPorchStandingSpot();
            }
            return null;
        }

        private static bool IsWalkableTile(GameLocation location, int x, int y)
        {
            try
            {
                if (x < 1 || y < 1 || x >= location.Map.Layers[0].LayerWidth - 1 || y >= location.Map.Layers[0].LayerHeight - 1)
                    return false;
                if (!location.isTilePassable(new Location(x, y), Game1.viewport))
                    return false;
                if (location.Objects.ContainsKey(new Vector2(x, y)))
                    return false;
                if (location.getBuildingAt(new Vector2(x, y)) != null)
                    return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static int CountCabins(Farm farm) =>
            farm.buildings.Count(b => b.GetIndoors() is Cabin);

        private static void FinalizeFreshWorldProgression(Farmer host, ServerConfig.WorldSection worldConfig)
        {
            // Stamp canonical 1.6 save-fix level so fresh worlds never serialize with lastAppliedSaveFix = NONE.
            GameInternals.SetGameStaticFlag("hasApplied1_3_UpdateChanges", true);
            GameInternals.SetGameStaticFlag("hasApplied1_4_UpdateChanges", true);
            GameInternals.SetGameStaticFlag("lastAppliedSaveFix", SaveMigrator.LatestSaveFix);

            host.team.sharedDailyLuck.Value = 0.001;

            // Populate Ginger Island Golden Walnut bushes (only invoked on !loadedGame in Game1.loadForNewGame,
            // so omitting this permanently deprives the save of those Golden Walnuts!).
            foreach (GameLocation location in Game1.locations)
            {
                if (location is IslandLocation islandLocation)
                {
                    try { islandLocation.AddAdditionalWalnutBushes(); }
                    catch (Exception ex) { Log.Warn("World", $"AddAdditionalWalnutBushes failed on '{islandLocation.Name}': {ex.Message}"); }
                }
            }

            // Generate Community Center bundle definitions (Default/Normal or Remixed) and Traveling Cart Y1 Red Cabbage counter.
            Game1.BundleType bundleType = string.Equals(worldConfig.BundleType, "Remixed", StringComparison.OrdinalIgnoreCase)
                ? Game1.BundleType.Remixed
                : Game1.BundleType.Default;
            Game1.bundleType = bundleType;
            Game1.GenerateBundles(bundleType, use_seed: true);

            foreach (string bundleVal in Game1.netWorldState.Value.BundleData.Values)
            {
                string[] parts = bundleVal.Split('/');
                if (parts.Length < 3)
                    continue;

                string[] items = ArgUtility.SplitBySpace(parts[2]);
                for (int i = 0; i < items.Length; i += 3)
                {
                    if (items[i] == "266")
                    {
                        Random r = Utility.CreateRandom((double)Game1.uniqueIDForThisGame * 12.0);
                        Game1.netWorldState.Value.VisitsUntilY1Guarantee = r.Next(2, (16 - 2) * 2 + 3);
                    }
                }
            }

            host.addQuest("9");
            try { Game1.UpdateDishOfTheDay(); } catch { }
            try { Game1.RefreshQuestOfTheDay(); } catch { }
            Game1.updateCellarAssignments();
            Game1.netWorldState.Value.RegisterSpecialCurrencies();
            InitializeWeatherForNewWorld();
        }

        public static void InitializeWeatherForNewWorld()
        {
            try
            {
                Game1.weatherForTomorrow = "Sun";
                Game1.UpdateWeatherForNewDay();
                Game1.ApplyWeatherForNewDay();
                Game1.netWorldState.Value.UpdateFromGame1();
            }
            catch (Exception ex)
            {
                Log.Warn("Weather", $"Failed to initialize Day 1 weather: {ex.Message}");
            }
        }

        public static void EnsureWeatherConsistencyAfterLoad()
        {
            if (Game1.netWorldState?.Value == null)
                return;

            LocationWeather def = Game1.netWorldState.Value.GetWeatherForLocation("Default");
            def.IsRaining = Game1.isRaining;
            def.IsLightning = Game1.isLightning;
            def.IsSnowing = Game1.isSnowing;
            def.IsDebrisWeather = Game1.isDebrisWeather;
            def.IsGreenRain = Game1.isGreenRain;
            if (string.IsNullOrEmpty(def.Weather))
            {
                def.Weather = def.IsGreenRain ? "GreenRain"
                    : def.IsLightning ? "Storm"
                    : def.IsRaining ? "Rain"
                    : def.IsSnowing ? "Snow"
                    : def.IsDebrisWeather ? "Wind"
                    : Utility.isFestivalDay(Game1.dayOfMonth, Game1.season) ? "Festival"
                    : "Sun";
            }
            if (string.IsNullOrEmpty(Game1.weatherForTomorrow))
                Game1.weatherForTomorrow = string.IsNullOrEmpty(def.WeatherForTomorrow) ? "Sun" : def.WeatherForTomorrow;

            // Heal older saves created before Community Center bundle generation was wired into fresh worlds.
            if (Game1.netWorldState.Value.BundleData.Count == 0)
            {
                Game1.GenerateBundles(Game1.bundleType, use_seed: true);
                Log.Info("World", $"Populated missing Community Center BundleData ({Game1.netWorldState.Value.BundleData.Count} entries) on loaded save.");
            }

            Game1.netWorldState.Value.UpdateFromGame1();
        }

        public static void SyncWeatherForCurrentDate()
        {
            if (Game1.netWorldState?.Value == null)
                return;

            Game1.netWorldState.Value.UpdateFromGame1();
            LocationWeather def = Game1.netWorldState.Value.GetWeatherForLocation("Default");
            string current = def.Weather ?? "Sun";

            string targetWeather;
            if (Utility.isFestivalDay(Game1.dayOfMonth, Game1.season))
                targetWeather = "Festival";
            else if (Utility.isGreenRainDay(Game1.dayOfMonth, Game1.season))
                targetWeather = "GreenRain";
            else if (Game1.season == Season.Summer && Game1.dayOfMonth % 13 == 0)
                targetWeather = "Storm";
            else if (current is "Festival" or "GreenRain" ||
                     (current == "Snow" && Game1.season != Season.Winter) ||
                     (current is "Rain" or "Storm" && Game1.season == Season.Winter))
                targetWeather = "Sun";
            else
                targetWeather = current;

            ApplyWeatherById(targetWeather);
        }

        public static bool TryParseWeatherId(string raw, out string canonicalId)
        {
            switch ((raw ?? "").Trim().ToLowerInvariant())
            {
                case "sun":
                case "clear":
                case "sunny":
                    canonicalId = "Sun";
                    return true;
                case "rain":
                case "rainy":
                    canonicalId = "Rain";
                    return true;
                case "storm":
                case "stormy":
                case "lightning":
                case "thunder":
                    canonicalId = "Storm";
                    return true;
                case "wind":
                case "windy":
                case "debris":
                    canonicalId = "Wind";
                    return true;
                case "snow":
                case "snowy":
                    canonicalId = "Snow";
                    return true;
                case "greenrain":
                case "green_rain":
                    canonicalId = "GreenRain";
                    return true;
                case "festival":
                    canonicalId = "Festival";
                    return true;
                default:
                    canonicalId = "Sun";
                    return false;
            }
        }

        public static void ApplyWeatherById(string weatherId)
        {
            if (Game1.netWorldState?.Value == null)
                return;

            LocationWeather def = Game1.netWorldState.Value.GetWeatherForLocation("Default");
            string prevTomorrow = string.IsNullOrEmpty(def.WeatherForTomorrow) ? "Sun" : def.WeatherForTomorrow;

            def.WeatherForTomorrow = weatherId;
            def.InitializeDayWeather();
            switch (weatherId)
            {
                case "Rain":
                    def.IsRaining = true;
                    break;
                case "Storm":
                    def.IsRaining = true;
                    def.IsLightning = true;
                    break;
                case "Wind":
                    def.IsDebrisWeather = true;
                    break;
                case "Snow":
                    def.IsSnowing = true;
                    break;
                case "GreenRain":
                    def.IsGreenRain = true;
                    break;
            }

            WorldDate tomorrow = new WorldDate(Game1.Date);
            tomorrow.TotalDays++;
            string tomorrowForecast = Game1.getWeatherModificationsForDate(tomorrow, prevTomorrow);
            def.WeatherForTomorrow = string.IsNullOrEmpty(tomorrowForecast) ? "Sun" : tomorrowForecast;
            Game1.weatherForTomorrow = def.WeatherForTomorrow;

            if (Game1.locationContextData != null)
            {
                foreach (var pair in Game1.locationContextData)
                {
                    if (pair.Value.CopyWeatherFromLocation == "Default")
                    {
                        try
                        {
                            Game1.netWorldState.Value.GetWeatherForLocation(pair.Key).CopyFrom(def);
                        }
                        catch { }
                    }
                }
            }

            Game1.ApplyWeatherForNewDay();
            Game1.netWorldState.Value.UpdateFromGame1();
        }

        public static string DescribeCurrentWeather()
        {
            LocationWeather? def = Game1.netWorldState?.Value?.GetWeatherForLocation("Default");
            string weather = def?.Weather ?? (Game1.isGreenRain ? "GreenRain"
                : Game1.isLightning ? "Storm"
                : Game1.isRaining ? "Rain"
                : Game1.isSnowing ? "Snow"
                : Game1.isDebrisWeather ? "Wind"
                : "Sun");
            return string.IsNullOrEmpty(weather) ? "Sun" : weather;
        }

        public static void LogWorldSnapshot(string tag, bool force = false)
        {
            try
            {
                Farm? farm = Game1.getFarm();
                if (farm == null)
                    return;

                var parts = new List<string> { DescribeLocation(farm) };
                if (Game1.getLocationFromName("FarmHouse") is FarmHouse mainHouse)
                    parts.Add(DescribeLocation(mainHouse));

                foreach (Building b in farm.buildings)
                {
                    if (b.GetIndoors() is Cabin cabin)
                        parts.Add(DescribeLocation(cabin));
                }

                string snap = string.Join(" | ", parts);
                if (!force && snap == _lastSnapshot)
                    return;

                _lastSnapshot = snap;
                // Operator-requested snapshots are always shown; periodic ones are diagnostic noise.
                Log.Write(force ? LogLevel.Info : LogLevel.Debug, "World", $"Snapshot ({tag}):\n  " + string.Join("\n  ", parts));
            }
            catch (Exception ex)
            {
                Log.Warn("World", $"Snapshot ({tag}) failed: {ex.Message}");
            }
        }

        private static string DescribeLocation(GameLocation loc)
        {
            int crops = loc.terrainFeatures.Values.OfType<HoeDirt>().Count(d => d.crop != null);
            string farmersStr = string.Join(",", loc.farmers.Select(f => $"{f.Name}@({f.TilePoint.X},{f.TilePoint.Y})"));
            return $"{loc.NameOrUniqueName}({loc.GetType().Name}) obj={loc.objects.Count()} deb={loc.debris.Count} farmers=[{farmersStr}] terr={loc.terrainFeatures.Count()} crops={crops} bld={loc.buildings.Count} furn={loc.furniture.Count}";
        }
    }
}
