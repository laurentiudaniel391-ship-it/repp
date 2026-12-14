using System.Text.Json;
using System.Text.Json.Serialization;
using Atlas.Core.Serialization;

namespace Atlas.Core.Memory;

/// <summary>One GameStates AOB pattern with its RIP-displacement location.</summary>
public sealed record GameStatesPatternEntry(
    [property: JsonPropertyName("pattern")] string Pattern,
    [property: JsonPropertyName("displacementOffset")] int DisplacementOffset,
    [property: JsonPropertyName("instructionLength")] int InstructionLength);

/// <summary>
/// Local live-provider offsets (data/offsets.json) — the clean-room
/// analogue of POAG's server-delivered schema. Values validated against
/// the retail build where possible; unknown fields stay 0 = auto-probe.
/// </summary>
public sealed record OffsetsFile
{
    [JsonPropertyName("gameStatesPatterns")]
    public required IReadOnlyList<GameStatesPatternEntry> GameStatesPatterns { get; init; }

    [JsonPropertyName("inGameStateOffset")]
    public long InGameStateOffset { get; init; } = 0x88;

    [JsonPropertyName("areaInstanceOffset")]
    public long AreaInstanceOffset { get; init; } = 0x290;

    [JsonPropertyName("localPlayerCandidates")]
    public long[] LocalPlayerCandidates { get; init; } = new[] { 0x5B8L, 0x5E0L };

    /// <summary>Entity component-vector data-ptr offset; 0 = auto-probe.</summary>
    [JsonPropertyName("entityComponentListOffset")]
    public long EntityComponentListOffset { get; init; }

    /// <summary>AreaInstance std::map (AwakeEntities) offset; 0 disables enumeration.</summary>
    [JsonPropertyName("entityListOffset")]
    public long EntityListOffset { get; init; } = 0x750;

    /// <summary>InGameState camera-object pointer offset.</summary>
    [JsonPropertyName("cameraOffset")]
    public long CameraOffset { get; init; } = 0x328;

    /// <summary>World-to-screen matrix offset inside the camera object (16 floats, row-major).</summary>
    [JsonPropertyName("cameraMatrixOffset")]
    public long CameraMatrixOffset { get; init; } = 0x290;

    /// <summary>Positioned component grid X offset (grid Y at +4).</summary>
    [JsonPropertyName("positionedGridXOffset")]
    public long PositionedGridXOffset { get; init; } = 0x210;

    /// <summary>Positioned component world X float offset (world Z at +4).</summary>
    [JsonPropertyName("positionedWorldXOffset")]
    public long PositionedWorldXOffset { get; init; } = 0x21C;

    /// <summary>WorldItem comp[0] grid X offset (grid Y at +4).</summary>
    [JsonPropertyName("worldItemGridXOffset")]
    public long WorldItemGridXOffset { get; init; } = 0x44C;

    /// <summary>WorldItem comp[0] world X float offset (world Z at +4).</summary>
    [JsonPropertyName("worldItemWorldXOffset")]
    public long WorldItemWorldXOffset { get; init; } = 0x458;

    /// <summary>Explicit projection selection: disabled (default), affine, camera, gridlinear, or viewfov.
    /// Enable only after held-out hover validation for this viewport/build.
    /// Nonzero legacy coefficients alone never enable projection.</summary>
    [JsonPropertyName("screenProjectionMode")]
    public string ScreenProjectionMode { get; init; } = "disabled";

    /// <summary>Camera parameters offset inside the camera object: [near, far, tan(fovY/2), half].</summary>
    [JsonPropertyName("cameraParamsOffset")]
    public long CameraParamsOffset { get; init; } = 0x2F0;

    /// <summary>World-units per grid cell (PoE default 250/23 ≈ 10.869565).</summary>
    [JsonPropertyName("worldToGridRatio")]
    public double WorldToGridRatio { get; init; } = 250.0 / 23.0;

    /// <summary>Default world Z coordinate when projecting 2D grid coordinates without per-entity Z.</summary>
    [JsonPropertyName("defaultWorldZ")]
    public double DefaultWorldZ { get; init; }

    /// <summary>Local grid->screen linear coefficients (px per grid unit, relative to player):
    /// sx = AnchorX + GridScreenM00*relGridX + GridScreenM01*relGridY (and M10/M11 for sy).
    /// Derived 2026-12-13 from two settled automated click-moves (exact fit); local tangent model,
    /// validated by automated click test — NOT a global affine calibration.</summary>
    [JsonPropertyName("gridScreenM00")] public double GridScreenM00 { get; init; }
    [JsonPropertyName("gridScreenM01")] public double GridScreenM01 { get; init; }
    [JsonPropertyName("gridScreenM10")] public double GridScreenM10 { get; init; }
    [JsonPropertyName("gridScreenM11")] public double GridScreenM11 { get; init; }

