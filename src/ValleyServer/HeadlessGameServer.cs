#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lidgren.Network;
using Microsoft.Xna.Framework;
using Netcode;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;
using StardewValley.Minigames;
using StardewValley.Network;
using StardewValley.Network.Dedicated;
using StardewValley.Objects;
using StardewValley.SaveSerialization;

namespace HeadlessServer
{
    /// <summary>
    /// Dedicated-server <see cref="IGameServer"/> implementation and Lidgren transport session manager.
    ///
    /// Design invariants:
    /// <list type="bullet">
    /// <item>Single-owner thread execution: pumped by the main simulation loop during the day,
    /// and exclusively by <see cref="OvernightCoordinator"/> during overnight <c>NewDaySync</c>.</item>
    /// <item>Strict lobby vs. active-peer separation: raw Lidgren connections on <c>FarmhandMenu</c>
    /// never receive gameplay broadcasts before completing <c>PlayerIntroduction</c> (Message 2).</item>
    /// <item>Authenticated sender verification: gameplay packets from a connection are processed
    /// only when that connection is bound to <c>message.FarmerID</c>.</item>
    /// </list>
    /// </summary>
    public sealed class HeadlessGameServer : IGameServer
    {
        private readonly NetServer _netServer;
        private readonly Dictionary<long, NetConnection> _peersByFarmer = new();
        private readonly Dictionary<NetConnection, long> _farmersByPeer = new();
        private readonly HashSet<NetConnection> _waitingForAvailabilityLobby = new();

        public HeadlessGameServer(NetServer netServer)
        {
            _netServer = netServer;
        }

        public int ActivePeerCount => _peersByFarmer.Count;
        public IReadOnlyDictionary<long, NetConnection> ActivePeers => _peersByFarmer;

        public int connectionsCount => _netServer.ConnectionsCount;
        public BandwidthLogger? BandwidthLogger => null;
        public bool LogBandwidth { get => false; set { } }

        public string getInviteCode() => "";
        public string getUserName(long farmerId) =>
            _peersByFarmer.TryGetValue(farmerId, out NetConnection? conn) && conn.RemoteEndPoint != null
                ? conn.RemoteEndPoint.Address.ToString()
                : "Player";

        public void setPrivacy(ServerPrivacy privacy)
        {
            if (Game1.netWorldState?.Value != null)
                Game1.netWorldState.Value.ServerPrivacy = privacy;
        }

        public bool canAcceptIPConnections() => true;
        public bool canOfferInvite() => false;
        public void offerInvite() { }
        public bool connected() => _netServer.Status == NetPeerStatus.Running;
        public void startServer() { }
        public void initializeHost() { }
        public void updateLobbyData() { }
        public bool isUserBanned(string userID) => Game1.bannedUsers.ContainsKey(userID);
        public void onConnect(string connectionID) { }
        public void onDisconnect(string connectionID) { }
        public bool IsLocalMultiplayerInitiatedServer() => false;

        public float getPingToClient(long peer) =>
            _peersByFarmer.TryGetValue(peer, out NetConnection? conn)
                ? conn.AverageRoundtripTime / 2f * 1000f
                : -1f;

        public bool isGameAvailable()
        {
            bool inIntro = Game1.currentMinigame is Intro || Game1.Date.DayOfMonth == 0;
            bool isWedding = Game1.CurrentEvent != null && Game1.CurrentEvent.isWedding;
            bool isSleeping = (Game1.newDaySync != null && Game1.newDaySync.hasInstance() && !Game1.newDaySync.hasFinished())
                              || OvernightCoordinator.IsActive;
            bool isDemolishing = Game1.player?.team?.demolishLock?.IsLocked() ?? false;
            return !Game1.isFestival()
                && !isWedding
                && !inIntro
                && !isSleeping
                && !isDemolishing
                && Game1.weddingsToday.Count == 0
                && Game1.gameMode != 6;
        }

        public bool whenGameAvailable(Action action, Func<bool>? customAvailabilityCheck = null)
        {
            Func<bool> check = customAvailabilityCheck ?? isGameAvailable;
            if (check())
            {
                action();
                return true;
            }
            return false;
        }

