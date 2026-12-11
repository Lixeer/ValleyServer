using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace SMAPI_to_ValleyServer;

public sealed record ServerMessagePayload(string Text, DateTime SentAtUtc);

public class ModEntry : Mod
{
    private const string ServerModId = "vls.core";
    private const string ServerMessageType = "ServerMessage";

    public override void Entry(IModHelper helper)
    {
        this.Monitor.Log("SMAPI-to-ValleyServer loaded; listening for messages from 'vls.core'.", LogLevel.Info);

        helper.Events.Multiplayer.PeerContextReceived += this.OnPeerContextReceived;
        helper.Events.Multiplayer.ModMessageReceived += this.OnModMessageReceived;
    }

    private void OnPeerContextReceived(object? sender, PeerContextReceivedEventArgs e)
    {
        if (!e.Peer.IsHost)
            return;

        IMultiplayerPeerMod? serverCore = e.Peer.GetMod(ServerModId);
        if (serverCore != null)
        {
            this.Monitor.Log(
                $"Connected to ValleyServer host (PlayerID={e.Peer.PlayerID}, Mod={serverCore.ID} v{serverCore.Version}).",
                LogLevel.Info);
        }
    }

    private void OnModMessageReceived(object? sender, ModMessageReceivedEventArgs e)
    {
        if (!string.Equals(e.FromModID, ServerModId, StringComparison.OrdinalIgnoreCase))
            return;

        if (string.Equals(e.Type, ServerMessageType, StringComparison.OrdinalIgnoreCase))
        {
            ServerMessagePayload? payload = e.ReadAs<ServerMessagePayload>();
            string text = payload?.Text ?? "(empty)";
            this.Monitor.Log($"[vls.core] {text}", LogLevel.Info);

            Game1.activeClickableMenu = new ServerMessageMenu(text);
            Game1.playSound("bigSelect");
            return;
        }

        object? raw = e.ReadAs<object>();
        this.Monitor.Log($"[vls.core:{e.Type}] {raw}", LogLevel.Info);
    }
}