    /// <summary>Life component vtable RVA in the main module (0 = unknown, heuristic scan only).
    /// Live-verified 2026-12-13: same vtable on player and summoned skeletons.</summary>
    [JsonPropertyName("lifeComponentVtableRva")]
    public long LifeComponentVtableRva { get; init; }

    /// <summary>Positioned component vtable RVA in the main module (0 = unknown).
    /// Live-verified 2026-12-13 on player and summons.</summary>
    [JsonPropertyName("positionedComponentVtableRva")]
    public long PositionedComponentVtableRva { get; init; }

    /// <summary>Render component vtable RVA in the main module (0 = unknown).
    /// Live-verified 2026-12-13 on player, summons, and monsters.</summary>
    [JsonPropertyName("renderComponentVtableRva")]
    public long RenderComponentVtableRva { get; init; }

    /// <summary>Render component 3D world position float3 offset (wx, wy, wz).</summary>
    [JsonPropertyName("renderWorldPosOffset")]
    public long RenderWorldPosOffset { get; init; } = 0x138;

    /// <summary>Chest/interactable component vtable RVA. Live-measured 2026-12-13 on
    /// CampsiteChest (PID 15604): the component at this vtable flipped exactly one
    /// field on open. 0 = not measured; chest IsOpen then stays unknown.</summary>
    [JsonPropertyName("chestComponentVtableRva")]
    public long ChestComponentVtableRva { get; init; }

    /// <summary>Chest IsOpened int32 offset inside the chest component (0 closed, nonzero
    /// open; flipped 0->1 in the measured differential). -1 = unknown.</summary>
    [JsonPropertyName("chestIsOpenedOffset")]
    public long ChestIsOpenedOffset { get; init; } = -1;

    /// <summary>Player-level component vtable RVA (0 = not live-measured; snapshot
    /// PlayerLevel stays -1 and the zone guard falls back to AppSettings.CharacterLevel).</summary>
    [JsonPropertyName("playerLevelComponentVtableRva")]
    public long PlayerLevelComponentVtableRva { get; init; }

    /// <summary>Character level int32 offset inside that component (-1 = unknown).
    /// Candidates exist (player-only comp vt 0x3A77840 +0x18A0 read 4 for a level-4
    /// character) but must be confirmed by a level-up differential before enabling.</summary>
    [JsonPropertyName("playerLevelOffset")]
    public long PlayerLevelOffset { get; init; } = -1;

    /// <summary>True when PlayerLevel is stored as a single byte (uint8) rather than int32.</summary>
    [JsonPropertyName("playerLevelIsByte")]
    public bool PlayerLevelIsByte { get; init; }

    /// <summary>Item Mods component vtable RVA (0 = not live-measured; rarity stays Unknown).</summary>
    [JsonPropertyName("itemModsComponentVtableRva")]
    public long ItemModsComponentVtableRva { get; init; }

    /// <summary>Item rarity int32 offset inside the Mods component (-1 = unknown).
    /// Raw mapping 0=Normal/1=Magic/2=Rare/3=Unique must be live-verified with known
    /// items before nonzero values are trusted.</summary>
    [JsonPropertyName("itemRarityOffset")]
    public long ItemRarityOffset { get; init; } = -1;

    /// <summary>Targetable component vtable RVA (0 = disabled). Live-verified on Waypoint,
    /// Checkpoint, OldForestGlyph1, SummonAlly (+0x50 == 1 when targetable).</summary>
    [JsonPropertyName("targetableComponentVtableRva")]
    public long TargetableComponentVtableRva { get; init; }

    /// <summary>Int32 flag offset inside the Targetable component (1 = targetable, -1 = unknown).</summary>
    [JsonPropertyName("targetableFlagOffset")]
    public long TargetableFlagOffset { get; init; } = -1;

    /// <summary>Interactable visibility/highlight component vtable RVA (0 = disabled).
    /// Live-verified on active vs hidden/completed quest objects (+0x38 == 0 when visible).</summary>
    [JsonPropertyName("interactHighlightVtableRva")]
    public long InteractHighlightVtableRva { get; init; }

    /// <summary>Int32 hidden/inactive flag offset inside the InteractHighlight component
    /// (0 = active/visible, 1 = hidden/completed, -1 = unknown).</summary>
    [JsonPropertyName("interactHiddenOffset")]
    public long InteractHiddenOffset { get; init; } = -1;

    /// <summary>AreaInstance terrain nibble-packed WalkableData std::vector (begin, end) offset (0 = disabled).</summary>
    [JsonPropertyName("terrainWalkableDataOffset")]
    public long TerrainWalkableDataOffset { get; init; }

    /// <summary>AreaInstance terrain BytesPerRow int32 offset (0 = disabled).</summary>
    [JsonPropertyName("terrainBytesPerRowOffset")]
    public long TerrainBytesPerRowOffset { get; init; }

