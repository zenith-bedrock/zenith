using Zenith.Ecs;
using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.WorldInteraction.Fire;
using Zenith.Gameplay.WorldInteraction.RandomTicks;
using Zenith.Player;
using Zenith.Rulebook;
using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// Thunderstorm lightning (plan 005 phase G): rolls 1 in 100,000 per viewed column per tick while <c>World.Level.Weather.Thunder</c>
/// holds, biased toward sky-exposed living actors in the rain, spawns a <c>minecraft:lightning_bolt</c> transient actor, plays
/// thunder and explosion cues, places fire on Normal/Hard when permitted by <see cref="EnvironmentChangePolicies"/>, and deals
/// <c>DamageSource.Lightning</c> (carrying the <c>lightning</c> family tag so data-driven <c>damage_sensor</c> rules charge
/// creepers and spare skeletons).
/// </summary>
[GameSystem("lightning")]
sealed class LightningSystem : IGameSystem
{
    public const int StrikeOneInPerColumn = 100_000;
    public const float BoltDamage = 5f;
    public const int EntityIgniteTicks = 160;
    public const float HorizontalRadius = 3f;
    public const float VerticalBelow = 1f;
    public const float VerticalAbove = 6f;

    private readonly World.World _world;
    private readonly PlayerManager _players;
    private readonly EntityRuntime _stores;
    private readonly DamageDispatch _damage;
    private readonly LivingBodies _bodies;
    private readonly ITransientActorSpawner _transients;
    private readonly EnvironmentChangePolicies _environment;
    private readonly Random _random;
    private readonly List<(int X, int Y, int Z)> _candidates = [];
    private readonly List<(int X, int Y, int Z, int BlockRuntimeId)> _fireChanges = [];
    private readonly List<EntityId> _mobScratch = [];
    private IReadOnlyList<Player.Player> _online = [];
    private ulong _currentTick;
    private readonly Action<WorldColumn> _visit;

    public LightningSystem(
        World.World world,
        PlayerManager players,
        EntityRuntime stores,
        DamageDispatch damage,
        LivingBodies bodies,
        ITransientActorSpawner transients,
        EnvironmentChangePolicies environment,
        Random? random = null)
    {
        _world = world;
        _players = players;
        _stores = stores;
        _damage = damage;
        _bodies = bodies;
        _transients = transients;
        _environment = environment;
        _random = random ?? new Random();
        _visit = VisitColumn;
    }

