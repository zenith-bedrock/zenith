using Zenith.Ecs;
using Zenith.Gameplay.Permissions;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Runtime;
using Zenith.Player;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// Status effects on every living body, players and mobs alike (ADR §174, §191): give, refresh, remove and clear, the periodic and instant
/// rules of <see cref="EffectTable"/> (poison, wither, regeneration, instant health and damage) and natural expiry. What each effect does is
/// data (<c>data/effects.json</c>); the <see cref="Body"/> turns running effects into attribute modifiers (Health Boost, Absorption). A
/// player's effect commands arrive as <see cref="EffectIntent"/>s; projectiles, clouds and commands give through <see cref="Give"/>. Sole
/// writer of every body's effects.
/// </summary>
[GameSystem("effect")]
sealed class EffectSystem(LivingBodies bodies, AuthorityGate gate) : IGameSystem
{
    private readonly List<EffectType> _expired = new();
    private readonly List<EntityId> _mobs = new();

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
        {
            if (!player.IsInGame) continue;
            ApplyPendingIntent(player, clock, online);
            if (player.IsDead || player.Effects.Active.Count == 0) continue;
            TickActive(bodies.Player(player), player.Body, clock, online);
        }

        _mobs.Clear();
        foreach (var id in Query.With(bodies.Stores.Bodies, bodies.Stores.Health)) _mobs.Add(id);
        foreach (var id in _mobs)
        {
            var mob = bodies.Mob(id);
            if (mob.Body is not { } body || body.Effects.Active.Count == 0 || body.Health.IsDead) continue;
            TickActive(mob, body, clock, online);
        }
    }

    private void ApplyPendingIntent(Player.Player player, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        if (!player.Effects.TryConsumeEffectIntent(out var intent)) return;
        if (!gate.Confirms(intent.Issuer)) return; // revoked, or the issuer left, since the command was queued
        var living = bodies.Player(player);
        if (intent.RemoveOne) Remove(living, intent.Type, online);
        else if (intent.ClearAll) Clear(living, online);
        else Give(living, intent.Type, intent.Amplifier, intent.DurationTicks, clock.CurrentTick, online);
    }

    /// <summary>
    /// Applies or refreshes an effect (an instant kind acts at once, scaled by <paramref name="potency"/>; the others last
    /// <paramref name="durationTicks"/>). False when the body is not alive or a stronger or longer instance already runs.
    /// </summary>
    public static bool Give(
        Living living, EffectType type, int amplifier, int durationTicks, ulong currentTick, IReadOnlyList<Player.Player> online, float potency = 1f)
    {
        if (!living.IsAlive || living.Body is not { } body) return false;
        amplifier = Math.Clamp(amplifier, 0, 5);
        if (EffectTable.Default.Of(type).Instant is { } instant)
        {
            var amount = instant.InstantAmount(amplifier) * MathF.Max(0f, potency);
            if (amount <= 0f) return false;
            if (instant.Heals) living.Heal(amount, online);
            else living.Damage(new DamageSource(instant.Cause), amount, currentTick, online);
            return true;
        }

        var duration = Math.Max(1, durationTicks);
        var wasActive = body.Effects.Active.ContainsKey(type);
        if (!body.Give(type, amplifier, currentTick + (ulong)duration, currentTick))
            return false; // a stronger or longer instance is already active - vanilla ignores the weaker one.
        living.TellEffect(wasActive ? EffectChange.Update : EffectChange.Add, type, amplifier, duration, online);
        living.BodyChanged(online);
        return true;
    }

    /// <summary>Applies an effect to a player (the common case for commands, potions and tipped arrows).</summary>
    public static bool Give(
        Player.Player player, PlayerManager players, EffectType type, int amplifier, int durationTicks, ulong currentTick,
        IReadOnlyList<Player.Player> online, float potency = 1f) =>
        Give(Living.OfPlayer(player, players), type, amplifier, durationTicks, currentTick, online, potency);

    /// <summary>Takes one effect off a body now; false when it does not have it.</summary>
    public static bool Remove(Living living, EffectType type, IReadOnlyList<Player.Player> online)
    {
        if (living.Body is not { } body || !body.Remove(type)) return false;
        living.TellEffect(EffectChange.Remove, type, 0, 0, online);
        living.BodyChanged(online);
        return true;
    }

    /// <summary>Takes every effect off a body now; false when it has none.</summary>
    public static bool Clear(Living living, IReadOnlyList<Player.Player> online)
    {
        if (living.Body is not { } body || body.Effects.Active.Count == 0) return false;
        var removed = body.Effects.Active.Keys.ToArray();
        if (!body.Clear()) return false;
        foreach (var type in removed) living.TellEffect(EffectChange.Remove, type, 0, 0, online);
        living.BodyChanged(online);
        return true;
    }

    private void TickActive(Living living, Body body, GameClock clock, IReadOnlyList<Player.Player> online)
    {
        _expired.Clear();
        foreach (var (type, effect) in body.Effects.Active)
        {
            if (effect.HasExpired(clock.CurrentTick))
            {
                _expired.Add(type);
                continue;
            }

            if (EffectTable.Default.Of(type).Periodic is { } periodic && periodic.DueAt(clock.CurrentTick, effect.Amplifier))
                RunPeriodic(living, body, periodic, clock.CurrentTick, online);
        }

        if (_expired.Count == 0) return;
        foreach (var type in _expired)
        {
            body.Remove(type);
            living.TellEffect(EffectChange.Remove, type, 0, 0, online);
        }
        living.BodyChanged(online);
    }

    /// <summary>
    /// One tick of a periodic rule. Healing stops at the maximum; damage is magic or wither (around armor), never takes poison below 1 and
    /// always does its table amount per due tick: a higher amplifier ticks more often, it does not deal more damage per tick.
    /// </summary>
    private static void RunPeriodic(Living living, Body body, EffectAction action, ulong tick, IReadOnlyList<Player.Player> online)
    {
        if (action.Heals)
        {
            if (body.Health.Current >= body.Health.Maximum) return;
            living.Heal(action.Amount, online);
            return;
        }

        var amount = action.DamageFor(body.Health.Current);
        if (amount > 0f) living.Damage(new DamageSource(action.Cause), amount, tick, online);
    }
}
