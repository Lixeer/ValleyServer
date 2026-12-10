using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Network.Dedicated;
using StardewValley.Network.NetReady;

namespace HeadlessServer
{
    /// <summary>
    /// Authoritative headless coordinator for Stardew Valley festivals and host-precondition story events.
    ///
    /// Replaces GUI-coupled <c>ReadyCheckDialog</c>, <c>DialogueBox</c>, and <c>ScreenFade</c> transitions
    /// from vanilla <see cref="DedicatedServer"/> with direct headless state transitions:
    /// <list type="bullet">
    ///   <item>Initializes daily festival metadata (<c>Game1.weatherIcon</c>, <c>Game1.whereIsTodaysFest</c>, passive festivals).</item>
    ///   <item>Coordinates <c>festivalStart</c>, <c>MainEvent_&lt;id&gt;</c> / <c>JudgeGrange</c>, <c>festivalEnd</c>,
    ///         AND every in-script <c>waitForOtherPlayers &lt;gateId&gt;</c> barrier (<c>startContest</c>, <c>endContest</c>, <c>start_movie_*</c>, etc.).</item>
    ///   <item>Keeps the server's active festival <see cref="Event"/> in a headless-safe inert state (<c>festivalScore = -1</c>,
    ///         no <c>GraphicsDevice</c> / <c>SpriteFont</c> calls) while clients run the visual festival scripts locally.</item>
    ///   <item>Completes headless host warps requested by <see cref="DedicatedServer"/> for broadcast story events,
    ///         triggers <c>checkForEvents()</c>, and returns the invisible host to <c>FarmHouse</c>.</item>
    /// </list>
    /// </summary>
    internal static class HeadlessEventCoordinator
    {
        private static readonly FieldInfo ShouldJudgeGrangeField =
            typeof(DedicatedServer).GetField("shouldJudgeGrange", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(DedicatedServer).FullName, "shouldJudgeGrange");

        private static readonly FieldInfo WarpingHostBroadcastEventField =
            typeof(DedicatedServer).GetField("warpingHostBroadcastEvent", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(DedicatedServer).FullName, "warpingHostBroadcastEvent");

        private static readonly FieldInfo ReadyChecksDictField =
            typeof(ReadySynchronizer).GetField("ReadyChecks", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(ReadySynchronizer).FullName, "ReadyChecks");

        private static string? _todaysFestivalKey;
        private static string? _todaysFestivalName;
        private static int _festivalStartTime;
        private static int _festivalEndTime;

        private static bool _hostVotedFestivalStart;
        private static string? _hostVotedMainEventKey;
        private static bool _startedFestivalMainEvent;
        private static bool _hostVotedFestivalEnd;
        private static bool _startedFestivalEnd;
        private static readonly HashSet<string> _hostVotedDynamicGates = new(StringComparer.Ordinal);
        private static int _activeHostEventTicks;

        public static bool IsFestivalDay => !string.IsNullOrEmpty(_todaysFestivalKey) && !string.IsNullOrEmpty(Game1.whereIsTodaysFest);
        public static string? TodaysFestivalName => _todaysFestivalName;
        public static int FestivalStartTime => _festivalStartTime;
        public static int FestivalEndTime => _festivalEndTime;

        /// <summary>
        /// True whenever a festival ready check, active festival, or active host story event is underway
        /// (prevents vanilla <see cref="DedicatedServer.Tick"/> from constructing XNA <c>ReadyCheckDialog</c> menus).
        /// </summary>
        public static bool IsFestivalOrHostEventActive =>
            Game1.isFestival()
            || Game1.CurrentEvent != null
            || _hostVotedFestivalStart
            || (Game1.netReady?.GetNumberReady("festivalStart") ?? 0) > 0;

