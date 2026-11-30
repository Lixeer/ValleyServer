#pragma warning disable SYSLIB0050

using System;
using System.Threading;
using Lidgren.Network;
using StardewValley;

namespace HeadlessServer
{
    partial class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("Starting ValleyServer (3.x Dedicated Headless Host)...");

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
            Console.WriteLine($"Server started and listening on port {peerConfig.Port}...");

            // 5. Register operator commands & shutdown hooks, then enter simulation loop.
            RegisterBuiltInCommands(gameServer);
            ConsoleCommandReader.Start();

            using CancellationTokenSource shutdown = ShutdownRequest;
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                RequestGracefulShutdown("Ctrl+C");
            };
            AppDomain.CurrentDomain.ProcessExit += (_, _) => RequestGracefulShutdown("process exit");

            SimulationLoop.RunUntilShutdown(gameServer, shutdown.Token);
            PerformGracefulShutdown(gameServer);
        }
    }
}
