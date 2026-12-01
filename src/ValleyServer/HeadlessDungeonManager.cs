#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.BellsAndWhistles;
using StardewValley.Extensions;
using StardewValley.Locations;
using StardewValley.Objects;
using xTile.Dimensions;
using xTile.Layers;
using xTile.Tiles;

namespace HeadlessServer
{
    /// <summary>
    /// Dedicated-server lifecycle helpers for dynamic dungeon instances
    /// (<see cref="MineShaft"/> and <see cref="VolcanoDungeon"/>).
    /// </summary>
    internal static class HeadlessDungeonManager
    {
        private static readonly FieldInfo VolcanoGeneratedField =
            typeof(VolcanoDungeon).GetField("generated", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(VolcanoDungeon).FullName, "generated");

        private static readonly FieldInfo LocationLoadedMapPathField =
            typeof(GameLocation).GetField("loadedMapPath", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(GameLocation).FullName, "loadedMapPath");

        private static readonly MethodInfo VolcanoCreateExitMethod =
            typeof(VolcanoDungeon).GetMethod("CreateExit", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(typeof(VolcanoDungeon).FullName, "CreateExit");

        private static readonly FieldInfo VolcanoShortcutOutPositionField =
            typeof(VolcanoDungeon).GetField("shortcutOutPosition", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(VolcanoDungeon).FullName, "shortcutOutPosition");

        private static readonly FieldInfo VolcanoBridgeUnlockedField =
            typeof(VolcanoDungeon).GetField("bridgeUnlocked", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(VolcanoDungeon).FullName, "bridgeUnlocked");

        private static readonly FieldInfo VolcanoShortcutOutUnlockedField =
            typeof(VolcanoDungeon).GetField("shortcutOutUnlocked", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(VolcanoDungeon).FullName, "shortcutOutUnlocked");

        /// <summary>
        /// Called before <see cref="Game1.RequireLocation"/> when a client warps to a dynamic dungeon.
        /// Ensures <see cref="VolcanoDungeon"/> levels are generated using CPU-decoded XNB layout pixels
        /// (avoiding <see cref="Texture2D.GetData"/> GPU crashes) and propagates farmhand Skull Key
        /// progression onto the headless host so <see cref="MineShaft.lowestLevelReached"/> records
        /// Skull Cavern levels (121+) properly.
        /// </summary>
        public static void EnsureDynamicLocationReady(string locationName, Farmer? requestingFarmer)
        {
            if (requestingFarmer != null)
                SyncSkullKeyToHost(requestingFarmer);

            if (MineShaft.IsGeneratedLevel(locationName, out int mineLevel))
            {
                if (mineLevel >= 120 && !Game1.player.hasSkullKey)
                {
                    foreach (Farmer f in Game1.getAllFarmers())
                    {
                        if (f.hasSkullKey)
                        {
                            Game1.player.hasSkullKey = true;
                            break;
                        }
                    }
                }
                return;
            }

            if (VolcanoDungeon.IsGeneratedLevel(locationName, out int volcanoLevel))
            {
                EnsureVolcanoLevelLoaded(locationName, volcanoLevel);
            }
        }

        public static void SyncSkullKeyToHost(Farmer farmer)
        {
            if (farmer.hasSkullKey && Game1.player != null && !Game1.player.hasSkullKey)
            {
                Game1.player.hasSkullKey = true;
                Log.Info("Mines", $"Propagated Skull Key progression from '{farmer.Name}' to headless host.");
            }
        }

        private static VolcanoDungeon EnsureVolcanoLevelLoaded(string name, int levelNumber)
        {
            foreach (VolcanoDungeon existing in VolcanoDungeon.activeLevels)
            {
                if (existing.Name.Equals(name, StringComparison.Ordinal))
                    return existing;
            }

            // Instantiate the exact vanilla VolcanoDungeon CLR type so NetRoot<GameLocation>
            // wire serialization matches retail clients 100%.
            var dungeon = new VolcanoDungeon(levelNumber);
            VolcanoDungeon.activeLevels.Add(dungeon);

            GenerateVolcanoContentsHeadless(dungeon);
            Log.Info("Volcano", $"Generated headless {dungeon.Name} (layout={dungeon.layoutIndex.Value}, seed={dungeon.generationSeed.Value}, objs={dungeon.objects.Count()}, monsters={dungeon.characters.Count}, gates={dungeon.dwarfGates.Count}).");
            return dungeon;
        }

        /// <summary>
        /// Mirrors <see cref="VolcanoDungeon.GenerateContents"/> + <see cref="VolcanoDungeon.GenerateLevel"/>
        /// verbatim, replacing only the single <see cref="Texture2D.GetData"/> call in <c>ApplyPixels</c>
        /// with pure-CPU XNB RGBA pixel reads from <see cref="HeadlessContentManager.TryReadXnbTexturePixels"/>.
        /// </summary>
        private static void GenerateVolcanoContentsHeadless(VolcanoDungeon dungeon)
        {
            VolcanoGeneratedField.SetValue(dungeon, true);

            int levelNum = dungeon.level.Value;
            dungeon.generationSeed.Value = Utility.CreateRandomSeed(
                Game1.stats.DaysPlayed * (levelNum + 1),
                levelNum * 5152,
                Game1.uniqueIDForThisGame / 2);

            var bridgeUnlocked = (Netcode.NetBool)VolcanoBridgeUnlockedField.GetValue(dungeon)!;
            var shortcutOutUnlocked = (Netcode.NetBool)VolcanoShortcutOutUnlockedField.GetValue(dungeon)!;
            Point shortcutOutPosition = (Point)VolcanoShortcutOutPositionField.GetValue(null)!;

            switch (levelNum)
            {
                case 0:
                    dungeon.layoutIndex.Value = 0;
                    bridgeUnlocked.Value = Game1.MasterPlayer.hasOrWillReceiveMail("Island_VolcanoBridge");
                    dungeon.parrotUpgradePerches.Clear();
                    dungeon.parrotUpgradePerches.Add(new ParrotUpgradePerch(
                        dungeon,
                        new Point(27, 39),
                        new Microsoft.Xna.Framework.Rectangle(28, 34, 5, 4),
                        5,
                        delegate
                        {
                            Game1.addMailForTomorrow("Island_VolcanoBridge", noLetter: true, sendToEveryone: true);
                            bridgeUnlocked.Value = true;
                        },
                        () => bridgeUnlocked.Value,
                        "VolcanoBridge",
                        "reachedCaldera, Island_Turtle"));
                    break;

                case 5:
                    dungeon.layoutIndex.Value = 31;
                    dungeon.waterColor.Value = Color.DeepSkyBlue * 0.6f;
                    shortcutOutUnlocked.Value = Game1.MasterPlayer.hasOrWillReceiveMail("Island_VolcanoShortcutOut");
                    dungeon.parrotUpgradePerches.Clear();
                    dungeon.parrotUpgradePerches.Add(new ParrotUpgradePerch(
                        dungeon,
                        new Point(shortcutOutPosition.X, shortcutOutPosition.Y),
                        new Microsoft.Xna.Framework.Rectangle(shortcutOutPosition.X - 1, shortcutOutPosition.Y - 1, 3, 3),
                        5,
                        delegate
                        {
                            Game1.addMailForTomorrow("Island_VolcanoShortcutOut", noLetter: true, sendToEveryone: true);
                            shortcutOutUnlocked.Value = true;
                        },
                        () => shortcutOutUnlocked.Value,
                        "VolcanoShortcutOut",
                        "Island_Turtle"));
                    break;

                case 9:
                    dungeon.layoutIndex.Value = 30;
                    break;

                default:
                {
                    var validLayouts = new List<int>();
                    for (int i = 1; i < dungeon.GetMaxRoomLayouts(); i++)
                        validLayouts.Add(i);

                    Random layoutRandom = Utility.CreateRandom(dungeon.generationSeed.Value);
                    float luckMultiplier = 1f
                        + (float)Game1.player.team.AverageLuckLevel() * 0.035f
                        + (float)Game1.player.team.AverageDailyLuck() / 2f;

                    if (levelNum > 1 && layoutRandom.NextDouble() < 0.5 * (double)luckMultiplier)
                    {
                        bool foundSpecial = false;
                        for (int j = 0; j < VolcanoDungeon.activeLevels.Count; j++)
                        {
                            if (VolcanoDungeon.activeLevels[j].layoutIndex.Value >= 32)
                            {
                                foundSpecial = true;
                                break;
                            }
                        }
                        if (!foundSpecial)
                        {
                            for (int k = 32; k < 38; k++)
                                validLayouts.Add(k);
                        }
                    }

                    if (levelNum > 0 &&
                        Game1.MasterPlayer.hasOrWillReceiveMail("volcanoShortcutUnlocked") &&
                        layoutRandom.NextDouble() < 0.75)
                    {
                        for (int l = 38; l < 58; l++)
                            validLayouts.Add(l);
                    }

                    for (int m = 0; m < VolcanoDungeon.activeLevels.Count; m++)
                    {
                        if (VolcanoDungeon.activeLevels[m].level.Value == levelNum - 1)
                        {
                            validLayouts.Remove(VolcanoDungeon.activeLevels[m].layoutIndex.Value);
                            break;
                        }
                    }

                    dungeon.layoutIndex.Value = layoutRandom.ChooseFrom(validLayouts);
                    break;
                }
            }

            GenerateVolcanoLevelHeadless(dungeon);

            if (levelNum == 5)
            {
                dungeon.ApplyMapOverride("Mines\\Volcano_Well", null, new Microsoft.Xna.Framework.Rectangle(25, 29, 6, 4));
                for (int x = 27; x < 31; x++)
                {
                    for (int y = 29; y < 33; y++)
                        dungeon.waterTiles[x, y] = true;
                }
                dungeon.ApplyMapOverride("Mines\\Volcano_DwarfShop", null, new Microsoft.Xna.Framework.Rectangle(34, 29, 5, 4));
                dungeon.setMapTile(36, 30, 77, "Buildings", "dungeon", "asedf");
                dungeon.setMapTile(36, 29, 61, "Front", "dungeon");
                dungeon.setMapTile(35, 31, 78, "Back", "dungeon");
                dungeon.setMapTile(36, 31, 79, "Back", "dungeon");
                dungeon.setMapTile(37, 31, 62, "Back", "dungeon");

                dungeon.objects.Add(new Vector2(34f, 29f), BreakableContainer.GetBarrelForVolcanoDungeon(new Vector2(34f, 29f)));
                dungeon.objects.Add(new Vector2(26f, 32f), BreakableContainer.GetBarrelForVolcanoDungeon(new Vector2(26f, 32f)));
                dungeon.objects.Add(new Vector2(38f, 33f), BreakableContainer.GetBarrelForVolcanoDungeon(new Vector2(38f, 33f)));
            }
        }

        private static void GenerateVolcanoLevelHeadless(VolcanoDungeon dungeon)
        {
            dungeon.generationRandom = Utility.CreateRandom(dungeon.generationSeed.Value);
            dungeon.generationRandom.Next();
            dungeon.mapPath.Value = "Maps\\Mines\\VolcanoTemplate";
            dungeon.updateMap();
            LocationLoadedMapPathField.SetValue(dungeon, dungeon.mapPath.Value);

            dungeon.mapWidth = 64;
            dungeon.mapHeight = 64;
            dungeon.waterTiles = new WaterTiles(dungeon.mapWidth, dungeon.mapHeight);

            for (int i = 0; i < dungeon.map.Layers.Count; i++)
            {
                Layer templateLayer = dungeon.map.Layers[i];
                dungeon.map.RemoveLayer(templateLayer);
                dungeon.map.InsertLayer(
                    new Layer(templateLayer.Id, dungeon.map, new Size(dungeon.mapWidth, dungeon.mapHeight), templateLayer.TileSize),
                    i);
            }

            dungeon.backLayer = dungeon.map.RequireLayer("Back");
            dungeon.buildingsLayer = dungeon.map.RequireLayer("Buildings");
            dungeon.frontLayer = dungeon.map.RequireLayer("Front");
            dungeon.alwaysFrontLayer = dungeon.map.RequireLayer("AlwaysFront");

            TileSheet tileSheet = dungeon.map.RequireTileSheet(0, "dungeon");
            int[] stoneTiles = { 1, 2, 3, 17, 18, 19, 528, 544, 560, 545, 561, 564, 565, 555, 571 };
            foreach (int tileIdx in stoneTiles)
                tileSheet.TileIndexProperties[tileIdx]["Type"] = "Stone";

            dungeon.pixelMap = new Color[dungeon.mapWidth * dungeon.mapHeight];
            dungeon.heightMap = new int[dungeon.mapWidth * dungeon.mapHeight];

            int layoutWidth = 640;
            if (Game1.content is HeadlessContentManager hcm &&
                hcm.TryReadXnbTexturePixels("VolcanoLayouts\\Layouts", out int texW, out int texH, out Color[] layoutPixels))
            {
                layoutWidth = texW;
                int columns = Math.Max(1, layoutWidth / 64);
                int layoutVal = dungeon.layoutIndex.Value;
                int sourceX = (layoutVal % columns) * 64;
                int sourceY = (layoutVal / columns) * 64;
                bool flipX = dungeon.generationRandom.Next(2) == 1;
                if (layoutVal == 0 || layoutVal == 31)
                    flipX = false;

                ApplyPixelsFromCpuBuffer(dungeon, layoutPixels, texW, texH, sourceX, sourceY, dungeon.mapWidth, dungeon.mapHeight, flipX);
            }
            else
            {
                Log.Warn("Volcano", "Could not decode VolcanoLayouts\\Layouts.xnb pixels; falling back to open floor.");
                Array.Fill(dungeon.pixelMap, Color.White);
            }

            for (int x = 0; x < dungeon.mapWidth; x++)
            {
                for (int y = 0; y < dungeon.mapHeight; y++)
                    dungeon.PlaceGroundTile(x, y);
            }

            int levelNum = dungeon.level.Value;
            dungeon.ApplyToColor(new Color(0, 255, 0), delegate (int x, int y)
            {
                if (!dungeon.startPosition.HasValue)
                    dungeon.startPosition = new Point(x, y);

                if (levelNum == 0)
                    dungeon.warps.Add(new Warp(x, y + 2, "IslandNorth", 40, 24, flipFarmer: false));
                else
                    dungeon.warps.Add(new Warp(x, y + 2, VolcanoDungeon.GetLevelName(levelNum - 1), x - dungeon.startPosition.Value.X, 0, flipFarmer: false));
            });

            dungeon.ApplyToColor(new Color(255, 0, 0), delegate (int x, int y)
            {
                if (!dungeon.endPosition.HasValue)
                    dungeon.endPosition = new Point(x, y);

                if (levelNum == 9)
                    dungeon.warps.Add(new Warp(x, y - 2, "Caldera", 21, 39, flipFarmer: false));
                else
                    dungeon.warps.Add(new Warp(x, y - 2, VolcanoDungeon.GetLevelName(levelNum + 1), x - dungeon.endPosition.Value.X, 1, flipFarmer: false));
            });

            VolcanoDungeon.setPieceAreas.Clear();
            Color setPieceColor = new Color(255, 255, 0);
            dungeon.ApplyToColor(setPieceColor, delegate (int x, int y)
            {
                int size = 0;
                for (; size < 32 &&
                       dungeon.GetPixel(x + size, y, Color.Black) == setPieceColor &&
                       dungeon.GetPixel(x, y + size, Color.Black) == setPieceColor; size++)
                {
                }
                VolcanoDungeon.setPieceAreas.Add(new Microsoft.Xna.Framework.Rectangle(x, y, size, size));
                for (int dx = 0; dx < size; dx++)
                {
                    for (int dy = 0; dy < size; dy++)
                        dungeon.SetPixelMap(x + dx, y + dy, Color.White);
                }
            });

            dungeon.possibleSwitchPositions = new Dictionary<int, List<Point>>();
            dungeon.possibleGatePositions = new Dictionary<int, List<Point>>();
            dungeon.ApplyToColor(new Color(128, 128, 128), (x, y) => dungeon.AddPossibleSwitchLocation(0, x, y));

            dungeon.ApplySetPieces();
            dungeon.GenerateWalls(Color.Black, 0, 4, 4, 4, start_in_wall: true, (x, y) => dungeon.SetPixelMap(x, y, Color.Chartreuse), use_corner_hack: true);
            dungeon.GenerateWalls(Color.Chartreuse, 0, 13, 1);

            dungeon.ApplyToColor(Color.Blue, delegate (int x, int y)
            {
                dungeon.waterTiles[x, y] = true;
                dungeon.SetTile(dungeon.backLayer, x, y, 4);
                dungeon.setTileProperty(x, y, "Back", "Water", "T");
                if (dungeon.generationRandom.NextDouble() < 0.1)
                {
                    dungeon.sharedLights.AddLight(new LightSource(
                        $"VolcanoDungeon_{levelNum}_Lava_{x}_{y}",
                        4,
                        new Vector2(x, y) * 64f,
                        2f,
                        new Color(0, 50, 50),
                        LightSource.LightContext.None,
                        0L,
                        dungeon.NameOrUniqueName));
                }
            });

            dungeon.GenerateBlobs(Color.Blue, 0, 16, fill_center: true, is_lava_pool: true);

            if (dungeon.startPosition.HasValue)
                dungeon.CreateEntrance(dungeon.startPosition.Value);

            if (dungeon.endPosition.HasValue)
                VolcanoCreateExitMethod.Invoke(dungeon, new object?[] { dungeon.endPosition, true });

            if (levelNum != 0)
                dungeon.GenerateDirtTiles();

            if ((levelNum == 9 || dungeon.generationRandom.NextDouble() < (dungeon.isMonsterLevel() ? 1.0 : 0.2)) &&
                dungeon.possibleSwitchPositions.TryGetValue(0, out var endSwitches) &&
                endSwitches.Count > 0 &&
                dungeon.endPosition.HasValue)
            {
                dungeon.AddPossibleGateLocation(0, dungeon.endPosition.Value.X, dungeon.endPosition.Value.Y);
            }

            foreach (int index in dungeon.possibleGatePositions.Keys)
            {
                if (dungeon.possibleGatePositions[index].Count > 0 &&
                    dungeon.possibleSwitchPositions.TryGetValue(index, out var switches) &&
                    switches.Count > 0)
                {
                    Point gatePoint = dungeon.generationRandom.ChooseFrom(dungeon.possibleGatePositions[index]);
                    dungeon.CreateDwarfGate(index, gatePoint);
                }
            }

            if (levelNum == 0)
            {
                VolcanoCreateExitMethod.Invoke(dungeon, new object?[] { (Point?)new Point(40, 48), false });
                dungeon.removeTile(40, 46, "Buildings");
                dungeon.removeTile(40, 45, "Buildings");
                dungeon.removeTile(40, 44, "Buildings");
                dungeon.setMapTile(40, 45, 266, "AlwaysFront", "dungeon");
                dungeon.setMapTile(40, 44, 76, "AlwaysFront", "dungeon");
                dungeon.setMapTile(39, 44, 76, "AlwaysFront", "dungeon");
                dungeon.setMapTile(41, 44, 76, "AlwaysFront", "dungeon");
                dungeon.removeTile(40, 43, "Front");
                dungeon.setMapTile(40, 43, 70, "AlwaysFront", "dungeon");
                dungeon.removeTile(39, 43, "Front");
                dungeon.setMapTile(39, 43, 69, "AlwaysFront", "dungeon");
                dungeon.removeTile(41, 43, "Front");
                dungeon.setMapTile(41, 43, 69, "AlwaysFront", "dungeon");
                dungeon.setMapTile(39, 45, 265, "AlwaysFront", "dungeon");
                dungeon.setMapTile(41, 45, 267, "AlwaysFront", "dungeon");
                dungeon.setMapTile(40, 45, 60, "Back", "dungeon");
                dungeon.setMapTile(40, 46, 60, "Back", "dungeon");
                dungeon.setMapTile(40, 47, 60, "Back", "dungeon");
                dungeon.setMapTile(40, 48, 555, "Back", "dungeon");
                dungeon.AddPossibleSwitchLocation(-1, 40, 51);
                dungeon.CreateDwarfGate(-1, new Point(40, 48));
                dungeon.setMapTile(34, 30, 90, "Buildings", "dungeon");
                dungeon.setMapTile(34, 29, 148, "Buildings", "dungeon");
                dungeon.setMapTile(34, 31, 180, "Buildings", "dungeon");
                dungeon.setMapTile(34, 32, 196, "Buildings", "dungeon");
                dungeon.CoolLava(34, 34, playSound: false);

                if (Game1.MasterPlayer.hasOrWillReceiveMail("volcanoShortcutUnlocked"))
                {
                    foreach (DwarfGate gate in dungeon.dwarfGates)
                    {
                        if (gate.gateIndex.Value != -1)
                            continue;
                        gate.opened.Value = true;
                        gate.triggeredOpen = true;
                        foreach (Point p in gate.switches.Keys)
                            gate.switches[p] = true;
                    }
                }

                VolcanoCreateExitMethod.Invoke(dungeon, new object?[] { (Point?)new Point(44, 50), true });
                dungeon.warps.Add(new Warp(44, 48, "Caldera", 11, 36, flipFarmer: false));
                dungeon.CreateEntrance(new Point(6, 48));
                dungeon.warps.Add(new Warp(6, 50, "IslandNorth", 12, 31, flipFarmer: false));
            }

            dungeon.GenerateEntities();
            dungeon.pixelMap = null;
            dungeon.SortLayers();
        }

        private static void ApplyPixelsFromCpuBuffer(
            VolcanoDungeon dungeon,
            Color[] texPixels,
            int texWidth,
            int texHeight,
            int sourceX,
            int sourceY,
            int width,
            int height,
            bool flipX)
        {
            for (int baseX = 0; baseX < width; baseX++)
            {
                int destX = flipX ? (width - 1 - baseX) : baseX;
                if (destX < 0 || destX >= dungeon.mapWidth)
                    continue;

                int srcX = sourceX + baseX;
                for (int baseY = 0; baseY < height; baseY++)
                {
                    if (baseY < 0 || baseY >= dungeon.mapHeight)
                        continue;

                    int srcY = sourceY + baseY;
                    Color color = (srcX >= 0 && srcX < texWidth && srcY >= 0 && srcY < texHeight)
                        ? texPixels[srcX + srcY * texWidth]
                        : Color.Black;
                    dungeon.SetPixelMap(destX, baseY, color);
                }
            }
        }
    }
}
