#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using Microsoft.Xna.Framework;
using Netcode;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Characters;
using StardewValley.Inventories;
using StardewValley.Locations;
using StardewValley.Network;
using StardewValley.Objects;
using StardewValley.Pathfinding;
using StardewValley.SaveMigrations;
using StardewValley.SaveSerialization;
using StardewValley.SpecialOrders;
using StardewValley.TerrainFeatures;
using StardewValley.Util;

namespace HeadlessServer
{
    /// <summary>
    /// Single-track, server-local Stardew Valley save manager.
    /// Reads and writes 100% genuine Stardew Valley XML save folders
    /// (<c>&lt;SavesDirectory&gt;/&lt;FarmName&gt;_&lt;GameId&gt;/</c>) without touching <c>%APPDATA%</c>
    /// and without maintaining separate <c>world.json</c> or <c>saved_farmhands</c> sidecar files.
    /// </summary>
    internal static class SaveManager
    {
        public static string ActiveWorldFolder { get; set; } = "";

        public static string CurrentSaveFolderName
        {
            get
            {
                string? rawFarm = Game1.player?.farmName?.Value;
                string cleanFarm = SaveGame.FilterFileName(string.IsNullOrWhiteSpace(rawFarm)
                    ? ServerConfig.Current.World.FarmName
                    : rawFarm);
                return $"{cleanFarm}_{Game1.uniqueIDForThisGame}";
            }
        }

        public static string CurrentSaveFilePath
        {
            get
            {
                string root = ServerConfig.Current.Paths.ResolveSavesRoot();
                string folder = CurrentSaveFolderName;
                return Path.Combine(root, folder, folder);
            }
        }

