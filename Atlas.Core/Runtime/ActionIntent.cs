namespace Atlas.Core.Runtime;

/// <summary>
/// Human-readable Auto Run intent for one emitted action, used by the host log
/// (console + persistent file log). Pure formatting over the action detail;
/// unparseable details fall back to the raw "Kind Detail" form, never throw.
/// </summary>
public static class ActionIntent
{
    public static string Describe(AgentAction action) => action.Kind switch
    {
        "RightClickAttack" => DescribeTargeted(action, "attacking"),
        "PickupLoot" => DescribeLoot(action),
        "OpenChest" => DescribeTargeted(action, "opening chest"),
        "InteractObject" => DescribeTargeted(action, "interacting with"),
        "EnterZone" => DescribeTargeted(action, "entering zone via"),
        "ResurrectCheckpoint" => DescribeTargeted(action, "resurrecting at"),
        "AdvanceDialog" => $"advancing dialogue ({action.Detail})",
        "DismissPanel" => $"closing panel ({action.Detail})",
        "MoveTo" => DescribeMove(action),
        "DodgeRoll" => DescribeDodge(action),
        "UseCombatSkill" => DescribeSkill(action),
        "DrinkHealthFlask" => $"drinking health flask ({action.Detail})",
        "DrinkManaFlask" => $"drinking mana flask ({action.Detail})",
        "CtrlClickNewInstance" => DescribeTargeted(action, "traveling to previous zone (Ctrl+Click new instance)"),
        "CreatePortal" => $"creating Town Portal (key {action.Detail})",
        "EnterPortal" => DescribeTargeted(action, "entering Town Portal"),
        "VendorSelectSell" => DescribeTargeted(action, "selecting vendor Sell"),
        "VendorSellItem" => DescribeTargeted(action, "Ctrl+Click selling item"),
        _ => $"{action.Kind} {action.Detail}",
    };

    private static string DescribeTargeted(AgentAction action, string verb)
    {
        // Detail shapes: "Name@x,y" (attack) or "Name d=12@x,y" (loot/chest/travel).
        string detail = action.Detail;
        int at = detail.LastIndexOf('@');
        if (at <= 0 || at == detail.Length - 1)
            return $"{verb}: {detail}";
        string head = detail[..at];
        string coords = detail[(at + 1)..];
        int distSep = head.IndexOf(" d=", StringComparison.Ordinal);
        string name = distSep > 0 ? head[..distSep] : head;
        string dist = distSep > 0 ? $" ({head[(distSep + 3)..]} cells away)" : "";
        return $"{verb} {name}{dist} at ({coords})";
    }

    private static string DescribeLoot(AgentAction action) => DescribeTargeted(action, "looting");

    private static string DescribeMove(AgentAction action)
    {
        // Detail shape: "ground@x,y".
        int at = action.Detail.IndexOf('@');
        if (at < 0 || at == action.Detail.Length - 1)
            return $"moving: {action.Detail}";
        return $"moving to ({action.Detail[(at + 1)..]})";
    }

    private static string DescribeDodge(AgentAction action)
    {
        int at = action.Detail.IndexOf('@');
        if (at < 0 || at == action.Detail.Length - 1)
            return $"dodging (Space): {action.Detail}";
        return $"dodging (Space) toward ({action.Detail[(at + 1)..]})";
    }

    private static string DescribeSkill(AgentAction action)
    {
        int at = action.Detail.IndexOf('@');
        if (at != 1 || at >= action.Detail.Length - 1)
            return $"casting skill: {action.Detail}";
        return $"casting skill {action.Detail[0]} at ({action.Detail[(at + 1)..]})";
    }
}
