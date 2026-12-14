namespace Atlas.Core.Runtime;

/// <summary>Camera view-projection parameters captured alongside a snapshot.</summary>
public sealed record CameraViewData(
    float[] Matrix,
    double TanHalfFovY,
    double WorldToGridRatio,
    double DefaultWorldZ,
    int ScreenWidth,
    int ScreenHeight);

/// <summary>Immutable view of the (mock or live) world for one tick.</summary>
public sealed record GameSnapshot(
    int Tick,
    double PlayerHealthPercent,
    double PlayerManaPercent,
    IReadOnlyList<MonsterInfo> Monsters,
    IReadOnlyList<LootInfo> Loot,
    bool ObservationComplete = true,
    string ObservationStatus = "complete",
    int PlayerGridX = -1,
    int PlayerGridY = -1,
    long AreaInstance = 0,
    TerrainGrid? Terrain = null,
    CameraViewData? Camera = null)
{
    /// <summary>Enumerated Metadata/Chests/ entities this tick (empty in mock/synthetic snapshots).</summary>
    public IReadOnlyList<ChestInfo> Chests { get; init; } = Array.Empty<ChestInfo>();

    /// <summary>Enumerated area-transition (zone entrance) entities this tick.</summary>
    public IReadOnlyList<AreaTransitionInfo> AreaTransitions { get; init; } = Array.Empty<AreaTransitionInfo>();

    /// <summary>Enumerated world interactables (waypoints, quest NPCs, shrines, events).</summary>
    public IReadOnlyList<InteractableInfo> Interactables { get; init; } = Array.Empty<InteractableInfo>();

    /// <summary>Screen regions that MoveTo left-clicks must avoid (Checkpoint pillars, etc.).</summary>
    public IReadOnlyList<ScreenAvoidZone> AvoidMoveZones { get; init; } = Array.Empty<ScreenAvoidZone>();

    /// <summary>Character level from the configured player-level component field, or -1
    /// when unconfigured/unreadable (never guessed). The effective level used by the zone
    /// guard may fall back to AppSettings.CharacterLevel when this is unknown.</summary>
    public int PlayerLevel { get; init; } = -1;

    /// <summary>Current area display name from WorldAreas.dat (empty when unconfigured).</summary>
    public string AreaName { get; init; } = "";

    /// <summary>True when WorldAreas IsTown flag is explicitly nonzero (town safe zone).</summary>
    public bool InTown { get; init; }

    /// <summary>Main backpack (12x5) state when Inventory offsets are configured; null otherwise.</summary>
    public InventoryState? Inventory { get; init; }

    /// <summary>Active MultiplexPortal entities in the current zone (town portals / return portals).</summary>
    public IReadOnlyList<PortalInfo> Portals { get; init; } = Array.Empty<PortalInfo>();

    /// <summary>Active town NPCs enumerated in town zones (for vendor sell interaction).</summary>
    public IReadOnlyList<TownNpcInfo> TownNpcs { get; init; } = Array.Empty<TownNpcInfo>();

    /// <summary>Live visibility &amp; screen hitboxes of inventory, NPC dialog, and Buy/Sell windows.</summary>
    public VendorUiState VendorUi { get; init; } = new();
}

/// <summary>Axis-aligned client-space screen rectangle for clickable UI elements.</summary>
public readonly record struct UiScreenRect(int X, int Y, int Width, int Height)
{
    public int CenterX => X + Width / 2;
    public int CenterY => Y + Height / 2;
    public bool IsValid => Width > 0 && Height > 0;
    public bool IsOnScreen(int screenWidth, int screenHeight) =>
        IsValid && CenterX > 2 && CenterX < screenWidth - 2 && CenterY > 2 && CenterY < screenHeight - 2;
}

/// <summary>One item occupying slots inside the player's main inventory grid.</summary>
public sealed record InventoryItemInfo(
    string Name,
    string MetadataPath,
    int SlotX,
    int SlotY,
    int Width,
    int Height,
    bool IsCurrency,
    bool IsSellable)
{
    /// <summary>Returns the client-screen click center for this item inside <paramref name="gridRect"/>.</summary>
    public (int X, int Y) ScreenCenter(UiScreenRect gridRect, int columns = 12, int rows = 5)
    {
        double cellW = (double)gridRect.Width / Math.Max(1, columns);
        double cellH = (double)gridRect.Height / Math.Max(1, rows);
        int cx = (int)Math.Round(gridRect.X + (SlotX + Math.Max(1, Width) / 2.0) * cellW);
        int cy = (int)Math.Round(gridRect.Y + (SlotY + Math.Max(1, Height) / 2.0) * cellH);
        return (cx, cy);
    }
}

