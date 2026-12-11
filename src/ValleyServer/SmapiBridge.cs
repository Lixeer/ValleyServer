#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using Lidgren.Network;
using StardewValley;
using StardewValley.Network;

namespace HeadlessServer
{
    /// <summary>
    /// Implements SMAPI 4.x's multiplayer wire protocol (<see cref="ModContextType"/> = 255 and
    /// <see cref="ModMessageType"/> = 254) without requiring SMAPI on the dedicated server.
    /// Advertises the server host with virtual mod identity <c>vls.core</c> so SMAPI clients
    /// recognize the host as SMAPI-compatible and deliver server messages via
    /// <c>Helper.Events.Multiplayer.ModMessageReceived</c>.
    /// </summary>
    internal static class SmapiBridge
    {
        public const string ServerModId = "vls.core";
        public const string ServerModName = "ValleyServer Core";
        public const string ServerModVersion = "1.0.0";
        public const string AdvertisedSmapiVersion = "4.0.0";

        public const byte ModMessageType = 254;
        public const byte ModContextType = 255;

        public sealed record SmapiPeerContext(
            string? ApiVersion,
            string? GameVersion,
            string? Platform,
            string[] ModIds,
            string RawJson);

        public sealed record ServerMessagePayload(
            string Text,
            DateTime SentAtUtc);

        private sealed class HostContextDto
        {
            public bool IsHost { get; init; }
            public string Platform { get; init; } = "Windows";
            public string GameVersion { get; init; } = "1.6.15";
            public string ApiVersion { get; init; } = AdvertisedSmapiVersion;
            public HostModDto[] Mods { get; init; } = Array.Empty<HostModDto>();
        }

        private sealed class HostModDto
        {
            public string ID { get; init; } = "";
            public string Name { get; init; } = "";
            public string Version { get; init; } = "1.0.0";
        }

        private sealed class OutboundModMessageDto
        {
            public long FromPlayerId { get; init; }
            public string FromModId { get; init; } = ServerModId;
            public long[]? ToPlayerIds { get; init; }
            public string[]? ToModIds { get; init; }
            public string Type { get; init; } = "";
            public object Data { get; init; } = "";
        }