        /// <summary>
        /// Refreshes today's festival &amp; weather flags after world creation, save load, <c>setdate</c>, or day rollover.
        /// </summary>
        public static void SyncForCurrentDay()
        {
            // If we were inside an unfinished festival (e.g. admin ran `setdate`), clean it up first.
            if (Game1.CurrentEvent != null)
            {
                Game1.eventOver = true;
                Game1.timeOfDayAfterFade = 0;
                CompletePendingEventOverImmediately();
            }

            _todaysFestivalKey = null;
            _todaysFestivalName = null;
            _festivalStartTime = 0;
            _festivalEndTime = 0;
            ResetTransientFestivalFlags();
            ClearNonOvernightReadyChecks();

            try
            {
                Game1.dedicatedServer?.ResetForNewDay();
            }
            catch { }

            try
            {
                Game1.updateWeatherIcon();
            }
            catch { }

            try
            {
                Game1.UpdatePassiveFestivalStates();
                Game1.PerformPassiveFestivalSetup();
            }
            catch { }

            Game1.whereIsTodaysFest = null;
            if (Utility.isFestivalDay())
            {
                string key = $"{Game1.currentSeason}{Game1.dayOfMonth}";
                if (Event.tryToLoadFestivalData(key, out _, out Dictionary<string, string>? data, out string? locName, out int startTime, out int endTime) &&
                    !string.IsNullOrEmpty(locName))
                {
                    _todaysFestivalKey = key;
                    _todaysFestivalName = data != null && data.TryGetValue("name", out string? name) ? name : key;
                    _festivalStartTime = startTime;
                    _festivalEndTime = endTime;
                    Game1.whereIsTodaysFest = locName;
                    Game1.weatherIcon = 1;

                    Log.Info("Festival", $"Today is '{_todaysFestivalName}' ({key}) at {locName} ({startTime:0000}-{endTime:0000}).");
                }
            }
        }

        private static void ResetTransientFestivalFlags()
        {
            _hostVotedFestivalStart = false;
            _hostVotedMainEventKey = null;
            _startedFestivalMainEvent = false;
            _hostVotedFestivalEnd = false;
            _startedFestivalEnd = false;
            _hostVotedDynamicGates.Clear();
            _activeHostEventTicks = 0;
        }

        /// <summary>
        /// Clears completed or stale non-overnight ready checks (such as <c>festivalStart</c>, <c>startContest</c>,
        /// <c>endContest</c>, <c>festivalEnd</c>) when transitioning days or executing <c>setdate</c>.
        /// </summary>
        private static void ClearNonOvernightReadyChecks()
        {
            if (Game1.netReady == null)
                return;

            try
            {
                if (ReadyChecksDictField.GetValue(Game1.netReady) is not IDictionary dict)
                    return;

                var toRemove = new List<string>();
                foreach (object? rawKey in dict.Keys)
                {
                    if (rawKey is string key &&
                        key != "sleep" &&
                        key != "ready_for_save" &&
                        key != "wakeup")
                    {
                        toRemove.Add(key);
                    }
                }

                foreach (string key in toRemove)
                {
                    dict.Remove(key);
                }
            }
            catch { }
        }

        /// <summary>
        /// Per-tick authoritative update for festivals, <c>waitForOtherPlayers</c> gates, and host story events.
        /// </summary>
        public static void Tick(HeadlessGameServer gameServer, GameTime simTime)
        {
            bool sleepVoteInProgress = (Game1.netReady?.GetNumberReady("sleep") ?? 0) > 0;

            if (!sleepVoteInProgress)
            {
                // 1. Coordinate festivalStart, MainEvent_<id>, JudgeGrange, and festivalEnd.
                TickFestivalLifecycle(gameServer);

                // 2. Automatically vote on every dynamic `waitForOtherPlayers <gateId>` ready check
                //    (e.g. `startContest`, `endContest`, `start_movie_*`, etc.) once all required online farmhands are ready!
                TickDynamicReadyGates(gameServer);
            }

            // 3. Let vanilla DedicatedServer process queued farmerWarps and eventLocks for host-precondition
            //    story events ONLY when neither a sleep vote nor a festival/host event is active.
            if (!sleepVoteInProgress && !IsFestivalOrHostEventActive && gameServer.ActivePeerCount > 0)
            {
                try
                {
                    Game1.dedicatedServer?.Tick();
                }
                catch (Exception ex)
                {
                    Log.Warn("Event", $"DedicatedServer.Tick error: {ex.Message}");
                }
            }

            // 4. Complete any pending headless host warp immediately (e.g. broadcast story event warp)
            //    and invoke checkForEvents() so BroadcastEvent commands fire for clients.
            CompletePendingHostWarpImmediately();

            // 5. Advance/auto-skip any active non-festival host story event and finalize Game1.eventOver.
            TickActiveNonFestivalHostEvent(simTime);
            CompletePendingEventOverImmediately();
        }

