using System.Buffers.Binary;
using Atlas.Core.Runtime;

namespace Atlas.Core.Memory;

/// <summary>Resolution diagnostics from a successful live walk (for `live-info`).</summary>
public sealed record LiveDiagnostics(
    string PatternUsed,
    long SlotAddress,
    long GameStates,
    long InGameState,
    long AreaInstance,
    long LocalPlayer,
    long ComponentListOffset,
    int ComponentCount,
    int HealthCurrent,
    int HealthMax,
    int ManaCurrent,
    int ManaMax,
    int EnergyShieldCurrent,
    int EnergyShieldMax);

public sealed record CalibrationPosition(float X, float Z);

public sealed record CalibrationLoot(string Entity, string Name, CalibrationPosition Position);

public readonly record struct CalibrationPlayerFields(int GridX, int GridZ, float RawFirst, float RawSecond);

public sealed record CalibrationFrame(string Area, string Player, CalibrationPosition PlayerPosition,
    CalibrationPlayerFields PlayerFields, IReadOnlyList<CalibrationLoot> Loot);

/// <summary>One candidate memory field on LocalPlayer matching an expected character level.</summary>
public sealed record PlayerLevelCandidate(
    long ComponentVtableRva,
    long Offset,
    bool IsByte,
    int Value,
    bool IsPlayerExclusive,
    string SourceNote);

/// <summary>
/// Live read-only provider: resolves GameStates via AOB patterns,
/// walks GameStates → InGameState → AreaInstance → LocalPlayer →
/// components → Life vitals, driven entirely by <see cref="OffsetsFile"/>.
/// Enumerates monsters and loot; screen targeting is disabled until calibrated.
/// </summary>
public sealed class LiveGameStateProvider : IGameStateProvider
{
    private readonly IMemoryReader _reader;
    private readonly long _moduleBase;
    private readonly byte[] _moduleImage;
    private readonly OffsetsFile _offsets;
    private long? _componentListOffset;
    private int _tick;
    private List<(GameStatesPatternEntry Entry, long Hit)>? _chainCandidates;
    private long _cachedAreaInstance;
    private TerrainGrid? _cachedTerrain;
    private bool _terrainAttempted;
    private long _cachedUiElements;
    private long _cachedInvGridElement;
    private readonly Dictionary<long, EntityCacheEntry> _entityCache = new();
    private readonly Dictionary<long, (long ItemEntity, string ItemName)?> _worldItemCache = new();

    private sealed class EntityCacheEntry
    {
        public long DetailsPtr { get; init; }
        public string? Name { get; init; }
        public long? PositionedComponent { get; set; }
        public long? LifeComponent { get; set; }
        public long? RenderComponent { get; set; }
    }

