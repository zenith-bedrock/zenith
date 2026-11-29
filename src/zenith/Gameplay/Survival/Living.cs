using Zenith.Ecs;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Replication;
using Zenith.Player;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// The living bodies of the server, players and mobs alike (ADR §191): where a <see cref="Living"/> handle is made and what it needs to act.
/// The player stays outside the ECS; a mob is an entity with a <see cref="BodyComponent"/>.
/// </summary>
sealed class LivingBodies(PlayerManager players, EntityRuntime stores, DamageDispatch damage)
{
    public PlayerManager Players { get; } = players;
    public EntityRuntime Stores { get; } = stores;
    public DamageDispatch Damage { get; } = damage;

    public Living Player(Player.Player player) => Living.OfPlayer(player, Players);

    public Living Mob(EntityId id) => new(Players, this, null, id);
}

/// <summary>
/// A player or a mob, for the rules every living thing shares (ADR §191): its <see cref="Body"/>, whether it lives, how it is hurt and
/// healed, and who is told. A struct over a player or an entity id, so making one costs nothing. Species reactions stay behind the damage
/// entry (<see cref="DamageDispatch"/>); a player's go through <see cref="PlayerDamage"/>.
/// </summary>
readonly struct Living
{
    private readonly PlayerManager _players;
    private readonly LivingBodies? _mobs;
    private readonly Player.Player? _player;
    private readonly EntityId _mob;

    internal Living(PlayerManager players, LivingBodies? mobs, Player.Player? player, EntityId mob)
    {
        _players = players;
        _mobs = mobs;
        _player = player;
        _mob = mob;
    }

    /// <summary>A player's handle: it needs only the player manager (its damage pipeline's).</summary>
    public static Living OfPlayer(Player.Player player, PlayerManager players) => new(players, null, player, default);

    private EntityRuntime Stores => _mobs!.Stores;

    public bool IsPlayer => _player is not null;

    /// <summary>The player behind the handle (null for a mob).</summary>
    public Player.Player? AsPlayer => _player;

    /// <summary>The mob behind the handle (meaningless for a player).</summary>
    public EntityId AsMob => _mob;

    /// <summary>The body, or null for a mob that no longer has one.</summary>
    public Body? Body => _player is { } player ? player.Body : Stores.TryGetBody(_mob, out var body) ? body : null;

    /// <summary>In the world and not dead: a player in game, a mob with a body that is not a corpse.</summary>
    public bool IsAlive => _player is { } player
        ? player.IsInGame && !player.IsDead
        : Stores.TryGetBody(_mob, out var body) && !body.Health.IsDead && !Stores.Corpses.Has(_mob);

    /// <summary>Hurts the body through its own pipeline (a player's, or the mob's species); true when the hit landed.</summary>
    public bool Damage(DamageSource source, float amount, ulong tick, IReadOnlyList<Player.Player> online)
    {
        if (_player is { } player)
        {
            var result = PlayerDamage.ApplyCore(player, _players, source, amount, tick);
            result.Conclude(online);
            return result.Applied;
        }
        return _mobs!.Damage.TryApplyDamage(_mob, source, amount, online, tick);
    }

    /// <summary>Mends the body up to its maximum; a player's client and peers see its hearts.</summary>
    public void Heal(float amount, IReadOnlyList<Player.Player> online)
    {
        if (_player is { } player)
        {
            player.Heal(amount);
            BodyChanged(online);
            return;
        }
        if (Stores.TryGetBody(_mob, out var body)) body.Health.Heal(amount);
    }

    /// <summary>The body's maximum health or absorption may have moved: a player's client and peers see it.</summary>
    public void BodyChanged(IReadOnlyList<Player.Player> online)
    {
        if (_player is not { } player) return;
        player.Client.Entity.SendPlayerAttributes(player);
        PlayerVisibility.RelayHealth(player, online);
    }

    /// <summary>An effect started, changed or ended: the player's own client is told, a mob's every in-game viewer.</summary>
    public void TellEffect(EffectChange change, EffectType type, int amplifier, int durationTicks, IReadOnlyList<Player.Player> online)
    {
        if (_player is { } player)
        {
            player.Client.Entity.SendMobEffect((ulong)player.RuntimeId, change, (int)type, amplifier, showParticles: change != EffectChange.Remove, durationTicks);
            return;
        }
        if (!Stores.Identities.TryGet(_mob, out var identity)) return;
        foreach (var peer in online)
            if (peer.IsInGame) peer.Client.Entity.SendMobEffect(identity.ActorRuntimeId, change, (int)type, amplifier, showParticles: true, durationTicks);
    }
}
