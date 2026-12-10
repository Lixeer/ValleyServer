#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using StardewValley;
using StardewValley.GameData.BigCraftables;
using StardewValley.GameData.Objects;
using StardewValley.GameData.Pants;
using StardewValley.GameData.Shirts;
using StardewValley.GameData.Tools;
using StardewValley.GameData.Weapons;
using StardewValley.ItemTypeDefinitions;

namespace HeadlessServer
{
    internal sealed record CatalogItemEntry(
        string QualifiedItemId,
        string LocalItemId,
        string TypeIdentifier,
        string InternalName,
        string EnglishName,
        string ChineseName,
        int TypePriority);

    /// <summary>
    /// Lazily indexes all vanilla Stardew Valley 1.6 item definitions across every <see cref="ItemRegistry.ItemTypes"/>
    /// provider, pairing qualified IDs and English names with Simplified Chinese (<c>zh-CN</c>) localized names
    /// without mutating global <see cref="LocalizedContentManager.CurrentLanguageCode"/>.
    /// </summary>
    internal static class ItemSearchCatalog
    {
        private static readonly object SyncLock = new();
        private static List<CatalogItemEntry>? _entries;
        private static Dictionary<string, CatalogItemEntry>? _byQualifiedId;

        public static bool TryResolveItem(string query, out CatalogItemEntry? match)
        {
            EnsureBuilt();
            match = null;
            if (string.IsNullOrWhiteSpace(query))
                return false;

            string trimmed = query.Trim();

            // 1. Exact qualified ID, e.g. "(BC)9", "(O)787", "(W)4"
            if (_byQualifiedId!.TryGetValue(trimmed, out CatalogItemEntry? exactQualified))
            {
                match = exactQualified;
                return true;
            }

            ParsedItemData? direct = ItemRegistry.GetData(trimmed);
            if (direct != null && !direct.IsErrorItem && trimmed.StartsWith('('))
            {
                if (_byQualifiedId.TryGetValue(direct.QualifiedItemId, out CatalogItemEntry? fromReg))
                {
                    match = fromReg;
                    return true;
                }
            }

            // 2. Exact bare ID (ONLY when purely numeric or exact ID with no Chinese/spaces, prioritizing (O) then (BC))
            bool looksLikeId = trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
            if (looksLikeId)
            {
                CatalogItemEntry? idHit = _entries!
                    .Where(e => string.Equals(e.LocalItemId, trimmed, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.TypePriority)
                    .FirstOrDefault();
                if (idHit != null && int.TryParse(trimmed, out _))
                {
                    match = idHit;
                    return true;
                }
            }

            // 3. Normalized name search across ChineseName, EnglishName, and InternalName
            string norm = NormalizeKey(trimmed);
            if (string.IsNullOrEmpty(norm))
                return false;

            CatalogItemEntry? best = _entries!
                .Select(e => (Entry: e, Score: ScoreMatch(e, norm, trimmed)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Entry.TypePriority)
                .ThenBy(x => PrimaryDisplayLength(x.Entry))
                .Select(x => x.Entry)
                .FirstOrDefault();

            match = best;
            return best != null;
        }

        public static IReadOnlyList<CatalogItemEntry> Search(string query, int limit = 15)
        {
            EnsureBuilt();
            if (string.IsNullOrWhiteSpace(query))
                return Array.Empty<CatalogItemEntry>();

            string trimmed = query.Trim();
            string norm = NormalizeKey(trimmed);

            return _entries!
                .Select(e => (Entry: e, Score: ScoreMatch(e, norm, trimmed)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Entry.TypePriority)
                .ThenBy(x => PrimaryDisplayLength(x.Entry))
                .Take(limit)
                .Select(x => x.Entry)
                .ToList();
        }

        public static string FormatLabel(CatalogItemEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.ChineseName) &&
                !string.Equals(entry.ChineseName, entry.EnglishName, StringComparison.OrdinalIgnoreCase))
            {
                return $"{entry.QualifiedItemId} {entry.ChineseName} ({entry.EnglishName})";
            }
            return $"{entry.QualifiedItemId} {entry.EnglishName}";
        }

        private static int PrimaryDisplayLength(CatalogItemEntry e) =>
            !string.IsNullOrEmpty(e.ChineseName) ? e.ChineseName.Length : e.EnglishName.Length;

        private static int ScoreMatch(CatalogItemEntry e, string normQuery, string rawQuery)
        {
            if (string.Equals(e.QualifiedItemId, rawQuery, StringComparison.OrdinalIgnoreCase))
                return 1000;

            string zh = NormalizeKey(e.ChineseName);
            string en = NormalizeKey(e.EnglishName);
            string internalKey = NormalizeKey(e.InternalName);

            if ((!string.IsNullOrEmpty(zh) && zh == normQuery) ||
                (!string.IsNullOrEmpty(en) && en == normQuery) ||
                (!string.IsNullOrEmpty(internalKey) && internalKey == normQuery))
                return 900;

            if (string.Equals(e.LocalItemId, rawQuery, StringComparison.OrdinalIgnoreCase))
                return 800;

            if ((!string.IsNullOrEmpty(zh) && zh.StartsWith(normQuery, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(en) && en.StartsWith(normQuery, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(internalKey) && internalKey.StartsWith(normQuery, StringComparison.Ordinal)))
                return 600;

            if ((!string.IsNullOrEmpty(zh) && zh.Contains(normQuery, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(en) && en.Contains(normQuery, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(internalKey) && internalKey.Contains(normQuery, StringComparison.Ordinal)))
                return 400;

            return 0;
        }

        private static string NormalizeKey(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "";

            Span<char> buf = text.Length <= 128 ? stackalloc char[text.Length] : new char[text.Length];
            int idx = 0;
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c) || c is '_' or '-' or '\'' or '"')
                    continue;
                buf[idx++] = char.ToLowerInvariant(c);
            }
            return new string(buf[..idx]);
        }

        private static void EnsureBuilt()
        {
            if (_entries != null && _byQualifiedId != null)
                return;

            lock (SyncLock)
            {
                if (_entries != null && _byQualifiedId != null)
                    return;

                var zhStringSheets = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                string[] stringAssets =
                {
                    "Strings\\Objects",
                    "Strings\\BigCraftables",
                    "Strings\\Weapons",
                    "Strings\\Tools",
                    "Strings\\Furniture",
                    "Strings\\Shirts",
                    "Strings\\Pants",
                    "Strings\\1_6_Strings",
                    "Strings\\StringsFromCSFiles"
                };

                using LocalizedContentManager? zhLoader = Game1.content?.CreateTemporary();
                foreach (string asset in stringAssets)
                {
                    var loaded = TryLoadZhDict(zhLoader, asset);
                    if (loaded != null)
                        zhStringSheets[asset.Replace('/', '\\')] = loaded;
                }

                var zhHats = TryLoadZhDict(zhLoader, "Data\\hats");
                var zhBoots = TryLoadZhDict(zhLoader, "Data\\Boots");

                var list = new List<CatalogItemEntry>(2600);
                var byQid = new Dictionary<string, CatalogItemEntry>(StringComparer.OrdinalIgnoreCase);

                foreach (IItemDataDefinition def in ItemRegistry.ItemTypes)
                {
                    int priority = GetTypePriority(def.Identifier);
                    foreach (string localId in def.GetAllIds())
                    {
                        ParsedItemData? parsed = def.GetData(localId);
                        if (parsed == null || parsed.IsErrorItem)
                            continue;

                        string zhName = ResolveChineseName(parsed, zhStringSheets, zhHats, zhBoots);
                        var entry = new CatalogItemEntry(
                            parsed.QualifiedItemId,
                            parsed.ItemId,
                            def.Identifier,
                            parsed.InternalName ?? "",
                            parsed.DisplayName ?? parsed.InternalName ?? parsed.QualifiedItemId,
                            zhName,
                            priority);

                        list.Add(entry);
                        byQid[entry.QualifiedItemId] = entry;
                    }
                }

                _entries = list;
                _byQualifiedId = byQid;
            }
        }

        private static int GetTypePriority(string identifier) => identifier switch
        {
            "(O)" => 1,
            "(BC)" => 2,
            "(W)" => 3,
            "(T)" => 4,
            "(TR)" => 5,
            "(B)" => 6,
            "(H)" => 7,
            "(F)" => 8,
            "(S)" => 9,
            "(P)" => 10,
            _ => 20
        };

        private static Dictionary<string, string>? TryLoadZhDict(LocalizedContentManager? loader, string assetName)
        {
            if (loader == null)
                return null;

            try
            {
                return loader.Load<Dictionary<string, string>>(assetName + ".zh-CN");
            }
            catch
            {
                try
                {
                    return loader.Load<Dictionary<string, string>>(assetName, LocalizedContentManager.LanguageCode.zh);
                }
                catch
                {
                    return null;
                }
            }
        }

        private static string ResolveChineseName(
            ParsedItemData parsed,
            Dictionary<string, Dictionary<string, string>> zhStringSheets,
            Dictionary<string, string>? zhHats,
            Dictionary<string, string>? zhBoots)
        {
            string id = parsed.ItemId;
            switch (parsed.ItemType.Identifier)
            {
                case "(H)":
                    if (zhHats != null && zhHats.TryGetValue(id, out string? hatRow))
                    {
                        string[] f = hatRow.Split('/');
                        if (f.Length > 5 && !string.IsNullOrWhiteSpace(f[5]))
                            return ResolveLocalizedToken(f[5], zhStringSheets);
                    }
                    break;

                case "(B)":
                    if (zhBoots != null && zhBoots.TryGetValue(id, out string? bootRow))
                    {
                        string[] f = bootRow.Split('/');
                        if (f.Length > 6 && !string.IsNullOrWhiteSpace(f[6]))
                            return ResolveLocalizedToken(f[6], zhStringSheets);
                    }
                    break;

                case "(F)":
                    if (parsed.RawData is string[] furnFields && furnFields.Length > 7)
                        return ResolveLocalizedToken(furnFields[7], zhStringSheets);
                    break;
            }

            string? rawDisplayToken = parsed.RawData switch
            {
                ObjectData obj => obj.DisplayName,
                BigCraftableData bc => bc.DisplayName,
                WeaponData wep => wep.DisplayName,
                ToolData tool => tool.DisplayName,
                ShirtData shirt => shirt.DisplayName,
                PantsData pants => pants.DisplayName,
                _ => ExtractRawDisplayNameMember(parsed.RawData)
            };

            if (!string.IsNullOrWhiteSpace(rawDisplayToken))
            {
                return ResolveLocalizedToken(rawDisplayToken, zhStringSheets);
            }

            return "";
        }

        private static string? ExtractRawDisplayNameMember(object? rawData)
        {
            if (rawData == null)
                return null;

            Type t = rawData.GetType();
            FieldInfo? field = t.GetField("DisplayName", BindingFlags.Instance | BindingFlags.Public);
            if (field?.GetValue(rawData) is string fv)
                return fv;

            PropertyInfo? prop = t.GetProperty("DisplayName", BindingFlags.Instance | BindingFlags.Public);
            return prop?.GetValue(rawData) as string;
        }

        private static string ResolveLocalizedToken(
            string rawText,
            Dictionary<string, Dictionary<string, string>> zhStringSheets)
        {
            if (string.IsNullOrWhiteSpace(rawText))
                return "";

            const string prefix = "[LocalizedText ";
            int start = rawText.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
                return rawText.Contains('[') ? "" : rawText;

            int bodyStart = start + prefix.Length;
            int end = rawText.IndexOf(']', bodyStart);
            if (end <= bodyStart)
                return "";

            string inner = rawText[bodyStart..end].Trim();
            int spaceIdx = inner.IndexOf(' ');
            string fullKey = spaceIdx > 0 ? inner[..spaceIdx] : inner;

            int colonIdx = fullKey.IndexOf(':');
            if (colonIdx <= 0 || colonIdx >= fullKey.Length - 1)
                return "";

            string sheetName = fullKey[..colonIdx].Replace('/', '\\');
            string entryKey = fullKey[(colonIdx + 1)..];

            if (zhStringSheets.TryGetValue(sheetName, out Dictionary<string, string>? sheet) &&
                sheet.TryGetValue(entryKey, out string? zhVal) &&
                !string.IsNullOrWhiteSpace(zhVal))
            {
                // Strip simple gender choice tokens if any (e.g. "爸爸^妈妈")
                int caretIdx = zhVal.IndexOf('^');
                string cleaned = caretIdx > 0 ? zhVal[..caretIdx] : zhVal;
                return cleaned.Replace("{0}", "").Trim();
            }

            return "";
        }
    }
}
