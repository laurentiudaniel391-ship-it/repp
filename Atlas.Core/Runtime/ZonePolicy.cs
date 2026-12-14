using Atlas.Core.Settings;

namespace Atlas.Core.Runtime;

/// <summary>Zone level assessment for the level guard. Fail-closed: any missing
/// level evidence (character level unknown, or no alive hostile monster with a
/// known level) yields <see cref="Unknown"/> and the bot never travels.</summary>
public enum ZoneAssessment
{
    /// <summary>Not enough verified level evidence to decide — stay put, never travel.</summary>
    Unknown,
    /// <summary>Known zone monsters do not outlevel the character — keep farming here.</summary>
    Stay,
    /// <summary>At least one alive hostile monster outlevels the character — retreat to
    /// the previous zone via Ctrl+Click (new instance).</summary>
    Retreat,
}

/// <summary>
/// Pure zone-level policy. Monster level comes from the metadata "@N" suffix
/// (<see cref="MonsterClassifier.LevelFromName"/>); character level comes from the
/// snapshot memory field when configured, else the settings override.
/// Only alive, explicitly hostile monsters count — player summons and corpses
/// never trigger a retreat.
/// </summary>
public static class ZonePolicy
{
    /// <summary>Effective character level: memory field wins, settings override is the
    /// fallback, 0/negative means unknown.</summary>
    public static int EffectivePlayerLevel(GameSnapshot snapshot, AppSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.PlayerLevel > 0)
            return snapshot.PlayerLevel;
        return settings?.CharacterLevel > 0 ? settings.CharacterLevel : -1;
    }

    public static ZoneAssessment Assess(GameSnapshot snapshot, int playerLevel)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (playerLevel <= 0)
            return ZoneAssessment.Unknown;
        int maxMonsterLevel = -1;
        foreach (MonsterInfo m in snapshot.Monsters)
        {
            if (m.IsAlive == true && m.IsHostile == true && m.Level > 0)
                maxMonsterLevel = Math.Max(maxMonsterLevel, m.Level);
        }
        if (maxMonsterLevel < 0)
            return ZoneAssessment.Unknown;
        return maxMonsterLevel > playerLevel ? ZoneAssessment.Retreat : ZoneAssessment.Stay;
    }

    /// <summary>Nearest navigable zone-entrance entity with a verified screen position to click
    /// (ties resolve by ordinal name). Blockage and grid-only transitions are excluded.</summary>
    public static AreaTransitionInfo? SelectTransition(GameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.AreaTransitions
            .Where(t => CombatPlanner.IsNavigableAreaTransitionName(t.Name) && t.HasScreenPosition && t.Distance >= 0)
            .OrderBy(t => t.Distance)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>Selects a non-blacklisted transition, optionally preferring forward exits away
    /// from the area spawn point when exploring onward.</summary>
    public static AreaTransitionInfo? SelectTransition(
        GameSnapshot snapshot,
        (int X, int Y)? areaSpawnGrid = null,
        bool preferAwayFromSpawn = false,
        Func<AreaTransitionInfo, bool>? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.AreaTransitions
            .Where(t => CombatPlanner.IsNavigableAreaTransitionName(t.Name) &&
                        (t.HasScreenPosition || t.HasGridPosition) &&
                        t.Distance >= 0 &&
                        (exclude is null || !exclude(t)))
            .OrderByDescending(t =>
            {
                if (!preferAwayFromSpawn || areaSpawnGrid is not { } sp || !t.HasGridPosition)
                    return false;
                int dx = t.GridX - sp.X, dy = t.GridY - sp.Y;
                return dx * dx + dy * dy >= 45 * 45;
            })
            .ThenByDescending(t => t.HasScreenPosition)
            .ThenBy(t => t.Distance)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .FirstOrDefault();
    }
}