/// <summary>Main inventory grid occupancy and sellable-item summary (12x5 = 60 cells).</summary>
public sealed record InventoryState(
    int Width,
    int Height,
    int OccupiedCells,
    IReadOnlyList<InventoryItemInfo> Items,
    bool[]? OccupiedGrid = null)
{
    public int TotalCells => Math.Max(0, Width * Height);
    public int FreeCells => Math.Max(0, TotalCells - OccupiedCells);
    public int SellableCount => Items.Count(i => i.IsSellable);

    /// <summary>True when at least one sellable item exists AND either &lt;= 3 free cells remain
    /// or no contiguous 2x3 item footprint can fit anywhere in the grid.</summary>
    public bool IsFull => TotalCells > 0 && SellableCount > 0 && (FreeCells <= 3 || !CanPlace(2, 3));

    /// <summary>Returns true if an item of size (<paramref name="itemWidth"/>, <paramref name="itemHeight"/>)
    /// fits anywhere in empty cells.</summary>
    public bool CanPlace(int itemWidth, int itemHeight)
    {
        if (Width <= 0 || Height <= 0 || itemWidth <= 0 || itemHeight <= 0 ||
            itemWidth > Width || itemHeight > Height)
            return false;
        bool[] grid = OccupiedGrid is { Length: int len } && len == Width * Height
            ? OccupiedGrid
            : BuildOccupiedGrid();
        for (int y = 0; y <= Height - itemHeight; y++)
        {
            for (int x = 0; x <= Width - itemWidth; x++)
            {
                bool free = true;
                for (int dy = 0; dy < itemHeight && free; dy++)
                for (int dx = 0; dx < itemWidth && free; dx++)
                {
                    if (grid[(y + dy) * Width + (x + dx)])
                        free = false;
                }
                if (free)
                    return true;
            }
        }
        return false;
    }

    private bool[] BuildOccupiedGrid()
    {
        var grid = new bool[Width * Height];
        foreach (InventoryItemInfo item in Items)
        {
            for (int dy = 0; dy < Math.Max(1, item.Height); dy++)
            for (int dx = 0; dx < Math.Max(1, item.Width); dx++)
            {
                int gx = item.SlotX + dx;
                int gy = item.SlotY + dy;
                if (gx >= 0 && gx < Width && gy >= 0 && gy < Height)
                    grid[gy * Width + gx] = true;
            }
        }
        return grid;
    }
}

/// <summary>One active Town Portal (MultiplexPortal) with optional UI world nameplate rect.</summary>
public sealed record PortalInfo(
    string Name,
    int Distance,
    int ScreenX = -1,
    int ScreenY = -1,
    int GridX = -1,
    int GridY = -1,
    UiScreenRect? LabelRect = null)
{
    public bool HasScreenPosition => (LabelRect is { IsValid: true }) || (ScreenX >= 0 && ScreenY >= 0);
    public bool HasGridPosition => GridX >= 0 && GridY >= 0;
}

/// <summary>One active town NPC with vendor priority and optional UI world nameplate rect.</summary>
public sealed record TownNpcInfo(
    string Name,
    string MetadataPath,
    int Distance,
    bool IsKnownVendor,
    int ScreenX = -1,
    int ScreenY = -1,
    int GridX = -1,
    int GridY = -1,
    UiScreenRect? LabelRect = null)
{
    public bool HasScreenPosition => (LabelRect is { IsValid: true }) || (ScreenX >= 0 && ScreenY >= 0);
    public bool HasGridPosition => GridX >= 0 && GridY >= 0;
}

/// <summary>Snapshot of vendor/inventory UI window visibility and clickable rects.</summary>
public sealed record VendorUiState(
    bool InventoryVisible = false,
    UiScreenRect? InventoryGridRect = null,
    bool NpcDialogVisible = false,
    UiScreenRect? SellOptionRect = null,
    bool VendorWindowVisible = false);

/// <summary>Screen hitbox around an unintended-click hazard (e.g., Checkpoint pillar that opens an overlay map on left-click).</summary>
public sealed record ScreenAvoidZone(
    string Name,
    int ScreenX,
    int ScreenY,
    int HalfWidth = 160,
    int TopHeight = 220,
    int BottomHeight = 100)
{
    public bool Contains(int x, int y) =>
        ScreenX >= 0 && ScreenY >= 0 &&
        x >= ScreenX - HalfWidth && x <= ScreenX + HalfWidth &&
        y >= ScreenY - TopHeight && y <= ScreenY + BottomHeight;
}

/// <summary>Category for world interactables other than chests/transitions/loot.</summary>
public enum InteractableKind
{
    Waypoint = 0,
    QuestNpc,
    Event,
    Shrine,
}

