using System.Collections.Frozen;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// The <c>on_damage.event</c> names of BDS damage sensors the server acts on. <c>bedrock-data pack-tables</c> copies a sensor trigger from
/// the pack only when it has no event or one listed here (ADR §187); a species system declares the ones it handles from this set.
/// </summary>
static class MobEvents
{
    public const string BecomeCharged = "minecraft:become_charged";

    public static readonly FrozenSet<string> Handled = new[] { BecomeCharged }.ToFrozenSet(StringComparer.Ordinal);
}