        private static readonly JsonSerializerOptions WireJsonOptions = new()
        {
            WriteIndented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static readonly Dictionary<NetConnection, SmapiPeerContext> PendingLobbyContexts = new();
        private static readonly Dictionary<long, SmapiPeerContext> ActivePeerContexts = new();

        public static bool HasSmapi(long farmerId) => ActivePeerContexts.ContainsKey(farmerId);

        public static bool TryGetPeerContext(long farmerId, out SmapiPeerContext? context) =>
            ActivePeerContexts.TryGetValue(farmerId, out context);

        public static IReadOnlyDictionary<long, SmapiPeerContext> GetActivePeers() => ActivePeerContexts;

        public static string BuildHostContextJson()
        {
            string platform = OperatingSystem.IsLinux() ? "Linux"
                : OperatingSystem.IsMacOS() ? "Mac"
                : "Windows";

            var dto = new HostContextDto
            {
                IsHost = true,
                Platform = platform,
                GameVersion = string.IsNullOrWhiteSpace(Game1.version) ? "1.6.15" : Game1.version,
                ApiVersion = AdvertisedSmapiVersion,
                Mods = new[]
                {
                    new HostModDto
                    {
                        ID = ServerModId,
                        Name = ServerModName,
                        Version = ServerModVersion
                    }
                }
            };

            return JsonSerializer.Serialize(dto, WireJsonOptions);
        }

        /// <summary>
        /// Handles SMAPI's <c>MessageType.ModContext</c> (255) sent by a SMAPI client right before
        /// <c>PlayerIntroduction</c> (2), records the client's SMAPI metadata, and replies with
        /// ValleyServer's host context (<c>vls.core</c>).
        /// </summary>
        public static void HandleIncomingModContext(
            NetConnection sender,
            IncomingMessage message,
            long? authenticatedFarmerId,
            Action<OutgoingMessage> sendToSender)
        {
            string rawJson;
            try
            {
                rawJson = message.Reader.ReadString();
            }
            catch (Exception ex)
            {
                Log.Warn("SMAPI", $"Failed to read ModContext payload from {sender.RemoteEndPoint}: {ex.Message}");
                return;
            }

            SmapiPeerContext? parsed = ParsePeerContext(rawJson);
            if (parsed == null)
                return;

            if (authenticatedFarmerId.HasValue && authenticatedFarmerId.Value != 0)
            {
                ActivePeerContexts[authenticatedFarmerId.Value] = parsed;
                PendingLobbyContexts.Remove(sender);
            }
            else
            {
                PendingLobbyContexts[sender] = parsed;
            }

            // Reply immediately with ValleyServer's host ModContext (255) BEFORE ServerIntroduction (1)
            // so the SMAPI client registers HostPeer.HasSmapi = true and sees mod 'vls.core'.
            var hostContextMsg = new OutgoingMessage(ModContextType, Game1.player, BuildHostContextJson());
            sendToSender(hostContextMsg);

            Log.Info("SMAPI", $"Received SMAPI {parsed.ApiVersion} context from {sender.RemoteEndPoint} ({parsed.ModIds.Length} mod(s)); replied with host identity '{ServerModId}'.");
        }

        /// <summary>
        /// Promotes any pre-auth lobby SMAPI context to the newly authenticated farmer ID and
        /// exchanges contexts with other online SMAPI peers.
        /// </summary>
        public static void OnPeerAuthenticated(
            NetConnection sender,
            long farmerId,
            string farmerName,
            Action<OutgoingMessage> sendToSender,
            Action<long, OutgoingMessage> sendToFarmer)
        {
            if (PendingLobbyContexts.Remove(sender, out SmapiPeerContext? ctx))
            {
                ActivePeerContexts[farmerId] = ctx;

                // Share other online SMAPI peers' contexts with the newly joined SMAPI client,
                // and forward this client's context to other online SMAPI clients.
                foreach (var kvp in ActivePeerContexts)
                {
                    long otherId = kvp.Key;
                    if (otherId == farmerId)
                        continue;

                    if (Game1.otherFarmers.TryGetValue(otherId, out Farmer? otherFarmer) && otherFarmer != null)
                        sendToSender(new OutgoingMessage(ModContextType, otherFarmer, kvp.Value.RawJson));

                    if (Game1.otherFarmers.TryGetValue(farmerId, out Farmer? newFarmer) && newFarmer != null)
                        sendToFarmer(otherId, new OutgoingMessage(ModContextType, newFarmer, ctx.RawJson));
                }

                Log.Info("SMAPI", $"Bound SMAPI {ctx.ApiVersion} session to '{farmerName}' ({farmerId}), {ctx.ModIds.Length} mod(s).");
            }
        }

        /// <summary>
        /// Handles an incoming SMAPI <c>MessageType.ModMessage</c> (254) from a connected SMAPI client.
        /// Logs messages addressed to <c>vls.core</c> and forwards peer-targeted messages to other SMAPI clients.
        /// </summary>
        public static void HandleIncomingModMessage(
            IncomingMessage message,
            Action<long, OutgoingMessage> sendToFarmer)
        {
            string rawJson;
            try
            {
                rawJson = message.Reader.ReadString();
            }
            catch (Exception ex)
            {
                Log.Warn("SMAPI", $"Failed to read ModMessage from farmer {message.FarmerID}: {ex.Message}");
                return;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(rawJson);
                JsonElement root = doc.RootElement;

                string fromModId = TryGetString(root, "FromModId") ?? "(unknown)";
                string msgType = TryGetString(root, "Type") ?? "(unknown)";
                long fromPlayerId = TryGetInt64(root, "FromPlayerId") ?? message.FarmerID;
                string[]? toModIds = TryGetStringArray(root, "ToModIds");
                long[]? toPlayerIds = TryGetInt64Array(root, "ToPlayerIds");

                bool targetsServerHost = toPlayerIds == null || toPlayerIds.Contains(Game1.player.UniqueMultiplayerID);
                bool targetsServerMod = toModIds == null || toModIds.Any(id => string.Equals(id, ServerModId, StringComparison.OrdinalIgnoreCase));
                if (targetsServerHost && targetsServerMod)
                {
                    string dataPreview = root.TryGetProperty("Data", out JsonElement dataEl) ? dataEl.GetRawText() : "null";
                    Log.Info("SMAPI", $"Received ModMessage from '{fromModId}' (player {fromPlayerId}, type='{msgType}'): {dataPreview}");
                }

                // Forward to other SMAPI peers if targeted (matching SMultiplayer host routing).
                IEnumerable<long> targetPeers = toPlayerIds != null
                    ? toPlayerIds.Where(id => id != Game1.player.UniqueMultiplayerID && id != fromPlayerId && ActivePeerContexts.ContainsKey(id))
                    : ActivePeerContexts.Keys.Where(id => id != fromPlayerId);

                foreach (long peerId in targetPeers)
                {
                    if (!Game1.otherFarmers.TryGetValue(peerId, out Farmer? targetFarmer) || targetFarmer == null)
                        continue;

                    object dataObj = root.TryGetProperty("Data", out JsonElement dataEl)
                        ? JsonSerializer.Deserialize<JsonElement>(dataEl.GetRawText())
                        : "";

                    var forwarded = new OutboundModMessageDto
                    {
                        FromPlayerId = fromPlayerId,
                        FromModId = fromModId,
                        ToPlayerIds = new[] { peerId },
                        ToModIds = toModIds,
                        Type = msgType,
                        Data = dataObj
                    };
                    string forwardedJson = JsonSerializer.Serialize(forwarded, WireJsonOptions);
                    sendToFarmer(peerId, new OutgoingMessage(ModMessageType, targetFarmer, forwardedJson));
                }
            }
            catch (Exception ex)
            {
                Log.Warn("SMAPI", $"Malformed ModMessage JSON from farmer {message.FarmerID}: {ex.Message}");
            }
        }

        /// <summary>
        /// Broadcasts or sends a SMAPI-compatible <c>ModMessage</c> (254) from <c>vls.core</c>
        /// to connected SMAPI clients. Vanilla (non-SMAPI) clients are safely skipped.
        /// </summary>
        public static List<string> SendModMessage(
            HeadlessGameServer gameServer,
            string messageType,
            object data,
            string[]? toModIds = null,
            IReadOnlyCollection<long>? toPlayerIds = null)
        {
            var deliveredNames = new List<string>();
            long hostId = Game1.player?.UniqueMultiplayerID ?? 99999999L;

            IEnumerable<long> candidateIds = toPlayerIds != null
                ? toPlayerIds.Where(ActivePeerContexts.ContainsKey)
                : ActivePeerContexts.Keys;

            foreach (long peerId in candidateIds.ToList())
            {
                if (!Game1.otherFarmers.TryGetValue(peerId, out Farmer? farmer) || farmer == null)
                    continue;

                var payload = new OutboundModMessageDto
                {
                    FromPlayerId = hostId,
                    FromModId = ServerModId,
                    ToPlayerIds = new[] { peerId },
                    ToModIds = toModIds,
                    Type = messageType,
                    Data = data
                };

                string json = JsonSerializer.Serialize(payload, WireJsonOptions);
                // Matches SMAPI SMultiplayer.cs: OutgoingMessage((byte)MessageType.ModMessage, peer.PlayerID, json)
                var outMsg = new OutgoingMessage(ModMessageType, farmer, json);
                gameServer.sendMessage(peerId, outMsg);
                deliveredNames.Add(string.IsNullOrWhiteSpace(farmer.Name) ? peerId.ToString() : farmer.Name);
            }

            return deliveredNames;
        }

        public static void OnLobbyDisconnected(NetConnection conn)
        {
            PendingLobbyContexts.Remove(conn);
        }

        public static void OnPeerDisconnected(NetConnection conn, long farmerId)
        {
            PendingLobbyContexts.Remove(conn);
            ActivePeerContexts.Remove(farmerId);
        }

        public static void Clear()
        {
            PendingLobbyContexts.Clear();
            ActivePeerContexts.Clear();
        }

        private static SmapiPeerContext? ParsePeerContext(string rawJson)
        {
            if (string.IsNullOrWhiteSpace(rawJson) || rawJson.Trim() == "{}")
                return null;

            try
            {
                using JsonDocument doc = JsonDocument.Parse(rawJson);
                JsonElement root = doc.RootElement;
                string? apiVer = TryGetString(root, "ApiVersion");
                if (string.IsNullOrWhiteSpace(apiVer))
                    return null;

                string? gameVer = TryGetString(root, "GameVersion");
                string? platform = TryGetString(root, "Platform");

                var modIds = new List<string>();
                if (TryGetPropertyCaseInsensitive(root, "Mods", out JsonElement modsEl) && modsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in modsEl.EnumerateArray())
                    {
                        string? id = TryGetString(item, "ID");
                        if (!string.IsNullOrWhiteSpace(id))
                            modIds.Add(id);
                    }
                }

                return new SmapiPeerContext(apiVer, gameVer, platform, modIds.ToArray(), rawJson);
            }
            catch (Exception ex)
            {
                Log.Warn("SMAPI", $"Failed to parse SMAPI ModContext JSON: {ex.Message}");
                return null;
            }
        }

