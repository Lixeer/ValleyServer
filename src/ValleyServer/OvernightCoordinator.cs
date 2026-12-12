#pragma warning disable SYSLIB0050

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Events;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Network.NetReady;

namespace HeadlessServer
{
    /// <summary>
    /// Coordinates multiplayer sleep agreement (<c>ReadySynchronizer</c> "sleep") and executes
    /// the overnight <c>_newDayAfterFade</c> rollover synchronously on the main simulation thread.
    ///
    /// Because <see cref="HeadlessGameServer.receiveMessages"/> and <see cref="HeadlessGameServer.sendMessages"/>
    /// pump Lidgren directly, <c>NewDaySynchronizer.processMessages()</c> keeps network traffic flowing
    /// inside every barrier wait with zero background threads and zero concurrent state access.
    /// </summary>
    internal static class OvernightCoordinator
    {
        private static readonly FieldInfo? ReadyChecksField =
            typeof(ReadySynchronizer).GetField("ReadyChecks", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly Type? ServerReadyCheckType =
            typeof(ReadySynchronizer).Assembly.GetType("StardewValley.Network.NetReady.Internal.ServerReadyCheck");

        private static readonly FieldInfo? ReadyStatesField =
            ServerReadyCheckType?.GetField("ReadyStates", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly MethodInfo? ReceivePassoutRequestMethod =
            typeof(Multiplayer).GetMethod("_receivePassoutRequest", BindingFlags.Instance | BindingFlags.NonPublic);

        private static bool _hostVotedSleep;
        private static long _reached2600AtMs;
        private static readonly Dictionary<long, long> _forcedPassoutSentAtMs = new();

        public static bool IsActive { get; private set; }

        public static void Reset()
        {
            _hostVotedSleep = false;
            IsActive = false;
            ClearPassoutTracking();
        }

        private static void ClearPassoutTracking()
        {
            _reached2600AtMs = 0;
            _forcedPassoutSentAtMs.Clear();
        }

        /// <summary>
        /// Evaluates the "sleep" ready check on each tick. When all connected farmhands have
        /// entered bed (or passed out at 02:00), adds the automated host's vote and triggers
        /// <see cref="RunOvernightRollover"/> once the ready check locks.
        /// Also enforces 02:00 AM (2600) server-side passout &amp; stall recovery so AFK menus
        /// or uncustomized/unresponsive peers can never deadlock overnight rollover.
        /// </summary>
        public static void EvaluateSleepAndMaybeRollDay(HeadlessGameServer gameServer)
        {
            if (IsActive || Game1.netReady == null || Game1.dedicatedServer == null)
                return;

            if (gameServer.ActivePeerCount == 0)
            {
                ClearPassoutTracking();
                if (_hostVotedSleep)
                {
                    Game1.netReady.SetLocalReady("sleep", ready: false);
                    _hostVotedSleep = false;
                }
                return;
            }

            if (Game1.timeOfDay < 2600)
            {
                ClearPassoutTracking();
            }
            else
            {
                EnforceLateNightPassoutIfStalled(gameServer);
                if (gameServer.ActivePeerCount == 0)
                {
                    ClearPassoutTracking();
                    return;
                }
            }

            int ready = Game1.netReady.GetNumberReady("sleep");
            int required = Game1.netReady.GetNumberRequired("sleep");

            if (_hostVotedSleep)
            {
                // If a player stepped out of bed and cancelled before lock, withdraw host vote too.
                if (ready < required)
                {
                    Game1.netReady.SetLocalReady("sleep", ready: false);
                    _hostVotedSleep = false;
                    Log.Info("Overnight", $"Farmhand cancelled sleep ({ready}/{required}); host standing by.");
                    return;
                }

                if (!Game1.netReady.IsReady("sleep"))
                    return;

                _hostVotedSleep = false;
                RunOvernightRollover(gameServer);
                return;
            }

            bool allFarmhandsReady = ready > 0 && required > 1 && ready >= required - 1;
            if (!allFarmhandsReady || Game1.netReady.IsReady("sleep"))
                return;

            Farmer host = Game1.player;
            host.isInBed.Value = true;
            host.timeWentToBed.Value = Game1.timeOfDay;
            host.Halt();

            Game1.netReady.SetLocalReady("sleep", ready: true);
            _hostVotedSleep = true;
            Log.Info("Overnight", $"All farmhands ready ({ready}/{required - 1}); host voted sleep.");
        }

        private static void RunOvernightRollover(HeadlessGameServer gameServer)
        {
            Log.Info("Overnight", $"Starting day rollover from Y{Game1.year} {Game1.currentSeason} D{Game1.dayOfMonth} ({Game1.timeOfDay})...");
            IsActive = true;
            uint daysPlayedBefore = Game1.stats.DaysPlayed;

            try
            {
                PinOnlineFarmhandSleepSpots();
                PrepareEndOfNightMenuPlaceholder();
                GameInternals.SetHasDedicatedHost(Game1.player.team, true);

                Game1.NewDay(0f);

                IEnumerator<int> coroutine = GameInternals.StartOvernightCoroutine();
                while (coroutine.MoveNext())
                {
                    // Inside MoveNext(), barriers call NewDaySynchronizer.processMessages()
                    // -> Multiplayer.UpdateLate() & UpdateEarly() -> HeadlessGameServer.receiveMessages(),
                    // keeping everything 100% single-threaded!
                }

                // Finalize any overnight FarmEvent (Fairy, Witch, Meteorite, Summer 3 Earthquake,
                // Community Center / Joja WorldChangeEvent, etc.) BEFORE resyncing AlwaysActive locations
                // or saving so authoritative location mutations take effect and Game1.farmEvent never
                // remains non-null blocking DedicatedServer story events!
                bool hadFarmEvent = FinalizeHeadlessFarmEventIfPresent();

                // Re-send canonical AlwaysActive roots so any overnight building upgrades / crops / shipping
                // resets (and FarmEvent mutations!) are guaranteed identical across all connected clients.
                gameServer.ResyncAlwaysActiveLocationsToAllPeers("overnight");

                if (Game1.newDaySync != null && Game1.newDaySync.hasInstance())
                {
                    int saveStageTimeoutMs = hadFarmEvent ? 75000 : 45000;
                    if (!Game1.newDaySync.hasSaved())
                    {
                        PollStageUntilReady(() => Game1.newDaySync.readyForSave(), "ready_for_save", timeoutMs: saveStageTimeoutMs);
                        bool savedOk = SaveManager.WriteWorldSave();
                        Game1.newDaySync.flagSaved();
                        if (savedOk && ServerConfig.Current.Backup.Enabled && ServerConfig.Current.Backup.AutoBackupOnOvernight)
                        {
                            BackupManager.CreateBackupFromDisk(SaveManager.CurrentSaveFolderName, "overnight");
                        }
                    }

                    if (!Game1.newDaySync.hasFinished())
                    {
                        PollStageUntilReady(() => Game1.newDaySync.readyForFinish(), "wakeup", timeoutMs: 45000);
                        Game1.newDaySync.finish();
                    }

                    Game1.newDaySync.destroy();
                }

                Game1.showingEndOfNightStuff = false;
                Game1.activeClickableMenu = null;
                Game1.player.isInBed.Value = false;

                if (Game1.stats.DaysPlayed != daysPlayedBefore)
                {
                    Game1.timeOfDay = 600;
                    SimulationLoop.ResetClockAccumulator();
                    HeadlessEventCoordinator.SyncForCurrentDay();
                    Game1.netWorldState.Value.UpdateFromGame1();
                    // Flush final morning state (including FarmerTeam money from Shipping Bin!) to all peers.
                    GameInternals.Multiplayer.UpdateLate(forceSync: true);
                }

                ClearPassoutTracking();
                WorldManager.LogWorldSnapshot("morning", force: true);
                Log.Info("Overnight", $"Rollover complete -> Y{Game1.year} {Game1.currentSeason} D{Game1.dayOfMonth} 06:00 (Money={Game1.player.team.money.Value}g).");
            }
            catch (Exception ex)
            {
                Log.Error("Overnight", $"Rollover failed", ex);
            }
            finally
            {
                Game1.farmEvent = null;
                Game1.newDay = false;
                IsActive = false;
            }
        }

        private static bool FinalizeHeadlessFarmEventIfPresent()
        {
            FarmEvent? activeEvent = Game1.farmEvent;
            if (activeEvent == null)
                return false;

            string eventName = activeEvent.GetType().Name;
            Log.Info("Overnight", $"Finalizing overnight FarmEvent '{eventName}' on headless host...");

            try
            {
                if (activeEvent is WorldChangeEvent wce)
                {
                    if (wce.whichEvent.Value == WorldChangeEvent.movieTheaterLightning)
                    {
                        try { Game1.RequireLocation<Town>("Town").crackOpenAbandonedJojaMartDoor(); }
                        catch (Exception ex) { Log.Warn("Overnight", $"crackOpenAbandonedJojaMartDoor failed: {ex.Message}"); }
                    }

                    try { wce.endEvent(); }
                    catch (Exception ex) { Log.Warn("Overnight", $"WorldChangeEvent.endEvent failed: {ex.Message}"); }
                }

                activeEvent.makeChangesToLocation();
            }
            catch (Exception ex)
            {
                Log.Warn("Overnight", $"FarmEvent '{eventName}.makeChangesToLocation' threw: {ex.Message}");
            }
            finally
            {
                Game1.farmEvent = null;
                Game1.timeOfDay = 600;
                Game1.outdoorLight = Color.White;
                Game1.displayHUD = true;
                Game1.displayFarmer = true;
                Game1.freezeControls = false;
                Game1.viewportFreeze = false;
                Game1.nonWarpFade = false;
                Game1.globalFade = false;
                Game1.fadeToBlack = false;
                Game1.messagePause = false;
                Game1.dialogueUp = false;
                Game1.activeClickableMenu = null;
                Game1.delayedActions.Clear();
                Game1.currentLightSources.Clear();

                try { Game1.netWorldState?.Value?.WriteToGame1(); } catch { }
                HeadlessEventCoordinator.ReturnHostToFarmHouse();

                try { Game1.RemoveDeliveredMailForTomorrow(); }
                catch (Exception ex) { Log.Warn("Overnight", $"RemoveDeliveredMailForTomorrow failed: {ex.Message}"); }

                try { GameInternals.InvokeHandlePostFarmEventActions(); }
                catch (Exception ex) { Log.Warn("Overnight", $"handlePostFarmEventActions failed: {ex.Message}"); }
            }

            return true;
        }

        private static void PollStageUntilReady(Func<bool> poll, string stageName, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (poll())
                    return;

                // If all players disconnected mid-save/wakeup, unblock immediately.
                if (Game1.otherFarmers.Count == 0)
                    return;

                Thread.Sleep(16);
            }

            Log.Warn("Overnight", $"Timed out after {timeoutMs}ms waiting for '{stageName}'; proceeding.");
        }

        private static void PinOnlineFarmhandSleepSpots()
        {
            foreach (Farmer farmer in Game1.otherFarmers.Values)
            {
                string? locName = farmer.currentLocation?.NameOrUniqueName;
                if (string.IsNullOrEmpty(locName))
                    continue;

                farmer.lastSleepLocation.Value = locName;
                farmer.lastSleepPoint.Value = new Point(
                    (int)(farmer.Position.X / 64f),
                    (int)(farmer.Position.Y / 64f));
            }
        }

        private static void EnforceLateNightPassoutIfStalled(HeadlessGameServer gameServer)
        {
            long nowMs = Environment.TickCount64;
            if (_reached2600AtMs == 0)
                _reached2600AtMs = nowMs;

            long elapsedAt2600 = nowMs - _reached2600AtMs;
            int graceMs = Math.Max(1000, ServerConfig.Current.Simulation.PassoutGraceMilliseconds);
            int kickTimeoutMs = ServerConfig.Current.Simulation.PassoutKickTimeoutMilliseconds;
            if (elapsedAt2600 < graceMs)
                return;

            foreach (long peerId in gameServer.ActivePeers.Keys.ToList())
            {
                if (!Game1.otherFarmers.TryGetValue(peerId, out Farmer? farmer) || farmer == null)
                    continue;

                if (IsFarmerSleepReady(peerId))
                {
                    _forcedPassoutSentAtMs.Remove(peerId);
                    continue;
                }

                // Uncustomized new farmhands sitting on CharacterCustomization cannot safely warp to bed;
                // disconnect them cleanly after the timeout so their cabin stays unclaimed and active players can sleep.
                if (!farmer.isCustomized.Value)
                {
                    if (kickTimeoutMs > 0 && elapsedAt2600 >= graceMs + kickTimeoutMs)
                    {
                        Log.Warn("Overnight", $"Uncustomized player ({peerId}) stalled overnight transition past 02:00 AM; disconnecting to unblock server.");
                        gameServer.kick(peerId);
                    }
                    continue;
                }

                // Stage 1: Proactively send Message 29 (passout) from the server.
                // On retail clients, receivePassout -> performPassoutWarp -> PassOutNewDay() runs
                // activeClickableMenu.emergencyShutDown() + exitActiveMenu() (closing bags/chests/shops/dialogues
                // and releasing held chest NetMutexes) and opens non-cancelable ReadyCheckDialog("sleep").
                if (!_forcedPassoutSentAtMs.TryGetValue(peerId, out long sentAtMs))
                {
                    _forcedPassoutSentAtMs[peerId] = nowMs;
                    SendForcedPassoutToFarmhand(gameServer, farmer);
                    Log.Info("Overnight", $"02:00 AM grace ({graceMs}ms) elapsed; sent forced passout to '{farmer.Name}' ({peerId}).");
                }
                else if (kickTimeoutMs > 0 && nowMs - sentAtMs >= kickTimeoutMs)
                {
                    // Stage 2: Client ignored forced passout (e.g. hung process or un-interruptible arcade minigame).
                    _forcedPassoutSentAtMs.Remove(peerId);
                    Log.Warn("Overnight", $"Player '{farmer.Name}' ({peerId}) remained unresponsive {kickTimeoutMs}ms after forced passout; disconnecting to unblock overnight rollover.");
                    gameServer.kick(peerId);
                }
            }
        }

        private static bool IsFarmerSleepReady(long farmerId)
        {
            if (Game1.netReady == null || ReadyChecksField?.GetValue(Game1.netReady) is not IDictionary checks)
                return false;

            if (!checks.Contains("sleep"))
                return false;

            object? sleepCheck = checks["sleep"];
            if (sleepCheck == null || ReadyStatesField?.GetValue(sleepCheck) is not IDictionary states)
                return false;

            if (!states.Contains(farmerId))
                return false;

            object? val = states[farmerId];
            return val != null && Convert.ToInt32(val) != 0;
        }

        private static void SendForcedPassoutToFarmhand(HeadlessGameServer gameServer, Farmer farmer)
        {
            farmer.currentLocation ??= Game1.getLocationFromName(farmer.homeLocation.Value) ?? Game1.getFarm();

            if (ReceivePassoutRequestMethod != null)
            {
                try
                {
                    ReceivePassoutRequestMethod.Invoke(GameInternals.Multiplayer, new object[] { farmer });
                    return;
                }
                catch (Exception ex)
                {
                    Log.Warn("Overnight", $"_receivePassoutRequest reflection fallback for '{farmer.Name}': {ex.Message}");
                }
            }

            FarmHouse home = Utility.getHomeOfFarmer(farmer) ?? Game1.RequireLocation<FarmHouse>("FarmHouse");
            Point bedSpot = home.GetPlayerBedSpot();
            bool hasBed = home.GetPlayerBed() != null;
            gameServer.sendMessage(
                farmer.UniqueMultiplayerID,
                MessageIds.Passout,
                Game1.player,
                home.NameOrUniqueName,
                bedSpot.X,
                bedSpot.Y,
                hasBed);
        }

        private static void PrepareEndOfNightMenuPlaceholder()
        {
            Game1.endOfNightMenus ??= new Stack<IClickableMenu>();
            Game1.endOfNightMenus.Clear();
            var placeholder = (SaveGameMenu)FormatterServices.GetUninitializedObject(typeof(SaveGameMenu));
            Game1.endOfNightMenus.Push(placeholder);
        }
    }
}
