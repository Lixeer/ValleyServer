#pragma warning disable SYSLIB0050

using System;
using System.Threading;

namespace HeadlessServer
{
    partial class Program
    {
        private static readonly CancellationTokenSource ShutdownRequest = new CancellationTokenSource();
        private static volatile bool _gracefulShutdownRequested;
        private static string _gracefulShutdownReason = "";

        internal static void RequestGracefulShutdown(string reason)
        {
            if (_gracefulShutdownRequested)
                return;

            _gracefulShutdownRequested = true;
            _gracefulShutdownReason = reason;
            Console.WriteLine($"[Shutdown] Requested by {reason}.");

            try
            {
                ShutdownRequest.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private static void PerformGracefulShutdown(HeadlessGameServer gameServer)
        {
            Console.WriteLine($"[Shutdown] Shutting down gracefully ({_gracefulShutdownReason})...");

            try
            {
                if (!SaveManager.WriteWorldSave())
                    Console.WriteLine("[Shutdown][ERROR] World save failed during shutdown!");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Shutdown][ERROR] Exception while saving world: {ex}");
            }

            gameServer.stopServer();
            Console.WriteLine("[Shutdown] Done.");
        }
    }
}
