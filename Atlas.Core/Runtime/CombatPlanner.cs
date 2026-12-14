namespace Atlas.Core.Runtime;

/// <summary>Hostility classification from verified entity metadata (2026-12-13 live-validated:
/// player summons share the Life component/vtable with the player; their names carry
/// "PlayerSummoned"). Non-summoned Metadata/Monsters are hostile; player-owned are not.
/// Unknown shapes return null (never hostile).</summary>
public static class MonsterClassifier
{
    public static bool? ClassifyHostile(string fullMetadataName)
    {
        if (string.IsNullOrWhiteSpace(fullMetadataName))
            return null;
        if (fullMetadataName.Contains("PlayerSummoned", StringComparison.OrdinalIgnoreCase) ||
            fullMetadataName.Contains("Player", StringComparison.OrdinalIgnoreCase) ||
            fullMetadataName.Contains("/Objects/", StringComparison.OrdinalIgnoreCase) ||
            fullMetadataName.Contains("Daemon", StringComparison.OrdinalIgnoreCase) ||
            fullMetadataName.Contains("Spawner", StringComparison.OrdinalIgnoreCase))
            return false;
        if (fullMetadataName.StartsWith("Metadata/Monsters/", StringComparison.Ordinal))
            return true;
        return null;
    }

    /// <summary>
    /// Monster level parsed from the metadata "@N" suffix (e.g. "WerewolfProwler1@4" -&gt; 4).
    /// Live-corroborated 2026-12-13: Grelwood/Clearfell fodder is @2, Mud Burrow werewolves
    /// are @4 (matching their zone levels); player summons carry a fixed @2 variant.
    /// Returns -1 when the suffix is absent or out of range — never guessed.
    /// </summary>
    public static int LevelFromName(string shortName)
    {
        if (string.IsNullOrWhiteSpace(shortName))
            return -1;
        int at = shortName.LastIndexOf('@');
        if (at < 0 || at == shortName.Length - 1)
            return -1;
        return int.TryParse(shortName.AsSpan(at + 1), out int level) && level is >= 1 and <= 100
            ? level
            : -1;
    }
}

/// <summary>Chest classification from verified entity metadata. Families:
/// Metadata/Chests/... and placeable Objects whose short name contains "Chest"
/// (live-verified: Metadata/Terrain/Gallows/Act1/1_2/Objects/CampsiteChest,
/// 2026-12-13 click differential). Armour/item paths stay unknown.</summary>
public static class ChestClassifier
{
    public static bool? ClassifyChest(string fullMetadataName)
    {
        if (string.IsNullOrWhiteSpace(fullMetadataName))
            return null;
        if (fullMetadataName.StartsWith("Metadata/Chests/", StringComparison.Ordinal))
            return true;
        string shortName = fullMetadataName[(fullMetadataName.LastIndexOf('/') + 1)..];
        if (fullMetadataName.Contains("/Objects/", StringComparison.Ordinal) &&
            (shortName.Contains("Chest", StringComparison.OrdinalIgnoreCase) ||
             shortName.Contains("Boulder", StringComparison.OrdinalIgnoreCase)))
            return true;
        return null;
    }
}

/// <summary>Classification for interactive non-chest world objects (Waypoints, Quest NPCs,
/// Shrines, and Quest/Area Events). Returns null for scenery, checkpoints, and transitions.</summary>
public static class InteractableClassifier
{
    private static readonly string[] EventKeywords =
    {
        "Summon", "Switch", "Lever", "Altar", "Monolith", "Glyph", "Stake",
        "Obelisk", "Pedestal", "Bell", "Brazier", "Seal", "Horn", "Event", "Essence",
        "Breach", "Delirium", "Trial",
    };

