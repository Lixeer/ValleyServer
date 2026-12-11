#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Netcode;
using StardewValley;
using StardewValley.Audio;
using StardewValley.BellsAndWhistles;
using StardewValley.GameData.LocationContexts;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Mods;
using StardewValley.Network;
using StardewValley.Network.Dedicated;
using StardewValley.Network.NetReady;
using StardewValley.SaveMigrations;
using StardewValley.SaveSerialization;
using StardewValley.SDKs;

namespace HeadlessServer
{
    /// <summary>
    /// Centralized reflection accessors for internal <see cref="Game1"/>, <see cref="Multiplayer"/>,
    /// and <see cref="FarmerTeam"/> members that are not public on the retail assembly.
    /// </summary>
    internal static class GameInternals
    {
        private static readonly FieldInfo PlayerField =
            typeof(Game1).GetField("_player", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(Game1).FullName, "_player");

        private static readonly FieldInfo MultiplayerField =
            typeof(Game1).GetField("multiplayer", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(Game1).FullName, "multiplayer");

        private static readonly FieldInfo HasDedicatedHostField =
            typeof(FarmerTeam).GetField("hasDedicatedHost", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(FarmerTeam).FullName, "hasDedicatedHost");

        private static readonly FieldInfo AllowChatCheatsField =
            typeof(FarmerTeam).GetField("allowChatCheats", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(FarmerTeam).FullName, "allowChatCheats");

        private static readonly FieldInfo UseLegacyRandomField =
            typeof(FarmerTeam).GetField("useLegacyRandom", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(FarmerTeam).FullName, "useLegacyRandom");

        private static readonly FieldInfo DisconnectingFarmersField =
            typeof(Multiplayer).GetField("disconnectingFarmers", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(Multiplayer).FullName, "disconnectingFarmers");

