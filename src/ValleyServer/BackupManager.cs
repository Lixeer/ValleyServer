#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using StardewValley;

namespace HeadlessServer
{
    /// <summary>
    /// Manages compressed rolling world backups (<c>backups/&lt;WorldFolder&gt;/*.zip</c>)
    /// with atomic archive writes, automatic retention pruning, and safe restore with pre-restore snapshotting.
    /// </summary>
    internal static class BackupManager
    {
        public sealed record BackupEntry(
            int Index,
            string FileName,
            string FullPath,
            long SizeBytes,
            DateTime CreatedLocal);

        /// <summary>
        /// Creates a compressed backup zip of the on-disk save folder for <paramref name="worldFolder"/>.
        /// Assumes <see cref="SaveManager.WriteWorldSave"/> has already written the save files.
        /// </summary>
        public static bool CreateBackupFromDisk(
            string worldFolder,
            string reason,
            out string? archivePath,
            out string? error)
        {
            archivePath = null;
            error = null;

            if (string.IsNullOrWhiteSpace(worldFolder))
            {
                error = "World folder name is empty.";
                return false;
            }

            var sw = Stopwatch.StartNew();
            string savesRoot = ServerConfig.Current.Paths.ResolveSavesRoot();
            string sourceDir = Path.Combine(savesRoot, worldFolder);
            string mainSaveFile = Path.Combine(sourceDir, worldFolder);
            string saveInfoFile = Path.Combine(sourceDir, "SaveGameInfo");

            if (!Directory.Exists(sourceDir) || !File.Exists(mainSaveFile))
            {
                error = $"Save folder '{sourceDir}' does not contain '{worldFolder}'.";
                return false;
            }

            string backupsRoot = ServerConfig.Current.Backup.ResolveBackupsRoot();
            string worldBackupDir = Path.Combine(backupsRoot, worldFolder);
            string safeReason = SanitizeTag(reason);
            string gameDate = FormatGameDateTag();
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

            string baseName = $"{worldFolder}_{gameDate}_{stamp}_{safeReason}";
            string finalZip = Path.Combine(worldBackupDir, baseName + ".zip");
            int suffix = 1;
            while (File.Exists(finalZip))
            {
                finalZip = Path.Combine(worldBackupDir, $"{baseName}_{suffix++}.zip");
            }
            string tempZip = finalZip + ".tmp";

            try
            {
                Directory.CreateDirectory(worldBackupDir);

                using (var fs = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Encoding.UTF8))
                {
                    AddFileToZip(zip, mainSaveFile, worldFolder);
                    if (File.Exists(saveInfoFile))
                        AddFileToZip(zip, saveInfoFile, "SaveGameInfo");
                }

                File.Move(tempZip, finalZip, overwrite: true);
                archivePath = finalZip;

                int pruned = PruneOldBackups(worldBackupDir, ServerConfig.Current.Backup.MaxBackupsPerWorld);
                var info = new FileInfo(finalZip);
                string prunedNote = pruned > 0 ? $", pruned {pruned} old" : "";
                Log.Info("Backup", $"Created backup '{Path.GetFileName(finalZip)}' ({info.Length / 1024} KB, {sw.ElapsedMilliseconds} ms{prunedNote}).");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Error("Backup", $"Failed to create backup for '{worldFolder}'", ex);
                TryDelete(tempZip);
                return false;
            }
        }

        public static bool CreateBackupFromDisk(string worldFolder, string reason) =>
            CreateBackupFromDisk(worldFolder, reason, out _, out _);

        /// <summary>Lists backups for <paramref name="worldFolder"/> sorted newest-first (1-based index).</summary>
        public static List<BackupEntry> ListBackups(string worldFolder)
        {
            var result = new List<BackupEntry>();
            if (string.IsNullOrWhiteSpace(worldFolder))
                return result;

            string worldBackupDir = Path.Combine(ServerConfig.Current.Backup.ResolveBackupsRoot(), worldFolder);
            if (!Directory.Exists(worldBackupDir))
                return result;

            var files = Directory.GetFiles(worldBackupDir, "*.zip")
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (int i = 0; i < files.Count; i++)
            {
                FileInfo f = files[i];
                result.Add(new BackupEntry(i + 1, f.Name, f.FullName, f.Length, f.LastWriteTime));
            }
            return result;
        }

        /// <summary>Resolves a backup by 1-based index (e.g. <c>#1</c> or <c>1</c>) or exact/partial filename.</summary>
        public static bool TryResolveBackup(
            string worldFolder,
            string selector,
            out BackupEntry? entry,
            out string error)
        {
            entry = null;
            error = "";

            List<BackupEntry> list = ListBackups(worldFolder);
            if (list.Count == 0)
            {
                error = $"No backups found for world '{worldFolder}'.";
                return false;
            }

            string clean = (selector ?? "").Trim();
            if (string.IsNullOrEmpty(clean))
            {
                error = "Backup selector cannot be empty. Use 'backups' to list available archives.";
                return false;
            }

            string indexCandidate = clean.StartsWith("#", StringComparison.Ordinal) ? clean[1..] : clean;
            if (int.TryParse(indexCandidate, out int idx))
            {
                if (idx >= 1 && idx <= list.Count)
                {
                    entry = list[idx - 1];
                    return true;
                }
                error = $"Backup index #{idx} is out of range (1..{list.Count}).";
                return false;
            }

            entry = list.FirstOrDefault(b => b.FileName.Equals(clean, StringComparison.OrdinalIgnoreCase))
                 ?? list.FirstOrDefault(b => b.FileName.Contains(clean, StringComparison.OrdinalIgnoreCase));

            if (entry != null)
                return true;

            error = $"No backup matching '{clean}' found for world '{worldFolder}'.";
            return false;
        }

