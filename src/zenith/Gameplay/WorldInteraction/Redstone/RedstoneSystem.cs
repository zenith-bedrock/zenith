using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Runtime;
using Zenith.World;

namespace Zenith.Gameplay.WorldInteraction.Redstone;

/// <summary>
/// The redstone circuit on the game loop (ADR §407). It learns its components from the cells the block-update step fanned out this tick
/// (a block placed, broken or changed), lets go of pressed buttons when their time is up, and evaluates the circuit every second game tick,
/// as BDS's <c>CircuitSystem::TICK_RATE</c>, committing what changed and telling the clients. It runs right after the block-update step.
/// </summary>
[GameSystem("redstone")]
sealed class RedstoneSystem(World.World world, BlockUpdateSystem blockUpdates, EnvironmentChangePolicies policies) : IGameSystem
{
    /// <summary>The circuit is evaluated every this many game ticks (BDS's redstone tick).</summary>
    public const int TickRate = 2;

    /// <summary>How long a button stays pressed: a stone one 20 game ticks, a wooden one 30.</summary>
    public const int StoneButtonTicks = 20;
    public const int WoodenButtonTicks = 30;

    private readonly RedstoneCircuit _circuit = new(world);
    private readonly HashSet<(int X, int Y, int Z)> _components = [];
    private readonly Dictionary<(int X, int Y, int Z), bool> _openablePowered = [];
    private readonly Dictionary<(int X, int Y, int Z), ulong> _buttonReleases = [];
    private readonly List<BlockWrite> _writes = [];
    private readonly List<(int X, int Y, int Z, int BlockRuntimeId)> _published = [];

    internal IReadOnlyCollection<(int X, int Y, int Z)> Components => _components;
    internal RedstoneCircuit Circuit => _circuit;

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        var now = clock.CurrentTick;
        foreach (var cell in blockUpdates.ChangedThisTick) Learn(cell, now);

        _writes.Clear();
        ReleaseButtons(now);
        if (now % TickRate == 0) _circuit.Evaluate(_components, _openablePowered, _writes);
        Commit(now, online);
    }

    /// <summary>A changed cell joins the circuit when it is a component and leaves it when it no longer is.</summary>
    internal void Learn((int X, int Y, int Z) cell, ulong now)
    {
        var id = world.GetBlock(cell.X, cell.Y, cell.Z);
        var role = RedstoneCircuit.RoleOf(id);
        if (role == CircuitRole.None)
        {
            _components.Remove(cell);
            _openablePowered.Remove(cell);
            _buttonReleases.Remove(cell);
            return;
        }

        _components.Add(cell);
        if (role == CircuitRole.Button && Blocks.Catalog.States.Bit(id, StateKeys.ButtonPressed) && !_buttonReleases.ContainsKey(cell))
            _buttonReleases[cell] = now + (ulong)PressTicks(id);
    }

    private static int PressTicks(int buttonId) =>
        Blocks.Catalog.States.FamilyOf(buttonId)?.Name is "minecraft:stone_button" or "minecraft:polished_blackstone_button"
            ? StoneButtonTicks
            : WoodenButtonTicks;

    private void ReleaseButtons(ulong now)
    {
        List<(int X, int Y, int Z)>? due = null;
        foreach (var (cell, at) in _buttonReleases)
            if (now >= at) (due ??= []).Add(cell);
        if (due is null) return;
        foreach (var cell in due)
        {
            _buttonReleases.Remove(cell);
            var id = world.GetBlock(cell.X, cell.Y, cell.Z);
            var released = id;
            if (RedstoneCircuit.RoleOf(id) == CircuitRole.Button && Blocks.Catalog.States.TrySet(ref released, StateKeys.ButtonPressed, false) &&
                released != id)
                _writes.Add(new BlockWrite(cell.X, cell.Y, cell.Z, released));
        }
    }

    /// <summary>Commits the circuit's writes, each asked of the environment policies under <see cref="EnvironmentCause.Redstone"/>.</summary>
    private void Commit(ulong now, IReadOnlyList<Player.Player> online)
    {
        if (_writes.Count == 0) return;
        _published.Clear();
        foreach (var write in _writes)
            if (policies.Allows(EnvironmentCause.Redstone, now, write.X, write.Y, write.Z, world.GetBlock(write.X, write.Y, write.Z),
                    write.BlockRuntimeId) &&
                world.TrySetBlock(write.X, write.Y, write.Z, write.BlockRuntimeId))
                _published.Add((write.X, write.Y, write.Z, write.BlockRuntimeId));
        if (_published.Count == 0) return;
        foreach (var peer in online)
            if (peer.IsInGame) peer.Client.World.PublishUpdateBlocks(_published);
    }
}
