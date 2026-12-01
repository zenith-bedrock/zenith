using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Runtime;
using Zenith.Player;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// A player's shield (ADR §227): the two flags the client sees and the ticks that end its transition, its lowering for an attack and
/// its disabling. Written only by <see cref="ShieldSystem"/>; everyone else reads it.
/// </summary>
sealed class ShieldState
{
    /// <summary>The shield is up (flag <c>Blocking</c>, 72): set at once when it is raised, as BDS does.</summary>
    public bool Blocking { get; private set; }

    /// <summary>The shield is going up or down (flag <c>TransitionBlocking</c>, 73).</summary>
    public bool Transitioning { get; private set; }

    /// <summary>The tick the current transition ends at.</summary>
    public ulong TransitionEndsAt { get; private set; }

    /// <summary>
    /// The first tick a new attack can lower the shield again. The shield tick just before it already raises the shield again: BDS
    /// counts an attack's lowering down in the shield tick of the attack's own tick.
    /// </summary>
    public ulong InterruptedUntil { get; private set; }

    /// <summary>Whether an attack keeps the shield down at this tick's shield tick.</summary>
    public bool IsInterruptedAt(ulong tick) => tick + 1 < InterruptedUntil;

    /// <summary>Until this tick an axe keeps the shield disabled.</summary>
    public ulong DisabledUntil { get; private set; }

    internal bool SetFlags(bool blocking, bool transitioning)
    {
        if (Blocking == blocking && Transitioning == transitioning) return false;
        Blocking = blocking;
        Transitioning = transitioning;
        return true;
    }

    internal void EndTransitionAt(ulong tick) => TransitionEndsAt = tick;
    internal void InterruptUntil(ulong tick) => InterruptedUntil = tick;
    internal void DisableUntil(ulong tick) => DisabledUntil = tick;
}

/// <summary>
/// Where a hit comes from, for the shield (ADR §227): the source's horizontal position (an attacker, a projectile one step back, an
/// explosion's centre), and whether it disables a raised shield (a player's axe).
/// </summary>
internal readonly record struct HitOrigin(float X, float Z, bool DisablesShield = false);

