#pragma warning disable SYSLIB0050

using System;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;
using StardewValley.TokenizableStrings;

namespace HeadlessServer
{
    /// <summary>
    /// Manages farmhand building move/paint permissions (<see cref="FarmerTeam.farmhandsCanMoveBuildings"/>)
    /// on the dedicated host, enforces <c>allowChatCheats = false</c> so players cannot run developer
    /// commands in the in-game chat box, and provides authoritative building demolition for the
    /// server operator console (<c>demolish</c>).
    /// </summary>
    internal static class BuildingPermissionManager
    {
        public static bool TryParsePermission(string? raw, out FarmerTeam.RemoteBuildingPermissions mode)
        {
            switch ((raw ?? "").Trim().ToLowerInvariant())
            {
                case "on":
                case "all":
                case "true":
                case "2":
                    mode = FarmerTeam.RemoteBuildingPermissions.On;
                    return true;

                case "owned":
                case "ownedbuildings":
                case "own":
                case "1":
                    mode = FarmerTeam.RemoteBuildingPermissions.OwnedBuildings;
                    return true;

                case "off":
                case "none":
                case "false":
                case "0":
                    mode = FarmerTeam.RemoteBuildingPermissions.Off;
                    return true;

                default:
                    mode = FarmerTeam.RemoteBuildingPermissions.On;
                    return false;
            }
        }

        public static string FormatPermission(FarmerTeam.RemoteBuildingPermissions mode) => mode switch
        {
            FarmerTeam.RemoteBuildingPermissions.On => "On (all farmhands can move buildings)",
            FarmerTeam.RemoteBuildingPermissions.OwnedBuildings => "OwnedBuildings (owners only)",
            _ => "Off (disabled)"
        };

        public static void ApplyConfiguredPermission()
        {
            if (Game1.player?.team == null)
                return;

            if (!TryParsePermission(ServerConfig.Current.World.BuildingPermission, out var mode))
                mode = FarmerTeam.RemoteBuildingPermissions.On;

            Game1.player.team.farmhandsCanMoveBuildings.Value = mode;
            // Ensure in-game chat box developer/cheat commands remain disabled for clients.
            GameInternals.SetAllowChatCheats(Game1.player.team, false);
        }

        public static void SetPermission(FarmerTeam.RemoteBuildingPermissions mode)
        {
            if (Game1.player?.team == null)
                return;

            Game1.player.team.farmhandsCanMoveBuildings.Value = mode;
            ServerConfig.Current.World.BuildingPermission = mode switch
            {
                FarmerTeam.RemoteBuildingPermissions.On => "On",
                FarmerTeam.RemoteBuildingPermissions.OwnedBuildings => "OwnedBuildings",
                _ => "Off"
            };
            GameInternals.Multiplayer.UpdateLate(forceSync: true);
        }

        public static bool TryDemolishBuildingAuthoritatively(
            GameLocation location,
            Building building,
            bool allowCustomizedCabin,
            out string demolishedSummary,
            out string? errorReason)
        {
            demolishedSummary = DescribeBuilding(building);
            errorReason = null;

            if (Game1.player.team.demolishLock.IsLocked())
            {
                errorReason = "Another building demolition is currently in progress.";
                return false;
            }

            if (!IsSafeToDemolish(location, building, allowCustomizedCabin, out errorReason))
                return false;

            try
            {
                building.BeforeDemolish();
                if (!location.destroyStructure(building))
                {
                    errorReason = "Failed to remove building from location.";
                    return false;
                }

                Game1.netWorldState.Value.UpdateUnderConstruction();
                WorldManager.EnsureUnclaimedSlotsForEmptyCabins();
                Game1.netWorldState.Value.UpdateFromGame1();
                GameInternals.Multiplayer.UpdateLate(forceSync: true);
                return true;
            }
            catch (Exception ex)
            {
                errorReason = ex.Message;
                return false;
            }
        }

