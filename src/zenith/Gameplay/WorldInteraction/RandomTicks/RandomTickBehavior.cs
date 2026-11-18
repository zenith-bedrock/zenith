using Zenith.Gameplay.Policy;
using Zenith.World;

namespace Zenith.Gameplay.WorldInteraction.RandomTicks;

/// <summary>
/// What one random-ticked block does (ADR §169). The blocks that get ticks are named in data (the <c>RandomTick</c>
/// trait in block_definitions.json); the behaviour is code, registered per block in <see cref="RandomTickBehaviors"/>.
/// </summary>
interface IRandomTickBehavior
{
    void OnRandomTick(RandomTickContext tick);
}

/// <summary>
/// The cell being ticked and the ways to act on the world. One instance is reused for every tick of a frame, so a
/// behaviour must not keep it. Writes go through <see cref="TrySet"/> so that clients are told about them; every write names its
/// cause and is asked of the environment policies first, so no random tick changes a cell the policies refuse.
/// </summary>
sealed class RandomTickContext(
    World.World world, Random random, List<(int X, int Y, int Z, int BlockRuntimeId)> changes, EnvironmentChangePolicies environment)
{
    /// <summary>The game tick being processed; carried into every proposal.</summary>
    public ulong Now { get; set; }

    /// <summary>The time of day (a tick of the 24000 day), for behaviours that need the sun.</summary>
    public int WorldTime { get; set; }

    /// <summary>How bright the cell is right now (block light, or sky light less what the time of day takes off).</summary>
    public int BrightnessAt(int x, int y, int z) => World.Environment.Light(x, y, z, WorldTime);

    /// <summary>
    /// Whether the environment policies let this behaviour change the cell, under the cause it names. A behaviour asks before it
    /// acts (and before it rolls anything it would waste on a refusal); a change that is refused is simply not made.
    /// </summary>
    public bool Allows(EnvironmentCause cause, int x, int y, int z, int before, int after) =>
        environment.Allows(cause, Now, x, y, z, before, after);

    public World.World World { get; } = world;

    public Random Random { get; } = random;

    public int X { get; private set; }
    public int Y { get; private set; }
    public int Z { get; private set; }

    /// <summary>The block at the ticked cell when the tick started.</summary>
    public int BlockRuntimeId { get; private set; }

    public void Aim(int x, int y, int z, int blockRuntimeId)
    {
        X = x;
        Y = y;
        Z = z;
        BlockRuntimeId = blockRuntimeId;
    }

    /// <summary>Reads a block; false when its chunk is not resident (a tick never wakes a chunk).</summary>
    public bool TryGetBlock(int x, int y, int z, out int blockRuntimeId) => World.TryGetBlock(x, y, z, out blockRuntimeId);

    /// <summary>
    /// Writes a block and queues it for the clients, under <paramref name="cause"/>; false when the policies or the world refuse.
    /// A behaviour whose unit of change is several cells (a tree) asks about all of them while planning, so this per-cell ask is
    /// then only a guard.
    /// </summary>
    public bool TrySet(EnvironmentCause cause, int x, int y, int z, int blockRuntimeId)
    {
        if (!TryGetBlock(x, y, z, out var before) || !Allows(cause, x, y, z, before, blockRuntimeId)) return false;
        if (!World.TrySetBlock(x, y, z, blockRuntimeId)) return false;
        changes.Add((x, y, z, blockRuntimeId));
        return true;
    }
}

/// <summary>The random-tick behaviours, by block family. Checked against the data at startup.</summary>
sealed class RandomTickBehaviors
{
    private readonly Dictionary<BlockFamily, IRandomTickBehavior> _byFamily = [];

    /// <summary>Every behaviour Zenith ships.</summary>
    public static RandomTickBehaviors Default()
    {
        var behaviors = new RandomTickBehaviors();
        behaviors.Register(Blocks.GrassBlock, new GrassSpreadBehavior());
        behaviors.Register(Blocks.OakSapling, new SaplingGrowthBehavior());
        behaviors.Register(Blocks.Lava, new LavaIgnitionBehavior());
        behaviors.Register(Blocks.Farmland, new FarmlandBehavior());
        behaviors.Register(Blocks.Wheat, new CropGrowthBehavior());
        behaviors.Register(Blocks.Ice, new IceMeltBehavior());
        behaviors.Register(Blocks.SnowLayer, new SnowMeltBehavior());
        var decay = new LeavesDecayBehavior();
        foreach (var family in Blocks.Catalog.States.Families)
            if (family.Kind == BlockKind.Leaves) behaviors.Register(family.DefaultId, decay);
        return behaviors;
    }

    /// <summary>Registers <paramref name="behavior"/> for the family of <paramref name="blockRuntimeId"/> (all its states).</summary>
    public void Register(int blockRuntimeId, IRandomTickBehavior behavior)
    {
        var family = Blocks.Catalog.States.FamilyOf(blockRuntimeId)
            ?? throw new InvalidOperationException($"Block {blockRuntimeId} has no family to register a random tick for.");
        if (!_byFamily.TryAdd(family, behavior))
            throw new InvalidOperationException($"{family.Name} already has a random-tick behaviour.");
    }

    public bool TryGet(int blockRuntimeId, out IRandomTickBehavior behavior)
    {
        behavior = null!;
        return Blocks.Catalog.States.FamilyOf(blockRuntimeId) is { } family && _byFamily.TryGetValue(family, out behavior!);
    }

    /// <summary>
    /// Fails, listing every problem, when the data and the code disagree: a block marked <c>RandomTick</c> with no
    /// behaviour would be counted as tickable and never do anything; a behaviour on an unmarked block would never run.
    /// </summary>
    public void Validate()
    {
        var problems = new List<string>();
        foreach (var family in Blocks.Catalog.States.Families)
        {
            var marked = (family.Traits & BlockTraits.RandomTick) != 0;
            var registered = _byFamily.ContainsKey(family);
            if (marked && !registered) problems.Add($"{family.Name} has the RandomTick trait but no behaviour");
            if (!marked && registered) problems.Add($"{family.Name} has a random-tick behaviour but not the RandomTick trait");
        }

        if (problems.Count > 0)
            throw new InvalidOperationException("Random ticks are inconsistent: " + string.Join("; ", problems));
    }
}
