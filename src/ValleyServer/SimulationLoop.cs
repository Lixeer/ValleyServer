#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Network;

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
        private static int _lastFarmBuildingCount = -1;
        private static readonly Dictionary<string, string> _loggedLocationErrors = new();
        private static readonly Dictionary<string, string> _loggedTenMinErrors = new();
        private static readonly Dictionary<long, string> _loggedFarmerErrors = new();
        private static readonly ConditionalWeakTable<Debris, DebrisLockTracker> _debrisLocks = new();
        private static readonly ConditionalWeakTable<Debris, object> _initializedMovingYDebris = new();

        private sealed class DebrisLockTracker
        {
            public long TargetFarmerId;
            public int LastChunkCount;
            public long LockedSinceMs;
        }

        public static void NotifyFirstPlayerJoined()
        {
            _discardNextElapsed = true;
            Log.Info("Clock", $"Resumed at {Game1.timeOfDay} (first player joined).");
        }

        public static void NotifyLastPlayerLeft()
        {
            _clockAccumulatorMs = 0;
            Log.Info("Clock", $"Paused at {Game1.timeOfDay} (no active players online).");
        }

        public static void ResetClockAccumulator()
        {
            _clockAccumulatorMs = 0;
            _lastLoggedTimeOfDay = Game1.timeOfDay;
        }

        public static void RunUntilShutdown(HeadlessGameServer gameServer, CancellationToken shutdownToken)
        {
            var stopwatch = Stopwatch.StartNew();
            long lastTickMs = stopwatch.ElapsedMilliseconds;
            _lastLoggedTimeOfDay = Game1.timeOfDay;
            Log.Info("Clock", "Paused: waiting for players to join.");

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

            // 1.5. CRITICAL: Advance remote farmers (enables NetPosition dead-reckoning extrapolation when clients
            //      walk in straight lines, updates currentLocationRef, MagneticRadius buffs/rings, and tool NetEvents!).
            UpdateOnlineFarmers(simTime);

            // 2. Advance world clock ONLY while at least one authenticated farmhand is online,
            //    no festival/wedding/overnight transition is active, and world time is not paused.
            if (ShouldAdvanceClock(gameServer))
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
                Log.Debug("Clock", $"Time advanced: {_lastLoggedTimeOfDay} -> {Game1.timeOfDay}");
                _lastLoggedTimeOfDay = Game1.timeOfDay;
            }

            Game1.netWorldState.Value.UpdateFromGame1();

            // 3. Update locations (assigns debris magnetic targets on master game, updates machines/NPCs/monsters).
            UpdateAllLocations(simTime, nowMs);

            // 4. Update FarmerTeam (CRITICAL: arbitrates buildLock, demolishLock, globalInventoryMutexes,
            //    ordersBoardMutex, chestHit, and polls building/horse/nut/mail NetEvents, plus netReady.Update()!).
            GameInternals.SetHasDedicatedHost(Game1.player.team, true);
            Game1.player.team.Update();

            // 4.5. If a farmhand built or demolished a building on Farm (e.g. a new Cabin at Robin's shop),
            //      immediately register an unclaimed farmhand slot so a new player can join without restarting!
            Farm? farm = Game1.getFarm();
            if (farm != null && farm.buildings.Count != _lastFarmBuildingCount)
            {
                _lastFarmBuildingCount = farm.buildings.Count;
                WorldManager.EnsureUnclaimedSlotsForEmptyCabins(farm);
                Game1.netWorldState.Value.UpdateFromGame1();
            }

            // 5. Coordinate headless festivals (festivalStart / MainEvent / JudgeGrange / festivalEnd)
            //    and host-precondition story events (DedicatedServer warp events, BroadcastEvent, eventOver).
            HeadlessEventCoordinator.Tick(gameServer, simTime);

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

        private static bool ShouldAdvanceClock(HeadlessGameServer gameServer)
        {
            if (gameServer.ActivePeerCount <= 0 || OvernightCoordinator.IsActive)
                return false;

            if (Game1.isFestival() || (Game1.CurrentEvent?.isWedding ?? false))
                return false;

            NetWorldState? ws = Game1.netWorldState?.Value;
            if (ws != null && (ws.IsPaused || ws.IsTimePaused))
                return false;

            return true;
        }

        private static void AdvanceGameClock(long elapsedMs)
        {
            if (Game1.timeOfDay >= 2600)
            {
                _clockAccumulatorMs = 0;
                return;
            }

            long msPerTenMinutes = ServerConfig.Current.Simulation.MillisecondsPerTenMinutes;
            _clockAccumulatorMs += elapsedMs;

            while (_clockAccumulatorMs >= msPerTenMinutes && Game1.timeOfDay < 2600)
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
                if (Game1.timeOfDay >= 2600)
                    _clockAccumulatorMs = 0;

                RunTenMinuteWorldUpdate();
            }
        }

        private static void RunTenMinuteWorldUpdate()
        {
            if (Game1.isLightning && Game1.timeOfDay < 2400)
            {
                try
                {
                    Utility.performLightningUpdate(Game1.timeOfDay);
                }
                catch (Exception ex)
                {
                    if (!_loggedTenMinErrors.TryGetValue("Lightning", out string? prev) || prev != ex.Message)
                    {
                        _loggedTenMinErrors["Lightning"] = ex.Message;
                        Log.Warn("Lightning", $"performLightningUpdate({Game1.timeOfDay}) failed: {ex.Message}");
                    }
                }
            }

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
                        Log.Warn("Clock", $"{key}: {ex.Message}");
                    }
                }
            }

            try { MineShaft.UpdateMines10Minutes(Game1.timeOfDay); } catch { }
            try { VolcanoDungeon.UpdateLevels10Minutes(Game1.timeOfDay); } catch { }
        }

        private static void UpdateOnlineFarmers(GameTime simTime)
        {
            if (Game1.otherFarmers == null)
                return;

            foreach (KeyValuePair<long, Farmer> kvp in Game1.otherFarmers)
            {
                Farmer? farmer = kvp.Value;
                if (farmer == null || kvp.Key == Game1.player.UniqueMultiplayerID)
                    continue;

                try
                {
                    farmer.Sprite ??= new FarmerSprite(null);
                    farmer.currentLocation ??= Game1.getLocationFromName(farmer.homeLocation.Value) ?? Game1.getFarm();
                    farmer.UpdateIfOtherPlayer(simTime);
                }
                catch (Exception ex)
                {
                    if (!_loggedFarmerErrors.TryGetValue(kvp.Key, out string? prev) || prev != ex.Message)
                    {
                        _loggedFarmerErrors[kvp.Key] = ex.Message;
                        Log.Warn("FarmerUpdate", $"Farmer {kvp.Key} ({farmer.Name}): {ex.Message}");
                    }
                }
            }
        }

        private static void UpdateAllLocations(GameTime simTime, long nowMs)
        {
            Utility.ForEachLocation(location =>
            {
                if (location == null)
                    return true;

                try
                {
                    if (location.farmers.Any())
                    {
                        if (location.debris.Count > 0)
                            ReconcileDebrisStateAndTargets(location, nowMs);
                        location.UpdateWhenCurrentLocation(simTime);
                    }
                    location.updateEvenIfFarmerIsntHere(simTime);
                }
                catch (Exception ex)
                {
                    string key = location.NameOrUniqueName;
                    if (!_loggedLocationErrors.TryGetValue(key, out string? prev) || prev != ex.Message)
                    {
                        _loggedLocationErrors[key] = ex.Message;
                        Log.Warn("Location", $"{key}: {ex.Message}");
                    }
                }
                return true;
            }, includeInteriors: true, includeGenerated: true);
        }

        /// <summary>
        /// Reconciles headless-server <see cref="Debris"/> physics &amp; magnet locks:
        /// 1. Restores <c>Debris.movingFinalYLevel = true</c> when <c>netChunkFinalYTarget &lt; netChunkFinalYLevel</c>
        ///    (compensating for an upstream Stardew 1.6 omission where <c>movingFinalYLevel</c> is not a NetField,
        ///    which otherwise drops downward-broken stone/wood ~96px lower on the server than on the client!).
        /// 2. Marks <c>Chunk.bounces = 3</c> once a client chunk has settled so server gravity doesn't re-accelerate it.
        /// 3. Releases stale out-of-range or stuck <c>Debris.player</c> locks so nearby clients always receive a dirty
        ///    <c>NetFarmerRef</c> assignment.
        /// </summary>
        private static void ReconcileDebrisStateAndTargets(GameLocation location, long nowMs)
        {
            foreach (Debris d in location.debris)
            {
                if (d == null || d.Chunks.Count == 0)
                    continue;

                // Fix A: Restore non-Netcode movingFinalYLevel when client broke stone/tree from above (FacingDirection=2).
                if (!_initializedMovingYDebris.TryGetValue(d, out _))
                {
                    _initializedMovingYDebris.Add(d, new object());
                    if (!d.movingFinalYLevel && d.chunkFinalYTarget > 0 && d.chunkFinalYLevel > d.chunkFinalYTarget)
                    {
                        d.movingFinalYLevel = true;
                    }
                }

                // Fix B: Prevent server from re-applying -0.4f gravity to chunks that already settled on the client.
                int maxBounces = d.floppingFish.Value ? 65 : 2;
                foreach (Chunk chunk in d.Chunks)
                {
                    if (chunk != null &&
                        chunk.bounces <= maxBounces &&
                        chunk.hasPassedRestingLineOnce.Value &&
                        Math.Abs(chunk.xVelocity.Value) < 0.01f &&
                        Math.Abs(chunk.yVelocity.Value) < 0.01f)
                    {
                        chunk.bounces = maxBounces + 1;
                    }
                }

                if (!d.chunksMoveTowardPlayer || d.isEssentialItem())
                    continue;

                Debris.DebrisType dtype = d.debrisType.Value;
                if (dtype != Debris.DebrisType.OBJECT &&
                    dtype != Debris.DebrisType.RESOURCE &&
                    dtype != Debris.DebrisType.ARCHAEOLOGY &&
                    !(dtype == Debris.DebrisType.CHUNKS && d.chunkType.Value == 8))
                {
                    continue;
                }

                Farmer? target = d.player.Value;
                if (target == null)
                {
                    continue;
                }

                // Fix C: Never let the invisible headless host claim or lock player drops, and immediately
                // release locks if the target farmer left the location or disconnected.
                // Note: Do NOT clear `d.player.Value` immediately when `!IsFarmerInDebrisRange(d, target)`,
                // because in vanilla Stardew (`Debris.cs:678`) a sprinting/mounted player can step past 128px
                // while chunks are actively chasing them at speed 8!
                if (target == Game1.player ||
                    target.currentLocation != location ||
                    !Game1.otherFarmers.ContainsKey(target.UniqueMultiplayerID))
                {
                    d.player.Value = null;
                    continue;
                }

                // Fix D: Recover from lost `NetFarmerRef` packets or abandoned out-of-range locks if a lock
                // makes zero chunk collection progress for >= 1500ms.
                DebrisLockTracker tracker = _debrisLocks.GetOrCreateValue(d);
                int chunkCount = d.Chunks.Count;
                long releaseThresholdMs = IsFarmerInDebrisRange(d, target) ? 1800 : 800;
                if (tracker.TargetFarmerId != target.UniqueMultiplayerID || tracker.LastChunkCount != chunkCount)
                {
                    tracker.TargetFarmerId = target.UniqueMultiplayerID;
                    tracker.LastChunkCount = chunkCount;
                    tracker.LockedSinceMs = nowMs;
                }
                else if (nowMs - tracker.LockedSinceMs >= releaseThresholdMs)
                {
                    d.player.Value = null;
                    tracker.LockedSinceMs = nowMs;
                }
            }
        }

        private static bool IsFarmerInDebrisRange(Debris debris, Farmer farmer)
        {
            Vector2 total = Vector2.Zero;
            int count = debris.Chunks.Count;
            if (count == 0)
                return false;

            foreach (Chunk chunk in debris.Chunks)
                total += chunk.position.Value;

            Vector2 avg = total / count;
            int radius = farmer.GetAppliedMagneticRadius();
            Point playerPixel = farmer.StandingPixel;
            return Math.Abs(avg.X + 32f - playerPixel.X) <= radius &&
                   Math.Abs(avg.Y + 32f - playerPixel.Y) <= radius;
        }
    }
}