        /// <summary>
        /// Drains all inbound Lidgren packets on the current owner thread (main loop during daytime,
        /// or overnight worker thread inside <c>NewDaySynchronizer.processMessages()</c>).
        /// </summary>
        public void receiveMessages()
        {
            NetIncomingMessage? inc;
            while ((inc = _netServer.ReadMessage()) != null)
            {
                try
                {
                    switch (inc.MessageType)
                    {
                        case NetIncomingMessageType.DiscoveryRequest:
                            HandleDiscoveryRequest(inc);
                            break;

                        case NetIncomingMessageType.ConnectionApproval:
                            HandleConnectionApproval(inc);
                            break;

                        case NetIncomingMessageType.StatusChanged:
                            HandleStatusChanged(inc);
                            break;

                        case NetIncomingMessageType.Data:
                            HandleDataPacket(inc);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Net", $"Error handling {inc.MessageType} from {inc.SenderEndPoint}", ex);
                }
                finally
                {
                    _netServer.Recycle(inc);
                }
            }

            // Flush any lobby connections that connected while the server was mid-sleep once morning arrives.
            if (_waitingForAvailabilityLobby.Count > 0 && isGameAvailable())
            {
                var readyConnections = _waitingForAvailabilityLobby.ToList();
                _waitingForAvailabilityLobby.Clear();
                foreach (NetConnection conn in readyConnections)
                {
                    if (conn.Status == NetConnectionStatus.Connected && !_farmersByPeer.ContainsKey(conn))
                        SendAvailableFarmhandsToConnection(conn);
                }
            }
        }

        /// <summary>
        /// Flushes outbound queued messages on <see cref="Game1.otherFarmers"/> and <see cref="Game1.player"/>.
        /// Called automatically by <c>Multiplayer.UpdateLate()</c>.
        /// </summary>
        public void sendMessages()
        {
            foreach (Farmer farmer in Game1.otherFarmers.Values)
            {
                if (farmer.messageQueue.Count == 0)
                    continue;

                if (_peersByFarmer.TryGetValue(farmer.UniqueMultiplayerID, out NetConnection? conn) &&
                    conn.Status == NetConnectionStatus.Connected)
                {
                    foreach (OutgoingMessage outMsg in farmer.messageQueue)
                        SendRaw(conn, outMsg);
                }
                farmer.messageQueue.Clear();
            }

            if (Game1.player != null && Game1.player.messageQueue.Count > 0)
            {
                foreach (OutgoingMessage outMsg in Game1.player.messageQueue)
                {
                    foreach (var kvp in _peersByFarmer)
                    {
                        if (kvp.Value.Status == NetConnectionStatus.Connected)
                            SendRaw(kvp.Value, outMsg);
                    }
                }
                Game1.player.messageQueue.Clear();
            }
        }

        public void sendMessage(long peerId, OutgoingMessage message)
        {
            if (_peersByFarmer.TryGetValue(peerId, out NetConnection? conn) &&
                conn.Status == NetConnectionStatus.Connected)
            {
                SendRaw(conn, message);
            }
        }

        public void sendMessage(long peerId, byte messageType, Farmer sourceFarmer, params object[] data) =>
            sendMessage(peerId, new OutgoingMessage(messageType, sourceFarmer, data));

        public void stopServer()
        {
            try
            {
                _netServer.Shutdown("Server is shutting down");
                _netServer.FlushSendQueue();
            }
            catch (Exception ex)
            {
                Log.Warn("Net", $"Error stopping Lidgren server: {ex.Message}");
            }
            finally
            {
                _peersByFarmer.Clear();
                _farmersByPeer.Clear();
                _waitingForAvailabilityLobby.Clear();
                SmapiBridge.Clear();
            }
        }

        public void kick(long disconnectee)
        {
            if (_peersByFarmer.TryGetValue(disconnectee, out NetConnection? conn))
            {
                sendMessage(disconnectee, new OutgoingMessage(MessageIds.ForceKick, Game1.player));
                conn.Disconnect(Multiplayer.kicked);
                _netServer.FlushSendQueue();
                HandlePeerDisconnected(conn, "kicked");
            }
        }

        public string ban(long farmerId)
        {
            if (_peersByFarmer.TryGetValue(farmerId, out NetConnection? conn) && conn.RemoteEndPoint != null)
            {
                string ip = conn.RemoteEndPoint.Address.ToString();
                if (!Game1.bannedUsers.ContainsKey(ip))
                    Game1.bannedUsers.Add(ip, getUserName(farmerId));
                kick(farmerId);
                return ip;
            }
            return "";
        }

        public void playerDisconnected(long disconnectee)
        {
            if (_peersByFarmer.TryGetValue(disconnectee, out NetConnection? conn))
                HandlePeerDisconnected(conn, "playerDisconnected");
        }

        public void sendServerIntroduction(long peer)
        {
            Multiplayer mp = GameInternals.Multiplayer;
            byte[] hostBytes = WriteRootFullBytes(Game1.serverHost, peer);
            byte[] teamBytes = WriteRootFullBytes(Game1.player.teamRoot, peer);
            byte[] worldBytes = WriteRootFullBytes(Game1.netWorldState, peer);

            sendMessage(peer, new OutgoingMessage(
                MessageIds.ServerIntroduction,
                Game1.serverHost.Value,
                hostBytes,
                teamBytes,
                worldBytes));

            foreach (KeyValuePair<long, NetRoot<Farmer>> kvp in Game1.otherFarmers.Roots)
            {
                long otherId = kvp.Key;
                if (otherId != Game1.player.UniqueMultiplayerID && otherId != peer && _peersByFarmer.ContainsKey(otherId))
                {
                    byte[] otherBytes = WriteRootFullBytes(kvp.Value, peer);
                    sendMessage(peer, new OutgoingMessage(
                        MessageIds.PlayerIntroduction,
                        kvp.Value.Value,
                        getUserName(otherId),
                        otherBytes));
                }
            }
        }

        public void checkFarmhandRequest(
            string userId,
            string connectionId,
            NetFarmerRoot farmer,
            Action<OutgoingMessage> sendMessage,
            Action approve)
        {
            // Handled directly via HandlePlayerIntroduction with NetConnection context.
        }

        public void sendAvailableFarmhands(
            string userId,
            string connectionId,
            Action<OutgoingMessage> sendMessage)
        {
            sendMessage(BuildAvailableFarmhandsMessage());
        }

        public void processIncomingMessage(IncomingMessage message) =>
            ProcessAuthenticatedClientMessage(message);

        // ------------------------------------------------------------------
        // Lidgren Transport & Handshake Implementation
        // ------------------------------------------------------------------

        private void HandleDiscoveryRequest(NetIncomingMessage inc)
        {
            string senderIp = inc.SenderEndPoint?.Address?.ToString() ?? "";
            if (isUserBanned(senderIp))
                return;

            NetOutgoingMessage response = _netServer.CreateMessage();
            response.Write(HeadlessRuntime.ProtocolVersion);
            response.Write("ValleyServer");
            _netServer.SendDiscoveryResponse(response, inc.SenderEndPoint);
        }

        private void HandleConnectionApproval(NetIncomingMessage inc)
        {
            string senderIp = inc.SenderEndPoint?.Address?.ToString() ?? "";
            if (isUserBanned(senderIp))
            {
                inc.SenderConnection.Deny("Banned");
                return;
            }
            inc.SenderConnection.Approve();
        }

        private void HandleStatusChanged(NetIncomingMessage inc)
        {
            var status = (NetConnectionStatus)inc.ReadByte();
            string reason = inc.ReadString();
            NetConnection? conn = inc.SenderConnection;
            if (conn == null)
                return;

            if (status == NetConnectionStatus.Connected)
            {
                Log.Info("Net", $"Connection established from {inc.SenderEndPoint}.");
                SendAvailableFarmhandsToConnection(conn);
            }
            else if (status is NetConnectionStatus.Disconnecting or NetConnectionStatus.Disconnected)
            {
                _waitingForAvailabilityLobby.Remove(conn);
                SmapiBridge.OnLobbyDisconnected(conn);
                HandlePeerDisconnected(conn, reason);
            }
        }

        private void SendAvailableFarmhandsToConnection(NetConnection conn)
        {
            if (!isGameAvailable())
            {
                SendRaw(conn, new OutgoingMessage(MessageIds.ConnectionMessage, Game1.player, "Strings\\UI:Client_WaitForHostAvailability"));
                _waitingForAvailabilityLobby.Add(conn);
                return;
            }

            OutgoingMessage msg = BuildAvailableFarmhandsMessage();
            SendRaw(conn, msg);
        }

        private OutgoingMessage BuildAvailableFarmhandsMessage()
        {
            WorldManager.EnsureUnclaimedSlotsForEmptyCabins();

            int maxFarmhands = ServerConfig.Current.World.MaxFarmhands;
            var availableRefs = new List<NetRef<Farmer>>();

            if (_peersByFarmer.Count < maxFarmhands)
            {
                foreach (NetRef<Farmer> farmhandRef in Game1.netWorldState.Value.farmhandData.FieldDict.Values)
                {
                    Farmer? fh = farmhandRef.Value;
                    if (fh == null || fh.UniqueMultiplayerID == 0 || fh.UniqueMultiplayerID == Game1.player.UniqueMultiplayerID)
                        continue;

                    long id = fh.UniqueMultiplayerID;
                    bool alreadyOnline = _peersByFarmer.TryGetValue(id, out NetConnection? activeConn)
                                         && activeConn.Status == NetConnectionStatus.Connected;
                    if (alreadyOnline)
                        continue;

                    if (!IsFarmhandSelectable(fh))
                        continue;

                    availableRefs.Add(farmhandRef);
                    if (availableRefs.Count >= maxFarmhands)
                        break;
                }
            }

            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(Game1.year);
                writer.Write(Game1.seasonIndex);
                writer.Write(Game1.dayOfMonth);
                writer.Write((byte)availableRefs.Count);

                foreach (NetRef<Farmer> farmhandRef in availableRefs)
                {
                    try
                    {
                        farmhandRef.Serializer = SaveSerializer.GetSerializer(typeof(Farmer));
                        farmhandRef.WriteFull(writer);
                    }
                    finally
                    {
                        farmhandRef.Serializer = null;
                    }
                }
            }

            return new OutgoingMessage(MessageIds.AvailableFarmhands, Game1.player, stream.ToArray());
        }

