#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;

namespace HeadlessServer
{
    /// <summary>
    /// Authoritative 60Hz dedicated-server simulation tick loop.
    /// Pauses world time when zero active farmhands are online, advances ten-minute intervals
    /// when inhabited, updates all locations, arbitrates <see cref="FarmerTeam"/> locks/events,
    /// completes headless host warps requested by <c>DedicatedServer</c>, and flushes Netcode deltas.
    /// </summary>
    internal static class SimulationLoop
    {
        private const long MsPerTick = 16;

        private static long _clockAccumulatorMs;
        private static long _totalSimulationMs;
        private static bool _discardNextElapsed;
        private static int _lastLoggedTimeOfDay = 600;
        private static long _lastSnapshotMs;
        private static readonly Dictionary<string, string> _loggedLocationErrors = new();
        private static readonly Dictionary<string, string> _loggedTenMinErrors = new();

        public static void NotifyFirstPlayerJoined()
        {
            _discardNextElapsed = true;
            Console.WriteLine($"[Clock] Resumed at {Game1.timeOfDay} (first player joined).");
        }

        public static void NotifyLastPlayerLeft()
        {
            _clockAccumulatorMs = 0;
            Console.WriteLine($"[Clock] Paused at {Game1.timeOfDay} (no active players online).");
        }

        public static void RunUntilShutdown(HeadlessGameServer gameServer, CancellationToken shutdownToken)
        {
            var stopwatch = Stopwatch.StartNew();
            long lastTickMs = stopwatch.ElapsedMilliseconds;
            _lastLoggedTimeOfDay = Game1.timeOfDay;
            Console.WriteLine("[Clock] Paused: waiting for players to join.");

            while (!shutdownToken.IsCancellationRequested)
            {
                // Execute queued operator console commands on the authoritative simulation thread.
                Program.PumpConsoleCommands();

                long nowMs = stopwatch.ElapsedMilliseconds;
                if (nowMs - lastTickMs >= MsPerTick)
                {
                    long elapsedMs = nowMs - lastTickMs;
                    lastTickMs = nowMs;
                    StepSimulationTick(gameServer, elapsedMs, nowMs);
                }
                else
                {
                    // Drain incoming packets promptly even between 16ms ticks for low handshake latency.
                    gameServer.receiveMessages();
                    Thread.Sleep(1);
                }
            }
        }

        private static void StepSimulationTick(HeadlessGameServer gameServer, long elapsedMs, long nowMs)
        {
            Game1.ticks++;
            _totalSimulationMs += elapsedMs;
            var simTime = new GameTime(
                TimeSpan.FromMilliseconds(_totalSimulationMs),
                TimeSpan.FromMilliseconds(elapsedMs));
            Game1.currentGameTime = simTime;

            Multiplayer mp = GameInternals.Multiplayer;

            // 1. Receive packets, tick all NetRoots, and prune disconnected farmers (running root.Disconnect(id)!).
            mp.UpdateEarly();

            // 2. Advance world clock ONLY while at least one authenticated farmhand is online.
            if (gameServer.ActivePeerCount > 0)
            {
                if (_discardNextElapsed)
                {
                    _discardNextElapsed = false;
                }
                else
                {
                    AdvanceGameClock(elapsedMs);
                }
            }

            if (Game1.timeOfDay != _lastLoggedTimeOfDay)
            {
                Console.WriteLine($"[Clock] Time advanced: {_lastLoggedTimeOfDay} -> {Game1.timeOfDay}");
                _lastLoggedTimeOfDay = Game1.timeOfDay;
            }

            Game1.netWorldState.Value.UpdateFromGame1();

            // 3. Update locations (assigns debris magnetic targets on master game, updates machines/NPCs/monsters).
            UpdateAllLocations(simTime);

            // 4. Update FarmerTeam (CRITICAL: arbitrates buildLock, demolishLock, globalInventoryMutexes,
            //    ordersBoardMutex, chestHit, and polls building/horse/nut/mail NetEvents, plus netReady.Update()!).
            GameInternals.SetHasDedicatedHost(Game1.player.team, true);
            Game1.player.team.Update();

            // 5. Tick DedicatedServer for warp story-event checks while not in the middle of sleep lock,
            //    and immediately complete any host warp without waiting for a GUI screen fade!
            bool sleepVoteInProgress = (Game1.netReady?.GetNumberReady("sleep") ?? 0) > 0;
            if (!sleepVoteInProgress)
            {
                try
                {
                    Game1.dedicatedServer?.Tick();
                    CompletePendingHostWarpImmediately();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[DedicatedServer][WARN] Tick error: {ex.Message}");
                }
            }

            // 6. Check if all online farmhands are ready to sleep and run synchronous overnight rollover if locked.
            OvernightCoordinator.EvaluateSleepAndMaybeRollDay(gameServer);

            // 7. Broadcast dirty Farmer, FarmerTeam (Message 13!), GameLocation (Message 6),
            //    and NetWorldState (Message 12) deltas, and flush outbound queues.
            mp.UpdateLate();

            if (nowMs - _lastSnapshotMs >= 5000)
            {
                _lastSnapshotMs = nowMs;
                WorldManager.LogWorldSnapshot("tick");
            }
        }