        private static readonly MethodInfo OvernightCoroutineMethod =
            typeof(Game1).GetMethod("_newDayAfterFade", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(typeof(Game1).FullName, "_newDayAfterFade");

        private static readonly FieldInfo IsWarpingField =
            typeof(Game1).GetField("_isWarping", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(Game1).FullName, "_isWarping");

        private static readonly MethodInfo HandleFarmerWarpMethod =
            typeof(DedicatedServer).GetMethod("HandleFarmerWarp", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(typeof(DedicatedServer).FullName, "HandleFarmerWarp");

        private static readonly MethodInfo? HandlePostFarmEventActionsMethod =
            typeof(Game1).GetMethod("handlePostFarmEventActions", BindingFlags.Static | BindingFlags.NonPublic);

        public static Multiplayer Multiplayer =>
            (Multiplayer)(MultiplayerField.GetValue(null) ?? throw new InvalidOperationException("Game1.multiplayer is not initialized."));

        public static void SetMultiplayer(Multiplayer instance) =>
            MultiplayerField.SetValue(null, instance);

        public static void SetLocalPlayer(Farmer farmer)
        {
            farmer.Items.IsLocalPlayerInventory = true;
            PlayerField.SetValue(null, farmer);
        }

        public static void SetHasDedicatedHost(FarmerTeam team, bool enabled)
        {
            if (HasDedicatedHostField.GetValue(team) is NetBool field)
                field.Value = enabled;
        }

        public static bool GetHasDedicatedHost(FarmerTeam team) =>
            HasDedicatedHostField.GetValue(team) is NetBool field && field.Value;

        public static void SetAllowChatCheats(FarmerTeam team, bool enabled)
        {
            if (AllowChatCheatsField.GetValue(team) is NetBool field)
                field.Value = enabled;
        }

        public static bool GetAllowChatCheats(FarmerTeam team) =>
            AllowChatCheatsField.GetValue(team) is NetBool field && field.Value;

        public static void SetUseLegacyRandom(FarmerTeam team, bool enabled)
        {
            if (UseLegacyRandomField.GetValue(team) is NetBool field)
                field.Value = enabled;
        }

        public static bool GetUseLegacyRandom(FarmerTeam team) =>
            UseLegacyRandomField.GetValue(team) is NetBool field && field.Value;

        public static List<long>? GetDisconnectingFarmers(Multiplayer mp) =>
            DisconnectingFarmersField.GetValue(mp) as List<long>;

        public static IEnumerator<int> StartOvernightCoroutine() =>
            (IEnumerator<int>)(OvernightCoroutineMethod.Invoke(null, null)
                ?? throw new InvalidOperationException("_newDayAfterFade returned null."));

        public static bool IsHostWarping
        {
            get => IsWarpingField.GetValue(null) is true;
            set => IsWarpingField.SetValue(null, value);
        }

        public static void SetGameStaticFlag(string fieldName, object value)
        {
            typeof(Game1).GetField(fieldName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?.SetValue(null, value);
        }

        public static SaveFixes GetLastAppliedSaveFix()
        {
            object? val = typeof(Game1).GetField("lastAppliedSaveFix", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(null);
            return val is SaveFixes sf ? sf : SaveFixes.NONE;
        }

        public static void InvokeHandleFarmerWarp(DedicatedServer? server, DedicatedServer.FarmerWarp warp)
        {
            if (server != null)
                HandleFarmerWarpMethod.Invoke(server, new object[] { warp });
        }

        public static void InvokeHandlePostFarmEventActions()
        {
            HandlePostFarmEventActionsMethod?.Invoke(null, null);
        }
    }

    /// <summary>
    /// Bootstraps the headless <see cref="Game1"/> static environment, native LZ4 compression,
    /// assembly resolution, content databases, input/audio/UI stubs, and multiplayer synchronizers.
    /// </summary>
    internal static class HeadlessRuntime
    {
        private static bool _assemblyResolverInstalled;
        private static string? _resolvedGameInstallRoot;

        public static string ProtocolVersion { get; private set; } = "1.6.15";

        public static void Initialize()
        {
            string? envGamePath = Environment.GetEnvironmentVariable("VALLEY_GAME_PATH");
            if (!string.IsNullOrWhiteSpace(envGamePath) && Directory.Exists(envGamePath))
                _resolvedGameInstallRoot = Path.GetFullPath(envGamePath);

            InstallAssemblyResolver();
            LoadNativeLz4Library();
            DetectProtocolVersion();
            BootstrapGameStaticState();
            LoadGameDataCatalogs();
        }

        private static void InstallAssemblyResolver()
        {
            if (_assemblyResolverInstalled)
                return;

            _assemblyResolverInstalled = true;
            AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
            {
                string? name = new AssemblyName(args.Name).Name;
                if (string.IsNullOrEmpty(name))
                    return null;

                string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".dll");
                if (File.Exists(localPath))
                    return Assembly.LoadFrom(localPath);

                if (!string.IsNullOrWhiteSpace(_resolvedGameInstallRoot))
                {
                    string gamePath = Path.Combine(_resolvedGameInstallRoot, name + ".dll");
                    if (File.Exists(gamePath))
                        return Assembly.LoadFrom(gamePath);
                }

                return null;
            };
        }

        private static void LoadNativeLz4Library()
        {
            string libName = OperatingSystem.IsWindows() ? "liblwjgl_lz4.dll" : "liblwjgl_lz4.so";
            string candidate = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, libName);
            if (!File.Exists(candidate) && !string.IsNullOrWhiteSpace(_resolvedGameInstallRoot))
                candidate = Path.Combine(_resolvedGameInstallRoot, libName);

            if (File.Exists(candidate))
            {
                NativeLibrary.Load(candidate);
                Log.Debug("Runtime", $"Loaded native LZ4 library: {candidate}");
            }
            else
            {
                Log.Warn("Runtime", $"{libName} not found beside server executable.");
            }
        }

        private static void DetectProtocolVersion()
        {
            var mpType = typeof(Multiplayer);
            string? detected = mpType.GetProperty("protocolVersion", BindingFlags.Public | BindingFlags.Static)
                ?.GetValue(null) as string;
            if (!string.IsNullOrWhiteSpace(detected))
            {
                ProtocolVersion = detected!;
                mpType.GetField("protocolVersionOverride", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    ?.SetValue(null, ProtocolVersion);
            }
            Log.Info("Runtime", $"Protocol version: {ProtocolVersion}");
        }

        private static void BootstrapGameStaticState()
        {
            var serviceContainer = new GameServiceContainer();
            var content = new HeadlessContentManager(serviceContainer, "Content");
            Game1.content = content;
            typeof(Game1).GetField("_temporaryContent", BindingFlags.Static | BindingFlags.NonPublic)
                ?.SetValue(null, content.CreateTemporary());

            string? parentOfContent = Directory.GetParent(HeadlessContentManager.ResolvedContentRoot)?.FullName;
            if (string.IsNullOrWhiteSpace(_resolvedGameInstallRoot) && !string.IsNullOrWhiteSpace(parentOfContent))
                _resolvedGameInstallRoot = parentOfContent;

            Game1.mapDisplayDevice = new HeadlessDisplayDevice();
            InitializeHeadlessGraphicsViewport();

            var gameInstance = (Game1)FormatterServices.GetUninitializedObject(typeof(Game1));
            Game1.game1 = gameInstance;
            typeof(Game1).GetField("_isMainInstance", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.SetValue(gameInstance, true);
            typeof(Game1).GetField("xTileContent", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.SetValue(gameInstance, content);
            typeof(Game1).GetField("_locations", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.SetValue(gameInstance, new List<GameLocation>());

            var requestedTracksField = typeof(Game1).GetField("_instanceRequestedMusicTracks", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (requestedTracksField != null)
                requestedTracksField.SetValue(gameInstance, Activator.CreateInstance(requestedTracksField.FieldType));

            // GameRunner stub so LocalMultiplayer.IsLocalMultiplayer() cleanly evaluates to false.
            var gameRunner = (GameRunner)FormatterServices.GetUninitializedObject(typeof(GameRunner));
            typeof(GameRunner).GetField("gameInstances", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.SetValue(gameRunner, new List<Game1>());
            GameRunner.instance = gameRunner;

            // Options & input arrays
            var options = (Options)FormatterServices.GetUninitializedObject(typeof(Options));
            InitializeOptionsInputArrays(options);
            options.ipConnectionsEnabled = true;
            options.enableFarmhandCreation = true;
            options.enableServer = true;
            Game1.options = options;

            // Input & keyboard stubs (required when Farmer.resetState/setMount calls Game1.GetKeyboardState())
            Game1.input = new InputState();
            Game1.keyboardDispatcher = (KeyboardDispatcher)FormatterServices.GetUninitializedObject(typeof(KeyboardDispatcher));

            // Audio & ambient sound stubs (prevents NRE in AmbientLocationSounds.update when fireplaces/machines run)
            var dummyCat = new DummyAudioCategory();
            Game1.soundCategory = dummyCat;
            Game1.musicCategory = dummyCat;
            Game1.ambientCategory = dummyCat;
            Game1.footstepCategory = dummyCat;
            Type? dummyEngineType = typeof(DummyAudioCategory).Assembly.GetType("StardewValley.Audio.DummyAudioEngine");
            if (dummyEngineType != null)
                Game1.audioEngine = (IAudioEngine?)Activator.CreateInstance(dummyEngineType, nonPublic: true);
            Game1.soundBank = new DummySoundBank();
            typeof(AmbientLocationSounds).GetField("shortestDistanceForCue", BindingFlags.Static | BindingFlags.NonPublic)
                ?.SetValue(null, new float[AmbientLocationSounds.numberOfSounds]);

            // SDK, ModHooks, UI & fade placeholders
            typeof(StardewValley.Program).GetField("_sdk", BindingFlags.Static | BindingFlags.NonPublic)
                ?.SetValue(null, new NullSDKHelper());
            typeof(Game1).GetField("hooks", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?.SetValue(null, new ModHooks());
            typeof(Game1).GetField("screenFade", BindingFlags.Static | BindingFlags.NonPublic)
                ?.SetValue(null, new ScreenFade(() => false, () => { }));

            Game1.buffsDisplay = (BuffsDisplay)FormatterServices.GetUninitializedObject(typeof(BuffsDisplay));
            Game1.dayTimeMoneyBox = (DayTimeMoneyBox)FormatterServices.GetUninitializedObject(typeof(DayTimeMoneyBox));
            Game1.hudMessages = new List<HUDMessage>();
            Game1.endOfNightMenus = new Stack<IClickableMenu>();
            Game1.morningQueue = new Queue<Action>();
            Game1.remoteEventQueue = new List<Action>();

            var onlineFarmersField = typeof(Game1).GetField("_onlineFarmers", BindingFlags.Static | BindingFlags.NonPublic);
            if (onlineFarmersField is { IsInitOnly: false } && onlineFarmersField.GetValue(null) == null)
                onlineFarmersField.SetValue(null, new FarmerCollection());

            // Multiplayer & synchronizer instances
            var mp = new Multiplayer();
            mp.playerLimit = Math.Max(8, ServerConfig.Current.World.MaxFarmhands * 2);
            GameInternals.SetMultiplayer(mp);

            Game1.newDaySync = new NewDaySynchronizer();
            Game1.netReady = new ReadySynchronizer();
            Game1.dedicatedServer = new DedicatedServer();
            Game1.netWorldState = new NetRoot<NetWorldState>(new NetWorldState());
            Game1.otherFarmers = new NetRootDictionary<long, Farmer>
            {
                Serializer = SaveSerializer.GetSerializer(typeof(Farmer))
            };
        }

        private static void LoadGameDataCatalogs()
        {
            typeof(ItemRegistry).GetMethod("RegisterItemTypes", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?.Invoke(null, null);

            Game1.objectData = DataLoader.Objects(Game1.content);
            Game1.bigCraftableData = DataLoader.BigCraftables(Game1.content);
            Game1.weaponData = DataLoader.Weapons(Game1.content);
            Game1.toolData = DataLoader.Tools(Game1.content);
            Game1.pantsData = DataLoader.Pants(Game1.content);
            Game1.shirtData = DataLoader.Shirts(Game1.content);
            Game1.locationData = DataLoader.Locations(Game1.content);
            Game1.locationContextData = DataLoader.LocationContexts(Game1.content);
            Game1.buildingData = DataLoader.Buildings(Game1.content);
            CraftingRecipe.craftingRecipes = DataLoader.CraftingRecipes(Game1.content);
            CraftingRecipe.cookingRecipes = DataLoader.CookingRecipes(Game1.content);
            Game1.characterData = DataLoader.Characters(Game1.content);
            Game1.cropData = DataLoader.Crops(Game1.content);
            Game1.fruitTreeData = DataLoader.FruitTrees(Game1.content);
            Game1.farmAnimalData = DataLoader.FarmAnimals(Game1.content);
            Game1.petData = DataLoader.Pets(Game1.content);
            Game1.floorPathData = DataLoader.FloorsAndPaths(Game1.content);
            Game1.achievements = DataLoader.Achievements(Game1.content);
            Game1.NPCGiftTastes = DataLoader.NpcGiftTastes(Game1.content);

            Log.Info("Runtime", "Game data catalogs loaded.");
        }

        private static void InitializeHeadlessGraphicsViewport()
        {
            var gdm = (GraphicsDeviceManager)FormatterServices.GetUninitializedObject(typeof(GraphicsDeviceManager));
            var gd = (GraphicsDevice)FormatterServices.GetUninitializedObject(typeof(GraphicsDevice));
            var vp = new Viewport(0, 0, 1280, 720);

            foreach (FieldInfo f in typeof(GraphicsDevice).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (f.FieldType == typeof(Viewport))
                    f.SetValue(gd, vp);
            }

            foreach (FieldInfo f in typeof(GraphicsDeviceManager).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (f.FieldType == typeof(GraphicsDevice))
                    f.SetValue(gdm, gd);
            }

            Game1.graphics = gdm;
            Game1.viewport = new xTile.Dimensions.Rectangle(0, 0, 1280, 720);
            Game1.uiViewport = new xTile.Dimensions.Rectangle(0, 0, 1280, 720);
        }

        private static void InitializeOptionsInputArrays(Options options)
        {
            var lengths = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["actionButton"] = 2, ["cancelButton"] = 1, ["useToolButton"] = 2,
                ["moveUpButton"] = 1, ["moveRightButton"] = 1, ["moveDownButton"] = 1, ["moveLeftButton"] = 1,
                ["menuButton"] = 2, ["runButton"] = 1, ["tmpKeyToReplace"] = 1, ["chatButton"] = 2,
                ["mapButton"] = 1, ["journalButton"] = 1, ["toolbarSwap"] = 1, ["emoteButton"] = 1,
            };
            for (int i = 1; i <= 12; i++)
                lengths["inventorySlot" + i] = 1;

            foreach (FieldInfo field in typeof(Options).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (field.FieldType != typeof(InputButton[]) || field.GetValue(options) != null)
                    continue;

                int length = lengths.TryGetValue(field.Name, out int declared) ? declared : 1;
                Keys defaultKey = field.Name == "runButton" ? Keys.LeftShift : Keys.None;
                var arr = new InputButton[length];
                for (int idx = 0; idx < length; idx++)
                    arr[idx] = new InputButton(defaultKey);
                field.SetValue(options, arr);
            }
        }
    }
}
