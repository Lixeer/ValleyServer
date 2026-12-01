#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.Serialization;
using System.Threading;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;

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
        private static bool _hostVotedSleep;

        public static bool IsActive { get; private set; }

        public static void Reset()
        {
            _hostVotedSleep = false;
            IsActive = false;
        }

        /// <summary>
        /// Evaluates the "sleep" ready check on each tick. When all connected farmhands have
        /// entered bed (or passed out at 02:00), adds the automated host's vote and triggers
        /// <see cref="RunOvernightRollover"/> once the ready check locks.
        /// </summary>
        public static void EvaluateSleepAndMaybeRollDay(HeadlessGameServer gameServer)
        {
            if (IsActive || Game1.netReady == null || Game1.dedicatedServer == null)
                return;

            if (gameServer.ActivePeerCount == 0)
            {
                if (_hostVotedSleep)
                {
                    Game1.netReady.SetLocalReady("sleep", ready: false);
                    _hostVotedSleep = false;
                }
                return;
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

                // Re-send canonical AlwaysActive roots so any overnight building upgrades / crops / shipping
                // resets are guaranteed identical across all connected clients.
                gameServer.ResyncAlwaysActiveLocationsToAllPeers("overnight");

                if (Game1.newDaySync != null && Game1.newDaySync.hasInstance())
                {
                    if (!Game1.newDaySync.hasSaved())
                    {
                        PollStageUntilReady(() => Game1.newDaySync.readyForSave(), "ready_for_save", timeoutMs: 45000);
                        SaveManager.WriteWorldSave();
                        Game1.newDaySync.flagSaved();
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
                    HeadlessEventCoordinator.SyncForCurrentDay();
                    Game1.netWorldState.Value.UpdateFromGame1();
                    // Flush final morning state (including FarmerTeam money from Shipping Bin!) to all peers.
                    GameInternals.Multiplayer.UpdateLate(forceSync: true);
                }

                WorldManager.LogWorldSnapshot("morning", force: true);
                Log.Info("Overnight", $"Rollover complete -> Y{Game1.year} {Game1.currentSeason} D{Game1.dayOfMonth} 06:00 (Money={Game1.player.team.money.Value}g).");
            }
            catch (Exception ex)
            {
                Log.Error("Overnight", $"Rollover failed", ex);
            }
            finally
            {
                Game1.newDay = false;
                IsActive = false;
            }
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

        private static void PrepareEndOfNightMenuPlaceholder()
        {
            Game1.endOfNightMenus ??= new Stack<IClickableMenu>();
            Game1.endOfNightMenus.Clear();
            var placeholder = (SaveGameMenu)FormatterServices.GetUninitializedObject(typeof(SaveGameMenu));
            Game1.endOfNightMenus.Push(placeholder);
        }
    }
}