        private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object)
            {
                if (obj.TryGetProperty(name, out value))
                    return true;
                foreach (JsonProperty prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }
            value = default;
            return false;
        }

        private static string? TryGetString(JsonElement obj, string name)
        {
            if (!TryGetPropertyCaseInsensitive(obj, name, out JsonElement el))
                return null;
            return el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
        }

        private static long? TryGetInt64(JsonElement obj, string name)
        {
            if (TryGetPropertyCaseInsensitive(obj, name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v))
                return v;
            return null;
        }

        private static string[]? TryGetStringArray(JsonElement obj, string name)
        {
            if (!TryGetPropertyCaseInsensitive(obj, name, out JsonElement el) || el.ValueKind != JsonValueKind.Array)
                return null;
            return el.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()!)
                .ToArray();
        }

        private static long[]? TryGetInt64Array(JsonElement obj, string name)
        {
            if (!TryGetPropertyCaseInsensitive(obj, name, out JsonElement el) || el.ValueKind != JsonValueKind.Array)
                return null;
            var list = new List<long>();
            foreach (JsonElement x in el.EnumerateArray())
            {
                if (x.ValueKind == JsonValueKind.Number && x.TryGetInt64(out long v))
                    list.Add(v);
            }
            return list.ToArray();
        }
    }
}
