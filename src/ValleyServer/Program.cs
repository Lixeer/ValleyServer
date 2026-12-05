#pragma warning disable SYSLIB0050

using System;
using System.Threading;
using HeadlessServer.Cli.Tui;
using Lidgren.Network;
using StardewValley;

namespace HeadlessServer
{
    partial class Program
    {
        static int Main(string[] args)
        {
            // 0. Console capabilities, log level overrides, and the splash screen.
            Terminal.Initialize(args);
            Log.ConfigureFromArgs(args);
            Banner.Print();

            // Background-thread crashes still terminate the process; make sure they are reported in our format.
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                Log.Fatal("Runtime", "Unhandled exception on a background thread; the server is terminating", e.ExceptionObject as Exception);

            try
            {
                Run(args);
                return 0;
            }
            catch (Exception ex)
            {
                Terminal.HidePrompt();
                Log.Fatal("Runtime", "The server stopped because of an unrecoverable error", ex);
                return 1;
            }
        }

        private static void Run(string[] args)
        {
            var startupClock = System.Diagnostics.Stopwatch.StartNew();

            // 1. Load layered configuration and select target world folder.
            ServerConfig config = ConfigLoader.Load(args);
            SaveSelection.Resolve(config, canPrompt: !Console.IsInputRedirected);

            // 2. Initialize headless Stardew Valley runtime, native LZ4, and data catalogs.
            HeadlessRuntime.Initialize();

            // 3. Construct or load the world and its canonical location roots.
            WorldManager.InitializeWorld(config.Paths.WorldSave);

            // 4. Start Lidgren UDP transport & attach dedicated IGameServer adapter.
            ServerConfig.NetworkSection netCfg = config.Network;
            var peerConfig = new NetPeerConfiguration("StardewValley")
            {
                Port = netCfg.Port,
                ConnectionTimeout = netCfg.ConnectionTimeoutSeconds,
                PingInterval = netCfg.PingIntervalSeconds,
                MaximumConnections = netCfg.MaxConnections,
                MaximumTransmissionUnit = netCfg.MaximumTransmissionUnit
            };
            peerConfig.EnableMessageType(NetIncomingMessageType.DiscoveryRequest);
            peerConfig.EnableMessageType(NetIncomingMessageType.ConnectionApproval);

            var lidgrenServer = new NetServer(peerConfig);
            lidgrenServer.Start();

            var gameServer = new HeadlessGameServer(lidgrenServer);
            Game1.server = gameServer;
            Log.Info("Net", $"Lidgren transport listening on UDP port {peerConfig.Port}.");

            // 5. Register operator commands & shutdown hooks, then enter simulation loop.
            RegisterBuiltInCommands(gameServer);

            using CancellationTokenSource shutdown = ShutdownRequest;
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                RequestGracefulShutdown("Ctrl+C");
            };
            AppDomain.CurrentDomain.ProcessExit += (_, _) => RequestGracefulShutdown("process exit");

            Banner.PrintReady(startupClock.Elapsed, peerConfig.Port, SaveManager.ActiveWorldFolder, config.World.MaxFarmhands);

            // The dashboard owns the keyboard while it is active; otherwise use the plain reader.
            if (!TuiApp.TryStart(args, CommandRegistry.AllNames()))
                ConsoleCommandReader.Start(CommandRegistry.AllNames);

            SimulationLoop.RunUntilShutdown(gameServer, shutdown.Token);
            PerformGracefulShutdown(gameServer);
        }
    }
}