    public LiveGameStateProvider(IMemoryReader reader, long moduleBase, byte[] moduleImage, OffsetsFile offsets)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _moduleBase = moduleBase;
        _moduleImage = moduleImage ?? throw new ArgumentNullException(nameof(moduleImage));
        _offsets = offsets ?? throw new ArgumentNullException(nameof(offsets));
    }

    /// <summary>Diagnostics from the most recent successful walk.</summary>
    public LiveDiagnostics? LastDiagnostics { get; private set; }

    /// <summary>Projection selection; disabled/unknown modes never produce targets.</summary>
    public string ScreenProjectionMode => _offsets.ScreenProjectionMode;

    public GameSnapshot Next() => ReadSnapshot(null, out _);

    /// <summary>Read the same positions that feed live projection, including WorldItem grid fallback.</summary>
    public CalibrationFrame ReadCalibrationFrame()
    {
        if (_offsets.EntityListOffset == 0)
            throw new InvalidDataException("Calibration requires the entity list offset.");

        var loot = new List<CalibrationLoot>();
        ReadSnapshot(loot, out var playerReading);
        var diagnostics = LastDiagnostics!;
        var player = playerReading ?? throw new InvalidDataException("Player position unavailable.");
        return new CalibrationFrame($"0x{diagnostics.AreaInstance:X}", $"0x{diagnostics.LocalPlayer:X}",
            player.Position, player.Fields, loot);
    }

    private GameSnapshot ReadSnapshot(List<CalibrationLoot>? calibrationLoot,
        out (CalibrationPosition Position, CalibrationPlayerFields Fields)? calibrationPlayer)
    {
        (LiveDiagnostics diag, _) = Walk();
        LastDiagnostics = diag;
        _tick++;
        calibrationPlayer = null;
        if (diag.AreaInstance != _cachedAreaInstance)
        {
            _cachedAreaInstance = diag.AreaInstance;
            _cachedTerrain = null;
            _terrainAttempted = false;
            _cachedInvGridElement = 0;
            _entityCache.Clear();
            _worldItemCache.Clear();
        }

        double hp = diag.HealthMax > 0 ? diag.HealthCurrent * 100d / diag.HealthMax : 100d;
        double mp = diag.ManaMax > 0 ? diag.ManaCurrent * 100d / diag.ManaMax : 100d;

        List<MonsterInfo> monsters = new();
        List<LootInfo> loot = new();
        List<ChestInfo> chests = new();
        List<AreaTransitionInfo> transitions = new();
        List<InteractableInfo> interactables = new();
        List<ScreenAvoidZone> avoidMoveZones = new();
        List<PortalInfo> portals = new();
        List<TownNpcInfo> townNpcs = new();
        (string areaName, bool inTown) = ReadWorldAreaInfo(diag.AreaInstance);
        (VendorUiState vendorUi, List<(string Meta, UiScreenRect Rect)>? worldLabels, long invGridEl) =
            ReadVendorUiAndLabels(diag.InGameState);
        InventoryState? inventory = ReadMainInventory(diag.AreaInstance, invGridEl);
        bool observationComplete = true;
        string observationStatus = "complete";
        int playerGridX = -1, playerGridY = -1;
        TerrainGrid? terrain = null;
        CameraViewData? cameraView = null;
        if (_offsets.EntityListOffset != 0)
        {
            try
            {
                var playerWorld = ReadPositioned(diag.LocalPlayer, diag.ComponentListOffset, out var playerFields);
                var playerRender = _offsets.RenderComponentVtableRva != 0
                    ? ReadRenderWorldPosition(diag.LocalPlayer, diag.ComponentListOffset, null)
                    : null;
                if (playerRender is { } pr0 && _offsets.WorldToGridRatio > 1e-6)
                {
                    playerGridX = (int)Math.Round(pr0.Wx / _offsets.WorldToGridRatio);
                    playerGridY = (int)Math.Round(pr0.Wy / _offsets.WorldToGridRatio);
                }
                else if (playerWorld is { } pw0)
                {
                    playerGridX = (int)Math.Round(pw0.X);
                    playerGridY = (int)Math.Round(pw0.Z);
                }
                if (calibrationLoot is not null && playerWorld is { } player)
                    calibrationPlayer = (new CalibrationPosition(player.X, player.Z), playerFields);
                (float[]? matrix, double tanHalfFovY) = ReadCameraState(diag.InGameState);
                if (matrix is { Length: 16 } && tanHalfFovY > 1e-6)
                {
                    double wz = playerRender?.Wz ?? _offsets.DefaultWorldZ;
                    cameraView = new CameraViewData(matrix, tanHalfFovY, _offsets.WorldToGridRatio, wz,
                        _offsets.ScreenWidth, _offsets.ScreenHeight);
                }
                terrain = ReadTerrainGridCached(diag.AreaInstance);
                var effectivePlayerWorld = playerRender is { } pr1 && _offsets.WorldToGridRatio > 1e-6
                    ? ((float)(pr1.Wx / _offsets.WorldToGridRatio), (float)(pr1.Wy / _offsets.WorldToGridRatio))
                    : playerWorld;
                EnumerateEntities(diag.AreaInstance, diag.LocalPlayer, diag.ComponentListOffset,
                    effectivePlayerWorld, matrix, tanHalfFovY, inTown, worldLabels,
                    monsters, loot, calibrationLoot, chests, transitions, interactables, avoidMoveZones, portals, townNpcs);
            }
            catch (Exception ex) when (calibrationLoot is null && ex is (InvalidDataException or IOException))
            {
                observationComplete = false;
                observationStatus = "entity enumeration failed: " + ex.Message;
            }
        }
        else
        {
            observationComplete = false;
            observationStatus = "entity enumeration disabled";
        }
        return new GameSnapshot(_tick, hp, mp, monsters, loot, observationComplete, observationStatus,
            playerGridX, playerGridY, diag.AreaInstance, terrain, cameraView)
        {
            Chests = chests,
            AreaTransitions = transitions,
            Interactables = interactables,
            AvoidMoveZones = avoidMoveZones,
            PlayerLevel = ReadPlayerLevel(diag.LocalPlayer, diag.ComponentListOffset),
            AreaName = areaName,
            InTown = inTown,
            Inventory = inventory,
            Portals = portals,
            TownNpcs = townNpcs,
            VendorUi = vendorUi,
        };
    }

    // MSVC std::_Tree_node layout (isnil flag at +0x19 verified in disassembly).
    private const long NodeLeft = 0x00;
    private const long NodeParent = 0x08;
    private const long NodeRight = 0x10;
    private const long NodeIsnil = 0x19;
    private const long NodeValueEntity = 0x28;
    private const int MaxEnumeratedNodes = 20000;

    private void EnumerateEntities(
        long areaInstance,
        long localPlayer,
        long componentListOffset,
        (float X, float Z)? playerWorld,
        float[]? cameraMatrix,
        double tanHalfFovY,
        bool inTown,
        List<(string Meta, UiScreenRect Rect)>? worldLabels,
        List<MonsterInfo> monsters,
        List<LootInfo> loot,
        List<CalibrationLoot>? calibrationLoot,
        List<ChestInfo> chests,
        List<AreaTransitionInfo> transitions,
        List<InteractableInfo> interactables,
        List<ScreenAvoidZone> avoidMoveZones,
        List<PortalInfo> portals,
        List<TownNpcInfo> townNpcs)
    {
        long head = _reader.ReadPointer(areaInstance + _offsets.EntityListOffset);
        if (!IsSane(head))
            return;
        long root = _reader.ReadPointer(head + NodeParent);
        if (!IsSane(root) || root == head)
            return;

        var visited = new HashSet<long>();
        var stack = new Stack<long>();
        stack.Push(root);
        while (stack.Count > 0 && visited.Count < MaxEnumeratedNodes)
        {
            long node = stack.Pop();
            if (!visited.Add(node))
                continue;
            byte isnil = _reader.ReadBytes(node + NodeIsnil, 1)[0];
            if (isnil != 0)
                continue;

            long left = _reader.ReadPointer(node + NodeLeft);
            long right = _reader.ReadPointer(node + NodeRight);
            if (IsSane(left))
                stack.Push(left);
            if (IsSane(right))
                stack.Push(right);

            long entity;
            EntityCacheEntry? cached;
            string? name;
            try
            {
                entity = _reader.ReadPointer(node + NodeValueEntity);
                if (!IsSane(entity) || entity == localPlayer)
                    continue;
                cached = GetOrReadEntityCache(entity);
                name = cached?.Name;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                continue; // skip unreadable entity, keep enumerating
            }
            if (name is null)
                continue;
            string shortName = name[(name.LastIndexOf('/') + 1)..];
            bool isMonsterEntity = name.StartsWith("Metadata/Monsters/", StringComparison.Ordinal) &&
                                   !name.Contains("/Objects/", StringComparison.OrdinalIgnoreCase);
            bool isPortal = !isMonsterEntity && name.Contains("MultiplexPortal", StringComparison.Ordinal);
            bool isTownNpc = inTown && !isMonsterEntity && IsTownVendorCandidateName(name);
            InteractableKind? interactKind = isMonsterEntity || isPortal || isTownNpc ? null : InteractableClassifier.Classify(name);
            bool isCheckpoint = !isMonsterEntity && name.Contains("Checkpoint", StringComparison.OrdinalIgnoreCase);
            bool relevant = isMonsterEntity ||
                            isCheckpoint ||
                            isPortal ||
                            isTownNpc ||
                            ChestClassifier.ClassifyChest(name) == true ||
                            interactKind is not null ||
                            (name.Contains("AreaTransition", StringComparison.Ordinal) &&
                             CombatPlanner.IsNavigableAreaTransitionName(name)) ||
                            name.Equals("Metadata/MiscellaneousObjects/WorldItem", StringComparison.Ordinal) ||
                            name.Contains("/Items/", StringComparison.Ordinal);
            if (!relevant)
                continue;

            (float X, float Z)? world;
            try
            {
                world = ReadPositioned(entity, componentListOffset, cached, out _);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                world = null;
            }
            (float Wx, float Wy, float Wz)? renderPos = _offsets.RenderComponentVtableRva != 0
                ? ReadRenderWorldPosition(entity, componentListOffset, cached)
                : null;
            (float X, float Z)? entityWorld = renderPos is { } rp && _offsets.WorldToGridRatio > 1e-6
                ? ((float)(rp.Wx / _offsets.WorldToGridRatio), (float)(rp.Wy / _offsets.WorldToGridRatio))
                : world;
            if (world is null)
                world = entityWorld;
            int distance = entityWorld is { } w && playerWorld is { } pw
                ? (int)Math.Round(Math.Sqrt((w.X - pw.X) * (w.X - pw.X) + (w.Z - pw.Z) * (w.Z - pw.Z)))
                : int.MaxValue;
            (int Sx, int Sy) screen = renderPos is { } rp2 && _offsets.ScreenProjectionMode == "viewfov"
                ? WorldScreenProjection.ProjectWorld(_offsets, rp2.Wx, rp2.Wy, rp2.Wz, cameraMatrix, tanHalfFovY)
                : entityWorld is { } w2
                    ? ProjectScreen(w2.X, w2.Z, playerWorld, cameraMatrix, tanHalfFovY)
                    : (-1, -1);
            if (isMonsterEntity)
            {
                (bool? alive, int hpCur, int hpMax, int esCur, int esMax) = ReadMonsterLife(entity, componentListOffset, cached);
                bool? hostile = MonsterClassifier.ClassifyHostile(name);
                bool targetable = ReadInteractableActiveState(entity, componentListOffset, requireTargetableIfPresent: true) != false;
                int mgx = entityWorld is { } mw && (mw.X != 0 || mw.Z != 0) ? (int)Math.Round(mw.X) : -1;
                int mgy = entityWorld is { } mw2 && (mw2.X != 0 || mw2.Z != 0) ? (int)Math.Round(mw2.Z) : -1;
                monsters.Add(new MonsterInfo(
                    shortName, distance,
                    name.Contains("Boss", StringComparison.OrdinalIgnoreCase),
                    alive, hostile, screen.Sx, screen.Sy, hpCur, hpMax, mgx, mgy,
                    MonsterClassifier.LevelFromName(shortName), esCur, esMax, targetable));
            }
            else if (ChestClassifier.ClassifyChest(name) == true)
            {
                int cgx = entityWorld is { } cw && (cw.X != 0 || cw.Z != 0) ? (int)Math.Round(cw.X) : -1;
                int cgy = entityWorld is { } cw2 && (cw2.X != 0 || cw2.Z != 0) ? (int)Math.Round(cw2.Z) : -1;
                chests.Add(new ChestInfo(
                    shortName, distance, ReadChestIsOpen(entity, componentListOffset),
                    screen.Sx, screen.Sy, cgx, cgy, MatchNearestWorldLabel(worldLabels, name, screen.Sx, screen.Sy)));
            }
            else if (name.Contains("AreaTransition", StringComparison.Ordinal) &&
                     CombatPlanner.IsNavigableAreaTransitionName(name))
            {
                bool? visibleActive = ReadInteractableActiveState(entity, componentListOffset, requireTargetableIfPresent: false);
                if (visibleActive == false)
                    continue;
                int tgx = entityWorld is { } tw && (tw.X != 0 || tw.Z != 0) ? (int)Math.Round(tw.X) : -1;
                int tgy = entityWorld is { } tw2 && (tw2.X != 0 || tw2.Z != 0) ? (int)Math.Round(tw2.Z) : -1;
                transitions.Add(new AreaTransitionInfo(shortName, distance, screen.Sx, screen.Sy, tgx, tgy,
                    MatchNearestWorldLabel(worldLabels, name, screen.Sx, screen.Sy)));
            }
            else if (isCheckpoint)
            {
                if (screen.Sx >= 0 && screen.Sy >= 0 &&
                    ReadInteractableActiveState(entity, componentListOffset, requireTargetableIfPresent: false) != false)
                {
                    avoidMoveZones.Add(new ScreenAvoidZone(shortName, screen.Sx, screen.Sy));
                }
            }
            else if (interactKind is { } kind)
            {
                if (ReadInteractableActiveState(entity, componentListOffset, requireTargetableIfPresent: true) == true)
                {
                    int igx = entityWorld is { } iw && (iw.X != 0 || iw.Z != 0) ? (int)Math.Round(iw.X) : -1;
                    int igy = entityWorld is { } iw2 && (iw2.X != 0 || iw2.Z != 0) ? (int)Math.Round(iw2.Z) : -1;
                    interactables.Add(new InteractableInfo(shortName, kind, distance, true, screen.Sx, screen.Sy, igx, igy,
                        MatchNearestWorldLabel(worldLabels, name, screen.Sx, screen.Sy)));
                }
            }
            else if (isPortal)
            {
                if (ReadInteractableActiveState(entity, componentListOffset, requireTargetableIfPresent: true) != false)
                {
                    int pgx = entityWorld is { } pw2 && (pw2.X != 0 || pw2.Z != 0) ? (int)Math.Round(pw2.X) : -1;
                    int pgy = entityWorld is { } pw3 && (pw3.X != 0 || pw3.Z != 0) ? (int)Math.Round(pw3.Z) : -1;
                    portals.Add(new PortalInfo(shortName, distance, screen.Sx, screen.Sy, pgx, pgy,
                        MatchNearestWorldLabel(worldLabels, name, screen.Sx, screen.Sy)));
                }
            }
            else if (isTownNpc)
            {
                if (ReadInteractableActiveState(entity, componentListOffset, requireTargetableIfPresent: true) == true)
                {
                    int ngx = entityWorld is { } nw && (nw.X != 0 || nw.Z != 0) ? (int)Math.Round(nw.X) : -1;
                    int ngy = entityWorld is { } nw2 && (nw2.X != 0 || nw2.Z != 0) ? (int)Math.Round(nw2.Z) : -1;
                    townNpcs.Add(new TownNpcInfo(shortName, name, distance, IsKnownVendorNpcName(shortName),
                        screen.Sx, screen.Sy, ngx, ngy, MatchNearestWorldLabel(worldLabels, name, screen.Sx, screen.Sy)));
                }
            }
            else if (name.Equals("Metadata/MiscellaneousObjects/WorldItem", StringComparison.Ordinal))
            {
                // Ground item: resolve the wrapped item entity for its name/position.
                (long ItemEntity, string ItemName)? resolved = ResolveWorldItemCached(entity, componentListOffset);
                string lootName = NormalizeLootName(
                    resolved is { } r ? r.ItemName[(r.ItemName.LastIndexOf('/') + 1)..] : shortName);
                if (world is null)
                    world = ReadWorldItemPosition(entity, componentListOffset);
                if (world is null && resolved is { } r2)
                    world = ReadPositioned(r2.ItemEntity, componentListOffset);
                if (world is { } w3 && playerWorld is { } pw3)
                {
                    distance = (int)Math.Round(Math.Sqrt((w3.X - pw3.X) * (w3.X - pw3.X) + (w3.Z - pw3.Z) * (w3.Z - pw3.Z)));
                    screen = ProjectScreen(w3.X, w3.Z, playerWorld, cameraMatrix, tanHalfFovY);
                }
                int lgx = world is { } gw && (gw.X != 0 || gw.Z != 0) ? (int)Math.Round(gw.X) : -1;
                int lgy = world is { } gw2 && (gw2.X != 0 || gw2.Z != 0) ? (int)Math.Round(gw2.Z) : -1;
                string itemMetadata = resolved is { } rm ? rm.ItemName : name;
                ItemRarity rarity = resolved is { } rr
                    ? ReadItemRarity(rr.ItemEntity, componentListOffset)
                    : ReadItemRarity(entity, componentListOffset);
                bool isCurrency = LootFilter.IsCurrencyMetadata(itemMetadata);
                loot.Add(new LootInfo(lootName, distance, isCurrency || rarity is ItemRarity.Rare or ItemRarity.Unique,
                    screen.Sx, screen.Sy, lgx, lgy, rarity, isCurrency,
                    MatchNearestWorldLabel(worldLabels, itemMetadata, screen.Sx, screen.Sy) ??
                    MatchNearestWorldLabel(worldLabels, name, screen.Sx, screen.Sy)));
                if (calibrationLoot is not null && world is { } position)
                    calibrationLoot.Add(new CalibrationLoot($"0x{entity:X}", lootName, new CalibrationPosition(position.X, position.Z)));
            }
            else
            {
                int lgx = entityWorld is { } gw && (gw.X != 0 || gw.Z != 0) ? (int)Math.Round(gw.X) : -1;
                int lgy = entityWorld is { } gw2 && (gw2.X != 0 || gw2.Z != 0) ? (int)Math.Round(gw2.Z) : -1;
                ItemRarity rarity = ReadItemRarity(entity, componentListOffset);
                bool isCurrency = LootFilter.IsCurrencyMetadata(name);
                loot.Add(new LootInfo(NormalizeLootName(shortName), distance,
                    isCurrency || rarity is ItemRarity.Rare or ItemRarity.Unique,
                    screen.Sx, screen.Sy, lgx, lgy, rarity, isCurrency,
                    MatchNearestWorldLabel(worldLabels, name, screen.Sx, screen.Sy)));
            }
        }
    }

    /// <summary>
    /// Finds the Positioned component by its grid/world field consistency:
    /// int32 grid pair at +GridX, float world pair at +WorldX approximating
    /// the ints (either axis order). Returns world (x, z) floats.
    /// </summary>
    private (float X, float Z)? ReadPositioned(long entity, long componentListOffset) =>
        ReadPositioned(entity, componentListOffset, null, out _);

    private (float X, float Z)? ReadPositioned(long entity, long componentListOffset, out CalibrationPlayerFields fields) =>
        ReadPositioned(entity, componentListOffset, null, out fields);

    private (float X, float Z)? ReadPositioned(long entity, long componentListOffset,
        EntityCacheEntry? cache, out CalibrationPlayerFields fields)
    {
        fields = default;
        if (cache?.PositionedComponent is { } cachedPos &&
            TryReadPositionedAt(cachedPos, out var cachedResult, out fields))
        {
            return cachedResult;
        }
        if (cache is not null)
            cache.PositionedComponent = null;

        List<long> components;
        try
        {
            components = ReadComponentList(entity, componentListOffset);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }

        foreach (long component in components)
        {
            if (TryReadPositionedFields(component, out var directPos, out fields))
            {
                if (cache is not null) cache.PositionedComponent = component;
                return directPos;
            }
        }
        // Vtable-tier fallback: Positioned component identified by type, grid ints read directly.
        // Covers entities whose float pair does not mirror the ints.
        long? posComp = FindByVtable(components, _offsets.PositionedComponentVtableRva);
        if (posComp is { } pc && TryReadPositionedVtableGrid(pc, out var vtPos, out fields))
        {
            if (cache is not null) cache.PositionedComponent = pc;
            return vtPos;
        }
        return null;
    }

    private bool TryReadPositionedAt(long component, out (float X, float Z) pos, out CalibrationPlayerFields fields)
    {
        if (TryReadPositionedFields(component, out pos, out fields))
            return true;
        if (_offsets.PositionedComponentVtableRva != 0)
        {
            try
            {
                if (_reader.ReadPointer(component) == _moduleBase + _offsets.PositionedComponentVtableRva &&
                    TryReadPositionedVtableGrid(component, out pos, out fields))
                    return true;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException) { }
        }
        pos = default;
        fields = default;
        return false;
    }

    private bool TryReadPositionedFields(long component, out (float X, float Z) pos, out CalibrationPlayerFields fields)
    {
        pos = default;
        fields = default;
        try
        {
            int gx = _reader.ReadInt32(component + _offsets.PositionedGridXOffset);
            int gy = _reader.ReadInt32(component + _offsets.PositionedGridXOffset + 4);
            if (gx is < 0 or > 1_000_000 || gy is < 0 or > 1_000_000)
                return false;
            if (gx == 0 && gy == 0)
                return false; // zero-filled components must not false-match as positioned
            float fx = ReadSingle(component + _offsets.PositionedWorldXOffset);
            float fz = ReadSingle(component + _offsets.PositionedWorldXOffset + 4);
            if (!float.IsFinite(fx) || !float.IsFinite(fz))
                return false;
            bool direct = Math.Abs(fx - gx) < 2f && Math.Abs(fz - gy) < 2f;
            bool reversed = Math.Abs(fx - gy) < 2f && Math.Abs(fz - gx) < 2f;
            if (direct || reversed)
            {
                fields = new CalibrationPlayerFields(gx, gy, fx, fz);
                pos = direct ? (fx, fz) : (fz, fx);
                return true;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { }
        return false;
    }

    private bool TryReadPositionedVtableGrid(long pc, out (float X, float Z) pos, out CalibrationPlayerFields fields)
    {
        pos = default;
        fields = default;
        try
        {
            int gx = _reader.ReadInt32(pc + _offsets.PositionedGridXOffset);
            int gy = _reader.ReadInt32(pc + _offsets.PositionedGridXOffset + 4);
            if ((gx != 0 || gy != 0) && gx is >= 0 and <= 1_000_000 && gy is >= 0 and <= 1_000_000)
            {
                fields = new CalibrationPlayerFields(gx, gy, gx, gy);
                pos = (gx, gy);
                return true;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { }
        return false;
    }

    /// <summary>First component whose vtable equals moduleBase+rva (0 = disabled).</summary>
    private long? FindByVtable(List<long> components, long vtableRva)
    {
        if (vtableRva == 0)
            return null;
        long target = _moduleBase + vtableRva;
        foreach (long component in components)
        {
            try
            {
                if (_reader.ReadPointer(component) == target)
                    return component;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException) { }
        }
        return null;
    }

    /// <summary>Reads character level from the configured player-level component.
    /// -1 when unconfigured (0/-1 = not live-measured) or out of range 1..200.</summary>
    private int ReadPlayerLevel(long localPlayer, long componentListOffset)
    {
        if (_offsets.PlayerLevelComponentVtableRva == 0 || _offsets.PlayerLevelOffset < 0 || localPlayer == 0)
            return -1;
        try
        {
            List<long> components = ReadComponentList(localPlayer, componentListOffset);
            long? comp = FindByVtable(components, _offsets.PlayerLevelComponentVtableRva);
            if (comp is not { } c)
                return -1;
            int level = _offsets.PlayerLevelIsByte
                ? _reader.ReadBytes(c + _offsets.PlayerLevelOffset, 1)[0]
                : _reader.ReadInt32(c + _offsets.PlayerLevelOffset);
            return level is >= 1 and <= 200 ? level : -1;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return -1;
        }
    }

    /// <summary>Read-only scan of LocalPlayer component fields for character-level candidates
    /// (compares component vtables against other entities so player-exclusive components rank first).</summary>
    public IReadOnlyList<PlayerLevelCandidate> ScanPlayerLevelCandidates(int? expectedLevel = null)
    {
        LiveDiagnostics diag = LastDiagnostics ?? Walk().Item1;
        if (diag.LocalPlayer == 0 || diag.ComponentListOffset == 0)
            return Array.Empty<PlayerLevelCandidate>();

        var sharedVtables = new HashSet<long>();
        IEnumerable<long> otherEntities = _entityCache.Count > 0
            ? _entityCache.Keys
            : EnumerateEntityPointers(diag.AreaInstance);
        int checkedEntities = 0;
        foreach (long ent in otherEntities)
        {
            if (ent == diag.LocalPlayer)
                continue;
            if (++checkedEntities > 32)
                break;
            try
            {
                foreach (long c in ReadComponentList(ent, diag.ComponentListOffset))
                {
                    long vt = _reader.ReadPointer(c);
                    if (vt >= _moduleBase && vt < _moduleBase + _moduleImage.Length)
                        sharedVtables.Add(vt - _moduleBase);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException) { }
        }

        var results = new List<PlayerLevelCandidate>();
        try
        {
            List<long> playerComps = ReadComponentList(diag.LocalPlayer, diag.ComponentListOffset);
            for (int ci = 0; ci < playerComps.Count; ci++)
            {
                long c = playerComps[ci];
                long vt = _reader.ReadPointer(c);
                long rva = vt >= _moduleBase && vt < _moduleBase + _moduleImage.Length ? vt - _moduleBase : 0;
                if (rva == 0)
                    continue;
                bool playerExclusive = !sharedVtables.Contains(rva);
                byte[] block;
                try { block = _reader.ReadBytes(c, 0x2400); }
                catch (Exception ex) when (ex is InvalidDataException or IOException) { continue; }

                int targetMin = expectedLevel ?? 2;
                int targetMax = expectedLevel ?? 100;
                for (int off = 8; off <= block.Length - 4; off += 4)
                {
                    int v32 = BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(off, 4));
                    if (v32 >= targetMin && v32 <= targetMax)
                    {
                        results.Add(new PlayerLevelCandidate(rva, off, false, v32, playerExclusive,
                            $"comp[{ci}] vt=0x{rva:X} +0x{off:X} int32={v32}{(playerExclusive ? " (player-only)" : "")}"));
                    }
                }
                if (playerExclusive && expectedLevel is >= 1 and <= 200)
                {
                    for (int off = 8; off < Math.Min(0x800, block.Length); off++)
                    {
                        byte vb = block[off];
                        if (vb == expectedLevel.Value && (off % 4 != 0 || BinaryPrimitives.ReadInt32LittleEndian(block.AsSpan(off, 4)) != vb))
                        {
                            results.Add(new PlayerLevelCandidate(rva, off, true, vb, true,
                                $"comp[{ci}] vt=0x{rva:X} +0x{off:X} uint8={vb} (player-only)"));
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { }

        return results
            .OrderByDescending(r => r.IsPlayerExclusive)
            .ThenBy(r => r.IsByte)
            .ThenBy(r => r.Offset)
            .Take(80)
            .ToList();
    }

    private IEnumerable<long> EnumerateEntityPointers(long areaInstance)
    {
        if (_offsets.EntityListOffset == 0 || areaInstance == 0)
            yield break;
        long head = 0;
        long root = 0;
        try
        {
            head = _reader.ReadPointer(areaInstance + _offsets.EntityListOffset);
            if (IsSane(head))
                root = _reader.ReadPointer(head + NodeParent);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { yield break; }

        if (!IsSane(root) || root == head)
            yield break;

        var visited = new HashSet<long>();
        var stack = new Stack<long>();
        stack.Push(root);
        while (stack.Count > 0 && visited.Count < MaxEnumeratedNodes)
        {
            long node = stack.Pop();
            if (!visited.Add(node))
                continue;
            long ent = 0;
            try
            {
                if (_reader.ReadBytes(node + NodeIsnil, 1)[0] != 0)
                    continue;
                long left = _reader.ReadPointer(node + NodeLeft);
                long right = _reader.ReadPointer(node + NodeRight);
                if (IsSane(left)) stack.Push(left);
                if (IsSane(right)) stack.Push(right);
                ent = _reader.ReadPointer(node + NodeValueEntity);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException) { continue; }
            if (IsSane(ent))
                yield return ent;
        }
    }

    /// <summary>Reads the chest IsOpened flag from the configured chest component
    /// (vtable RVA + field offset). Null when unconfigured (0/-1 = not live-measured)
    /// or unreadable -- unknown state is never guessed as open or closed.</summary>
    private bool? ReadChestIsOpen(long entity, long componentListOffset)
    {
        if (_offsets.ChestComponentVtableRva == 0 || _offsets.ChestIsOpenedOffset < 0)
            return null;
        try
        {
            List<long> components = ReadComponentList(entity, componentListOffset);
            long? comp = FindByVtable(components, _offsets.ChestComponentVtableRva);
            if (comp is not { } c)
                return null;
            return _reader.ReadInt32(c + _offsets.ChestIsOpenedOffset) != 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads targetability/visibility flags from the live-measured Targetable (0x3A84A48)
    /// and InteractHighlight (0x3A856A8) components. Returns true only when active/visible
    /// and (when required/present) targetable; null when neither RVA is configured.
    /// </summary>
    private bool? ReadInteractableActiveState(long entity, long componentListOffset, bool requireTargetableIfPresent)
    {
        bool hasHighlightCfg = _offsets.InteractHighlightVtableRva != 0 && _offsets.InteractHiddenOffset >= 0;
        bool hasTargetCfg = _offsets.TargetableComponentVtableRva != 0 && _offsets.TargetableFlagOffset >= 0;
        if (!hasHighlightCfg && !hasTargetCfg)
            return null;
        try
        {
            List<long> components = ReadComponentList(entity, componentListOffset);
            bool sawAny = false;
            if (hasHighlightCfg && FindByVtable(components, _offsets.InteractHighlightVtableRva) is { } hc)
            {
                sawAny = true;
                if (_reader.ReadInt32(hc + _offsets.InteractHiddenOffset) != 0)
                    return false;
            }
            if (hasTargetCfg && FindByVtable(components, _offsets.TargetableComponentVtableRva) is { } tc)
            {
                sawAny = true;
                if (requireTargetableIfPresent && _reader.ReadInt32(tc + _offsets.TargetableFlagOffset) == 0)
                    return false;
            }
            return sawAny ? true : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    /// <summary>Reads item rarity from the configured item Mods component. Unknown when
    /// unconfigured (0/-1 = not live-measured) or the raw value is out of range.</summary>
    private ItemRarity ReadItemRarity(long entity, long componentListOffset)
    {
        if (_offsets.ItemModsComponentVtableRva == 0 || _offsets.ItemRarityOffset < 0)
            return ItemRarity.Unknown;
        try
        {
            List<long> components = ReadComponentList(entity, componentListOffset);
            long? comp = FindByVtable(components, _offsets.ItemModsComponentVtableRva);
            if (comp is not { } c)
                return ItemRarity.Unknown;
            return LootFilter.RarityFromRawValue(_reader.ReadInt32(c + _offsets.ItemRarityOffset));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return ItemRarity.Unknown;
        }
    }

    private bool TryReadLifeAt(long component, int minHpMax,
        out (int HpCur, int HpMax, int MpCur, int MpMax, int EsCur, int EsMax) vitals,
        bool allowEsOverflow = false)
    {
        vitals = default;
        try
        {
            long currentDelta = _offsets.LifeMaximumFirst ? 4 : 0;
            long maximumDelta = _offsets.LifeMaximumFirst ? 0 : 4;
            int hpCur = _reader.ReadInt32(component + _offsets.LifeHealthOffset + currentDelta);
            int hpMax = _reader.ReadInt32(component + _offsets.LifeHealthOffset + maximumDelta);
            int mpCur = _reader.ReadInt32(component + _offsets.LifeManaOffset + currentDelta);
            int mpMax = _reader.ReadInt32(component + _offsets.LifeManaOffset + maximumDelta);
            int esCur = _reader.ReadInt32(component + _offsets.LifeEnergyShieldOffset + currentDelta);
            int esMax = _reader.ReadInt32(component + _offsets.LifeEnergyShieldOffset + maximumDelta);
            bool esOk = esCur >= 0 && esMax >= 0 && esMax <= 10_000_000 &&
                        (esMax == 0 || esCur <= (allowEsOverflow ? (long)esMax * 4 : esMax));
            bool mpOk = mpMax is >= 0 and <= 10_000_000 && mpCur >= 0 &&
                        (mpMax == 0 ? mpCur == 0 : mpCur <= (allowEsOverflow ? (long)mpMax * 4 : mpMax));
            if (hpMax >= minHpMax && hpMax <= 10_000_000 &&
                hpCur >= 0 && hpCur <= hpMax &&
                mpOk && esOk)
            {
                vitals = (hpCur, hpMax, mpCur, mpMax, esCur, esMax);
                return true;
            }
        }
        catch (InvalidDataException) { }
        return false;
    }

    private bool TryReadMonsterHealthOnly(long component, out int hpCur, out int hpMax, out int esCur, out int esMax)
    {
        hpCur = -1;
        hpMax = -1;
        esCur = -1;
        esMax = -1;
        try
        {
            long currentDelta = _offsets.LifeMaximumFirst ? 4 : 0;
            long maximumDelta = _offsets.LifeMaximumFirst ? 0 : 4;
            int cur = _reader.ReadInt32(component + _offsets.LifeHealthOffset + currentDelta);
            int max = _reader.ReadInt32(component + _offsets.LifeHealthOffset + maximumDelta);
            if (max is >= 1 and <= 100_000_000 && cur >= 0 && cur <= (long)max * 2)
            {
                hpCur = cur;
                hpMax = max;
                int ec = _reader.ReadInt32(component + _offsets.LifeEnergyShieldOffset + currentDelta);
                int em = _reader.ReadInt32(component + _offsets.LifeEnergyShieldOffset + maximumDelta);
                if (em is >= 0 and <= 100_000_000 && ec >= 0 && ec <= Math.Max(100L, (long)em * 4))
                {
                    esCur = ec;
                    esMax = em;
                }
                return true;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { }
        return false;
    }

    /// <summary>Monster life via the Life vtable component first, then the heuristic scan.
    /// Alive = HP current &gt; 0; also preserves Energy Shield (ES) current/max so ES enemies
    /// whose HP has not dropped yet do not trip the attack-stall detector.</summary>
    private (bool? Alive, int HpCur, int HpMax, int EsCur, int EsMax) ReadMonsterLife(
        long entity, long componentListOffset, EntityCacheEntry? cache = null)
    {
        if (cache?.LifeComponent is { } cachedLife &&
            (TryReadLifeAt(cachedLife, 1, out var cv, allowEsOverflow: true) ||
             (_offsets.LifeComponentVtableRva != 0 &&
              TryReadMonsterHealthOnly(cachedLife, out cv.HpCur, out cv.HpMax, out cv.EsCur, out cv.EsMax))))
            return (cv.HpCur > 0, cv.HpCur, cv.HpMax, cv.EsCur, cv.EsMax);
        if (cache is not null)
            cache.LifeComponent = null;

        List<long> components;
        try { components = ReadComponentList(entity, componentListOffset); }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { return (null, -1, -1, -1, -1); }

        long? lifeComp = FindByVtable(components, _offsets.LifeComponentVtableRva);
        if (lifeComp is { } lc &&
            (TryReadLifeAt(lc, 1, out var v, allowEsOverflow: true) ||
             TryReadMonsterHealthOnly(lc, out v.HpCur, out v.HpMax, out v.EsCur, out v.EsMax)))
        {
            if (cache is not null) cache.LifeComponent = lc;
            return (v.HpCur > 0, v.HpCur, v.HpMax, v.EsCur, v.EsMax);
        }
        foreach (long component in components)
        {
            if (TryReadLifeAt(component, 1, out var v2))
            {
                if (cache is not null) cache.LifeComponent = component;
                return (v2.HpCur > 0, v2.HpCur, v2.HpMax, v2.EsCur, v2.EsMax);
            }
        }
        return (null, -1, -1, -1, -1);
    }

    /// <summary>
    /// Ground-item position from the WorldItem entity's first component:
    /// grid ints at +WorldItemGridX; consistent floats refine them, otherwise grid fallback.
    /// </summary>
    private (float X, float Z)? ReadWorldItemPosition(long entity, long componentListOffset)
    {
        try
        {
            List<long> components = ReadComponentList(entity, componentListOffset);
            if (components.Count == 0)
                return null;
            long comp = components[0];
            int gx = _reader.ReadInt32(comp + _offsets.WorldItemGridXOffset);
            int gy = _reader.ReadInt32(comp + _offsets.WorldItemGridXOffset + 4);
            if ((gx == 0 && gy == 0) || gx is < 0 or > 1_000_000 || gy is < 0 or > 1_000_000)
                return null;
            float fx = ReadSingle(comp + _offsets.WorldItemWorldXOffset);
            float fz = ReadSingle(comp + _offsets.WorldItemWorldXOffset + 4);
            if (float.IsFinite(fx) && float.IsFinite(fz))
            {
                if (Math.Abs(fx - gx) < 2f && Math.Abs(fz - gy) < 2f)
                    return (fx, fz);
                if (Math.Abs(fx - gy) < 2f && Math.Abs(fz - gx) < 2f)
                    return (fz, fx);
            }
            return (gx, gy);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    private float ReadSingle(long address) =>
        BinaryPrimitives.ReadSingleLittleEndian(_reader.ReadBytes(address, 4));

    private TerrainGrid? ReadTerrainGridCached(long areaInstance)
    {
        if (_offsets.TerrainWalkableDataOffset == 0 || _offsets.TerrainBytesPerRowOffset == 0)
            return null;
        if (_terrainAttempted)
            return _cachedTerrain;
        _terrainAttempted = true;
        try
        {
            int bytesPerRow = _reader.ReadInt32(areaInstance + _offsets.TerrainBytesPerRowOffset);
            long begin = _reader.ReadPointer(areaInstance + _offsets.TerrainWalkableDataOffset);
            long end = _reader.ReadPointer(areaInstance + _offsets.TerrainWalkableDataOffset + 8);
            long size = end - begin;
            if (bytesPerRow is < 16 or > 16384 || !IsSane(begin) || !IsSane(end) ||
                size < bytesPerRow || size > 64_000_000)
                return null;
            int height = (int)(size / bytesPerRow);
            if (height < 1)
                return null;
            byte[] data = _reader.ReadBytes(begin, (int)size);
            _cachedTerrain = new TerrainGrid(bytesPerRow, height, data);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            _cachedTerrain = null;
        }
        return _cachedTerrain;
    }

    private (float Wx, float Wy, float Wz)? ReadRenderWorldPosition(long entity, long componentListOffset, EntityCacheEntry? cache)
    {
        if (_offsets.RenderComponentVtableRva == 0)
            return null;
        if (cache?.RenderComponent is { } cachedRender && TryReadRenderAt(cachedRender, out var cachedPos))
            return cachedPos;
        if (cache is not null)
            cache.RenderComponent = null;

        List<long> components;
        try { components = ReadComponentList(entity, componentListOffset); }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { return null; }

        long? renderComp = FindByVtable(components, _offsets.RenderComponentVtableRva);
        if (renderComp is { } rc && TryReadRenderAt(rc, out var pos))
        {
            if (cache is not null) cache.RenderComponent = rc;
            return pos;
        }
        return null;
    }

    private bool TryReadRenderAt(long component, out (float Wx, float Wy, float Wz) pos)
    {
        pos = default;
        try
        {
            if (_reader.ReadPointer(component) != _moduleBase + _offsets.RenderComponentVtableRva)
                return false;
            byte[] raw = _reader.ReadBytes(component + _offsets.RenderWorldPosOffset, 12);
            float wx = BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(0, 4));
            float wy = BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(4, 4));
            float wz = BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(8, 4));
            if (float.IsFinite(wx) && float.IsFinite(wy) && float.IsFinite(wz) && (wx != 0 || wy != 0))
            {
                pos = (wx, wy, wz);
                return true;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { }
        return false;
    }

    private (float[]? Matrix, double TanHalfFovY) ReadCameraState(long inGameState)
    {
        if (_offsets.ScreenProjectionMode is not ("camera" or "viewfov"))
            return (null, 0);
        try
        {
            long camera = _reader.ReadPointer(inGameState + _offsets.CameraOffset);
            if (!IsSane(camera))
                return (null, 0);
            byte[] raw = _reader.ReadBytes(camera + _offsets.CameraMatrixOffset, 64);
            var matrix = new float[16];
            for (int i = 0; i < 16; i++)
                matrix[i] = BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(i * 4, 4));
            double tanHalfFovY = 0;
            if (_offsets.ScreenProjectionMode == "viewfov" && _offsets.CameraParamsOffset != 0)
                tanHalfFovY = ReadSingle(camera + _offsets.CameraParamsOffset + 8);
            return (matrix, tanHalfFovY);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return (null, 0);
        }
    }

    /// <summary>Projects only with an explicitly enabled, validated calibration.</summary>
    private (int Sx, int Sy) ProjectScreen(float x, float z, (float X, float Z)? playerWorld, float[]? matrix, double tanHalfFovY) =>
        WorldScreenProjection.Project(_offsets, x, z, playerWorld, matrix, _offsets.DefaultWorldZ, tanHalfFovY);

    private EntityCacheEntry? GetOrReadEntityCache(long entity)
    {
        long details = _reader.ReadPointer(entity + 0x8);
        if (!IsSane(details))
            return null;
        if (_entityCache.TryGetValue(entity, out var cached) && cached.DetailsPtr == details)
            return cached;
        string? name = ReadEntityNameFromDetails(details);
        var entry = new EntityCacheEntry { DetailsPtr = details, Name = name };
        _entityCache[entity] = entry;
        return entry;
    }

    private (long ItemEntity, string ItemName)? ResolveWorldItemCached(long worldItemEntity, long componentListOffset)
    {
        if (_worldItemCache.TryGetValue(worldItemEntity, out var cached))
            return cached;
        var resolved = ResolveWorldItem(worldItemEntity, componentListOffset);
        _worldItemCache[worldItemEntity] = resolved;
        return resolved;
    }

    /// <summary>Strips the "Currency" metadata prefix so catalog names match (CurrencyRegalShard → RegalShard).</summary>
    private static string NormalizeLootName(string shortName) =>
        shortName.StartsWith("Currency", StringComparison.Ordinal) && shortName.Length > "Currency".Length
            ? shortName["Currency".Length..]
            : shortName;

    /// <summary>
    /// Finds the item entity wrapped by a WorldItem entity: scans its
    /// components' first 0x100 bytes for a pointer to an entity whose
    /// metadata path contains "/Items/".
    /// </summary>
    private (long ItemEntity, string ItemName)? ResolveWorldItem(long worldItemEntity, long componentListOffset)
    {
        List<long> components;
        try
        {
            components = ReadComponentList(worldItemEntity, componentListOffset);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }

        foreach (long component in components)
        {
            byte[] block;
            try
            {
                block = _reader.ReadBytes(component, 0x100);
            }
            catch (InvalidDataException)
            {
                continue;
            }
            for (int o = 0; o + 8 <= block.Length; o += 8)
            {
                long candidate = BinaryPrimitives.ReadInt64LittleEndian(block.AsSpan(o, 8));
                if (!IsSane(candidate) || candidate == worldItemEntity)
                    continue;
                string? itemName = ReadEntityName(candidate);
                if (itemName is not null && itemName.Contains("/Items/", StringComparison.Ordinal))
                    return (candidate, itemName);
            }
        }
        return null;
    }

    private string? ReadEntityName(long entity)
    {
        long details;
        try
        {
            details = _reader.ReadPointer(entity + 0x8);
            if (!IsSane(details))
                return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
        return ReadEntityNameFromDetails(details);
    }

    private string? ReadEntityNameFromDetails(long details)
    {
        long namePtr;
        try
        {
            namePtr = _reader.ReadPointer(details + 0x8);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
        if (!IsSane(namePtr))
            return null;
        byte[] raw;
        try
        {
            raw = _reader.ReadBytes(namePtr, 512);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
        var chars = new List<char>();
        for (int i = 0; i + 1 < raw.Length; i += 2)
        {
            char c = (char)BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i, 2));
            if (c == '\0')
                break;
            chars.Add(c);
        }
        return chars.Count > 0 ? new string(chars.ToArray()) : null;
    }

    private (LiveDiagnostics, (int HpCur, int HpMax, int MpCur, int MpMax, int EsCur, int EsMax)) Walk()
    {
        // The module image is immutable for this attachment. Scan it once, but
        // dereference every candidate afresh so area/player changes are not cached.
        _chainCandidates ??= _offsets.GameStatesPatterns
            .SelectMany(entry => PatternScanner.FindAll(_moduleImage, _moduleBase, entry.Pattern)
                .Select(hit => (entry, hit))).ToList();
        foreach (var (entry, hit) in _chainCandidates)
        {
            try
            {
                (LiveDiagnostics diag, var vitals) = TryChain(hit, entry);
                return (diag, vitals);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                // Chain candidate invalid or temporarily unavailable; try the next.
            }
        }
        throw new InvalidOperationException(
            "No GameStates AOB pattern produced a valid chain (patch drift or not in-game?).");
    }

    private (LiveDiagnostics, (int, int, int, int, int, int)) TryChain(long hit, GameStatesPatternEntry entry)
    {
        int disp = BinaryPrimitives.ReadInt32LittleEndian(
            _moduleImage.AsSpan((int)(hit - _moduleBase) + entry.DisplacementOffset, 4));
        // RIP-relative target = end of the instruction containing the disp32 + disp.
        long slot = hit + entry.InstructionLength + disp;

        long gameStates = _reader.ReadPointer(slot);
        RequireSane(gameStates, "GameStates");
        long inGameState = _reader.ReadPointer(gameStates + _offsets.InGameStateOffset);
        RequireSane(inGameState, "InGameState");
        long area = _reader.ReadPointer(inGameState + _offsets.AreaInstanceOffset);
        RequireSane(area, "AreaInstance");

        foreach (long candidateOffset in _offsets.LocalPlayerCandidates)
        {
            long localPlayer = _reader.ReadPointer(area + candidateOffset);
            if (!IsSane(localPlayer))
                continue;

            long componentListOffset = _offsets.EntityComponentListOffset != 0
                ? _offsets.EntityComponentListOffset
                : (_componentListOffset ??= ProbeComponentListOffset(localPlayer));
            if (componentListOffset < 0)
                continue;

            if (TryFindLife(localPlayer, componentListOffset, out var vitals, out int componentCount))
            {
                _componentListOffset = componentListOffset;
                var diag = new LiveDiagnostics(
                    entry.Pattern, slot, gameStates, inGameState, area, localPlayer,
                    componentListOffset, componentCount,
                    vitals.HpCur, vitals.HpMax, vitals.MpCur, vitals.MpMax, vitals.EsCur, vitals.EsMax);
                return (diag, vitals);
            }
        }
        throw new InvalidDataException("No LocalPlayer candidate yielded a plausible Life component.");
    }

    private bool TryFindLife(
        long entity, long componentListOffset,
        out (int HpCur, int HpMax, int MpCur, int MpMax, int EsCur, int EsMax) vitals,
        out int componentCount)
    {
        vitals = default;
        componentCount = 0;
        List<long> components = ReadComponentList(entity, componentListOffset);
        componentCount = components.Count;

        long? vtableLife = FindByVtable(components, _offsets.LifeComponentVtableRva);
        if (vtableLife is { } vl && TryReadLifeAt(vl, 50, out vitals, allowEsOverflow: true))
            return true;

        foreach (long component in components)
        {
            if (TryReadLifeAt(component, 50, out vitals))
                return true;
        }
        return false;
    }

    private List<long> ReadComponentList(long entity, long offset)
    {
        long begin = _reader.ReadPointer(entity + offset);
        long end = _reader.ReadPointer(entity + offset + 8);
        if (!IsSane(begin) || end < begin || (end - begin) % 8 != 0)
            throw new InvalidDataException($"Implausible component vector at entity+0x{offset:X}.");
        int count = (int)((end - begin) / 8);
        if (count is < 1 or > 512)
            throw new InvalidDataException($"Implausible component count {count} at entity+0x{offset:X}.");

        var result = new List<long>(count);
        byte[] raw = _reader.ReadBytes(begin, count * 8);
        for (int i = 0; i < count; i++)
            result.Add(BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(i * 8, 8)));
        return result;
    }

    /// <summary>
    /// Scans entity memory for a std::vector-like (data,end) pair whose
    /// elements look like component pointers (sane heap pointers whose
    /// first qword — vtable — lands inside the main module). Returns the
    /// best offset, or -1 when nothing qualifies.
    /// </summary>
    private long ProbeComponentListOffset(long entity)
    {
        long bestOffset = -1;
        int bestScore = 0;
        for (long off = 0; off <= 0x100; off += 8)
        {
            List<long> components;
            try
            {
                components = ReadComponentList(entity, off);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                continue;
            }

            int score = 0;
            foreach (long component in components)
            {
                if (!IsSane(component))
                    continue;
                try
                {
                    long vtable = _reader.ReadPointer(component);
                    if (vtable >= _moduleBase && vtable < _moduleBase + _moduleImage.Length)
                        score++;
                }
                catch (InvalidDataException)
                {
                    // ignore
                }
            }
            if (score > bestScore)
            {
                bestScore = score;
                bestOffset = off;
            }
        }
        return bestScore > 0 ? bestOffset : -1;
    }

    private (string AreaName, bool InTown) ReadWorldAreaInfo(long areaInstance)
    {
        if (_offsets.AreaWorldAreaOffset <= 0 || _offsets.WorldAreaIsTownOffset < 0)
            return ("", false);
        try
        {
            long wa = _reader.ReadPointer(areaInstance + _offsets.AreaWorldAreaOffset);
            if (!IsSane(wa))
                return ("", false);
            long namePtr = _reader.ReadPointer(wa + 8);
            string areaName = IsSane(namePtr) ? ReadNullTerminatedUtf16(namePtr, 128) : "";
            byte isTown = _reader.ReadBytes(wa + _offsets.WorldAreaIsTownOffset, 1)[0];
            return (areaName, isTown != 0);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return ("", false);
        }
    }

    private InventoryState? ReadMainInventory(long areaInstance, long invGridEl)
    {
        if (_offsets.InventoryGridSizeOffset <= 0 || _offsets.InventorySlotVectorOffset <= 0)
            return null;
        try
        {
            long inv = 0;
            if (IsSane(invGridEl) && _offsets.InventoryGridServerInventoryOffset > 0)
            {
                inv = _reader.ReadPointer(invGridEl + _offsets.InventoryGridServerInventoryOffset);
            }
            else if (_offsets.AreaServerDataOffset > 0 && _offsets.ServerDataInventoryOffset > 0)
            {
                long serverData = _reader.ReadPointer(areaInstance + _offsets.AreaServerDataOffset);
                if (IsSane(serverData))
                    inv = _reader.ReadPointer(serverData + _offsets.ServerDataInventoryOffset);
            }
            if (!IsSane(inv))
                return null;
            byte[] sizeRaw = _reader.ReadBytes(inv + _offsets.InventoryGridSizeOffset, 8);
            int width = BinaryPrimitives.ReadInt32LittleEndian(sizeRaw.AsSpan(0, 4));
            int height = BinaryPrimitives.ReadInt32LittleEndian(sizeRaw.AsSpan(4, 4));
            if (width is < 1 or > 24 || height is < 1 or > 24)
                return null;
            int totalCells = width * height;
            long vecBegin = _reader.ReadPointer(inv + _offsets.InventorySlotVectorOffset);
            long vecEnd = _reader.ReadPointer(inv + _offsets.InventorySlotVectorOffset + 8);
            if (!IsSane(vecBegin) || !IsSane(vecEnd) || vecEnd < vecBegin || (vecEnd - vecBegin) != (long)totalCells * 8)
                return null;

            byte[] slotsRaw = _reader.ReadBytes(vecBegin, totalCells * 8);
            var occupiedGrid = new bool[totalCells];
            int occupiedCount = 0;
            var uniqueItemPtrs = new List<long>();
            var seenPtrs = new HashSet<long>();
            for (int i = 0; i < totalCells; i++)
            {
                long itemPtr = BinaryPrimitives.ReadInt64LittleEndian(slotsRaw.AsSpan(i * 8, 8));
                if (itemPtr == 0)
                    continue;
                occupiedGrid[i] = true;
                occupiedCount++;
                if (IsSane(itemPtr) && seenPtrs.Add(itemPtr))
                    uniqueItemPtrs.Add(itemPtr);
            }

            var items = new List<InventoryItemInfo>(uniqueItemPtrs.Count);
            foreach (long itemPtr in uniqueItemPtrs)
            {
                byte[] ii = _reader.ReadBytes(itemPtr, 0x18);
                long ent = BinaryPrimitives.ReadInt64LittleEndian(ii.AsSpan(0, 8));
                if (!IsSane(ent))
                    continue;
                string? meta = GetOrReadEntityCache(ent)?.Name;
                if (string.IsNullOrEmpty(meta))
                    continue;
                int minX = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(ii.AsSpan(8, 4)), 0, width - 1);
                int minY = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(ii.AsSpan(12, 4)), 0, height - 1);
                int maxX = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(ii.AsSpan(16, 4)), minX + 1, width);
                int maxY = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(ii.AsSpan(20, 4)), minY + 1, height);
                string shortName = meta[(meta.LastIndexOf('/') + 1)..];
                bool isCurrency = LootFilter.IsCurrencyMetadata(meta);
                bool isSellable = LootFilter.IsSellableInventoryMetadata(meta);
                items.Add(new InventoryItemInfo(shortName, meta, minX, minY, maxX - minX, maxY - minY, isCurrency, isSellable));
            }
            return new InventoryState(width, height, occupiedCount, items, occupiedGrid);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    private (VendorUiState Ui, List<(string Meta, UiScreenRect Rect)>? Labels, long InvGridEl) ReadVendorUiAndLabels(long inGameState)
    {
        if (_offsets.InGameUiElementsOffset <= 0)
            return (new VendorUiState(), null, 0);
        try
        {
            long ui = _reader.ReadPointer(inGameState + _offsets.InGameUiElementsOffset);
            if (!IsSane(ui))
                return (new VendorUiState(), null, 0);
            if (ui != _cachedUiElements)
            {
                _cachedUiElements = ui;
                _cachedInvGridElement = 0;
            }

            long invPanel = _offsets.UiInventoryPanelOffset > 0 ? _reader.ReadPointer(ui + _offsets.UiInventoryPanelOffset) : 0;
            bool invVis = IsUiElementVisible(invPanel);
            if (IsSane(invPanel) && !IsSane(_cachedInvGridElement))
                _cachedInvGridElement = FindInventoryGridElement(invPanel, 0);
            UiScreenRect? invGridRect = invVis ? ResolveInventoryGridRect(invPanel) : null;

            long npcDlg = _offsets.UiNpcDialogOffset > 0 ? _reader.ReadPointer(ui + _offsets.UiNpcDialogOffset) : 0;
            bool dlgVis = IsUiElementVisible(npcDlg);
            UiScreenRect? sellOpt = dlgVis ? FindDialogSellOptionRect(npcDlg) : null;

            long buySellPanel = _offsets.UiVendorBuySellOffset > 0 ? _reader.ReadPointer(ui + _offsets.UiVendorBuySellOffset) : 0;
            bool vendorVis = IsUiElementVisible(buySellPanel);

            List<(string Meta, UiScreenRect Rect)>? labels = null;
            if (_offsets.UiWorldLabelsOffset > 0)
            {
                long lblRoot = _reader.ReadPointer(ui + _offsets.UiWorldLabelsOffset);
                if (IsUiElementVisible(lblRoot))
                {
                    labels = new List<(string Meta, UiScreenRect Rect)>();
                    CollectWorldLabels(lblRoot, 0, 5, labels);
                }
            }
            return (new VendorUiState(invVis, invGridRect, dlgVis, sellOpt, vendorVis), labels, _cachedInvGridElement);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return (new VendorUiState(), null, 0);
        }
    }

    private bool IsUiElementVisible(long el) =>
        IsSane(el) && (_reader.ReadBytes(el + 0x169, 1)[0] & 0x08) != 0;

    private UiScreenRect? ResolveInventoryGridRect(long invPanel)
    {
        if (!IsSane(_cachedInvGridElement))
            _cachedInvGridElement = FindInventoryGridElement(invPanel, 0);
        if (!IsSane(_cachedInvGridElement))
            return null;
        UiScreenRect rect = ReadUiScreenRect(_cachedInvGridElement, inheritParentScaleWhenUnit: true);
        return rect.IsValid ? rect : null;
    }

    private long FindInventoryGridElement(long el, int depth) =>
        FindInventoryGridElement(el, depth, allowScaledFallback: false) is { } exact && exact != 0
            ? exact
            : FindInventoryGridElement(el, depth, allowScaledFallback: true);

    private long FindInventoryGridElement(long el, int depth, bool allowScaledFallback)
    {
        if (depth > 6 || !IsSane(el))
            return 0;
        byte[] b = _reader.ReadBytes(el, 0x280);
        float w = BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(0x270, 4));
        float h = BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(0x274, 4));
        if (Math.Abs(w - 936f) < 4f && Math.Abs(h - 390f) < 4f)
            return el;
        if (allowScaledFallback && depth > 0 &&
            w is >= 300f and <= 2400f && h is >= 120f and <= 1000f &&
            Math.Abs(w / 12f - h / 5f) < 4f &&
            Has12x5ServerInventory(el))
        {
            return el;
        }
        long cb = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(0x10, 8));
        long ce = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(0x18, 8));
        if (IsSane(cb) && IsSane(ce) && ce > cb && (ce - cb) <= 8 * 80)
        {
            byte[] arr = _reader.ReadBytes(cb, (int)(ce - cb));
            for (int i = 0; i < arr.Length; i += 8)
            {
                long hit = FindInventoryGridElement(
                    BinaryPrimitives.ReadInt64LittleEndian(arr.AsSpan(i, 8)),
                    depth + 1,
                    allowScaledFallback);
                if (hit != 0)
                    return hit;
            }
        }
        return 0;
    }

    private bool Has12x5ServerInventory(long el)
    {
        if (_offsets.InventoryGridServerInventoryOffset <= 0 || _offsets.InventoryGridSizeOffset <= 0)
            return false;
        try
        {
            long inv = _reader.ReadPointer(el + _offsets.InventoryGridServerInventoryOffset);
            if (!IsSane(inv))
                return false;
            byte[] sz = _reader.ReadBytes(inv + _offsets.InventoryGridSizeOffset, 8);
            int cols = BinaryPrimitives.ReadInt32LittleEndian(sz.AsSpan(0, 4));
            int rows = BinaryPrimitives.ReadInt32LittleEndian(sz.AsSpan(4, 4));
            return cols == 12 && rows == 5;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return false;
        }
    }

    private UiScreenRect? FindDialogSellOptionRect(long npcDialog)
    {
        int visited = 0;
        var stack = new Stack<(long El, int Depth)>();
        stack.Push((npcDialog, 0));
        UiScreenRect? exactSell = null;
        while (stack.Count > 0 && visited++ < 220)
        {
            (long el, int depth) = stack.Pop();
            if (!IsSane(el))
                continue;
            byte[] b = _reader.ReadBytes(el, 0x380);
            if ((b[0x169] & 0x08) == 0 && depth > 0)
                continue;
            string txt = ReadUiWString(b, 0x358);
            if (!string.IsNullOrEmpty(txt))
            {
                if (txt.Contains("Buy or Sell", StringComparison.OrdinalIgnoreCase) ||
                    txt.Equals("Sell Items", StringComparison.OrdinalIgnoreCase) ||
                    txt.Equals("Sell", StringComparison.OrdinalIgnoreCase))
                {
                    UiScreenRect rect = ReadUiScreenRect(el, inheritParentScaleWhenUnit: true);
                    if (rect.IsValid)
                        return rect;
                }
                if (exactSell is null &&
                    txt.Contains("Sell", StringComparison.OrdinalIgnoreCase) &&
                    !txt.Contains("Goodbye", StringComparison.OrdinalIgnoreCase))
                {
                    UiScreenRect rect = ReadUiScreenRect(el, inheritParentScaleWhenUnit: true);
                    if (rect.IsValid)
                        exactSell = rect;
                }
            }
            if (depth < 7)
            {
                long cb = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(0x10, 8));
                long ce = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(0x18, 8));
                if (IsSane(cb) && IsSane(ce) && ce > cb && (ce - cb) <= 8 * 80)
                {
                    byte[] arr = _reader.ReadBytes(cb, (int)(ce - cb));
                    for (int i = arr.Length - 8; i >= 0; i -= 8)
                        stack.Push((BinaryPrimitives.ReadInt64LittleEndian(arr.AsSpan(i, 8)), depth + 1));
                }
            }
        }
        return exactSell;
    }

    private void CollectWorldLabels(long el, int depth, int maxDepth, List<(string Meta, UiScreenRect Rect)> labels)
    {
        if (depth > maxDepth || labels.Count >= 96 || !IsSane(el))
            return;
        byte[] b = _reader.ReadBytes(el, 0x280);
        if ((b[0x169] & 0x08) == 0)
            return;
        string meta = ReadUiWString(b, 0x098);
        if (meta.StartsWith("Metadata/", StringComparison.Ordinal))
        {
            UiScreenRect rect = ReadUiScreenRect(el, inheritParentScaleWhenUnit: false);
            if (rect.IsValid)
                labels.Add((meta, rect));
            return;
        }
        long cb = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(0x10, 8));
        long ce = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(0x18, 8));
        if (IsSane(cb) && IsSane(ce) && ce > cb && (ce - cb) <= 8 * 80)
        {
            byte[] arr = _reader.ReadBytes(cb, (int)(ce - cb));
            for (int i = 0; i < arr.Length; i += 8)
                CollectWorldLabels(BinaryPrimitives.ReadInt64LittleEndian(arr.AsSpan(i, 8)), depth + 1, maxDepth, labels);
        }
    }

    private static UiScreenRect? MatchNearestWorldLabel(
        List<(string Meta, UiScreenRect Rect)>? labels, string metadataPath, int screenX, int screenY)
    {
        if (labels is null || labels.Count == 0 || string.IsNullOrEmpty(metadataPath))
            return null;
        UiScreenRect? best = null;
        long bestDistSq = long.MaxValue;
        bool hasScreen = screenX >= 0 && screenY >= 0;
        foreach (var (meta, rect) in labels)
        {
            if (!meta.Equals(metadataPath, StringComparison.Ordinal))
                continue;
            if (!hasScreen)
                return rect;
            long dx = rect.CenterX - screenX;
            long dy = rect.CenterY - screenY;
            long d2 = dx * dx + dy * dy;
            if (d2 < bestDistSq && d2 <= 320L * 320L)
            {
                bestDistSq = d2;
                best = rect;
            }
        }
        return best;
    }

    private UiScreenRect ReadUiScreenRect(long el, bool inheritParentScaleWhenUnit)
    {
        byte[] eb = _reader.ReadBytes(el, 0x280);
        float scale = BinaryPrimitives.ReadSingleLittleEndian(eb.AsSpan(0xF8, 4));
        if (inheritParentScaleWhenUnit && Math.Abs(scale - 1f) < 1e-4f)
        {
            long par = BinaryPrimitives.ReadInt64LittleEndian(eb.AsSpan(0xB8, 8));
            if (IsSane(par))
            {
                float ps = ReadSingle(par + 0xF8);
                if (ps > 0.1f && ps < 4f)
                    scale = ps;
            }
        }
        float w = BinaryPrimitives.ReadSingleLittleEndian(eb.AsSpan(0x270, 4)) * scale;
        float h = BinaryPrimitives.ReadSingleLittleEndian(eb.AsSpan(0x274, 4)) * scale;
        double x = 0, y = 0;
        long cur = el;
        for (int i = 0; i < 16 && IsSane(cur); i++)
        {
            byte[] cb = i == 0 ? eb : _reader.ReadBytes(cur, 0x110);
            float cs = BinaryPrimitives.ReadSingleLittleEndian(cb.AsSpan(0xF8, 4));
            if (inheritParentScaleWhenUnit && Math.Abs(cs - 1f) < 1e-4f && scale != 1f)
                cs = scale;
            x += BinaryPrimitives.ReadSingleLittleEndian(cb.AsSpan(0x100, 4)) * cs;
            y += BinaryPrimitives.ReadSingleLittleEndian(cb.AsSpan(0x104, 4)) * cs;
            cur = BinaryPrimitives.ReadInt64LittleEndian(cb.AsSpan(0xB8, 8));
        }
        return new UiScreenRect((int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(w), (int)Math.Round(h));
    }

    private string ReadUiWString(byte[] buf, int off)
    {
        if (off + 0x20 > buf.Length)
            return "";
        long sz = BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(off + 0x10, 8));
        long cap = BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(off + 0x18, 8));
        if (sz is <= 0 or > 160 || cap < sz || cap is < 7 or > 256)
            return "";
        byte[] src = buf;
        int srcOff = off;
        if (cap > 7)
        {
            long ptr = BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(off, 8));
            if (!IsSane(ptr))
                return "";
            src = _reader.ReadBytes(ptr, (int)(sz * 2));
            srcOff = 0;
        }
        for (int i = 0; i < sz; i++)
        {
            ushort ch = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(srcOff + i * 2, 2));
            if (ch < 0x20 || ch > 0x7E)
                return "";
        }
        return System.Text.Encoding.Unicode.GetString(src, srcOff, (int)sz * 2);
    }

    private string ReadNullTerminatedUtf16(long ptr, int maxChars)
    {
        byte[] raw = _reader.ReadBytes(ptr, maxChars * 2);
        int chars = 0;
        while (chars < maxChars && (raw[chars * 2] != 0 || raw[chars * 2 + 1] != 0))
            chars++;
        return chars == 0 ? "" : System.Text.Encoding.Unicode.GetString(raw, 0, chars * 2);
    }

    private static bool IsTownVendorCandidateName(string fullMetadataName) =>
        fullMetadataName.StartsWith("Metadata/NPC/", StringComparison.Ordinal) &&
        !fullMetadataName.Contains("Civilian", StringComparison.OrdinalIgnoreCase) &&
        !fullMetadataName.Contains("Posting", StringComparison.OrdinalIgnoreCase) &&
        !fullMetadataName.Contains("Injured", StringComparison.OrdinalIgnoreCase) &&
        !fullMetadataName.Contains("WeaponCache", StringComparison.OrdinalIgnoreCase) &&
        !fullMetadataName.Contains("Player", StringComparison.OrdinalIgnoreCase) &&
        !fullMetadataName.Contains("Kneeling", StringComparison.OrdinalIgnoreCase);

    private static bool IsKnownVendorNpcName(string shortName) =>
        shortName is "Una" or "Renly" or "Zarka" or "Shambrin" or "Risu" or
            "Servi" or "Oswald" or "Alva" or "Doryani" or "Ange" or "Tujen" or "Rog" or
            "Gwennen" or "Dannig" or "Nessa" or "Tarkleigh" or "Yeena" or "Greust" or
            "Clarissa" or "Hargan" or "Lilly" or "Helena";

    private static bool IsSane(long ptr) => ptr is >= 0x10000 and < 0x0000_8000_0000_0000;

    private static void RequireSane(long ptr, string what)
    {
        if (!IsSane(ptr))
            throw new InvalidDataException($"{what} pointer is not sane: 0x{ptr:X}.");
    }
}
