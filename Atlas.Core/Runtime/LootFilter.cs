using Atlas.Core.Data;

namespace Atlas.Core.Runtime;

/// <summary>
/// Pure, fail-closed loot worth classification and selection.
/// Precedence: an explicit drops.json rule (true or false) wins. With a catalog
/// loaded, a catalog miss falls back to verified structure only (currency
/// metadata, Rare/Unique rarity) -- the provider flag is itself derived from
/// that structure in the live provider, so a miss never inherits a stale flag.
/// Without a catalog, the provider flag also counts. Unknown Normal/Magic/
/// uncategorized items are never worth picking up.
/// </summary>
public static class LootFilter
{
    /// <summary>True for Metadata/Items/Currency/... paths -- a structural fact of the
    /// metadata name, not a guessed rarity field.</summary>
    public static bool IsCurrencyMetadata(string fullMetadataName) =>
        !string.IsNullOrWhiteSpace(fullMetadataName) &&
        fullMetadataName.Contains("/Items/Currency/", StringComparison.Ordinal);

    /// <summary>True when an inventory item should be Ctrl+Click sold to a town vendor.
    /// Excludes currency (/Items/Currency/) and quest items (/Items/QuestItems/).</summary>
    public static bool IsSellableInventoryMetadata(string fullMetadataName) =>
        !string.IsNullOrWhiteSpace(fullMetadataName) &&
        !IsCurrencyMetadata(fullMetadataName) &&
        !fullMetadataName.Contains("/Items/QuestItems/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Maps a raw item-Mods rarity int to <see cref="ItemRarity"/>. Out-of-range
    /// values stay Unknown (never clamped into a guessed rarity).</summary>
    public static ItemRarity RarityFromRawValue(int raw) => raw switch
    {
        0 => ItemRarity.Normal,
        1 => ItemRarity.Magic,
        2 => ItemRarity.Rare,
        3 => ItemRarity.Unique,
        _ => ItemRarity.Unknown,
    };

    public static bool IsWorthPickingUp(LootInfo item, DropCatalog? drops = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (drops is not null && drops.TryGetWorth(item.Name, out bool rule))
            return rule;
        if (item.IsWorthByClassification)
            return true;
        return drops is null && item.WorthPickingUp;
    }

    /// <summary>Nearest worth-picking loot within <paramref name="radius"/> (grid units)
    /// that has a verified screen position to click. Ties resolve by ordinal name.</summary>
    public static LootInfo? SelectLoot(GameSnapshot snapshot, int radius = 50, DropCatalog? drops = null,
        Func<LootInfo, bool>? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (radius < 0)
            return null;
        return snapshot.Loot
            .Where(l => l.Distance >= 0 && l.Distance <= radius && l.HasScreenPosition &&
                        (exclude is null || !exclude(l)) &&
                        IsWorthPickingUp(l, drops))
            .OrderBy(l => l.Distance)
            .ThenBy(l => l.Name, StringComparer.Ordinal)
            .FirstOrDefault();
    }
}