        private static void TickFestivalLifecycle(HeadlessGameServer gameServer)
        {
            if (Game1.netReady == null)
                return;

            // Case A: Currently inside an active festival.
            if (Game1.CurrentEvent is { isFestival: true } fest)
            {
                // Keep headless host festival score at -1 so it never ties with farmhands at 0 in Egg Hunt / Ice Fishing.
                Game1.player.festivalScore = -1;

                // If all farmhands disconnected mid-festival, exit immediately so the server isn't stuck in a festival.
                if (gameServer.ActivePeerCount == 0)
                {
                    Log.Info("Festival", $"All farmhands disconnected during '{fest.id}'; ending festival cleanly.");
                    EndFestivalAuthoritatively(fest);
                    return;
                }

                // A1. Fall 16 Stardew Valley Fair Grange Judging (triggered by client HostAction "JudgeGrange").
                //     Broadcast "festivalEvent" directly so every client executes initiateGrangeJudging() locally
                //     against synced FarmerTeam.grangeDisplay without touching headless NPC dialogues/menus!
                if (!_startedFestivalMainEvent && fest.isSpecificFestival("fall16") && ConsumeShouldJudgeGrange())
                {
                    _startedFestivalMainEvent = true;
                    Log.Info("Festival", "Farmhand triggered Grange judging (festival_fall16); broadcasting festivalEvent.");
                    try
                    {
                        GameInternals.Multiplayer.sendServerToClientsMessage(Multiplayer.MSG_START_FESTIVAL_EVENT);
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Festival", $"Grange judging broadcast failed: {ex.Message}");
                    }
                }

                // A2. All other festivals' MainEvent_<id> ready check (Egg Hunt, Flower Dance, Luau, Jellies, Ice, Winter Star).
                //     Once `MainEvent_<id>` locks, each client's ReadyCheckDialog invokes `forceFestivalContinue()` locally.
                if (!_startedFestivalMainEvent && !fest.isSpecificFestival("fall16"))
                {
                    string mainKey = "MainEvent_" + fest.id;
                    if (EvaluateHostVoteForReadyCheck(mainKey, ref _hostVotedMainEventKey, mainKey))
                    {
                        _startedFestivalMainEvent = true;
                        Log.Info("Festival", $"All farmhands ready for '{mainKey}'; festival main event started.");
                    }
                }

                // A3. festivalEnd ready check (either early exit dialogue OR `waitForOtherPlayers festivalEnd/end` at script end).
                if (!_startedFestivalEnd)
                {
                    bool votedEnd = _hostVotedFestivalEnd;
                    bool locked = EvaluateHostVoteForReadyCheck("festivalEnd", ref votedEnd);
                    _hostVotedFestivalEnd = votedEnd;
                    if (locked)
                    {
                        Log.Info("Festival", $"All farmhands completed '{fest.id}' ('festivalEnd'); finalizing festival.");
                        EndFestivalAuthoritatively(fest);
                    }
                }

                return;
            }

            // Case B: Not in a festival yet — watch "festivalStart" ready check on festival days.
            if (!IsFestivalDay || string.IsNullOrEmpty(Game1.whereIsTodaysFest))
                return;

            if (gameServer.ActivePeerCount == 0)
            {
                if (_hostVotedFestivalStart)
                {
                    Game1.netReady.SetLocalReady("festivalStart", ready: false);
                    _hostVotedFestivalStart = false;
                }
                return;
            }

            bool votedStart = _hostVotedFestivalStart;
            bool startLocked = EvaluateHostVoteForReadyCheck("festivalStart", ref votedStart);
            _hostVotedFestivalStart = votedStart;

            if (startLocked)
            {
                EnterTodaysFestivalAuthoritatively();
            }
        }