        private static void AdvanceGameClock(long elapsedMs)
        {
            long msPerTenMinutes = ServerConfig.Current.Simulation.MillisecondsPerTenMinutes;
            _clockAccumulatorMs += elapsedMs;

            while (_clockAccumulatorMs >= msPerTenMinutes)
            {
                _clockAccumulatorMs -= msPerTenMinutes;

                int minutes = Game1.timeOfDay % 100 + 10;
                int hours = Game1.timeOfDay / 100;
                if (minutes >= 60)
                {
                    hours++;
                    minutes -= 60;
                }
                Game1.timeOfDay = Math.Min(hours * 100 + minutes, 2600);
                RunTenMinuteWorldUpdate();
            }
        }

        private static void RunTenMinuteWorldUpdate()
        {
            foreach (GameLocation? location in Game1.locations)
            {
                if (location == null)
                    continue;

                try
                {
                    location.performTenMinuteUpdate(Game1.timeOfDay);
                    location.timeUpdate(10);
                }
                catch (Exception ex)
                {
                    string key = location.NameOrUniqueName;
                    if (!_loggedTenMinErrors.TryGetValue(key, out string? prev) || prev != ex.Message)
                    {
                        _loggedTenMinErrors[key] = ex.Message;
                        Console.WriteLine($"[TenMin][WARN] {key}: {ex.Message}");
                    }
                }
            }

            try { MineShaft.UpdateMines10Minutes(Game1.timeOfDay); } catch { }
            try { VolcanoDungeon.UpdateLevels10Minutes(Game1.timeOfDay); } catch { }
        }

        private static void UpdateAllLocations(GameTime simTime)
        {
            Utility.ForEachLocation(location =>
            {
                if (location == null)
                    return true;

                try
                {
                    if (location.farmers.Any())
                        location.UpdateWhenCurrentLocation(simTime);
                    location.updateEvenIfFarmerIsntHere(simTime);
                }
                catch (Exception ex)
                {
                    string key = location.NameOrUniqueName;
                    if (!_loggedLocationErrors.TryGetValue(key, out string? prev) || prev != ex.Message)
                    {
                        _loggedLocationErrors[key] = ex.Message;
                        Console.WriteLine($"[LocationUpdate][WARN] {key}: {ex.Message}");
                    }
                }
                return true;
            }, includeInteriors: true, includeGenerated: true);
        }

        /// <summary>
        /// Retail <c>DedicatedServer</c> calls <c>Game1.warpFarmer</c> when warping the invisible host
        /// for a broadcast event or festival, which normally waits for <c>ScreenFade</c> in the render loop.
        /// On a headless server, complete the host warp immediately so <c>DedicatedServer.IsWarping()</c>
        /// never stalls.
        /// </summary>
        private static void CompletePendingHostWarpImmediately()
        {
            LocationRequest? req = Game1.locationRequest;
            if (req == null)
                return;

            try
            {
                GameLocation? target = req.Location ?? Game1.getLocationFromName(req.Name, req.IsStructure);
                if (target != null)
                {
                    target.hostSetup();
                    Game1.currentLocation = target;
                    req.Location = target;
                    req.Loaded(target);
                    target.resetForPlayerEntry();
                    Game1.player.currentLocation = target;
                    Game1.player.Position = new Vector2(Game1.xLocationAfterWarp * 64f, Game1.yLocationAfterWarp * 64f);
                    Game1.player.faceDirection(Game1.facingDirectionAfterWarp);
                    req.Warped(target);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[HostWarp][WARN] Completing host warp to '{req.Name}' failed: {ex.Message}");
            }
            finally
            {
                Game1.locationRequest = null;
                GameInternals.IsHostWarping = false;
                Game1.fadeToBlack = false;
            }
        }
    }
}