        private static bool IsFarmhandSelectable(Farmer farmhand)
        {
            if (!EnsureValidCabinAssignment(farmhand))
                return false;

            if (Utility.getHomeOfFarmer(farmhand) is Cabin cabin && cabin.isInventoryOpen())
                return false;

            return true;
        }

        private void HandleDataPacket(NetIncomingMessage inc)
        {
            NetConnection? sender = inc.SenderConnection;
            if (sender == null)
                return;

            using var incomingMsg = new IncomingMessage();
            using var stream = new NetBufferReadStream(inc);
            while (inc.LengthBits - inc.Position >= 8)
            {
                MockLidgrenMessageUtils.ReadStreamToMessage(stream, incomingMsg);

                // Case A: Connection is already an authenticated active player matching FarmerID
                if (_farmersByPeer.TryGetValue(sender, out long boundFarmerId) && boundFarmerId == incomingMsg.FarmerID)
                {
                    if (incomingMsg.MessageType == SmapiBridge.ModContextType)
                    {
                        SmapiBridge.HandleIncomingModContext(sender, incomingMsg, boundFarmerId, msg => SendRaw(sender, msg));
                    }
                    else if (incomingMsg.MessageType == SmapiBridge.ModMessageType)
                    {
                        SmapiBridge.HandleIncomingModMessage(incomingMsg, sendMessage);
                    }
                    else
                    {
                        ProcessAuthenticatedClientMessage(incomingMsg);
                    }
                }
                // Case B: SMAPI ModContext (255) sent on lobby connection right before PlayerIntroduction (2)
                else if (!_farmersByPeer.ContainsKey(sender) && incomingMsg.MessageType == SmapiBridge.ModContextType)
                {
                    SmapiBridge.HandleIncomingModContext(sender, incomingMsg, authenticatedFarmerId: null, msg => SendRaw(sender, msg));
                }
                // Case C: Lobby connection requesting farmhand activation via PlayerIntroduction (Message 2)
                else if (!_farmersByPeer.ContainsKey(sender) && incomingMsg.MessageType == MessageIds.PlayerIntroduction)
                {
                    HandlePlayerIntroduction(sender, incomingMsg);
                }
                else
                {
                    // Drop unauthenticated or mismatched-FarmerID packets cleanly.
                    Log.Warn("Net", $"Dropped unauthenticated packet type={incomingMsg.MessageType} farmer={incomingMsg.FarmerID} from {inc.SenderEndPoint}.");
                }
            }
        }