        /// <summary>
        /// Automatically votes as the headless host on every in-event <c>waitForOtherPlayers &lt;gateId&gt;</c>
        /// ready check (such as <c>startContest</c> before Egg Hunt / Ice Fishing, <c>endContest</c> after timer ends,
        /// <c>start_movie_*</c> in MovieTheater, etc.) once all required online farmhands are ready.
        /// </summary>
        private static void TickDynamicReadyGates(HeadlessGameServer gameServer)
        {
            if (Game1.netReady == null)
                return;

            if (gameServer.ActivePeerCount == 0)
            {
                if (_hostVotedDynamicGates.Count > 0)
                {
                    foreach (string gate in _hostVotedDynamicGates)
                        Game1.netReady.SetLocalReady(gate, ready: false);
                    _hostVotedDynamicGates.Clear();
                }
                return;
            }

            IDictionary? dict;
            try
            {
                dict = ReadyChecksDictField.GetValue(Game1.netReady) as IDictionary;
            }
            catch
            {
                return;
            }

            if (dict == null || dict.Count == 0)
                return;

            var candidateKeys = new List<string>();
            foreach (object? rawKey in dict.Keys)
            {
                if (rawKey is not string key || string.IsNullOrEmpty(key))
                    continue;

                if (key == "sleep" ||
                    key == "ready_for_save" ||
                    key == "wakeup" ||
                    key == "festivalStart" ||
                    key == "festivalEnd" ||
                    key.StartsWith("MainEvent_", StringComparison.Ordinal))
                {
                    continue;
                }

                candidateKeys.Add(key);
            }

            foreach (string gateId in candidateKeys)
            {
                bool voted = _hostVotedDynamicGates.Contains(gateId);
                bool locked = EvaluateHostVoteForReadyCheck(gateId, ref voted);
                if (voted)
                    _hostVotedDynamicGates.Add(gateId);
                else
                    _hostVotedDynamicGates.Remove(gateId);

                if (locked)
                {
                    Log.Info("Festival", $"Synchronized ready gate '{gateId}'.");
                }
            }
        }

        private static bool EvaluateHostVoteForReadyCheck(string checkId, ref bool hostVoted)
        {
            if (Game1.netReady == null)
                return false;

            int ready = Game1.netReady.GetNumberReady(checkId);
            int required = Game1.netReady.GetNumberRequired(checkId);

            if (hostVoted)
            {
                if (ready < required)
                {
                    Game1.netReady.SetLocalReady(checkId, ready: false);
                    hostVoted = false;
                    return false;
                }

                if (!Game1.netReady.IsReady(checkId))
                    return false;

                hostVoted = false;
                return true;
            }

            bool allFarmhandsReady = ready > 0 && required > 1 && ready >= required - 1;
            if (!allFarmhandsReady || Game1.netReady.IsReady(checkId))
                return false;

            Game1.netReady.SetLocalReady(checkId, ready: true);
            hostVoted = true;
            Log.Info("Festival", $"All farmhands ready for '{checkId}' ({ready}/{required - 1}); host voted ready.");
            return false;
        }

        private static bool EvaluateHostVoteForReadyCheck(string checkId, ref string? votedKey, string keyValue)
        {
            bool voted = string.Equals(votedKey, keyValue, StringComparison.Ordinal);
            bool result = EvaluateHostVoteForReadyCheck(checkId, ref voted);
            votedKey = voted ? keyValue : null;
            return result;
        }

