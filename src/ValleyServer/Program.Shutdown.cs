#pragma warning disable SYSLIB0050

using System;
using System.Threading;

namespace HeadlessServer
{
    partial class Program
    {
        private static readonly CancellationTokenSource ShutdownRequest = new CancellationTokenSource();
        private static volatile bool _gracefulShutdownRequested;
        private static volatile bool _skipSaveOnShutdown;
        private static string _gracefulShutdownReason = "";

        internal static void RequestGracefulShutdown(string reason, bool skipSave = false)
        {
            if (_gracefulShutdownRequested)
                return;

            _gracefulShutdownRequested = true;
            _skipSaveOnShutdown = skipSave;
            _gracefulShutdownReason = reason;
            Log.Info("Shutdown", $"Requested by {reason}.");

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
            Terminal.HidePrompt();
            Log.Info("Shutdown", $"Shutting down gracefully ({_gracefulShutdownReason})...");

            if (_skipSaveOnShutdown)
            {
                Log.Info("Shutdown", "Skipping world save on shutdown as requested (e.g. backup restore).");
            }
            else
            {
                try
                {
                    if (!SaveManager.WriteWorldSave())
                    {
                        Log.Error("Shutdown", "World save failed during shutdown!");
                    }
                    else if (ServerConfig.Current.Backup.Enabled && ServerConfig.Current.Backup.AutoBackupOnShutdown)
                    {
                        BackupManager.CreateBackupFromDisk(SaveManager.CurrentSaveFolderName, "shutdown");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Shutdown", $"Exception while saving world", ex);
                }
            }

            gameServer.stopServer();
            Log.Info("Shutdown", "Done. Goodbye!");
        }
    }
}