/// <summary>
/// The shield (ADR §227), as Falcon's <c>ServerPlayer</c> shield (BDS's numbers): a player in game, alive and sneaking, holding a
/// shield in either hand that is not disabled and not lowered by an attack, raises it. Raising and lowering go through a 2-tick
/// transition. A raised shield blocks a hit from the front (the <c>shield</c> damage stage, <see cref="Blocks"/>); an attack lowers it
/// for 6 ticks; a player's axe disables it for 100.
/// </summary>
[GameSystem("shield")]
sealed class ShieldSystem : IGameSystem
{
    public const string ItemName = "minecraft:shield";
    /// <summary>The item cooldown category the client shows a disabled shield under.</summary>
    public const string CooldownCategory = "shield";
    public const int TransitionTicks = 2;
    public const int AttackReenableTicks = 6;
    public const int DisableTicks = 100;
    /// <summary>A blocked hit below this does not wear the shield.</summary>
    public const float MinDurabilityDamage = 3f;
    /// <summary>How hard a blocked melee attacker is pushed back.</summary>
    public const float KnockbackForce = 0.4f;

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        foreach (var player in online)
            Tick(player, clock.CurrentTick, online);
    }

    /// <summary>One player's shield tick: a finished transition ends, then the shield goes up or down if it should.</summary>
    public static void Tick(Player.Player player, ulong tick, IReadOnlyList<Player.Player> online)
    {
        var shield = player.Shield;
        if (shield.Transitioning && tick >= shield.TransitionEndsAt)
            SetFlags(player, shield.Blocking, false, online);

        // An attack keeps it down until its time is up.
        if (shield.IsInterruptedAt(tick)) return;

        var raise = ShouldRaise(player, tick);
        if (raise == shield.Blocking) return;
        shield.EndTransitionAt(tick + TransitionTicks);
        SetFlags(player, raise, true, online);
    }

    /// <summary>
    /// A player who attacks while sneaking with a ready shield lowers it for <see cref="AttackReenableTicks"/> (Falcon's
    /// <c>interruptShieldForAttack</c>). BDS reads the attack before the player's shield tick counts it down, so the attack's own tick is
    /// the first of both the lowering and the transition; as deadlines, that holds whichever system resolves the attack.
    /// </summary>
    public static void InterruptForAttack(Player.Player player, ulong tick, IReadOnlyList<Player.Player> online)
    {
        var shield = player.Shield;
        if (tick < shield.InterruptedUntil || !player.IsSneaking || !IsReady(player, tick)) return;
        shield.InterruptUntil(tick + AttackReenableTicks);
        shield.EndTransitionAt(tick + TransitionTicks - 1);
        SetFlags(player, false, true, online);
    }

    /// <summary>
    /// The <c>shield</c> damage stage's decision: the shield is up and ready, the hit comes from the front half of the player's look
    /// (<c>-sin(yaw) · towardX + cos(yaw) · towardZ &gt; 0</c>), and the invulnerability window would not ignore it anyway.
    /// </summary>
    public static bool Blocks(Player.Player player, HitOrigin origin, DamageSource source, float amount, ulong tick)
    {
        if (!player.Shield.Blocking || !IsReady(player, tick)) return false;
        if (player.Body.Health.WouldIgnore(source, amount, tick)) return false;
        var yaw = player.Yaw * MathF.PI / 180f;
        var towardX = origin.X - player.PositionX;
        var towardZ = origin.Z - player.PositionZ;
        return -MathF.Sin(yaw) * towardX + MathF.Cos(yaw) * towardZ > 0f;
    }

    /// <summary>
    /// What a blocked hit does to the player themself (Falcon's <c>blockWithShield</c> and its caller): the invulnerability window opens
    /// as for a hit of <paramref name="amount"/>, and the shield wears.
    /// </summary>
    public static void TakeBlockedHit(Player.Player player, float amount, ulong tick)
    {
        player.Body.Health.OpenWindow(amount, tick);
        GearWear.WearShield(player, amount);
    }

    /// <summary>What a blocked hit does that everyone sees: the block sound and, for an axe, the shield disabled.</summary>
    public static void ConcludeBlock(Player.Player player, HitOrigin? origin, ulong tick, IReadOnlyList<Player.Player> online)
    {
        foreach (var peer in online)
            if (peer.IsInGame)
                peer.Client.World.SendSoundCue(SoundCue.ShieldBlock, player.PositionX, player.PositionY, player.PositionZ);

        if (origin is not { DisablesShield: true }) return;
        var shield = player.Shield;
        shield.DisableUntil(tick + DisableTicks);
        shield.EndTransitionAt(0);
        player.Client.Entity.SendShieldDisabled(DisableTicks);
        SetFlags(player, false, false, online);
    }

    /// <summary>Pushes a player whose melee hit was blocked back from <paramref name="blocker"/>, through the attacker's client.</summary>
    public static void PushBack(Player.Player attacker, Player.Player blocker)
    {
        var dx = attacker.PositionX - blocker.PositionX;
        var dz = attacker.PositionZ - blocker.PositionZ;
        var length = MathF.Sqrt(dx * dx + dz * dz);
        if (length <= 0f) return;
        attacker.Client.Entity.SendKnockback((ulong)attacker.RuntimeId, dx / length * KnockbackForce, KnockbackForce, dz / length * KnockbackForce);
    }

    /// <summary>Falcon's <c>_shouldRaiseShield</c>: in game, alive, sneaking, not lowered by an attack, and a ready shield.</summary>
    private static bool ShouldRaise(Player.Player player, ulong tick) =>
        player.IsInGame && !player.IsDead && player.IsSneaking && !player.Shield.IsInterruptedAt(tick) && IsReady(player, tick);

    /// <summary>Falcon's <c>_hasShieldReady</c>: not disabled, and a shield in the main hand or the offhand.</summary>
    public static bool IsReady(Player.Player player, ulong tick) =>
        tick >= player.Shield.DisabledUntil && (IsShield(player, player.Inventory.Get(player.SelectedHotbarSlot)) || IsShield(player, player.Inventory.Offhand));

    public static bool IsShield(Player.Player player, InventorySlot stack) =>
        !stack.IsEmpty && stack.Id.IsItem && player.ItemPalette.TryGetName(stack.Id.Value, out var name) && name == ItemName;

    /// <summary>Sets the two flags and tells the player and everyone who sees them, when they changed.</summary>
    private static void SetFlags(Player.Player player, bool blocking, bool transitioning, IReadOnlyList<Player.Player> online)
    {
        if (!player.Shield.SetFlags(blocking, transitioning)) return;
        var rid = (ulong)player.RuntimeId;
        player.Client.Entity.SendBlocking(rid, blocking, transitioning);
        foreach (var peer in online)
        {
            if (!peer.IsInGame || ReferenceEquals(peer, player)) continue;
            peer.Client.Entity.SendBlocking(rid, blocking, transitioning);
        }
    }
}
