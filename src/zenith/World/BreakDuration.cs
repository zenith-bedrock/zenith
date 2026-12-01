namespace Zenith.World;

/// <summary>
/// How one block type digs (ADR §186), derived by <see cref="BlockCatalog"/> from the BDS block facts and the block's hardness.
/// <see cref="EffectiveTools"/> dig it faster; <see cref="Harvest"/> says which tools get its loot: any, only
/// <see cref="HarvestTools"/> at <see cref="MinHarvestLevel"/> or above, or never.
/// </summary>
readonly record struct DigProfile(
    double DestroySpeed,
    ToolKind EffectiveTools,
    Harvest Harvest,
    ToolKind HarvestTools = ToolKind.None,
    int MinHarvestLevel = 0)
{
    /// <summary>Digging with the wrong tool is slower (vanilla's ×100 instead of ×30) only for a block whose loot needs a tool.</summary>
    public bool RequiresCorrectToolForDrops => Harvest == Harvest.Tools;
}

/// <summary>
/// Dig duration in GameLoop ticks (20 TPS), as vanilla computes it without haste, water, airborne or Efficiency (ADR §27 / §55).
/// A block without a <see cref="DigProfile"/> (unsupported or unbreakable) returns -1: survival must not dig it.
/// </summary>
static class BreakDuration
{
    /// <summary>Empty-hand dig; -1 if the block has no dig profile.</summary>
    public static int BreakTicks(int blockRuntimeId) => BreakTicks(blockRuntimeId, held: default);

    /// <summary>Dig ticks for block + held stack; 0 is an instant break, -1 a block survival cannot dig.</summary>
    public static int BreakTicks(int blockRuntimeId, StackId held, double speedDivisor = 1.0)
    {
        if (blockRuntimeId == Blocks.Air) return 0;
        if (!Blocks.TryGetDigProfile(blockRuntimeId, out var profile)) return -1;
        if (profile.DestroySpeed <= 0) return 0;

        var tool = held.IsItem ? Tools.AsTool(held.Value) : ToolInfo.None;
        // Speed depends only on the tool kind: a wooden pickaxe on diamond ore still digs faster than a hand, it just gets no loot.
        var speed = IsEffective(profile, tool) ? tool.MiningEfficiency : 1.0;
        // Efficiency adds level² + 1 to an effective tool that can harvest the block (ADR §406, Falcon's BlockActionHandler).
        if (IsEffective(profile, tool) && IsHarvestable(profile, tool) && ItemEnchantments.LevelOf(held, EnchantmentNames.Efficiency) is var efficiency and > 0)
            speed += efficiency * efficiency + 1;
        var penalty = profile.RequiresCorrectToolForDrops && !IsHarvestable(profile, tool) ? 100.0 : 30.0;

        var damage = speed / speedDivisor / profile.DestroySpeed / penalty;
        if (damage >= 1.0) return 0;
        return (int)Math.Ceiling(1.0 / damage);
    }

    public static bool IsEffective(DigProfile profile, ToolInfo tool) => (profile.EffectiveTools & tool.Kind) != ToolKind.None;

    /// <summary>Whether breaking the block with <paramref name="tool"/> yields its loot (the BDS loot rule, ADR §186).</summary>
    public static bool IsHarvestable(DigProfile profile, ToolInfo tool) => profile.Harvest switch
    {
        Harvest.Any => true,
        Harvest.Never => false,
        _ => (profile.HarvestTools & tool.Kind) != ToolKind.None && tool.HarvestLevel >= profile.MinHarvestLevel
    };
}
