#pragma warning disable SYSLIB0050

using System;
using System.IO;
using StardewValley.Network;

namespace HeadlessServer
{
    /// <summary>Well-known Stardew Valley 1.6.15 multiplayer message IDs.</summary>
    public static class MessageIds
    {
        public const byte FarmerDelta = 0;
        public const byte ServerIntroduction = 1;
        public const byte PlayerIntroduction = 2;
        public const byte LocationIntroduction = 3;
        public const byte ForceEvent = 4;
        public const byte WarpFarmer = 5;
        public const byte LocationDelta = 6;
        public const byte LocationSprites = 7;
        public const byte CharacterWarp = 8;
        public const byte AvailableFarmhands = 9;
        public const byte ChatMessage = 10;
        public const byte ConnectionMessage = 11;
        public const byte WorldDelta = 12;
        public const byte TeamDelta = 13;
        public const byte NewDaySync = 14;
        public const byte ChatInfoMessage = 15;
        public const byte UserNameUpdate = 16;
        public const byte ServerToClientsMessage = 18;
        public const byte Disconnecting = 19;
        public const byte GlobalMessage = 21;
        public const byte ForceKick = 23;
        public const byte PassoutRequest = 28;
        public const byte Passout = 29;
        public const byte StartNewDaySync = 30;
        public const byte ReadySync = 31;
        public const byte ChestHitSync = 32;
        public const byte DedicatedServerSync = 33;
    }

    public static class ProtocolDiagnostics
    {
        public static string DescribeOutgoing(OutgoingMessage message)
        {
            try
            {
                if (message.MessageType == MessageIds.NewDaySync && message.Data.Count >= 2)
                    return $"type=14(NewDaySync) kind={message.Data[0]} name={message.Data[1]}";
                if (message.MessageType == MessageIds.ReadySync && message.Data.Count >= 2)
                    return $"type=31(ReadySync) check={message.Data[0]} kind={message.Data[1]}";
                return $"type={message.MessageType}";
            }
            catch (Exception ex)
            {
                return $"type={message.MessageType} err={ex.Message}";
            }
        }

        public static string DescribeIncoming(IncomingMessage message)
        {
            try
            {
                using var stream = new MemoryStream(message.Data, writable: false);
                using var reader = new BinaryReader(stream);
                if (message.MessageType == MessageIds.NewDaySync)
                    return $"type=14(NewDaySync) kind={reader.ReadByte()} name={reader.ReadString()}";
                if (message.MessageType == MessageIds.ReadySync)
                    return $"type=31(ReadySync) check={reader.ReadString()} kind={reader.ReadByte()}";
                return $"type={message.MessageType}";
            }
            catch (Exception ex)
            {
                return $"type={message.MessageType} err={ex.Message}";
            }
        }
    }
}