    /// <summary>Player screen anchor for a validated affine calibration.</summary>
    [JsonPropertyName("screenAnchorX")]
    public int ScreenAnchorX { get; init; } = 610;

    [JsonPropertyName("screenAnchorY")]
    public int ScreenAnchorY { get; init; } = 540;

    [JsonPropertyName("affineA")]
    public double AffineA { get; init; }

    [JsonPropertyName("affineB")]
    public double AffineB { get; init; }

    [JsonPropertyName("affineC")]
    public double AffineC { get; init; }

    [JsonPropertyName("affineD")]
    public double AffineD { get; init; }

    [JsonPropertyName("screenWidth")]
    public int ScreenWidth { get; init; } = 1920;

    [JsonPropertyName("screenHeight")]
    public int ScreenHeight { get; init; } = 1080;

    /// <summary>True when each configured Life pair is maximum then current.
    /// False preserves the legacy current-then-maximum layout; never inferred from values.</summary>
    [JsonPropertyName("lifeMaximumFirst")]
    public bool LifeMaximumFirst { get; init; }

    [JsonPropertyName("lifeHealthOffset")]
    public long LifeHealthOffset { get; init; } = 0x1B0;

    [JsonPropertyName("lifeManaOffset")]
    public long LifeManaOffset { get; init; } = 0x208;

    [JsonPropertyName("lifeEnergyShieldOffset")]
    public long LifeEnergyShieldOffset { get; init; } = 0x248;

    // ---- Town, Inventory & Vendor UI (0 / -1 = unconfigured -> fail-closed) ----

    /// <summary>AreaInstance -> WorldAreas.dat row pointer offset (0 = unknown).</summary>
    [JsonPropertyName("areaWorldAreaOffset")]
    public long AreaWorldAreaOffset { get; init; }

    /// <summary>Byte offset inside WorldAreas.dat row for IsTown flag (-1 = unknown).</summary>
    [JsonPropertyName("worldAreaIsTownOffset")]
    public long WorldAreaIsTownOffset { get; init; } = -1;

    /// <summary>AreaInstance -> ServerData pointer offset (0 = unknown).</summary>
    [JsonPropertyName("areaServerDataOffset")]
    public long AreaServerDataOffset { get; init; }

    /// <summary>ServerData -> player main ServerInventory pointer offset (0 = unknown).</summary>
    [JsonPropertyName("serverDataInventoryOffset")]
    public long ServerDataInventoryOffset { get; init; }

    /// <summary>Offset inside ServerInventory to int32 (Width, Height) grid size (12, 5).</summary>
    [JsonPropertyName("inventoryGridSizeOffset")]
    public long InventoryGridSizeOffset { get; init; } = 0x150;

    /// <summary>Offset inside ServerInventory to std::vector&lt;InventoryItem*&gt; slots.</summary>
    [JsonPropertyName("inventorySlotVectorOffset")]
    public long InventorySlotVectorOffset { get; init; } = 0x170;

    /// <summary>InGameState -> InGameUIElements table pointer offset (0 = unknown).</summary>
    [JsonPropertyName("inGameUiElementsOffset")]
    public long InGameUiElementsOffset { get; init; }

    /// <summary>InGameUIElements -> InventoryPanel element pointer offset.</summary>
    [JsonPropertyName("uiInventoryPanelOffset")]
    public long UiInventoryPanelOffset { get; init; } = 0x748;

    /// <summary>InGameUIElements -> world ground/NPC/portal labels root pointer offset.</summary>
    [JsonPropertyName("uiWorldLabelsOffset")]
    public long UiWorldLabelsOffset { get; init; } = 0x818;

    /// <summary>InGameUIElements -> NPC dialogue window pointer offset.</summary>
    [JsonPropertyName("uiNpcDialogOffset")]
    public long UiNpcDialogOffset { get; init; } = 0x8A8;

    /// <summary>InGameUIElements -> Vendor Buy or Sell window pointer offset.</summary>
    [JsonPropertyName("uiVendorBuySellOffset")]
    public long UiVendorBuySellOffset { get; init; } = 0x8C8;

    /// <summary>Offset inside the 936x390 UI inventory grid element pointing to the live
    /// ServerInventory (12x5) struct regardless of zone or panel open/closed state (0 = disabled).</summary>
    [JsonPropertyName("inventoryGridServerInventoryOffset")]
    public long InventoryGridServerInventoryOffset { get; init; }

    public static OffsetsFile Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Offsets file not found: {path}", path);
        return JsonSerializer.Deserialize(File.ReadAllText(path), AtlasJsonContext.Default.OffsetsFile)
            ?? throw new InvalidDataException($"Malformed offsets file '{path}'.");
    }

    public static void Save(string path, OffsetsFile offsets)
    {
        ArgumentNullException.ThrowIfNull(offsets);
        File.WriteAllText(path, JsonSerializer.Serialize(offsets, AtlasJsonContext.Default.OffsetsFile));
    }
}