    public static InteractableKind? Classify(string fullMetadataName)
    {
        if (string.IsNullOrWhiteSpace(fullMetadataName))
            return null;
        if (fullMetadataName.Contains("AreaTransition", StringComparison.OrdinalIgnoreCase) ||
            fullMetadataName.Contains("WorldItem", StringComparison.OrdinalIgnoreCase) ||
            fullMetadataName.StartsWith("Metadata/Chests/", StringComparison.Ordinal) ||
            fullMetadataName.StartsWith("Metadata/Monsters/", StringComparison.Ordinal) ||
            fullMetadataName.StartsWith("Metadata/Effects/", StringComparison.Ordinal) ||
            fullMetadataName.StartsWith("Metadata/Critters/", StringComparison.Ordinal) ||
            fullMetadataName.Contains("/Items/", StringComparison.Ordinal) ||
            fullMetadataName.Contains("Checkpoint", StringComparison.OrdinalIgnoreCase) ||
            fullMetadataName.Contains("CameraZoom", StringComparison.OrdinalIgnoreCase) ||
            fullMetadataName.Contains("Unlockable", StringComparison.OrdinalIgnoreCase))
            return null;

        string shortName = fullMetadataName[(fullMetadataName.LastIndexOf('/') + 1)..];
        if (fullMetadataName.Contains("Waypoint", StringComparison.OrdinalIgnoreCase) &&
            !shortName.Contains("Portal", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.Waypoint;
        if (fullMetadataName.StartsWith("Metadata/NPC/", StringComparison.Ordinal) &&
            !shortName.Contains("Player", StringComparison.OrdinalIgnoreCase) &&
            !shortName.Contains("Kneeling", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.QuestNpc;
        if (shortName.Contains("Shrine", StringComparison.OrdinalIgnoreCase))
            return InteractableKind.Shrine;
        if (fullMetadataName.StartsWith("Metadata/QuestObjects/", StringComparison.Ordinal) ||
            (fullMetadataName.Contains("/Objects/", StringComparison.Ordinal) &&
             EventKeywords.Any(k => shortName.Contains(k, StringComparison.OrdinalIgnoreCase))))
            return InteractableKind.Event;
        return null;
    }
}

/// <summary>Pure, fail-closed selection for an explicitly verified combat snapshot.</summary>
public static class CombatPlanner
{
    public static MonsterInfo? SelectTarget(GameSnapshot snapshot, int radius = 45,
        double minimumHealth = 35, double minimumMana = 5, bool requireHudSafeBounds = false,
        Func<MonsterInfo, bool>? exclude = null)
    {
        if (radius <= 0 || !double.IsFinite(minimumHealth) || minimumHealth < 0 || minimumHealth > 100 ||
            !double.IsFinite(minimumMana) || minimumMana < 0 || minimumMana > 100 ||
            !double.IsFinite(snapshot.PlayerHealthPercent) || snapshot.PlayerHealthPercent <= minimumHealth ||
            snapshot.PlayerHealthPercent > 100 || !double.IsFinite(snapshot.PlayerManaPercent) ||
            snapshot.PlayerManaPercent < minimumMana || snapshot.PlayerManaPercent > 100)
            return null;

        int minX = requireHudSafeBounds ? 140 : 0;
        int maxX = requireHudSafeBounds ? 1740 : 1920;
        int minY = requireHudSafeBounds ? 90 : 0;
        int maxY = requireHudSafeBounds ? 860 : 1080;

        return snapshot.Monsters
            .Where(m => m.IsVerifiedCombatTarget && m.Distance >= 0 && m.Distance <= radius &&
                m.HasScreenPosition && m.ScreenX >= minX && m.ScreenX < maxX &&
                m.ScreenY >= minY && m.ScreenY < maxY &&
                (exclude is null || !exclude(m)))
            .OrderBy(m => m.Distance)
            .ThenBy(m => m.Name, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>Selects the nearest verified hostile within seek range that has either
    /// valid screen coordinates or valid grid coordinates (tolerates intermittent missing grids).</summary>
    public static MonsterInfo? SelectSeekTarget(GameSnapshot snapshot, int maxSeekRadius = 300,
        double minimumHealth = 35, Func<MonsterInfo, bool>? exclude = null)
    {
        if (maxSeekRadius <= 0 || !double.IsFinite(minimumHealth) || minimumHealth < 0 || minimumHealth > 100 ||
            !double.IsFinite(snapshot.PlayerHealthPercent) || snapshot.PlayerHealthPercent <= minimumHealth ||
            snapshot.PlayerHealthPercent > 100)
            return null;

        bool hasPlayerGrid = snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0;
        var candidates = snapshot.Monsters
            .Where(m => m.IsVerifiedCombatTarget && (exclude is null || !exclude(m)) && (
                (m.HasScreenPosition && m.ScreenX < 1920 && m.ScreenY < 1080) ||
                (hasPlayerGrid && m.GridX >= 0 && m.GridY >= 0 && m.Distance >= 0 && m.Distance <= maxSeekRadius)))
            .OrderBy(m => m.Distance)
            .ThenBy(m => m.Name, StringComparer.Ordinal)
            .ToList();
        if (candidates.Count == 0)
            return null;

        if (snapshot.Terrain is { } terrain && hasPlayerGrid &&
            terrain.FindNearestWalkable((snapshot.PlayerGridX, snapshot.PlayerGridY)) is { } start)
        {
            MonsterInfo? nearestNoGrid = null;
            int checkedPaths = 0;
            foreach (MonsterInfo m in candidates)
            {
                if (m.GridX < 0 || m.GridY < 0)
                {
                    nearestNoGrid ??= m;
                    continue;
                }
                if (checkedPaths >= 16)
                    break;
                checkedPaths++;
                int pad = Math.Clamp(Math.Max(96, Math.Max(Math.Abs(m.GridX - start.X), Math.Abs(m.GridY - start.Y)) + 32), 96, 200);
                if (terrain.FindPath(start, (m.GridX, m.GridY), padding: pad, goalSnapRadius: 5) is not null)
                    return m;
            }
            return nearestNoGrid;
        }
        return candidates[0];
    }

    /// <summary>Selects the nearest explicitly-known-closed chest with a verified screen
    /// position, within interaction range. Open or unknown-state (null IsOpen) chests are
    /// never selected -- clicking a chest whose state is unmeasured is not guessed at.</summary>
    public static ChestInfo? SelectChest(GameSnapshot snapshot, int maxDistance = 90) =>
        SelectChest(snapshot, maxDistance, exclude: null);

    public static ChestInfo? SelectChest(GameSnapshot snapshot, int maxDistance, Func<ChestInfo, bool>? exclude)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (maxDistance < 0)
            return null;
        return snapshot.Chests
            .Where(c => c.IsInteractable && c.Distance <= maxDistance && (exclude is null || !exclude(c)))
            .OrderBy(c => c.Name.Contains("Boulder", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(c => c.Distance)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    public static InteractableInfo? SelectInteractable(
        GameSnapshot snapshot, int maxDistance = 90, Func<InteractableInfo, bool>? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (maxDistance < 0)
            return null;
        return snapshot.Interactables
            .Where(i => i.IsInteractable && i.Distance <= maxDistance && (exclude is null || !exclude(i)))
            .OrderBy(i => i.Distance)
            .ThenBy(i => i.Kind)
            .ThenBy(i => i.Name, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    public static bool IsNavigableAreaTransitionName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        !name.Contains("Blockage", StringComparison.OrdinalIgnoreCase);

    /// <summary>When an entity (or its UI nameplate) is already inside the clickable HUD-safe viewport,
    /// click it directly so PoE 2 highlights/interacts with it; otherwise A* path toward its grid.</summary>
    public static (int X, int Y) PickDirectScreenOrApproach(
        GameSnapshot snapshot, int gridX, int gridY, int screenX, int screenY, (int X, int Y) fallbackMove,
        UiScreenRect? labelRect = null)
    {
        int sw = snapshot.Camera?.ScreenWidth is > 100 and <= 7680 ? snapshot.Camera.ScreenWidth : 1920;
        int sh = snapshot.Camera?.ScreenHeight is > 100 and <= 4320 ? snapshot.Camera.ScreenHeight : 1080;
        if (labelRect is { } lr && lr.IsOnScreen(sw, sh))
            return (lr.CenterX, lr.CenterY);
        if (screenX >= 40 && screenX < sw - 40 && screenY >= 40 && screenY < Math.Max(120, sh - 160))
            return (screenX, screenY);
        return ComputeInteractScreenPoint(snapshot, gridX, gridY, screenX, screenY, fallbackMove);
    }

    /// <summary>Shifts a MoveTo click off any Checkpoint/portal/transition/label hitbox so plain
    /// left-click movement never accidentally opens Checkpoint/Waypoint overlays or crosses zones.</summary>
    public static (int X, int Y) AdjustMovePointAroundHazards(
        (int X, int Y) proposed,
        GameSnapshot snapshot,
        IReadOnlyList<ScreenAvoidZone>? extraZones = null)
    {
        static bool RectContainsPadded(UiScreenRect r, int x, int y, int padX = 36, int padY = 24) =>
            r.IsValid &&
            x >= r.X - padX && x <= r.X + r.Width + padX &&
            y >= r.Y - padY && y <= r.Y + r.Height + padY;

        const int AnchorX = 960, AnchorY = 470;
        static bool SegmentCrossesHazard(int x2, int y2, int hx, int hy, double clearancePx)
        {
            if (hx < 0 || hy < 0)
                return false;
            double sx = x2 - AnchorX, sy = y2 - AnchorY;
            double segLenSq = sx * sx + sy * sy;
            if (segLenSq < 1e-3)
                return false;
            double hxRel = hx - AnchorX, hyRel = hy - AnchorY;
            double proj = hxRel * sx + hyRel * sy;
            if (proj <= 0)
                return false; // moving away from hazard (safe even if standing right beside spawn doorway)
            double t = Math.Clamp(proj / segLenSq, 0.0, 1.0);
            double px = AnchorX + t * sx - hx;
            double py = AnchorY + t * sy - hy;
            return px * px + py * py <= clearancePx * clearancePx;
        }

        bool HitsHazard(int x, int y)
        {
            foreach (ScreenAvoidZone z in snapshot.AvoidMoveZones)
                if (z.Contains(x, y)) return true;
            foreach (AreaTransitionInfo t in snapshot.AreaTransitions)
            {
                if (t.ScreenX >= 0 && t.ScreenY >= 0 &&
                    (new ScreenAvoidZone(t.Name, t.ScreenX, t.ScreenY, 205, 260, 130).Contains(x, y) ||
                     SegmentCrossesHazard(x, y, t.ScreenX, t.ScreenY, 115.0)))
                    return true;
                if (t.LabelRect is { } lr && RectContainsPadded(lr, x, y))
                    return true;
            }
            foreach (PortalInfo p in snapshot.Portals)
            {
                if (p.ScreenX >= 0 && p.ScreenY >= 0 &&
                    (new ScreenAvoidZone(p.Name, p.ScreenX, p.ScreenY, 185, 230, 115).Contains(x, y) ||
                     SegmentCrossesHazard(x, y, p.ScreenX, p.ScreenY, 100.0)))
                    return true;
                if (p.LabelRect is { } lr && RectContainsPadded(lr, x, y))
                    return true;
            }
            if (extraZones is not null)
                foreach (ScreenAvoidZone z in extraZones)
                    if (z.Contains(x, y)) return true;
            return false;
        }

        if (!HitsHazard(proposed.X, proposed.Y))
            return proposed;

        const int MinX = 160, MaxX = 1760, MinY = 110, MaxY = 860;
        double dx = proposed.X - AnchorX, dy = proposed.Y - AnchorY;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-3) { dx = 0; dy = -1; len = 1; }
        double baseAng = Math.Atan2(dy, dx);

        foreach (double scale in new[] { 0.45, 0.65, 0.25, 1.30, 1.55 })
        {
            int cx = Math.Clamp((int)Math.Round(AnchorX + dx * scale), MinX, MaxX);
            int cy = Math.Clamp((int)Math.Round(AnchorY + dy * scale), MinY, MaxY);
            if (!HitsHazard(cx, cy))
                return (cx, cy);
        }

        foreach (int radius in new[] { 250, 160 })
        {
            foreach (double deg in new[] { 25, -25, 50, -50, 80, -80, 115, -115, 150, -150, 180 })
            {
                double ang = baseAng + deg * Math.PI / 180.0;
                int cx = Math.Clamp((int)Math.Round(AnchorX + Math.Cos(ang) * radius), MinX, MaxX);
                int cy = Math.Clamp((int)Math.Round(AnchorY + Math.Sin(ang) * radius), MinY, MaxY);
                if (!HitsHazard(cx, cy))
                    return (cx, cy);
            }
        }
        return !HitsHazard(960, 620) ? (960, 620) : proposed;
    }

    /// <summary>Click point for walking to / opening an interactable: the entity's own
    /// screen position when already in reach, otherwise a TerrainGrid A* lookahead
    /// waypoint toward its grid cell (mirrors seek steering, never a blind wall click).</summary>
    public static (int X, int Y) ComputeInteractScreenPoint(
        GameSnapshot snapshot, int gridX, int gridY, int screenX, int screenY,
        (int X, int Y) fallbackMove, int stridePx = 300)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        bool hasScreen = screenX >= 0 && screenY >= 0 && screenX < 1920 && screenY < 1080;
        if (snapshot.Terrain is { } terrain &&
            snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0 &&
            gridX >= 0 && gridY >= 0 &&
            terrain.FindNearestWalkable((snapshot.PlayerGridX, snapshot.PlayerGridY)) is { } start)
        {
            int pad = Math.Clamp(Math.Max(96, Math.Max(Math.Abs(gridX - start.X), Math.Abs(gridY - start.Y)) + 32), 96, 220);
            var path = terrain.FindPath(start, (gridX, gridY), padding: pad);
            if (path is { Count: > 0 })
            {
                var wp = terrain.SelectLookaheadWaypoint(start, path, maxLookaheadCells: 48);
                return ProjectGridToPlayableScreen(snapshot.Camera, start, wp, fallbackMove, stridePx);
            }
            if (!hasScreen)
            {
                double dx = gridX - start.X, dy = gridY - start.Y;
                if (dx * dx + dy * dy > 1e-3 &&
                    SelectTerrainExplorePoint(snapshot, fallbackMove, attemptIndex: 0, stridePx,
                        preferredDir: (dx, dy)) is { } steered)
                {
                    return steered;
                }
                return ProjectGridToPlayableScreen(snapshot.Camera, start, (gridX, gridY), fallbackMove, stridePx);
            }
        }
        if (hasScreen)
            return (screenX, screenY);
        if (snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0 && gridX >= 0 && gridY >= 0)
            return ProjectGridToPlayableScreen(snapshot.Camera, (snapshot.PlayerGridX, snapshot.PlayerGridY),
                (gridX, gridY), fallbackMove, stridePx);
        return fallbackMove;
    }

    /// <summary>Computes a playable-viewport click coordinate to step toward a seek target,
    /// routing around obstacles via <see cref="TerrainGrid"/> A* when terrain data is available.</summary>
    public static (int X, int Y) ComputeSeekScreenPoint(GameSnapshot snapshot, MonsterInfo target,
        (int X, int Y) fallbackMove, int stridePx = 280)
    {
        const int AnchorX = 960, AnchorY = 470;
        const int MinX = 220, MaxX = 1700, MinY = 140, MaxY = 820;

        if (snapshot.Terrain is { } terrain &&
            snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0 &&
            target.GridX >= 0 && target.GridY >= 0 &&
            terrain.FindNearestWalkable((snapshot.PlayerGridX, snapshot.PlayerGridY)) is { } start)
        {
            var path = terrain.FindPath(start, (target.GridX, target.GridY), padding: 96);
            if (path is { Count: > 0 })
            {
                var wp = terrain.SelectLookaheadWaypoint(start, path, maxLookaheadCells: 48);
                return ProjectGridToPlayableScreen(snapshot.Camera, start, wp, fallbackMove, stridePx);
            }
        }

        double dx = 0, dy = 0;
        bool hasVector = false;
        if (target.HasScreenPosition && target.ScreenX < 1920 && target.ScreenY < 1080)
        {
            dx = target.ScreenX - AnchorX;
            dy = target.ScreenY - AnchorY;
            hasVector = true;
        }
        else if (target.GridX >= 0 && target.GridY >= 0 && snapshot.PlayerGridX >= 0 && snapshot.PlayerGridY >= 0)
        {
            // PoE isometric camera basis: +screenX ~ (+dgx - dgy), +screenY ~ -(dgx + dgy).
            double dgx = target.GridX - snapshot.PlayerGridX;
            double dgy = target.GridY - snapshot.PlayerGridY;
            dx = dgx - dgy;
            dy = -(dgx + dgy);
            hasVector = true;
        }

        if (!hasVector)
            return fallbackMove;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (!double.IsFinite(len) || len < 1e-3)
            return fallbackMove;

        double step = target.HasScreenPosition ? Math.Min(len, stridePx) : stridePx;
        int sx = (int)Math.Round(AnchorX + dx / len * step);
        int sy = (int)Math.Round(AnchorY + dy / len * step);
        return (Math.Clamp(sx, MinX, MaxX), Math.Clamp(sy, MinY, MaxY));
    }

    private static readonly (int Dx, int Dy)[] CardinalExploreDirs =
    {
        (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1),
    };

    /// <summary>Finds an unvisited, walkable frontier cell around the player and returns both the
    /// resolved goal grid and the A* lookahead click point on screen (never blindly into walls).</summary>
    public static ((int X, int Y) GoalGrid, (int X, int Y) ScreenPoint)? SelectFrontierExploreStep(
        GameSnapshot snapshot,
        ISet<(int X, int Y)> visitedChunks,
        (int X, int Y)? currentGoal,
        (int X, int Y) fallbackMove,
        int chunkSize = 10,
        int stridePx = 340,
        (double Dx, double Dy)? momentumDir = null)
    {
        if (snapshot.Terrain is not { } terrain || snapshot.PlayerGridX < 0 || snapshot.PlayerGridY < 0)
            return null;

        if (terrain.FindNearestWalkable((snapshot.PlayerGridX, snapshot.PlayerGridY)) is not { } start)
            return null;

        if (currentGoal is { } g)
        {
            int d2 = (g.X - start.X) * (g.X - start.X) + (g.Y - start.Y) * (g.Y - start.Y);
            if (d2 > 12 * 12)
            {
                var existingPath = terrain.FindPath(start, g, padding: 96);
                if (existingPath is { Count: > 0 })
                {
                    var wp = terrain.SelectLookaheadWaypoint(start, existingPath, maxLookaheadCells: 48);
                    return (g, ProjectGridToPlayableScreen(snapshot.Camera, start, wp, fallbackMove, stridePx));
                }
            }
        }

        // Preferred grid direction: real travel momentum strongly; fallbackMove only as gentle tie-breaker.
        bool hasMomentum = momentumDir is { } m && m.Dx * m.Dx + m.Dy * m.Dy > 1e-6;
        double prefGx, prefGy;
        if (hasMomentum && momentumDir is { } mom)
        {
            prefGx = mom.Dx;
            prefGy = mom.Dy;
        }
        else
        {
            double sxBias = fallbackMove.X - 960;
            double syBias = fallbackMove.Y - 470;
            prefGx = sxBias - syBias;
            prefGy = -sxBias - syBias;
        }
        double prefLen = Math.Sqrt(prefGx * prefGx + prefGy * prefGy);
        if (prefLen > 1e-3) { prefGx /= prefLen; prefGy /= prefLen; }

        var candidates = new List<((int X, int Y) Cell, double Score)>();
        foreach (int radius in new[] { 110, 80, 55, 35, 18 })
        {
            for (int a = 0; a < 16; a++)
            {
                double ang = a * (Math.PI * 2.0 / 16.0);
                double ux = Math.Cos(ang), uy = Math.Sin(ang);
                int gx = start.X + (int)Math.Round(ux * radius);
                int gy = start.Y + (int)Math.Round(uy * radius);
                int clearance = terrain.GetCellValue(gx, gy);
                if (clearance <= 0 || GridStepCrossesTransition(snapshot, start, (gx, gy)))
                    continue;
                bool unvisited = !visitedChunks.Contains((gx / chunkSize, gy / chunkSize));
                int twoThirdsX = start.X + (int)Math.Round(ux * radius * 0.67);
                int twoThirdsY = start.Y + (int)Math.Round(uy * radius * 0.67);
                bool pathVisited = visitedChunks.Contains((twoThirdsX / chunkSize, twoThirdsY / chunkSize));
                double align = prefLen > 1e-3 ? (ux * prefGx + uy * prefGy) : 0;
                // Commit to deep open frontiers and steady forward heading; only gently break ties before moving.
                double momentumBonus = hasMomentum
                    ? (align >= 0 ? align * 80.0 : align * 140.0)
                    : align * 12.0;
                double score = (unvisited ? 95.0 : 0.0) - (pathVisited ? 45.0 : 0.0) + clearance * 8.0 + momentumBonus + radius * 0.85;
                candidates.Add(((gx, gy), score));
            }
        }

        foreach (var (cell, _) in candidates.OrderByDescending(c => c.Score))
        {
            var path = terrain.FindPath(start, cell, padding: 120);
            if (path is { Count: > 0 })
            {
                var wp = terrain.SelectLookaheadWaypoint(start, path, maxLookaheadCells: 48);
                if (GridStepCrossesTransition(snapshot, start, wp))
                    continue;
                return (cell, ProjectGridToPlayableScreen(snapshot.Camera, start, wp, fallbackMove, stridePx));
            }
        }
        return null;
    }

    private static bool GridStepCrossesTransition(GameSnapshot snapshot, (int X, int Y) start, (int X, int Y) end)
    {
        static bool SegmentHits(int sx, int sy, int ex, int ey, int gx, int gy, double minRadius)
        {
            if (gx < 0 || gy < 0)
                return false;
            double dx = ex - sx, dy = ey - sy;
            double lenSq = dx * dx + dy * dy;
            if (lenSq < 1e-3)
                return false;
            double startDistSq = (gx - sx) * (double)(gx - sx) + (gy - sy) * (double)(gy - sy);
            double endDistSq = (gx - ex) * (double)(gx - ex) + (gy - ey) * (double)(gy - ey);
            double rSq = minRadius * minRadius;
            if (endDistSq <= rSq)
                return true;
            double proj = (gx - sx) * dx + (gy - sy) * dy;
            if (proj <= 0)
                return false;
            double t = Math.Clamp(proj / lenSq, 0.0, 1.0);
            double cx = sx + t * dx - gx, cy = sy + t * dy - gy;
            double closestSq = cx * cx + cy * cy;
            // Reject any step whose forward ray passes within minRadius and closer than where we start.
            return closestSq <= rSq && closestSq < startDistSq - 0.5;
        }

        foreach (AreaTransitionInfo t in snapshot.AreaTransitions)
        {
            if (IsNavigableAreaTransitionName(t.Name) && t.HasGridPosition &&
                SegmentHits(start.X, start.Y, end.X, end.Y, t.GridX, t.GridY, 14.0))
                return true;
        }
        foreach (PortalInfo p in snapshot.Portals)
        {
            if (p.HasGridPosition && SegmentHits(start.X, start.Y, end.X, end.Y, p.GridX, p.GridY, 10.0))
                return true;
        }
        return false;
    }

    /// <summary>Selects a walkable, line-of-sight unstick/explore destination using TerrainGrid,
    /// keeping forward/unvisited bias when available instead of reversing immediately.</summary>
    public static (int X, int Y)? SelectTerrainExplorePoint(GameSnapshot snapshot,
        (int X, int Y) fallbackMove, int attemptIndex, int stridePx = 320,
        (double Dx, double Dy)? preferredDir = null, ISet<(int X, int Y)>? visitedChunks = null, int chunkSize = 10)
    {
        if (snapshot.Terrain is not { } terrain || snapshot.PlayerGridX < 0 || snapshot.PlayerGridY < 0)
            return null;

        if (terrain.FindNearestWalkable((snapshot.PlayerGridX, snapshot.PlayerGridY)) is not { } start)
            return null;
        bool hasPref = preferredDir is { } pd && pd.Dx * pd.Dx + pd.Dy * pd.Dy > 1e-6;
        double targetX = 0, targetY = 0;
        if (hasPref && preferredDir is { } pd2)
        {
            double baseAng = Math.Atan2(pd2.Dy, pd2.Dx);
            double sweep = attemptIndex == 0
                ? 0
                : ((attemptIndex + 1) / 2) * (attemptIndex % 2 == 1 ? 1 : -1) * (Math.PI / 4.0);
            targetX = Math.Cos(baseAng + sweep);
            targetY = Math.Sin(baseAng + sweep);
        }

        (int X, int Y)? bestCell = null;
        double bestScore = double.NegativeInfinity;
        (int X, int Y)? bestAwayFallback = null;
        double bestAwayScore = double.NegativeInfinity;
        for (int i = 0; i < CardinalExploreDirs.Length; i++)
        {
            var (dx, dy) = CardinalExploreDirs[(attemptIndex + i) % CardinalExploreDirs.Length];
            double dirLen = Math.Sqrt(dx * dx + dy * dy);
            double alignScore = hasPref ? ((dx / dirLen) * targetX + (dy / dirLen) * targetY) * 45.0 : -i * 60.0;
            foreach (int dist in new[] { 24, 14 })
            {
                int gx = start.X + dx * dist;
                int gy = start.Y + dy * dist;
                int clearance = terrain.GetCellValue(gx, gy);
                if (clearance <= 0 || !terrain.HasClearLine(start, (gx, gy)))
                    continue;
                bool unvisited = visitedChunks is not null && !visitedChunks.Contains((gx / chunkSize, gy / chunkSize));
                double score = (hasPref ? clearance * 6.0 : clearance * 10.0) + dist * 0.25 + alignScore + (unvisited ? 25.0 : 0.0);
                if (GridStepCrossesTransition(snapshot, start, (gx, gy)))
                {
                    bool movesAwayFromAll = true;
                    foreach (AreaTransitionInfo t in snapshot.AreaTransitions)
                    {
                        if (!IsNavigableAreaTransitionName(t.Name) || !t.HasGridPosition) continue;
                        long s2 = (long)(t.GridX - start.X) * (t.GridX - start.X) + (long)(t.GridY - start.Y) * (t.GridY - start.Y);
                        long e2 = (long)(t.GridX - gx) * (t.GridX - gx) + (long)(t.GridY - gy) * (t.GridY - gy);
                        if (e2 <= s2) { movesAwayFromAll = false; break; }
                    }
                    if (movesAwayFromAll && score > bestAwayScore)
                    {
                        bestAwayScore = score;
                        bestAwayFallback = (gx, gy);
                    }
                    continue;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    bestCell = (gx, gy);
                }
                break;
            }
        }
        return (bestCell ?? bestAwayFallback) is { } cell
            ? ProjectGridToPlayableScreen(snapshot.Camera, start, cell, fallbackMove, stridePx)
            : null;
    }

    /// <summary>Projects a target grid cell to a safe playable-viewport click coordinate using
    /// CameraViewData when present, enforcing a minimum forward stride away from the character.</summary>
    public static (int X, int Y) ProjectGridToPlayableScreen(CameraViewData? cam,
        (int X, int Y) playerGrid, (int X, int Y) targetGrid, (int X, int Y) fallbackMove, int stridePx = 340)
    {
        const int AnchorX = 960, AnchorY = 470;
        const int MinX = 220, MaxX = 1700, MinY = 140, MaxY = 820;
        const double MinClickDistPx = 240.0;

        if (cam is not null && Atlas.Core.Memory.WorldScreenProjection.TryProjectWorldUnclamped(
                targetGrid.X * cam.WorldToGridRatio, targetGrid.Y * cam.WorldToGridRatio, cam.DefaultWorldZ,
                cam.Matrix, cam.TanHalfFovY, cam.ScreenWidth, cam.ScreenHeight,
                out double rawX, out double rawY))
        {
            double originX = AnchorX, originY = AnchorY;
            if (Atlas.Core.Memory.WorldScreenProjection.TryProjectWorldUnclamped(
                    playerGrid.X * cam.WorldToGridRatio, playerGrid.Y * cam.WorldToGridRatio, cam.DefaultWorldZ,
                    cam.Matrix, cam.TanHalfFovY, cam.ScreenWidth, cam.ScreenHeight,
                    out double px, out double py))
            {
                originX = px;
                originY = py;
            }

            double dx = rawX - originX, dy = rawY - originY;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (double.IsFinite(len) && len >= 1e-3)
            {
                if (len >= MinClickDistPx && rawX >= MinX && rawX <= MaxX && rawY >= MinY && rawY <= MaxY)
                    return ((int)Math.Round(rawX), (int)Math.Round(rawY));
                double step = Math.Max(MinClickDistPx, Math.Min(len, stridePx));
                int sx = (int)Math.Round(originX + dx / len * step);
                int sy = (int)Math.Round(originY + dy / len * step);
                return (Math.Clamp(sx, MinX, MaxX), Math.Clamp(sy, MinY, MaxY));
            }
        }

        double dgx = targetGrid.X - playerGrid.X, dgy = targetGrid.Y - playerGrid.Y;
        double idx = dgx - dgy, idy = -(dgx + dgy);
        double ilen = Math.Sqrt(idx * idx + idy * idy);
        if (!double.IsFinite(ilen) || ilen < 1e-3)
            return fallbackMove;
        int fx = (int)Math.Round(AnchorX + idx / ilen * stridePx);
        int fy = (int)Math.Round(AnchorY + idy / ilen * stridePx);
        return (Math.Clamp(fx, MinX, MaxX), Math.Clamp(fy, MinY, MaxY));
    }
}