    public long StrikeCount { get; private set; }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        if (!_world.Level.Weather.Thunder || online.Count == 0) return;
        _online = online;
        _currentTick = clock.CurrentTick;
        _world.ForEachLoadedColumn(_visit);
        _online = [];
    }

    /// <summary>Executes an authoritative lightning strike at block cell (<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>).</summary>
    public EntityId StrikeAt(int x, int y, int z, IReadOnlyList<Player.Player> online, ulong currentTick)
    {
        StrikeCount++;
        var boltX = x + 0.5f;
        var boltY = (float)y;
        var boltZ = z + 0.5f;
        var bolt = _transients.Spawn(TransientActorDescriptor.LightningBolt, boltX, boltY, boltZ, online);

        foreach (var peer in online)
        {
            if (!peer.IsInGame) continue;
            peer.Client.World.SendSoundCue(SoundCue.Thunder, boltX, boltY, boltZ);
            peer.Client.World.SendSoundCue(SoundCue.Explosion, boltX, boltY, boltZ);
        }

        if (_world.Level.Difficulty.Value is Difficulty.Normal or Difficulty.Hard)
            SpreadBoltFire(x, y, z, online, currentTick);

        StrikeEntities(boltX, boltY, boltZ, online, currentTick);
        return bolt;
    }

    private void VisitColumn(WorldColumn column)
    {
        if (!_world.ChunkResidency.HasViewers(column.Coord.X, column.Coord.Z)) return;
        if (_random.Next(StrikeOneInPerColumn) != 0) return;
        if (!TryPickStrikeTarget(column, _online, out var x, out var y, out var z)) return;
        _ = StrikeAt(x, y, z, _online, _currentTick);
    }

    private bool TryPickStrikeTarget(WorldColumn column, IReadOnlyList<Player.Player> online, out int x, out int y, out int z)
    {
        var originX = ChunkMath.ChunkOrigin(column.Coord.X);
        var originZ = ChunkMath.ChunkOrigin(column.Coord.Z);
        var minX = originX - 3;
        var maxX = originX + 19;
        var minZ = originZ - 3;
        var maxZ = originZ + 19;

        _candidates.Clear();
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            var px = (int)MathF.Floor(player.PositionX);
            var py = (int)MathF.Floor(player.PositionY);
            var pz = (int)MathF.Floor(player.PositionZ);
            if (px < minX || px >= maxX || pz < minZ || pz >= maxZ) continue;
            if (_world.Environment.IsRainingAt(px, py, pz))
                _candidates.Add((px, py, pz));
        }

        // The column and a three-block margin: the mobs bucketed around its centre (ADR §193).
        foreach (var id in _stores.Actors.Near(originX + 8f, originZ + 8f, 16f, _currentTick))
        {
            if (_stores.Corpses.Has(id) || !_stores.Positions.TryGet(id, out var pos)) continue;
            var mx = (int)MathF.Floor(pos.X);
            var my = (int)MathF.Floor(pos.Y);
            var mz = (int)MathF.Floor(pos.Z);
            if (mx < minX || mx >= maxX || mz < minZ || mz >= maxZ) continue;
            if (_world.Environment.IsRainingAt(mx, my, mz))
                _candidates.Add((mx, my, mz));
        }

        if (_candidates.Count > 0)
        {
            (x, y, z) = _candidates[_random.Next(_candidates.Count)];
            return true;
        }

        var lx = _random.Next(16);
        var lz = _random.Next(16);
        if (!ClimateSurfacePass.TryFindSurface(column, lx, lz, out var surfaceY, out _))
        {
            (x, y, z) = (0, 0, 0);
            return false;
        }

        x = originX + lx;
        y = surfaceY + 1;
        z = originZ + lz;
        return y <= _world.Height.MaxY && _world.Environment.IsRainingAt(x, y, z);
    }

    private void SpreadBoltFire(int x, int y, int z, IReadOnlyList<Player.Player> online, ulong currentTick)
    {
        _fireChanges.Clear();
        TryIgniteCell(x, y, z, currentTick);
        for (var i = 0; i < 4; i++)
        {
            var fx = x + _random.Next(3) - 1;
            var fy = y + _random.Next(3) - 1;
            var fz = z + _random.Next(3) - 1;
            TryIgniteCell(fx, fy, fz, currentTick);
        }

        if (_fireChanges.Count == 0) return;
        foreach (var peer in online)
            if (peer.IsInGame) peer.Client.World.PublishUpdateBlocks(_fireChanges);
    }

    private void TryIgniteCell(int x, int y, int z, ulong currentTick)
    {
        if (!_world.TryGetBlock(x, y, z, out var before) || !Blocks.IsAir(before)) return;
        if (!CanSupportBoltFire(x, y, z)) return;

        var fire = FireBlocks.WithAge(0);
        if (!_environment.Allows(EnvironmentCause.Fire, currentTick, x, y, z, before, fire)) return;
        if (_world.TrySetBlock(x, y, z, fire))
            _fireChanges.Add((x, y, z, fire));
    }

    private bool CanSupportBoltFire(int x, int y, int z)
    {
        if (_world.TryGetBlock(x, y - 1, z, out var below) && (Blocks.CanSupportGroundActor(below) || Blocks.FlammabilityOf(below) > 0))
            return true;
        foreach (var (dx, dy, dz) in BlockFaces.Neighbours)
            if (_world.TryGetBlock(x + dx, y + dy, z + dz, out var side) && Blocks.FlammabilityOf(side) > 0)
                return true;
        return false;
    }

    private void StrikeEntities(float boltX, float boltY, float boltZ, IReadOnlyList<Player.Player> online, ulong currentTick)
    {
        foreach (var player in online)
        {
            if (!player.IsInGame || player.IsDead) continue;
            if (!InStrikeBox(boltX, boltY, boltZ, player.PositionX, player.PositionY, player.PositionZ)) continue;

            PlayerDamage.ApplyCore(player, _players, DamageSource.Lightning, BoltDamage, currentTick).Conclude(online);
            if (!player.IsDead)
                HazardSystem.Ignite(_bodies.Player(player), EntityIgniteTicks, online);
        }

        _mobScratch.Clear();
        foreach (var id in _stores.Actors.Near(boltX, boltZ, HorizontalRadius + 1f, currentTick))
            _mobScratch.Add(id);

        foreach (var id in _mobScratch)
        {
            if (!_stores.Entities.IsAlive(id) || _stores.Corpses.Has(id) || !_stores.Positions.TryGet(id, out var pos))
                continue;
            if (!InStrikeBox(boltX, boltY, boltZ, pos.X, pos.Y, pos.Z))
                continue;

            var dealt = _damage.TryApplyDamage(id, DamageSource.Lightning, BoltDamage, online, currentTick);
            if (dealt && _stores.Entities.IsAlive(id) && !_stores.Corpses.Has(id))
                HazardSystem.Ignite(_bodies.Mob(id), EntityIgniteTicks, online);
        }
    }

    private static bool InStrikeBox(float boltX, float boltY, float boltZ, float ex, float ey, float ez) =>
        MathF.Abs(ex - boltX) <= HorizontalRadius + 0.5f &&
        MathF.Abs(ez - boltZ) <= HorizontalRadius + 0.5f &&
        ey >= boltY - VerticalBelow &&
        ey <= boltY + VerticalAbove;
}