        /// <summary>
        /// Validates and restores a backup archive into <c>saves/&lt;worldFolder&gt;/</c>,
        /// first taking an automatic <c>pre-restore</c> safety snapshot of the current on-disk save.
        /// </summary>
        public static bool RestoreBackup(
            string worldFolder,
            BackupEntry target,
            out string? error)
        {
            error = null;
            if (!File.Exists(target.FullPath))
            {
                error = $"Backup archive not found: {target.FullPath}";
                return false;
            }

            string savesRoot = ServerConfig.Current.Paths.ResolveSavesRoot();
            string saveDir = Path.Combine(savesRoot, worldFolder);
            string finalDataPath = Path.Combine(saveDir, worldFolder);
            string finalInfoPath = Path.Combine(saveDir, "SaveGameInfo");
            string tempDataPath = finalDataPath + "_RESTORETMP";
            string tempInfoPath = finalInfoPath + "_RESTORETMP";

            try
            {
                // 1. Validate zip archive before touching the live save directory.
                using (ZipArchive zip = ZipFile.OpenRead(target.FullPath))
                {
                    ZipArchiveEntry? dataEntry = FindEntry(zip, worldFolder);
                    if (dataEntry == null)
                    {
                        error = $"Backup archive '{target.FileName}' does not contain save file '{worldFolder}'.";
                        return false;
                    }
                    ZipArchiveEntry? infoEntry = FindEntry(zip, "SaveGameInfo");

                    // 2. Take a safety snapshot of the current on-disk save before overwriting.
                    if (File.Exists(finalDataPath))
                    {
                        CreateBackupFromDisk(worldFolder, "pre-restore");
                    }

                    Directory.CreateDirectory(saveDir);

                    // 3. Extract to temporary files first, then atomically replace.
                    dataEntry.ExtractToFile(tempDataPath, overwrite: true);
                    if (infoEntry != null)
                        infoEntry.ExtractToFile(tempInfoPath, overwrite: true);
                }

                BackupAndReplace(tempDataPath, finalDataPath);
                if (File.Exists(tempInfoPath))
                    BackupAndReplace(tempInfoPath, finalInfoPath);

                Log.Info("Backup", $"Restored world '{worldFolder}' from '{target.FileName}'.");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Error("Backup", $"Failed to restore backup '{target.FileName}'", ex);
                TryDelete(tempDataPath);
                TryDelete(tempInfoPath);
                return false;
            }
        }

        private static int PruneOldBackups(string worldBackupDir, int maxBackups)
        {
            if (maxBackups <= 0 || !Directory.Exists(worldBackupDir))
                return 0;

            int removed = 0;
            try
            {
                var files = Directory.GetFiles(worldBackupDir, "*.zip")
                    .Select(p => new FileInfo(p))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                for (int i = maxBackups; i < files.Count; i++)
                {
                    try
                    {
                        files[i].Delete();
                        removed++;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            return removed;
        }

        private static void AddFileToZip(ZipArchive zip, string sourcePath, string entryName)
        {
            ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using FileStream input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using Stream output = entry.Open();
            input.CopyTo(output);
        }

        private static ZipArchiveEntry? FindEntry(ZipArchive zip, string expectedName) =>
            zip.Entries.FirstOrDefault(e =>
                e.Name.Equals(expectedName, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(e.Name));

        private static void BackupAndReplace(string tempPath, string targetPath)
        {
            string oldPath = targetPath + "_old";
            try
            {
                if (File.Exists(targetPath))
                    File.Move(targetPath, oldPath, overwrite: true);
            }
            catch
            {
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }

        private static string FormatGameDateTag()
        {
            try
            {
                string season = string.IsNullOrWhiteSpace(Game1.currentSeason) ? "spring" : Game1.currentSeason.ToLowerInvariant();
                return $"Y{Math.Max(1, Game1.year)}-{season}-D{Math.Max(1, Game1.dayOfMonth)}";
            }
            catch
            {
                return "Y1-spring-D1";
            }
        }

        private static string SanitizeTag(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "manual";

            var sb = new StringBuilder(raw.Length);
            foreach (char c in raw.Trim())
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
                    sb.Append(char.ToLowerInvariant(c));
                else if (char.IsWhiteSpace(c))
                    sb.Append('-');
            }
            string cleaned = sb.ToString().Trim('-');
            if (cleaned.Length > 32)
                cleaned = cleaned[..32];
            return string.IsNullOrEmpty(cleaned) ? "manual" : cleaned;
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }
    }
}
