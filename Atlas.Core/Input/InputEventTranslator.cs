using Atlas.Core.Runtime;
using Atlas.Core.Settings;

namespace Atlas.Core.Input;

/// <summary>
/// Pure translation from decided <see cref="AgentAction"/>s to primitive
/// input events. No OS calls — unit-testable and dry-runnable.
/// Action details (loot name/coords) are carried on the action by the
/// producer; loot screen coordinates are read from the snapshot item via
/// the action detail convention "Name|d=x|y" is avoided — instead the
/// translator focuses on flask keys, and loot actions carry coordinates
/// in <see cref="AgentAction.Detail"/> as "name@x,y".
/// </summary>
public static class InputEventTranslator
{
    public static IReadOnlyList<InputEvent> Translate(AgentAction action, AppSettings settings, ScreenSize screen)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(settings);

        return action.Kind switch
        {
            "DrinkHealthFlask" => KeyPress(settings.HealthKey),
            "DrinkManaFlask" => KeyPress(settings.ManaKey),
            "PickupLoot" => LeftClickTarget(action, screen),
            // Left-click the chest/boulder: walks to it and opens it when in reach.
            "OpenChest" => LeftClickTarget(action, screen),
            // Left-click an interactive world object (waypoint, event, quest NPC, shrine).
            "InteractObject" => LeftClickTarget(action, screen),
            // Left-click a zone transition to enter the connecting zone.
            "EnterZone" => LeftClickTarget(action, screen),
            // Left-click the Resurrect at Checkpoint button on the death screen.
            "ResurrectCheckpoint" => LeftClickTarget(action, screen),
            // Advance/skip NPC dialogue without interrupting pause detection.
            "AdvanceDialog" => KeyPress("Space"),
            // Close a modal UI panel (e.g., Waypoint world map) after interaction.
            "DismissPanel" => KeyPress("Escape"),
            // Ctrl+Left-click a zone entrance: opens a NEW instance of the destination zone.
            "CtrlClickNewInstance" => CtrlClickTarget(action, screen),
            // Cast Town Portal (default "." key), enter/return through portal, and vendor sell actions.
            "CreatePortal" => KeyPress(string.IsNullOrWhiteSpace(action.Detail) ? settings.PortalKey : action.Detail),
            "EnterPortal" => LeftClickTarget(action, screen),
            "VendorSelectSell" => LeftClickTarget(action, screen),
            "VendorSellItem" => CtrlClickTarget(action, screen),
            // Explicit client-coordinate destination: "ground@x,y"; no world projection.
            "MoveTo" => LeftClickTarget(action, screen),
            // Aim cursor toward open ground (dodge@x,y) and press Space to Dodge Roll out of swarms.
            "DodgeRoll" => DodgeRollAction(action, screen),
            "UseCombatSkill" => CombatSkill(action, screen),
            "RightClickAttack" => RightClickAttack(action, screen),
            _ => Array.Empty<InputEvent>(),
        };
    }

    private static IReadOnlyList<InputEvent> DodgeRollAction(AgentAction action, ScreenSize screen)
    {
        if (!TryGetTargetCoordinates(action.Detail, screen, out int nx, out int ny))
            return Array.Empty<InputEvent>();
        return new[] { InputEvent.MouseMove(nx, ny), InputEvent.KeyDown(0x20), InputEvent.KeyUp(0x20) };
    }

    private static IReadOnlyList<InputEvent> CombatSkill(AgentAction action, ScreenSize screen)
    {
        int at = action.Detail.IndexOf('@');
        if (at != 1 || !"QWERT".Contains(action.Detail[0]))
            return Array.Empty<InputEvent>();
        var aim = LeftClickTarget(action, screen);
        if (aim.Count == 0) return Array.Empty<InputEvent>();
        // Aim only: never left-click a combat target (which may cause pathing).
        return new[] { aim[0], InputEvent.KeyDown(action.Detail[0]), InputEvent.KeyUp(action.Detail[0]) };
    }

    private static IReadOnlyList<InputEvent> KeyPress(string keyName)
    {
        if (!TryParseVirtualKey(keyName, out ushort vk))
            return Array.Empty<InputEvent>();
        return new[] { InputEvent.KeyDown(vk), InputEvent.KeyUp(vk) };
    }

    private static IReadOnlyList<InputEvent> LeftClickTarget(AgentAction action, ScreenSize screen)
    {
        // Detail format from AgentLoop: "{Name} d={Distance}" plus optional "@x,y".
        if (!TryGetTargetCoordinates(action.Detail, screen, out int nx, out int ny))
            return Array.Empty<InputEvent>();

        return new[]
        {
            InputEvent.MouseMove(nx, ny),
            InputEvent.LeftDown(),
            InputEvent.LeftUp(),
        };
    }

    private static IReadOnlyList<InputEvent> CtrlClickTarget(AgentAction action, ScreenSize screen)
    {
        if (!TryGetTargetCoordinates(action.Detail, screen, out int nx, out int ny))
            return Array.Empty<InputEvent>();

        const ushort VkControl = 0x11;
        return new[]
        {
            InputEvent.MouseMove(nx, ny),
            InputEvent.KeyDown(VkControl),
            InputEvent.LeftDown(),
            InputEvent.LeftUp(),
            InputEvent.KeyUp(VkControl),
        };
    }

    private static IReadOnlyList<InputEvent> RightClickAttack(AgentAction action, ScreenSize screen)
    {
        // Detail format: "{name}@{x},{y}" where monster names themselves may include '@' (e.g. "RottenWolf1_@2").
        int at = action.Detail.LastIndexOf('@');
        if (at <= 0 ||
            string.IsNullOrWhiteSpace(action.Detail[..at]) ||
            !TryGetTargetCoordinates(action.Detail, screen, out int nx, out int ny))
        {
            return Array.Empty<InputEvent>();
        }

        return new[]
        {
            InputEvent.MouseMove(nx, ny),
            InputEvent.RightDown(),
            InputEvent.RightUp(),
        };
    }

    private static bool TryGetTargetCoordinates(string detail, ScreenSize screen, out int normalizedX, out int normalizedY)
    {
        normalizedX = 0;
        normalizedY = 0;

        int at = detail.LastIndexOf('@');
        if (at < 0)
            return false;

        string[] parts = detail[(at + 1)..].Split(',');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], out int x) ||
            !int.TryParse(parts[1], out int y))
        {
            return false;
        }

        // Never clamp an invalid target into an edge click.
        if (screen.Width <= 1 || screen.Height <= 1 || x < 0 || y < 0 || x >= screen.Width || y >= screen.Height)
            return false;

        (normalizedX, normalizedY) = screen.Normalize(x, y);
        return true;
    }

    /// <summary>Maps a configured key name ("1", "F5", "Space", …) to a Win32 VK code.</summary>
    public static bool TryParseVirtualKey(string? keyName, out ushort virtualKey)
    {
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(keyName))
            return false;

        string k = keyName.Trim();
        if (k.Length == 1)
        {
            char c = char.ToUpperInvariant(k[0]);
            if (c is >= '0' and <= '9' or >= 'A' and <= 'Z')
            {
                virtualKey = c;
                return true;
            }
            virtualKey = k[0] switch
            {
                ' ' => 0x20,
                '\t' => 0x09,
                '\r' or '\n' => 0x0D,
                '.' => 0xBE,
                ',' => 0xBC,
                '/' => 0xBF,
                '-' => 0xBD,
                '=' => 0xBB,
                _ => (ushort)0,
            };
            return virtualKey != 0;
        }

        virtualKey = k.ToUpperInvariant() switch
        {
            "SPACE" => 0x20,
            "ENTER" or "RETURN" => 0x0D,
            "TAB" => 0x09,
            "ESCAPE" or "ESC" => 0x1B,
            "PERIOD" or "OEM_PERIOD" or "DOT" => 0xBE,
            "COMMA" => 0xBC,
            "UP" => 0x26,
            "DOWN" => 0x28,
            "LEFT" => 0x25,
            "RIGHT" => 0x27,
            "F1" => 0x70, "F2" => 0x71, "F3" => 0x72, "F4" => 0x73,
            "F5" => 0x74, "F6" => 0x75, "F7" => 0x76, "F8" => 0x77,
            "F9" => 0x78, "F10" => 0x79, "F11" => 0x7A, "F12" => 0x7B,
            _ => (ushort)0,
        };
        return virtualKey != 0;
    }
}