        public static string? ResolveSaveFileToLoad(string selectedFolder)
        {
            if (string.IsNullOrWhiteSpace(selectedFolder) ||
                selectedFolder.Equals(SaveSelection.NewWorldChoice, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string savesRoot = ServerConfig.Current.Paths.ResolveSavesRoot();
            if (!Directory.Exists(savesRoot))
                return null;

            string candidate = Path.Combine(savesRoot, selectedFolder, selectedFolder);
            if (File.Exists(candidate))
                return candidate;

            if (File.Exists(candidate + ".xml"))
                return candidate + ".xml";

            Log.Warn("Save", $"Configured world '{selectedFolder}' not found at {candidate}.");
            return null;
        }

        /// <summary>
        /// Writes a standard Stardew Valley save folder (<c>&lt;Folder&gt;/&lt;Folder&gt;</c> + <c>SaveGameInfo</c>)
        /// atomically inside the configured <c>Paths.SavesDirectory</c>.
        /// </summary>
        public static bool WriteWorldSave()
        {
            var sw = Stopwatch.StartNew();
            string savesRoot = ServerConfig.Current.Paths.ResolveSavesRoot();
            string folderName = CurrentSaveFolderName;
            string saveDir = Path.Combine(savesRoot, folderName);
            string finalDataPath = Path.Combine(saveDir, folderName);
            string finalInfoPath = Path.Combine(saveDir, "SaveGameInfo");
            string tempDataPath = finalDataPath + "_STARDEWVALLEYSAVETMP";
            string tempInfoPath = finalInfoPath + "_STARDEWVALLEYSAVETMP";

            try
            {
                Directory.CreateDirectory(saveDir);

                // Snapshot online farmhands into offline `farmhandData` via `CloneInto` (never re-parenting
                // live `NetFarmerRoot` instances or resetting live online players' mid-day positions!).
                SnapshotOnlineFarmhandsForSave();

                foreach (Farmer farmer in Game1.getAllFarmers())
                {
                    try { farmer.UnapplyAllTrinketEffects(); } catch { }
                }

                Game1.player.gameVersion = Game1.version ?? HeadlessRuntime.ProtocolVersion;
                Game1.player.gameVersionLabel = Game1.versionLabel;

                foreach (GameLocation loc in Game1.locations)
                {
                    try { loc.cleanupBeforeSave(); } catch { }
                }

                Game1.player.team.globalInventories.RemoveWhere(p => !p.Value.HasAny());

                var saveData = new SaveGame
                {
                    player = Game1.player,
                    farmhands = new List<Farmer>(Game1.netWorldState.Value.farmhandData.Values),
                    locations = new List<GameLocation>(Game1.locations),
                    currentSeason = Game1.currentSeason,
                    samBandName = Game1.samBandName,
                    broadcastedMail = new HashSet<string>(Game1.player.team.broadcastedMail),
                    constructedBuildings = new HashSet<string>(Game1.player.team.constructedBuildings),
                    bannedUsers = Game1.bannedUsers.ToSaveableArray(),
                    skullCavesDifficulty = Game1.netWorldState.Value.SkullCavesDifficulty,
                    minesDifficulty = Game1.netWorldState.Value.MinesDifficulty,
                    visitsUntilY1Guarantee = Game1.netWorldState.Value.VisitsUntilY1Guarantee,
                    shuffleMineChests = Game1.netWorldState.Value.ShuffleMineChests,
                    elliottBookName = Game1.elliottBookName,
                    dayOfMonth = Game1.dayOfMonth,
                    year = Game1.year,
                    dailyLuck = Game1.player.team.sharedDailyLuck.Value,
                    isRaining = Game1.isRaining,
                    isLightning = Game1.isLightning,
                    isSnowing = Game1.isSnowing,
                    isDebrisWeather = Game1.isDebrisWeather,
                    shouldSpawnMonsters = Game1.spawnMonstersAtNight,
                    specialOrders = Game1.player.team.specialOrders.ToList(),
                    availableSpecialOrders = Game1.player.team.availableSpecialOrders.ToList(),
                    completedSpecialOrders = Game1.player.team.completedSpecialOrders.ToList(),
                    collectedNutTracker = Game1.player.team.collectedNutTracker.ToList(),
                    acceptedSpecialOrderTypes = Game1.player.team.acceptedSpecialOrderTypes.ToList(),
                    returnedDonations = Game1.player.team.returnedDonations.ToList(),
                    weddingToday = Game1.weddingToday,
                    weddingsToday = Game1.weddingsToday.ToList(),
                    shippingBin = Game1.getFarm().getShippingBin(Game1.player).ToArray(),
                    globalInventories = DictionarySaver<string, Item[]>.ArrayFrom(
                        Game1.player.team.globalInventories.FieldDict,
                        value => value.Value.ToArray()),
                    whichFarm = Game1.GetFarmTypeID(),
                    junimoKartLeaderboards = Game1.player.team.junimoKartScores,
                    lastAppliedSaveFix = (int)SaveFixes.MAX - 1,
                    locationWeather = SerializableDictionary<string, LocationWeather>.BuildFrom(
                        Game1.netWorldState.Value.LocationWeather.FieldDict,
                        value => value.Value),
                    builders = DictionarySaver<string, BuilderData>.ArrayFrom(
                        Game1.netWorldState.Value.Builders.FieldDict,
                        value => value.Value),
                    cellarAssignments = DictionarySaver<int, long>.ArrayFrom(
                        Game1.player.team.cellarAssignments.FieldDict,
                        value => value.Value),
                    uniqueIDForThisGame = Game1.uniqueIDForThisGame,
                    musicVolume = 0f,
                    soundVolume = 0f,
                    mine_lowestLevelReached = Game1.netWorldState.Value.LowestMineLevel,
                    mine_lowestLevelReachedForOrder = Game1.netWorldState.Value.LowestMineLevelForOrder,
                    currentGemBirdIndex = Game1.currentGemBirdIndex,
                    mine_permanentMineChanges = MineShaft.permanentMineChanges.ToSaveableArray(),
                    dishOfTheDay = Game1.dishOfTheDay,
                    latestID = (long)GameInternals.Multiplayer.latestID,
                    highestPlayerLimit = Game1.netWorldState.Value.HighestPlayerLimit,
                    // Leave options null on server saves so headless hosts never serialize XNA UI options;
                    // retail Stardew Valley clients also load saves with null <options> natively.
                    options = null,
                    splitscreenOptions = Array.Empty<SaveablePair<long, Options>>(),
                    CustomData = Game1.CustomData,
                    worldStateIDs = Game1.worldStateIDs,
                    weatherForTomorrow = Game1.weatherForTomorrow,
                    goldenWalnuts = Game1.netWorldState.Value.GoldenWalnuts,
                    goldenWalnutsFound = Game1.netWorldState.Value.GoldenWalnutsFound,
                    miniShippingBinsObtained = Game1.netWorldState.Value.MiniShippingBinsObtained,
                    goldenCoconutCracked = Game1.netWorldState.Value.GoldenCoconutCracked,
                    parrotPlatformsUnlocked = Game1.netWorldState.Value.ParrotPlatformsUnlocked,
                    farmPerfect = Game1.player.team.farmPerfect.Value,
                    lostBooksFound = Game1.netWorldState.Value.LostBooksFound,
                    foundBuriedNuts = Game1.netWorldState.Value.FoundBuriedNuts.ToList(),
                    checkedGarbage = Game1.netWorldState.Value.CheckedGarbage.ToList(),
                    mineShrineActivated = Game1.player.team.mineShrineActivated.Value,
                    skullShrineActivated = Game1.player.team.skullShrineActivated.Value,
                    timesFedRaccoons = Game1.netWorldState.Value.TimesFedRaccoons,
                    treasureTotemsUsed = Game1.netWorldState.Value.TreasureTotemsUsed,
                    perfectionWaivers = Game1.netWorldState.Value.PerfectionWaivers,
                    seasonOfCurrentRaccoonBundle = Game1.netWorldState.Value.SeasonOfCurrentRacconBundle,
                    raccoonBundles = Game1.netWorldState.Value.raccoonBundles.ToArray(),
                    activatedGoldenParrot = Game1.netWorldState.Value.ActivatedGoldenParrot,
                    daysPlayedWhenLastRaccoonBundleWasFinished = Game1.netWorldState.Value.DaysPlayedWhenLastRaccoonBundleWasFinished,
                    gameVersion = Game1.version ?? HeadlessRuntime.ProtocolVersion,
                    gameVersionLabel = Game1.versionLabel,
                    limitedNutDrops = DictionarySaver<string, int>.ArrayFrom(
                        Game1.player.team.limitedNutDrops.FieldDict,
                        value => value.Value),
                    bundleData = Game1.netWorldState.Value.BundleData.ToSaveableArray(),
                    moveBuildingPermissionMode = (int)Game1.player.team.farmhandsCanMoveBuildings.Value,
                    useLegacyRandom = GameInternals.GetUseLegacyRandom(Game1.player.team),
                    allowChatCheats = GameInternals.GetAllowChatCheats(Game1.player.team),
                    hasDedicatedHost = true,
                    hasApplied1_3_UpdateChanges = true,
                    hasApplied1_4_UpdateChanges = true,
                    farmerFriendships = DictionarySaver<FarmerPair, Friendship>.ArrayFrom(
                        Game1.player.team.friendshipData.FieldDict,
                        value => value.Value)
                };

                var xmlSettings = new XmlWriterSettings
                {
                    Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    CloseOutput = false
                };

                using (var fs = new FileStream(tempDataPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var xw = XmlWriter.Create(fs, xmlSettings))
                {
                    xw.WriteStartDocument();
                    SaveSerializer.Serialize(xw, saveData);
                    xw.WriteEndDocument();
                    xw.Flush();
                }

                Game1.player.saveTime = (int)(DateTime.UtcNow - new DateTime(2012, 6, 22)).TotalMinutes;
                Game1.player.dayOfMonthForSaveGame = Game1.dayOfMonth;
                Game1.player.seasonForSaveGame = Game1.seasonIndex;
                Game1.player.yearForSaveGame = Game1.year;

                using (var fsInfo = new FileStream(tempInfoPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var xwInfo = XmlWriter.Create(fsInfo, xmlSettings))
                {
                    xwInfo.WriteStartDocument();
                    SaveSerializer.Serialize(xwInfo, Game1.player);
                    xwInfo.WriteEndDocument();
                    xwInfo.Flush();
                }

                BackupAndReplace(tempDataPath, finalDataPath);
                BackupAndReplace(tempInfoPath, finalInfoPath);

                foreach (Farmer farmer in Game1.getAllFarmers())
                {
                    try { farmer.resetAllTrinketEffects(); } catch { }
                }
                Game1.player.sleptInTemporaryBed.Value = false;

                ActiveWorldFolder = folderName;
                if (!string.Equals(ServerConfig.Current.Paths.WorldSave, folderName, StringComparison.OrdinalIgnoreCase))
                {
                    ServerConfig.Current.Paths.WorldSave = folderName;
                    ConfigLoader.Save();
                }

                var fileInfo = new FileInfo(finalDataPath);
                Log.Info("Save", $"Saved world '{folderName}' to {finalDataPath} ({fileInfo.Length / 1024} KB, {sw.ElapsedMilliseconds} ms).");
                return fileInfo.Exists && fileInfo.Length > 0;
            }
            catch (Exception ex)
            {
                Log.Error("Save", $"Failed to write world save to {finalDataPath}", ex);
                TryDelete(tempDataPath);
                TryDelete(tempInfoPath);
                return false;
            }
        }

        private static void SnapshotOnlineFarmhandsForSave()
        {
            if (!Game1.IsMasterGame || Game1.otherFarmers == null || Game1.netWorldState?.Value == null)
                return;

            foreach (NetRoot<Farmer> root in Game1.otherFarmers.Roots.Values)
            {
                if (root is not NetFarmerRoot farmhandRoot || farmhandRoot.Value == null)
                    continue;

                long id = farmhandRoot.Value.UniqueMultiplayerID;
                if (id == 0 || id == Game1.player.UniqueMultiplayerID)
                    continue;

                if (!Game1.netWorldState.Value.farmhandData.FieldDict.TryGetValue(id, out NetRef<Farmer>? dataRef))
                {
                    dataRef = new NetRef<Farmer>();
                    Game1.netWorldState.Value.farmhandData.FieldDict[id] = dataRef;
                }

                farmhandRoot.CloneInto(dataRef);
                if (dataRef.Value != null)
                {
                    Game1.netWorldState.Value.ResetFarmhandState(dataRef.Value);
                }
            }
        }

        /// <summary>
        /// Loads a complete Stardew Valley save file onto the already-initialized world location catalog,
        /// restoring host player, FarmerTeam money/progress, NetWorldState bundles/walnuts/mines,
        /// buildings, interiors, crops, objects, and all farmhands.
        /// </summary>
        public static bool LoadWorldSave(string saveFilePath)
        {
            var sw = Stopwatch.StartNew();
            Log.Info("Save", $"Loading world save from {saveFilePath}...");

            try
            {
                SaveGame loaded = DeserializeSaveWithoutOptions(saveFilePath);
                SaveGame.loaded = loaded;

                GameInternals.SetGameStaticFlag("hasApplied1_3_UpdateChanges", loaded.hasApplied1_3_UpdateChanges);
                GameInternals.SetGameStaticFlag("hasApplied1_4_UpdateChanges", loaded.hasApplied1_4_UpdateChanges);
                GameInternals.SetGameStaticFlag("lastAppliedSaveFix", (SaveFixes)loaded.lastAppliedSaveFix);

                SaveGame.LoadFarmType();
                Game1.uniqueIDForThisGame = loaded.uniqueIDForThisGame;
                Game1.SetSaveName(Path.GetFileNameWithoutExtension(saveFilePath).Split('_')[0]);
                Game1.year = loaded.year;
                Game1.dayOfMonth = loaded.dayOfMonth;
                Game1.currentSeason = loaded.currentSeason;
                Game1.worldStateIDs = loaded.worldStateIDs ?? new HashSet<string>();
                Game1.samBandName = loaded.samBandName;
                Game1.elliottBookName = loaded.elliottBookName;

                Game1.weatherForTomorrow = int.TryParse(loaded.weatherForTomorrow, out int legacyWeather)
                    ? Utility.LegacyWeatherToWeather(legacyWeather)
                    : loaded.weatherForTomorrow;
                Game1.isRaining = loaded.isRaining;
                Game1.isLightning = loaded.isLightning;
                Game1.isSnowing = loaded.isSnowing;
                Game1.isDebrisWeather = loaded.isDebrisWeather;
                Game1.isGreenRain = Utility.isGreenRainDay();
                Game1.spawnMonstersAtNight = loaded.shouldSpawnMonsters;
                Game1.weddingToday = loaded.weddingToday;
                Game1.weddingsToday = loaded.weddingsToday != null ? new List<long>(loaded.weddingsToday) : new List<long>();
                Game1.currentGemBirdIndex = loaded.currentGemBirdIndex;
                Game1.dishOfTheDay = loaded.dishOfTheDay;
                if (loaded.CustomData != null)
                    Game1.CustomData = loaded.CustomData;

                // Restore host Farmer & FarmerTeam root (preserves team money, stats, mail, eventsSeen, etc.!)
                if (loaded.player != null)
                {
                    PrepareRestoredFarmer(loaded.player);
                    loaded.player.teamRoot ??= new NetRoot<FarmerTeam>(new FarmerTeam());
                    GameInternals.SetLocalPlayer(loaded.player);
                    Game1.serverHost = new NetFarmerRoot(loaded.player);
                }

                FarmerTeam team = Game1.player.team;
                GameInternals.SetUseLegacyRandom(team, loaded.useLegacyRandom);
                GameInternals.SetAllowChatCheats(team, loaded.allowChatCheats);
                GameInternals.SetHasDedicatedHost(team, true);
                team.sharedDailyLuck.Value = loaded.dailyLuck;
                team.farmPerfect.Value = loaded.farmPerfect;
                team.farmhandsCanMoveBuildings.Value = (FarmerTeam.RemoteBuildingPermissions)loaded.moveBuildingPermissionMode;
                team.mineShrineActivated.Value = loaded.mineShrineActivated;
                team.skullShrineActivated.Value = loaded.skullShrineActivated;
                if (loaded.junimoKartLeaderboards != null)
                    team.junimoKartScores.LoadScores(loaded.junimoKartLeaderboards.GetScores());

                ReplaceStringSet(team.broadcastedMail, loaded.broadcastedMail);
                ReplaceStringSet(team.constructedBuildings, loaded.constructedBuildings);

                team.friendshipData.Clear();
                if (loaded.farmerFriendships != null)
                {
                    foreach (var pair in loaded.farmerFriendships)
                        team.friendshipData[pair.Key] = pair.Value;
                }

                team.limitedNutDrops.Clear();
                if (loaded.limitedNutDrops != null)
                {
                    foreach (var pair in loaded.limitedNutDrops)
                    {
                        if (pair.Value > 0)
                            team.limitedNutDrops[pair.Key] = pair.Value;
                    }
                }

                ReplaceStringSet(team.completedSpecialOrders, loaded.completedSpecialOrders);

                team.specialOrders.Clear();
                if (loaded.specialOrders != null)
                {
                    foreach (SpecialOrder? order in loaded.specialOrders)
                    {
                        if (order != null)
                            team.specialOrders.Add(order);
                    }
                }

                team.availableSpecialOrders.Clear();
                if (loaded.availableSpecialOrders != null)
                {
                    foreach (SpecialOrder? order in loaded.availableSpecialOrders)
                    {
                        if (order != null)
                            team.availableSpecialOrders.Add(order);
                    }
                }

                ReplaceStringSet(team.acceptedSpecialOrderTypes, loaded.acceptedSpecialOrderTypes);
                ReplaceStringSet(team.collectedNutTracker, loaded.collectedNutTracker);

                team.globalInventories.Clear();
                if (loaded.globalInventories != null)
                {
                    foreach (var pair in loaded.globalInventories)
                        team.GetOrCreateGlobalInventory(pair.Key).AddRange(pair.Value);
                }

                team.returnedDonations.Clear();
                if (loaded.returnedDonations != null)
                {
                    foreach (Item item in loaded.returnedDonations)
                        team.returnedDonations.Add(item);
                }

                team.cellarAssignments.Clear();
                if (loaded.cellarAssignments != null)
                {
                    foreach (var pair in loaded.cellarAssignments)
                        team.cellarAssignments[pair.Key] = pair.Value;
                }

                // Restore NetWorldState
                NetWorldState ws = Game1.netWorldState.Value;
                ws.CurrentPlayerLimit = GameInternals.Multiplayer.playerLimit;
                ws.HighestPlayerLimit = loaded.highestPlayerLimit >= 0
                    ? loaded.highestPlayerLimit
                    : Math.Max(ws.HighestPlayerLimit, GameInternals.Multiplayer.MaxPlayers);

                if (loaded.bundleData is { Length: > 0 })
                {
                    Dictionary<string, string> bundles = loaded.bundleData.ToDictionary();
                    if (!loaded.HasSaveFix(SaveFixes.StandardizeBundleFields))
                        SaveMigrator_1_6.StandardizeBundleFields(bundles);
                    ws.SetBundleData(bundles);
                }

                if (loaded.locationWeather != null)
                {
                    ws.LocationWeather.Clear();
                    foreach (var pair in loaded.locationWeather)
                        ws.LocationWeather[pair.Key] = pair.Value;
                }

                if (loaded.builders != null)
                {
                    ws.Builders.Clear();
                    foreach (var pair in loaded.builders)
                        ws.Builders[pair.Key] = pair.Value;
                }

                if (loaded.mine_permanentMineChanges != null)
                {
                    MineShaft.permanentMineChanges = new SerializableDictionary<int, MineInfo>(loaded.mine_permanentMineChanges.ToDictionary());
                    ws.LowestMineLevel = loaded.mine_lowestLevelReached;
                    ws.LowestMineLevelForOrder = loaded.mine_lowestLevelReachedForOrder;
                }

                ws.RegisterSpecialCurrencies();
                ws.SkullCavesDifficulty = loaded.skullCavesDifficulty;
                ws.MinesDifficulty = loaded.minesDifficulty;
                ws.VisitsUntilY1Guarantee = loaded.visitsUntilY1Guarantee;
                ws.ShuffleMineChests = loaded.shuffleMineChests;
                ws.DishOfTheDay = loaded.dishOfTheDay;
                ws.MiniShippingBinsObtained = loaded.miniShippingBinsObtained;
                ws.LostBooksFound = loaded.lostBooksFound;
                ws.GoldenWalnuts = loaded.goldenWalnuts;
                ws.GoldenWalnutsFound = loaded.goldenWalnutsFound;
                ws.GoldenCoconutCracked = loaded.goldenCoconutCracked;
                ws.ParrotPlatformsUnlocked = loaded.parrotPlatformsUnlocked;
                ws.TimesFedRaccoons = loaded.timesFedRaccoons;
                ws.TreasureTotemsUsed = loaded.treasureTotemsUsed;
                ws.PerfectionWaivers = loaded.perfectionWaivers;
                ws.SeasonOfCurrentRacconBundle = loaded.seasonOfCurrentRaccoonBundle;
                if (loaded.raccoonBundles != null)
                    ws.raccoonBundles.Set(loaded.raccoonBundles);
                ws.ActivatedGoldenParrot = loaded.activatedGoldenParrot;
                ws.DaysPlayedWhenLastRaccoonBundleWasFinished = loaded.daysPlayedWhenLastRaccoonBundleWasFinished;

                ReplaceStringSet(ws.FoundBuriedNuts, loaded.foundBuriedNuts);
                ReplaceStringSet(ws.CheckedGarbage, loaded.checkedGarbage);

                if (loaded.bannedUsers != null)
                    Game1.bannedUsers = new SerializableDictionary<string, string>(loaded.bannedUsers.ToDictionary());

                GameInternals.Multiplayer.latestID = (ulong)loaded.latestID;

                // Restore farmhand directory BEFORE loadDataToLocations so Cabin.farmhandReference resolves!
                ws.farmhandData.Clear();
                if (GameInternals.GetLastAppliedSaveFix() < SaveFixes.MigrateFarmhands)
                    SaveMigrator_1_6.MigrateFarmhands(loaded.locations);

                if (loaded.farmhands != null)
                {
                    foreach (Farmer? fh in loaded.farmhands)
                    {
                        if (fh == null || fh.UniqueMultiplayerID == 0 || fh.UniqueMultiplayerID == Game1.player.UniqueMultiplayerID)
                            continue;
                        PrepareRestoredFarmer(fh);
                        fh.teamRoot = Game1.player.teamRoot;
                        ws.farmhandData[fh.UniqueMultiplayerID] = fh;
                    }
                }

                // Merge saved locations (buildings, cabins, crops, objects, terrain, animals, furniture)
                SaveGame.loadDataToLocations(loaded.locations);

                if (loaded.shippingBin != null)
                {
                    IInventory bin = Game1.getFarm().getShippingBin(Game1.player);
                    bin.Clear();
                    bin.AddRange(loaded.shippingBin);
                }

                // Prune orphaned unclaimed farmhands & link individual money, matching SaveGame.getLoadEnumerator
                var validCabinOwners = new HashSet<long>();
                Utility.ForEachBuilding(building =>
                {
                    if (building?.GetIndoors() is Cabin cabin && cabin.farmhandReference.UID != 0)
                        validCabinOwners.Add(cabin.farmhandReference.UID);
                    return true;
                });

                var orphaned = ws.farmhandData.Values
                    .Where(f => !f.isCustomized.Value && !validCabinOwners.Contains(f.UniqueMultiplayerID))
                    .ToList();
                foreach (Farmer orphan in orphaned)
                    team.DeleteFarmhand(orphan);

                foreach (Farmer farmer in Game1.getAllFarmers())
                {
                    int farmerMoney = farmer.Money;
                    if (!team.individualMoney.TryGetValue(farmer.UniqueMultiplayerID, out var moneyField))
                        moneyField = (team.individualMoney[farmer.UniqueMultiplayerID] = new NetIntDelta(farmerMoney));
                    moneyField.Value = farmerMoney;
                }

                Game1.updateCellarAssignments();
                foreach (GameLocation location in Game1.locations)
                {
                    foreach (Building building in location.buildings)
                    {
                        GameLocation? indoors = building.GetIndoors();
                        if (indoors != null)
                        {
                            if (indoors is FarmHouse house)
                                house.updateCellarWarps();
                            indoors.parentLocationName.Value = location.NameOrUniqueName;
                        }
                    }
                    if (location is FarmHouse mainHouse)
                        mainHouse.updateCellarWarps();
                }

                foreach (Farmer farmhand in ws.farmhandData.Values)
                {
                    try { ws.ResetFarmhandState(farmhand); } catch { }
                }

                try { SaveMigrator.ApplySaveFixes(); } catch { }

                Utility.ForEachBuilding(building =>
                {
                    if (building is Stable stable)
                        stable.grabHorse();
                    else if (building?.GetIndoors() is Cabin cabin)
                        cabin.updateFarmLayout();
                    else if (building?.GetIndoors() is Shed shed)
                    {
                        shed.updateLayout();
                        building.updateInteriorWarps(shed);
                    }
                    return true;
                });

                Game1.UpdateHorseOwnership();
                Game1.UpdatePassiveFestivalStates();
                Game1.PerformPassiveFestivalSetup();

                int repairedFurniture = RepairAllFurnitureRects();
                if (repairedFurniture > 0)
                {
                    Log.Info("Save", $"Self-healed {repairedFurniture} furniture sourceRect(s) using authentic XNB texture dimensions.");
                }

                // Ensure all top-level locations have canonical multiplayer roots and clean clocks
                foreach (GameLocation loc in Game1.locations)
                    GameInternals.Multiplayer.locationRoot(loc);

                Farm farm = Game1.getFarm();
                GameLocation hostHome = Game1.getLocationFromName("FarmHouse") ?? (GameLocation)farm;
                Point hostSpot = hostHome is FarmHouse mainFarmHouse
                    ? mainFarmHouse.GetPlayerBedSpot()
                    : WorldManager.GetSafeSpawnPoint(hostHome);
                Game1.player.homeLocation.Value = hostHome.NameOrUniqueName;
                Game1.player.hidden.Value = true;
                Game1.player.currentLocation = hostHome;
                Game1.player.Position = new Vector2(hostSpot.X * 64f, hostSpot.Y * 64f);
                Game1.currentLocation = hostHome;

                ws.UpdateFromGame1();
                Game1.serverHost.MarkClean();
                Game1.player.teamRoot.MarkClean();
                Game1.netWorldState.MarkClean();
                Game1.flushLocationLookup();
                SaveGame.loaded = null;

                ActiveWorldFolder = Path.GetFileName(Path.GetDirectoryName(saveFilePath)) ?? CurrentSaveFolderName;
                int cropCount = farm.terrainFeatures.Values.OfType<HoeDirt>().Count(h => h.crop != null);
                Log.Info("Save", $"Loaded world '{ActiveWorldFolder}': Y{Game1.year} {Game1.currentSeason} D{Game1.dayOfMonth} " +
                                  $"(DaysPlayed={Game1.stats.DaysPlayed}, Money={Game1.player.team.money.Value}g, " +
                                  $"FarmObjs={farm.objects.Count()}, Crops={cropCount}, Farmhands={ws.farmhandData.Count()}) in {sw.ElapsedMilliseconds} ms.");
                return true;
            }
            catch (Exception ex)
            {
                SaveGame.loaded = null;
                Log.Error("Save", $"Failed to load save {saveFilePath}", ex);
                return false;
            }
        }

        /// <summary>
        /// Strips the client graphics/input <c>&lt;options&gt;...&lt;/options&gt;</c> element if present
        /// (for example when loading a single-player save copied from a PC client) and deserializes
        /// the document in a single pass with zero exception probes.
        /// </summary>
        private static SaveGame DeserializeSaveWithoutOptions(string saveFilePath)
        {
            string xml = File.ReadAllText(saveFilePath, Encoding.UTF8);
            const string openTag = "<options>";
            const string closeTag = "</options>";
            int start = xml.IndexOf(openTag, StringComparison.Ordinal);
            if (start >= 0)
            {
                int end = xml.IndexOf(closeTag, start, StringComparison.Ordinal);
                if (end > start)
                    xml = string.Concat(xml.AsSpan(0, start), xml.AsSpan(end + closeTag.Length));
            }

            byte[] utf8 = Encoding.UTF8.GetBytes(xml);
            using var ms = new MemoryStream(utf8, writable: false);
            return SaveSerializer.Deserialize<SaveGame>(ms)
                ?? throw new InvalidDataException($"Deserializing {saveFilePath} returned null.");
        }

        private static void PrepareRestoredFarmer(Farmer farmer)
        {
            farmer.Items.OverwriteWith(farmer.Items);
            farmer.canMove = true;
            farmer.Sprite ??= new FarmerSprite(null);
            for (int i = 0; i < farmer.maxItems.Value; i++)
            {
                if (farmer.Items.Count <= i)
                    farmer.Items.Add(null);
            }
            farmer.questLog.RemoveWhere(q => q == null);
            try { farmer.ConvertClothingOverrideToClothesItems(); } catch { }
        }

        private static void BackupAndReplace(string tempPath, string targetPath)
        {
            string oldPath = targetPath + "_old";
            try
            {
                if (File.Exists(targetPath))
                    File.Move(targetPath, oldPath, overwrite: true);
            }
            catch { }

            File.Move(tempPath, targetPath, overwrite: true);
        }

        private static int RepairAllFurnitureRects()
        {
            int repaired = 0;
            Utility.ForEachLocation(loc =>
            {
                foreach (Furniture f in loc.furniture)
                    repaired += RepairFurnitureTree(f);

                foreach (StardewValley.Object obj in loc.objects.Values)
                {
                    if (obj is Chest chest)
                    {
                        foreach (Item? item in chest.Items)
                        {
                            if (item is Furniture cf)
                                repaired += RepairFurnitureTree(cf);
                        }
                    }
                }
                return true;
            }, includeInteriors: true, includeGenerated: true);

            foreach (Farmer farmer in Game1.getAllFarmers())
            {
                foreach (Item? item in farmer.Items)
                {
                    if (item is Furniture invFurn)
                        repaired += RepairFurnitureTree(invFurn);
                }
            }

            return repaired;
        }

        private static int RepairFurnitureTree(Furniture f)
        {
            int count = 0;
            try
            {
                Rectangle canonical = Furniture.GetDefaultSourceRect(f.ItemId);
                if (canonical.Width > 0 && canonical.Height > 0 && f.defaultSourceRect.Value != canonical)
                {
                    int savedRotation = f.currentRotation.Value;
                    bool savedIsOn = f.isOn.Value;
                    Vector2 tile = f.TileLocation;
                    f.InitializeAtTile(tile);
                    f.currentRotation.Value = savedRotation;
                    f.updateRotation();
                    f.isOn.Value = savedIsOn;
                    count++;
                }

                if (f.heldObject.Value is Furniture held)
                    count += RepairFurnitureTree(held);
            }
            catch { }

            return count;
        }

        private static void ReplaceStringSet(ICollection<string> target, IEnumerable<string>? items)
        {
            target.Clear();
            if (items == null)
                return;

            foreach (string item in items)
            {
                if (item != null)
                    target.Add(item);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }
    }
}
