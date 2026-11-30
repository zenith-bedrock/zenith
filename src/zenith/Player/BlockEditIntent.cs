using Zenith.World;

namespace Zenith.Player;

/// <summary>Intenção de bloco pendente — escrita só no handler; mutação no BlockEditSystem.</summary>
readonly struct BlockEditIntent
{
    public bool HasValue { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Z { get; init; }
    public int BlockRuntimeId { get; init; }

    /// <summary>Slot do hotbar a consumir no place; ignorado no break (−1).</summary>
    public int HotbarSlot { get; init; }

    /// <summary>
    /// Exact stack identity observed by the inbound placement handler. The gameplay tick rechecks
    /// it before it consumes the slot, so a queued inventory rearrangement cannot turn one block
    /// request into a placement paid for by another stack.
    /// </summary>
    public StackId ExpectedPlacementStackId { get; init; }

    /// <summary>Whether <see cref="ExpectedPlacementStackId"/> was supplied by an ingress handler.</summary>
    public bool HasExpectedPlacementStackId { get; init; }

    /// <summary>
    /// Survival dig auth snapshotted at queue time (§27). When true, timing uses
    /// <see cref="DigStartedTick"/> / <see cref="DigRequiredTicks"/> — not live <c>HasBreakTarget</c>.
    /// </summary>
    public bool DigAuthorized { get; init; }
    public ulong DigStartedTick { get; init; }

    /// <summary>Right-click on a door/trapdoor/fence gate: flips its open state, consumes nothing.</summary>
    public bool IsToggle { get; init; }

    /// <summary>Right-click with a hoe on dirt/grass: turns it into farmland and wears the tool by 1.</summary>
    public bool IsTill { get; init; }

    /// <summary>Landing on farmland after a fall: turns it back into dirt.</summary>
    public bool IsTrample { get; init; }

    /// <summary>Right-click on a campfire with food (it goes on to cook) or a shovel (it puts the fire out).</summary>
    public bool IsCampfireUse { get; init; }

    public static BlockEditIntent CampfireUse(int x, int y, int z, int hotbarSlot, StackId expectedHeld) => new()
    {
        HasValue = true,
        X = x,
        Y = y,
        Z = z,
        BlockRuntimeId = World.World.AirRuntimeId,
        HotbarSlot = hotbarSlot,
        ExpectedPlacementStackId = expectedHeld,
        HasExpectedPlacementStackId = !expectedHeld.IsEmpty,
        IsCampfireUse = true
    };

    public static BlockEditIntent Toggle(int x, int y, int z) => new()
    {
        HasValue = true,
        X = x,
        Y = y,
        Z = z,
        BlockRuntimeId = World.World.AirRuntimeId,
        HotbarSlot = -1,
        IsToggle = true
    };

    public static BlockEditIntent Till(int x, int y, int z, int hotbarSlot, StackId expectedHoeStackId) => new()
    {
        HasValue = true,
        X = x,
        Y = y,
        Z = z,
        BlockRuntimeId = Blocks.Farmland,
        HotbarSlot = hotbarSlot,
        ExpectedPlacementStackId = expectedHoeStackId,
        HasExpectedPlacementStackId = !expectedHoeStackId.IsEmpty,
        IsTill = true
    };

    public static BlockEditIntent Trample(int x, int y, int z) => new()
    {
        HasValue = true,
        X = x,
        Y = y,
        Z = z,
        BlockRuntimeId = Blocks.Dirt,
        HotbarSlot = -1,
        IsTrample = true
    };

    public int DigRequiredTicks { get; init; }

    /// <summary>
    /// The arm swing peers see for this edit, relayed by <c>BlockEditSystem</c> when it takes the edit on the loop. Set for edits the
    /// network thread queues, which may not fan out to peers themselves (ADR §183).
    /// </summary>
    public Zenith.Gameplay.Ports.ArmSwing? SwingOnApply { get; init; }

    public static BlockEditIntent Set(
        int x,
        int y,
        int z,
        int blockRuntimeId,
        int hotbarSlot = -1,
        StackId expectedPlacementStackId = default) => new()
    {
        HasValue = true,
        X = x,
        Y = y,
        Z = z,
        BlockRuntimeId = blockRuntimeId,
        HotbarSlot = hotbarSlot,
        ExpectedPlacementStackId = expectedPlacementStackId,
        HasExpectedPlacementStackId = !expectedPlacementStackId.IsEmpty
    };

    /// <summary>Survival break with dig progress frozen into the intent (receive-thread retarget-safe).</summary>
    public static BlockEditIntent BreakWithDig(
        int x,
        int y,
        int z,
        ulong digStartedTick,
        int digRequiredTicks) => new()
    {
        HasValue = true,
        X = x,
        Y = y,
        Z = z,
        BlockRuntimeId = World.World.AirRuntimeId,
        HotbarSlot = -1,
        DigAuthorized = true,
        DigStartedTick = digStartedTick,
        DigRequiredTicks = digRequiredTicks
    };

    public bool IsInWorldBounds() =>
        Y is >= -64 and <= 320 &&
        X is > -30_000_000 and < 30_000_000 &&
        Z is > -30_000_000 and < 30_000_000;
}