/// <summary>One verified interactive world object (Waypoint, Quest NPC, Shrine, Event).</summary>
public sealed record InteractableInfo(
    string Name,
    InteractableKind Kind,
    int Distance,
    bool IsTargetable,
    int ScreenX = -1,
    int ScreenY = -1,
    int GridX = -1,
    int GridY = -1,
    UiScreenRect? LabelRect = null)
{
    public bool HasScreenPosition => (LabelRect is { IsValid: true }) || (ScreenX >= 0 && ScreenY >= 0);
    public bool HasGridPosition => GridX >= 0 && GridY >= 0;
    public bool IsInteractable => IsTargetable && HasScreenPosition && Distance >= 0;
}

/// <summary>One zone-entrance entity (Metadata/.../AreaTransition...). Ctrl+Clicking it
/// opens a new instance of the destination (previous) zone.</summary>
public sealed record AreaTransitionInfo(string Name, int Distance,
    int ScreenX = -1, int ScreenY = -1, int GridX = -1, int GridY = -1, UiScreenRect? LabelRect = null)
{
    public bool HasScreenPosition => ScreenX >= 0 && ScreenY >= 0;
    public bool HasGridPosition => GridX >= 0 && GridY >= 0;
}

/// <summary>
/// Item rarity from the item Mods component. <see cref="Unknown"/> is the
/// fail-closed default: rarity is only populated when the configured
/// vtable/offset pair has been live-measured for the current build.
/// </summary>
public enum ItemRarity
{
    Unknown = 0,
    Normal,
    Magic,
    Rare,
    Unique,
}

/// <summary>
/// One Metadata/Chests/ entity. <see cref="IsOpen"/> is null when the chest
/// component identity/field has not been live-measured (unknown, never
/// guessed); only an explicit <c>false</c> (known closed) is interactable.
/// </summary>
public sealed record ChestInfo(string Name, int Distance, bool? IsOpen,
    int ScreenX = -1, int ScreenY = -1, int GridX = -1, int GridY = -1, UiScreenRect? LabelRect = null)
{
    public bool HasScreenPosition => (LabelRect is { IsValid: true }) || (ScreenX >= 0 && ScreenY >= 0);
    public bool HasGridPosition => GridX >= 0 && GridY >= 0;
    /// <summary>Explicitly known closed -- the only state the planner may click.</summary>
    public bool IsKnownClosed => IsOpen == false;
    public bool IsInteractable => IsKnownClosed && HasScreenPosition && Distance >= 0;
}

public sealed record MonsterInfo(string Name, int Distance, bool IsBoss,
    bool? IsAlive = null, bool? IsHostile = null, int ScreenX = -1, int ScreenY = -1,
    int HealthCurrent = -1, int HealthMax = -1, int GridX = -1, int GridY = -1, int Level = -1,
    int EsCurrent = -1, int EsMax = -1, bool IsTargetable = true)
{
    // A negative name filter excludes friendlies; it never proves hostility.
    public bool IsPlayerOwned => Name.Contains("Player", StringComparison.OrdinalIgnoreCase);
    public bool HasScreenPosition => ScreenX >= 0 && ScreenY >= 0;
    public bool IsVerifiedCombatTarget => !IsPlayerOwned && IsTargetable && IsAlive == true && IsHostile == true;
    /// <summary>Combined Health + Energy Shield for damage/stall detection (ignores negative ES unknown sentinel).</summary>
    public long EffectiveHealth => HealthCurrent >= 0 ? (long)HealthCurrent + Math.Max(0, EsCurrent) : -1;
}

public sealed record LootInfo(string Name, int Distance, bool WorthPickingUp, int ScreenX = -1, int ScreenY = -1,
    int GridX = -1, int GridY = -1, ItemRarity Rarity = ItemRarity.Unknown, bool IsCurrency = false,
    UiScreenRect? LabelRect = null)
{
    /// <summary>False when projection is disabled, missing, or outside the viewport.</summary>
    public bool HasScreenPosition => (LabelRect is { IsValid: true }) || (ScreenX >= 0 && ScreenY >= 0);
    public bool HasGridPosition => GridX >= 0 && GridY >= 0;

    /// <summary>Structural worth from verified metadata/rarity alone (provider-classified):
    /// currency-category items and Rare/Unique rarity. Catalog rules layer on top in LootFilter.</summary>
    public bool IsWorthByClassification =>
        IsCurrency || Rarity is ItemRarity.Rare or ItemRarity.Unique;
}

/// <summary>Source of game snapshots. Mock implementation ships in v1.</summary>
public interface IGameStateProvider
{
    GameSnapshot Next();
}

/// <summary>An action the agent decided to take this tick.</summary>
public sealed record AgentAction(string Kind, string Detail, int Tick);

/// <summary>Consumes decided actions. v1 sinks log/record them; no live input.</summary>
public interface IActionSink
{
    void Emit(AgentAction action);
}

/// <summary>In-memory sink used by tests and the mock CLI run.</summary>
public sealed class ListActionSink : IActionSink
{
    public List<AgentAction> Actions { get; } = new();
    public void Emit(AgentAction action) => Actions.Add(action);
}