        private static void EnterTodaysFestivalAuthoritatively()
        {
            string? festLocName = Game1.whereIsTodaysFest;
            string? festKey = _todaysFestivalKey;
            if (string.IsNullOrEmpty(festLocName) || string.IsNullOrEmpty(festKey))
                return;

            try
            {
                GameLocation target = Game1.RequireLocation(festLocName, isStructure: false);
                target.hostSetup();

                int tileX = -1;
                int tileY = -1;
                Utility.getDefaultWarpLocation(festLocName, ref tileX, ref tileY);

                Game1.currentLocation = target;
                Game1.player.hidden.Value = true;
                Game1.player.currentLocation = target;
                Game1.player.Position = new Vector2(tileX * 64f, tileY * 64f);
                Game1.player.faceDirection(2);
                target.resetForPlayerEntry();

                int savedTime = Game1.timeOfDay;
                if (_festivalEndTime > _festivalStartTime && Game1.timeOfDay >= _festivalEndTime)
                {
                    Game1.timeOfDay = _festivalEndTime - 10;
                }

                if (Event.tryToLoadFestival(festKey, out Event? festival) && festival != null)
                {
                    // Put the server's festival Event in a headless-safe inert state so `Location.UpdateWhenCurrentLocation`
                    // never invokes `InitializeEvent` (`Game1.graphics.GraphicsDevice.Viewport` NRE) or XNA `DialogueBox`.
                    festival.eventCommands = new[] { "pause 1000" };
                    festival.CurrentCommand = 0;
                    festival.eventSwitched = true;
                    festival.playerControlSequence = true;
                    Game1.player.festivalScore = -1;

                    target.startEvent(festival);
                    _startedFestivalMainEvent = false;
                    _startedFestivalEnd = false;
                    _hostVotedMainEventKey = null;
                    _hostVotedFestivalEnd = false;
                    _hostVotedDynamicGates.Clear();
                    Log.Info("Festival", $"Host entered festival '{festival.id}' ({_todaysFestivalName}) at {festLocName}.");
                }
                else
                {
                    Game1.timeOfDay = savedTime;
                    Log.Warn("Festival", $"Event.tryToLoadFestival('{festKey}') returned false at {festLocName} (time={Game1.timeOfDay}).");
                    ReturnHostToFarmHouse();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Festival", $"Failed to enter festival '{festKey}': {ex.Message}");
                ReturnHostToFarmHouse();
            }
        }

        private static void EndFestivalAuthoritatively(Event fest)
        {
            _startedFestivalEnd = true;
            bool lateNightFest = fest.isSpecificFestival("summer28") || fest.isSpecificFestival("fall27");

            try
            {
                GameInternals.Multiplayer.sendServerToClientsMessage(Multiplayer.MSG_END_FESTIVAL);
            }
            catch (Exception ex)
            {
                Log.Warn("Festival", $"Broadcasting endFest failed: {ex.Message}");
            }

            Game1.timeOfDayAfterFade = lateNightFest ? 2400 : 2200;
            Game1.eventOver = true;

            CompletePendingEventOverImmediately();
            ResetTransientFestivalFlags();
            ClearNonOvernightReadyChecks();
        }

        private static bool ConsumeShouldJudgeGrange()
        {
            if (Game1.dedicatedServer == null)
                return false;

            if (ShouldJudgeGrangeField.GetValue(Game1.dedicatedServer) is true)
            {
                ShouldJudgeGrangeField.SetValue(Game1.dedicatedServer, false);
                return true;
            }
            return false;
        }

        private static void TickActiveNonFestivalHostEvent(GameTime simTime)
        {
            Event? ev = Game1.CurrentEvent;
            if (ev == null || ev.isFestival)
            {
                _activeHostEventTicks = 0;
                return;
            }

            _activeHostEventTicks++;
            Game1.activeClickableMenu = null;
            Game1.dialogueUp = false;

            try
            {
                if (Game1.currentLocation != null)
                    ev.Update(Game1.currentLocation, simTime);

                if (_activeHostEventTicks >= 10 && !ev.skipped && ev.skippable)
                {
                    ev.skipped = true;
                    ev.skipEvent();
                    Game1.freezeControls = false;
                }
                else if (_activeHostEventTicks >= 300)
                {
                    Log.Warn("Event", $"Host event '{ev.id}' exceeded headless timeout; forcing exitEvent().");
                    ev.exitEvent();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Event", $"Host event '{ev.id}' tick error: {ex.Message}; exiting event.");
                try { ev.exitEvent(); } catch { Game1.eventOver = true; }
            }
        }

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
                    Game1.player.hidden.Value = true;
                    Game1.player.currentLocation = target;
                    Game1.player.Position = new Vector2(Game1.xLocationAfterWarp * 64f, Game1.yLocationAfterWarp * 64f);
                    Game1.player.faceDirection(Game1.facingDirectionAfterWarp);
                    req.Warped(target);

                    if (Game1.CurrentEvent == null)
                    {
                        target.checkForEvents();
                        if (target.currentEvent != null)
                        {
                            Log.Info("Event", $"Started host event '{target.currentEvent.id}' in '{target.NameOrUniqueName}'.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("HostWarp", $"Completing host warp to '{req.Name}' failed: {ex.Message}");
            }
            finally
            {
                Game1.locationRequest = null;
                GameInternals.IsHostWarping = false;
                Game1.fadeToBlack = false;
                if (Game1.dedicatedServer != null)
                {
                    WarpingHostBroadcastEventField.SetValue(Game1.dedicatedServer, false);
                }
            }
        }

        private static void CompletePendingEventOverImmediately()
        {
            if (!Game1.eventOver)
                return;

            try
            {
                int prevTime = Game1.timeOfDay;
                if (Game1.timeOfDayAfterFade > 0)
                {
                    int targetTime = Game1.timeOfDayAfterFade;
                    Game1.timeOfDayAfterFade = -1;
                    int minutesPassed = Utility.CalculateMinutesBetweenTimes(prevTime, targetTime);
                    Game1.timeOfDay = targetTime;
                    SimulationLoop.ResetClockAccumulator();

                    if (minutesPassed > 0)
                    {
                        foreach (GameLocation loc in Game1.locations)
                        {
                            if (loc == null) continue;
                            try { loc.passTimeForObjects(minutesPassed); } catch { }
                            try { loc.timeUpdate(minutesPassed); } catch { }
                        }
                    }
                    Log.Info("Festival", $"Post-event clock advanced: {prevTime:0000} -> {Game1.timeOfDay:0000} (+{minutesPassed}m).");
                }

                try { Game1.CurrentEvent?.cleanup(); } catch { }
            }
            catch (Exception ex)
            {
                Log.Warn("Event", $"Event cleanup failed: {ex.Message}");
            }
            finally
            {
                if (Game1.currentLocation != null)
                    Game1.currentLocation.currentEvent = null;
                Game1.eventUp = false;
                Game1.eventOver = false;
                Game1.fadeToBlack = false;
                Game1.activeClickableMenu = null;
                Game1.dialogueUp = false;
                _activeHostEventTicks = 0;

                ReturnHostToFarmHouse();

                try
                {
                    Game1.netWorldState?.Value?.UpdateFromGame1();
                    GameInternals.Multiplayer.UpdateLate(forceSync: true);
                }
                catch { }
            }
        }

        public static void ReturnHostToFarmHouse()
        {
            try
            {
                GameLocation? hostHome = Game1.getLocationFromName("FarmHouse") ?? Game1.getFarm();
                if (hostHome == null)
                    return;

                Point hostSpot = hostHome is FarmHouse mainFarmHouse
                    ? mainFarmHouse.GetPlayerBedSpot()
                    : WorldManager.GetSafeSpawnPoint(hostHome);

                Game1.player.hidden.Value = true;
                Game1.player.currentLocation = hostHome;
                Game1.player.Position = new Vector2(hostSpot.X * 64f, hostSpot.Y * 64f);
                Game1.currentLocation = hostHome;
            }
            catch { }
        }
    }
}