        private void HandlePlayerIntroduction(NetConnection sender, IncomingMessage incomingMsg)
        {
            Multiplayer mp = GameInternals.Multiplayer;
            NetFarmerRoot farmerRoot = mp.readFarmer(incomingMsg.Reader);
            Farmer? joiningFarmer = farmerRoot.Value;

            if (joiningFarmer == null)
            {
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            long id = joiningFarmer.UniqueMultiplayerID;
            if (!isGameAvailable())
            {
                Log.Info("Join", $"Postponing join for {id}: world is currently busy (overnight/event).");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            if (_peersByFarmer.Count >= ServerConfig.Current.World.MaxFarmhands)
            {
                Log.Warn("Join", $"Rejecting join for {id}: server is at MaxFarmhands ({ServerConfig.Current.World.MaxFarmhands}).");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            // CRITICAL: Reject duplicate claims if another client already activated this farmhand!
            bool inUse = (_peersByFarmer.TryGetValue(id, out NetConnection? existing) && existing.Status == NetConnectionStatus.Connected)
                         || (Game1.otherFarmers.ContainsKey(id) && !mp.isDisconnecting(id))
                         || id == Game1.player.UniqueMultiplayerID;
            if (inUse)
            {
                Log.Warn("Join", $"Rejecting join for farmhand {id}: already claimed by another active player. Refreshing slot list.");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            if (!Game1.netWorldState.Value.farmhandData.ContainsKey(id))
            {
                Log.Warn("Join", $"Rejecting unknown farmhand ID {id} (not in world farmhandData).");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            if (!EnsureValidCabinAssignment(joiningFarmer))
            {
                Log.Warn("Join", $"Rejecting farmhand {id}: no available cabin to assign.");
                SendAvailableFarmhandsToConnection(sender);
                return;
            }

            // Register authenticated session BEFORE sending packets so sendMessage(id, ...) routes properly.
            bool wasServerIdle = _peersByFarmer.Count == 0;
            _peersByFarmer[id] = sender;
            _farmersByPeer[sender] = id;
            _waitingForAvailabilityLobby.Remove(sender);

            Game1.updateCellarAssignments();
            mp.addPlayer(farmerRoot);
            joiningFarmer.currentLocation = Game1.getLocationFromName(joiningFarmer.homeLocation.Value)
                ?? Game1.getFarm();
            farmerRoot.MarkClean();
            joiningFarmer.position.Field.ResetNewestReceivedChangeVersion();

            // 1. Introduce the new player to all existing active players (never lobby connections!).
            mp.broadcastPlayerIntroduction(farmerRoot);
            SmapiBridge.OnPeerAuthenticated(sender, id, joiningFarmer.Name ?? id.ToString(), msg => SendRaw(sender, msg), sendMessage);

            // 2. Send EVERY AlwaysActive location (Farm, FarmHouse, Greenhouse, IslandWest, etc.) FIRST,
            //    matching vanilla GameServer.checkFarmhandRequest (lines 570-576).
            //    Farm's NetRoot carries all Buildings and their Cabin interiors, so the client can
            //    resolve homeLocation & lastSleepLocation as soon as ServerIntroduction arrives!
            foreach (GameLocation loc in Game1.locations)
            {
                if (mp.isAlwaysActiveLocation(loc))
                    SendLocation(id, loc, forceCurrent: false);
            }

            // 3. If the farmhand disconnected earlier today or last slept in a non-AlwaysActive top-level
            //    location (e.g. a town interior or island location not inside Farm), send that location too.
            if (joiningFarmer.disconnectDay.Value == Game1.MasterPlayer.stats.DaysPlayed &&
                !string.IsNullOrEmpty(joiningFarmer.disconnectLocation.Value))
            {
                GameLocation? discLoc = Game1.getLocationFromName(joiningFarmer.disconnectLocation.Value);
                if (discLoc != null && !mp.isAlwaysActiveLocation(discLoc))
                    SendLocation(id, discLoc, forceCurrent: true);
            }
            else if (!string.IsNullOrEmpty(joiningFarmer.lastSleepLocation.Value))
            {
                GameLocation? sleepLoc = Game1.getLocationFromName(joiningFarmer.lastSleepLocation.Value);
                if (sleepLoc != null && Game1.isLocationAccessible(sleepLoc.Name) && !mp.isAlwaysActiveLocation(sleepLoc))
                    SendLocation(id, sleepLoc, forceCurrent: true);
            }

            // 4. Send ServerIntroduction (Message 1) + existing online players' introductions (Message 2).
            sendServerIntroduction(id);

            if (wasServerIdle)
                SimulationLoop.NotifyFirstPlayerJoined();

            Log.Info("Join", $"Approved farmhand '{joiningFarmer.Name}' ({id}) at home='{joiningFarmer.homeLocation.Value}' (active={_peersByFarmer.Count}).");
        }

        private void ProcessAuthenticatedClientMessage(IncomingMessage message)
        {
            Multiplayer mp = GameInternals.Multiplayer;

            switch (message.MessageType)
            {
                case MessageIds.WarpFarmer:
                    HandleClientWarp(message);
                    break;

                case MessageIds.PlayerIntroduction:
                    // Re-introduction update from an already-authenticated player:
                    // GameServer.cs:718 reads the leading userId string before delegating.
                    if (message.Reader.BaseStream.Position < message.Reader.BaseStream.Length)
                    {
                        mp.processIncomingMessage(message);
                    }
                    break;

                case MessageIds.ChatMessage:
                    HandleChatMessage(message, mp);
                    break;

                case MessageIds.DedicatedServerSync:
                    HandleDedicatedServerSync(message, mp);
                    break;

                case MessageIds.Disconnecting:
                    if (_peersByFarmer.TryGetValue(message.FarmerID, out NetConnection? conn))
                        HandlePeerDisconnected(conn, "client disconnect packet");
                    return; // HandlePeerDisconnected already broadcasts Message 19 to peers.

                default:
                    mp.processIncomingMessage(message);
                    break;
            }

            // Keep host progression flags synced from active farmhands.
            // IMPORTANT: NEVER assign the live `src` Farmer into `netWorldState.farmhandData[id]`!
            // Doing so re-parents `src.NetFields.Root` from `NetFarmerRoot` to `Game1.netWorldState`,
            // stamping `ChangeVersion` with `netWorldState.Clock` ticks and causing `IsPriorityOver`
            // to reject client `FarmerDelta` (Message 0) position/inventory updates!
            Farmer? src = message.SourceFarmer;
            if (src != null && src.UniqueMultiplayerID != 0 && src.UniqueMultiplayerID != Game1.player.UniqueMultiplayerID)
            {
                HeadlessDungeonManager.SyncSkullKeyToHost(src);
            }

            if (mp.isClientBroadcastType(message.MessageType))
            {
                if (message.MessageType == MessageIds.LocationDelta || message.MessageType == MessageIds.LocationSprites)
                {
                    RebroadcastLocationScopedMessage(message, mp);
                }
                else
                {
                    RebroadcastClientMessage(message, Multiplayer.AllPlayers);
                }
            }
        }

        private void HandleClientWarp(IncomingMessage message)
        {
            short x = message.Reader.ReadInt16();
            short y = message.Reader.ReadInt16();
            string name = message.Reader.ReadString();
            byte flags = message.Reader.ReadByte();

            bool isStructure = (flags & 1) != 0;
            bool warpingForForcedRemoteEvent = (flags & 2) != 0;
            bool needsLocationInfo = (flags & 4) != 0;
            int facingDirection = (flags & 0x10) != 0 ? 1
                : (flags & 0x20) != 0 ? 2
                : (flags & 0x40) != 0 ? 3
                : 0;

            Farmer? farmer = message.SourceFarmer;
            if (farmer == null)
                return;

            // Prepare dynamic dungeons (VolcanoDungeon CPU pixel generation & Skull Key sync)
            // before RequireLocation instantiates or resolves the target location.
            HeadlessDungeonManager.EnsureDynamicLocationReady(name, farmer);

            // Update server-side farmer location & position for BOTH needsLocationInfo=true AND false!
            // When warping back to an AlwaysActive location (e.g. Town -> Farm, or Cabin <-> Farm),
            // clients send needsLocationInfo=false; updating currentLocation here keeps server-side
            // location.farmers accurate for debris magnet targeting, monster AI, and sleep tracking!
            GameLocation location = Game1.RequireLocation(name, isStructure);
            if (Game1.IsMasterGame)
                location.hostSetup();

            farmer.currentLocation = location;
            int spriteHeight = farmer.Sprite?.getHeight() ?? 32;
            farmer.Position = new Vector2(x * 64f, y * 64f - (spriteHeight - 32) + 16f);
            farmer.faceDirection(facingDirection);
            farmer.NetFields.MarkClean();
            farmer.position.Field.ResetNewestReceivedChangeVersion();
            farmer.position.moving.ResetNewestReceivedChangeVersion();

            if (needsLocationInfo)
            {
                SendLocation(farmer.UniqueMultiplayerID, location, forceCurrent: false);
            }

            // Forward warp to DedicatedServer so host-precondition story events (Community Center,
            // Marnie pet event, Demetrius cave choice, Willy rod, Mines sword) trigger for clients!
            GameInternals.InvokeHandleFarmerWarp(
                Game1.dedicatedServer,
                new DedicatedServer.FarmerWarp(
                    farmer,
                    x,
                    y,
                    name,
                    isStructure,
                    facingDirection,
                    warpingForForcedRemoteEvent));
        }

        private void HandleDedicatedServerSync(IncomingMessage message, Multiplayer mp)
        {
            long startPos = message.Reader.BaseStream.Position;
            string senderName = message.SourceFarmer?.Name ?? message.FarmerID.ToString();
            try
            {
                byte syncKind = message.Reader.ReadByte();
                if (syncKind == 0)
                {
                    string locName = message.Reader.ReadString();
                    _ = message.Reader.ReadByte();
                    string eventId = message.Reader.ReadString();
                    Log.Info("Event", $"Farmhand '{senderName}' completed host event '{eventId}' in '{locName}'.");
                }
                else if (syncKind == 1)
                {
                    string action = message.Reader.ReadString();
                    Log.Info("Event", $"Farmhand '{senderName}' requested host action '{action}'.");
                }
            }
            catch { }
            finally
            {
                message.Reader.BaseStream.Position = startPos;
            }

            mp.processIncomingMessage(message);
        }

        private void HandleChatMessage(IncomingMessage message, Multiplayer mp)
        {
            long startPos = message.Reader.BaseStream.Position;
            long recipient = message.Reader.ReadInt64();
            var lang = message.Reader.ReadEnum<LocalizedContentManager.LanguageCode>();
            string chatText = message.Reader.ReadString();
            message.Reader.BaseStream.Position = startPos;

            string senderName = message.SourceFarmer?.Name ?? message.FarmerID.ToString();
            if (recipient == Multiplayer.AllPlayers)
            {
                Log.Info("Chat", $"<{senderName}> {chatText}");
                mp.processIncomingMessage(message);
            }
            else
            {
                Log.Info("Chat", $"[Whisper -> {recipient}] <{senderName}> {chatText}");
                if (recipient == Game1.player.UniqueMultiplayerID)
                    mp.processIncomingMessage(message);
            }

            RebroadcastClientMessage(message, recipient);
        }

        private void RebroadcastLocationScopedMessage(IncomingMessage message, Multiplayer mp)
        {
            GameLocation? targetLoc = null;
            try
            {
                if (message.Data is { Length: > 2 })
                {
                    using var ms = new MemoryStream(message.Data, writable: false);
                    using var br = new BinaryReader(ms);
                    bool isStructure = br.ReadByte() != 0;
                    string locName = br.ReadString();
                    targetLoc = Game1.getLocationFromName(locName, isStructure);
                }
            }
            catch { }

            if (targetLoc == null || mp.isAlwaysActiveLocation(targetLoc))
            {
                RebroadcastClientMessage(message, Multiplayer.AllPlayers);
                return;
            }

            var outMsg = new OutgoingMessage(message);
            foreach (Farmer peer in targetLoc.farmers)
            {
                if (peer.UniqueMultiplayerID == message.FarmerID || peer.UniqueMultiplayerID == Game1.player.UniqueMultiplayerID)
                    continue;
                if (_peersByFarmer.TryGetValue(peer.UniqueMultiplayerID, out NetConnection? conn) &&
                    conn.Status == NetConnectionStatus.Connected)
                {
                    SendRaw(conn, outMsg);
                }
            }

            foreach (Building building in targetLoc.buildings)
            {
                GameLocation? indoors = building.GetIndoors();
                if (indoors == null)
                    continue;
                foreach (Farmer peer in indoors.farmers)
                {
                    if (peer.UniqueMultiplayerID == message.FarmerID || peer.UniqueMultiplayerID == Game1.player.UniqueMultiplayerID)
                        continue;
                    if (_peersByFarmer.TryGetValue(peer.UniqueMultiplayerID, out NetConnection? conn) &&
                        conn.Status == NetConnectionStatus.Connected)
                    {
                        SendRaw(conn, outMsg);
                    }
                }
            }
        }

        private void RebroadcastClientMessage(IncomingMessage message, long recipientPeerId)
        {
            var outMsg = new OutgoingMessage(message);
            foreach (var kvp in _peersByFarmer)
            {
                long peerId = kvp.Key;
                NetConnection conn = kvp.Value;
                if (peerId == message.FarmerID || conn.Status != NetConnectionStatus.Connected)
                    continue;

                if (recipientPeerId == Multiplayer.AllPlayers || peerId == recipientPeerId)
                    SendRaw(conn, outMsg);
            }
        }

        private void HandlePeerDisconnected(NetConnection conn, string reason)
        {
            if (!_farmersByPeer.TryGetValue(conn, out long farmerId))
                return;

            _farmersByPeer.Remove(conn);
            _peersByFarmer.Remove(farmerId);
            SmapiBridge.OnPeerDisconnected(conn, farmerId);

            Game1.otherFarmers.TryGetValue(farmerId, out Farmer? disconnectedFarmer);

            // Delegate to canonical Multiplayer.playerDisconnected(farmerId) so:
            // 1. Mounted horses are cleanly dismounted on the map instead of vanishing;
            // 2. farmer.handleDisconnect() records disconnectDay / disconnectLocation / disconnectPosition;
            // 3. saveFarmhand() snapshots the farmhand into netWorldState.farmhandData;
            // 4. disconnectingFarmers queues root.Disconnect(id) on the next UpdateEarly to release held NetMutexes!
            try
            {
                GameInternals.Multiplayer.playerDisconnected(farmerId);
            }
            catch (Exception ex)
            {
                Log.Warn("Net", $"playerDisconnected({farmerId}) threw: {ex.Message}");
            }

            if (disconnectedFarmer != null)
            {
                var discMsg = new OutgoingMessage(MessageIds.Disconnecting, disconnectedFarmer);
                foreach (var kvp in _peersByFarmer)
                {
                    if (kvp.Key != farmerId && kvp.Value.Status == NetConnectionStatus.Connected)
                        SendRaw(kvp.Value, discMsg);
                }
            }

            Log.Info("Net", $"Player '{disconnectedFarmer?.Name ?? "?"}' ({farmerId}) disconnected ({reason}). Active={_peersByFarmer.Count}.");
            if (_peersByFarmer.Count == 0)
                SimulationLoop.NotifyLastPlayerLeft();
        }

        public void ResyncAlwaysActiveLocationsToAllPeers(string reason)
        {
            if (_peersByFarmer.Count == 0)
                return;

            Multiplayer mp = GameInternals.Multiplayer;
            foreach (long peerId in _peersByFarmer.Keys.ToList())
            {
                foreach (GameLocation loc in Game1.locations)
                {
                    if (mp.isAlwaysActiveLocation(loc))
                        SendLocation(peerId, loc, forceCurrent: false);
                }
            }
            Log.Info("Resync", $"Re-sent canonical AlwaysActive locations to {_peersByFarmer.Count} peer(s) ({reason}).");
        }

        private void SendLocation(long peerId, GameLocation location, bool forceCurrent)
        {
            Multiplayer mp = GameInternals.Multiplayer;
            // Always resolve the canonical root (for a Cabin inside Farm, location.Root is Farm.Root;
            // callers should pass top-level locations so Farm is sent once cleanly).
            NetRoot<GameLocation>? root = mp.locationRoot(location);
            if (root == null)
                return;

            byte[] bytes = WriteRootFullBytes(root, peerId);
            sendMessage(peerId, MessageIds.LocationIntroduction, Game1.serverHost.Value, forceCurrent, bytes);
        }

        private void SendRaw(NetConnection conn, OutgoingMessage message)
        {
            NetOutgoingMessage lidgrenMsg = _netServer.CreateMessage();
            MockLidgrenMessageUtils.WriteMessage(message, lidgrenMsg);
            _netServer.SendMessage(lidgrenMsg, conn, NetDeliveryMethod.ReliableOrdered);
        }

        private static byte[] WriteRootFullBytes<T>(NetRoot<T> root, long peer)
            where T : class, INetObject<INetSerializable>
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            root.CreateConnectionPacket(writer, peer);
            return stream.ToArray();
        }

        /// <summary>
        /// Ensures a farmhand points to a valid <see cref="Cabin"/> that either already belongs to them
        /// or is unclaimed, without adopting a temporary sleeping cabin as their permanent home.
        /// </summary>
        private static bool EnsureValidCabinAssignment(Farmer farmer)
        {
            if (farmer.IsMainPlayer)
                return true;

            string currentHome = farmer.homeLocation.Value ?? "";
            if (!string.IsNullOrEmpty(currentHome) &&
                Game1.getLocationFromName(currentHome) is Cabin existingCabin &&
                (existingCabin.owner == null ||
                 existingCabin.OwnerId == farmer.UniqueMultiplayerID ||
                 existingCabin.owner.isUnclaimedFarmhand))
            {
                if (existingCabin.OwnerId != farmer.UniqueMultiplayerID)
                    existingCabin.AssignFarmhand(farmer);

                EnsureCabinHasBed(existingCabin);
                SanitizeAuxLocations(farmer, existingCabin);
                return true;
            }

            // Fallback: pick first cabin with no claimed owner
            Farm? farm = Game1.getFarm();
            if (farm != null)
            {
                foreach (Building b in farm.buildings)
                {
                    if (b.GetIndoors() is not Cabin candidate)
                        continue;

                    if (!candidate.CanAssignTo(farmer))
                        continue;

                    candidate.AssignFarmhand(farmer);
                    EnsureCabinHasBed(candidate);
                    SanitizeAuxLocations(farmer, candidate);
                    return true;
                }
            }

            return false;
        }

        private static void EnsureCabinHasBed(Cabin cabin)
        {
            if (cabin.GetPlayerBed() == null)
                cabin.furniture.Add(new BedFurniture(BedFurniture.DEFAULT_BED_INDEX, new Vector2(9f, 8f)));
        }

        private static void SanitizeAuxLocations(Farmer farmer, Cabin homeCabin)
        {
            if (string.IsNullOrEmpty(farmer.lastSleepLocation.Value) ||
                Game1.getLocationFromName(farmer.lastSleepLocation.Value) == null)
            {
                farmer.lastSleepLocation.Value = homeCabin.NameOrUniqueName;
                farmer.lastSleepPoint.Value = homeCabin.GetPlayerBedSpot();
            }

            if (!string.IsNullOrEmpty(farmer.disconnectLocation.Value) &&
                Game1.getLocationFromName(farmer.disconnectLocation.Value) == null)
            {
                farmer.disconnectLocation.Value = "";
            }
        }
    }
}