        public static bool TrySelectBuilding(
            GameLocation location,
            string selector,
            out Building? match,
            out string error)
        {
            match = null;
            error = "";
            var list = location.buildings.ToList();
            if (list.Count == 0)
            {
                error = $"Location '{location.NameOrUniqueName}' currently has no buildings.";
                return false;
            }

            string clean = selector.Trim().TrimStart('#');

            // 1. 1-based index (#1, 1, 2...)
            if (int.TryParse(clean, out int idx))
            {
                if (idx < 1 || idx > list.Count)
                {
                    error = $"Building index out of range (1..{list.Count}). Run 'demolish list' to inspect.";
                    return false;
                }
                match = list[idx - 1];
                return true;
            }

            // 2. Tile coordinate "x,y"
            int comma = clean.IndexOf(',');
            if (comma > 0 &&
                int.TryParse(clean[..comma].Trim(), out int tx) &&
                int.TryParse(clean[(comma + 1)..].Trim(), out int ty))
            {
                match = location.getBuildingAt(new Vector2(tx, ty))
                    ?? list.FirstOrDefault(b => b.tileX.Value == tx && b.tileY.Value == ty);
                if (match == null)
                {
                    error = $"No building found at tile ({tx},{ty}).";
                    return false;
                }
                return true;
            }

            // 3. Building type / localized display name (only if unambiguous)
            var nameHits = list.Where(b =>
                string.Equals(b.buildingType.Value, clean, StringComparison.OrdinalIgnoreCase) ||
                GetBuildingDisplayName(b).Contains(clean, StringComparison.OrdinalIgnoreCase)).ToList();

            if (nameHits.Count == 1)
            {
                match = nameHits[0];
                return true;
            }

            error = nameHits.Count > 1
                ? $"{nameHits.Count} buildings matched '{clean}'; specify #index or x,y (see 'demolish list')."
                : $"No building matched '{clean}' (see 'demolish list').";
            return false;
        }

        public static string DescribeBuilding(Building b) =>
            $"{GetBuildingDisplayName(b)} [{b.buildingType.Value}] @({b.tileX.Value},{b.tileY.Value})";

        public static string GetBuildingDisplayName(Building b)
        {
            try
            {
                string? rawName = b.GetData()?.Name;
                if (!string.IsNullOrWhiteSpace(rawName))
                {
                    string parsed = TokenParser.ParseText(rawName);
                    if (!string.IsNullOrWhiteSpace(parsed))
                        return parsed;
                }
            }
            catch { }
            return b.buildingType.Value ?? "Building";
        }

        private static bool IsSafeToDemolish(
            GameLocation location,
            Building building,
            bool allowCustomizedCabin,
            out string? reason)
        {
            reason = null;
            string type = building.buildingType.Value ?? "";

            if ((type.Equals("Farmhouse", StringComparison.OrdinalIgnoreCase) && building.HasIndoorsName("FarmHouse")) ||
                building.GetIndoors()?.NameOrUniqueName == "FarmHouse")
            {
                reason = "The main FarmHouse cannot be demolished.";
                return false;
            }

            if (type.Equals("Greenhouse", StringComparison.OrdinalIgnoreCase) || building is GreenhouseBuilding)
            {
                reason = "The Greenhouse cannot be demolished.";
                return false;
            }

            if (building is ShippingBin && location.buildings.Count(b => b is ShippingBin) <= 1)
            {
                reason = "Cannot demolish the last Shipping Bin on the farm.";
                return false;
            }

            if (building is PetBowl && location.buildings.Count(b => b is PetBowl) <= 1)
            {
                reason = "Cannot demolish the last Pet Bowl on the farm.";
                return false;
            }

            GameLocation? interior = building.GetIndoors();
            if (interior != null && interior.farmers.Any())
            {
                reason = "A player is currently inside this building.";
                return false;
            }

            if (interior is AnimalHouse animalHouse && animalHouse.animalsThatLiveHere.Count > 0)
            {
                reason = $"This building still houses {animalHouse.animalsThatLiveHere.Count} animal(s).";
                return false;
            }

            if (interior is Cabin cabin)
            {
                if (cabin.owner != null && Game1.otherFarmers.ContainsKey(cabin.OwnerId))
                {
                    reason = $"Cabin owner '{cabin.owner.Name}' is currently online.";
                    return false;
                }

                if (!allowCustomizedCabin && cabin.HasOwner && cabin.owner != null && cabin.owner.isCustomized.Value)
                {
                    reason = $"Cabin belongs to customized character '{cabin.owner.Name}'; pass '--force' to demolish it.";
                    return false;
                }
            }

            return true;
        }
    }
}
