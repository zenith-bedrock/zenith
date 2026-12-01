using Zenith.Gameplay.Replication;
using System.Collections.Generic;
using Zenith.Gameplay.Runtime;
using Zenith.Gameplay.Ports;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Survival;

/// <summary>
/// Aplica <see cref="MovementInputState"/> no tick e replica pose / FLAGS / swing aos peers quando dirty (ADR §44 / §53).
/// Void below threshold → death/Respawn handshake (ADR §40); soft-rescue retired.
/// </summary>
[GameSystem("movement")]
sealed class MovementSystem : IGameSystem
{
    /// <summary>Y below FlatMinY - margin triggers death (was soft-rescue before §40 adendo).</summary>
    public const float VoidRescueMargin = 8f;

    private readonly record struct ViolationState(
        int Strikes,
        float AnchorX,
        float AnchorY,
        float AnchorZ,
        bool AnchorOnGround);

    private readonly PlayerManager _players;
    private readonly MovementAllowancePolicy _allowance;
    private readonly Dictionary<long, ViolationState> _violations = new();
    private readonly List<global::Zenith.Player.Player> _dirtyPose = new();
    private readonly List<global::Zenith.Player.Player> _dirtyFlags = new();
    private readonly List<global::Zenith.Player.Player> _swing = new();
    private readonly List<AbsoluteActorPose> _posesForPeer = new();

    public MovementSystem(PlayerManager players, MovementAllowancePolicy? allowance = null)
    {
        _players = players;
        _allowance = allowance ?? MovementAllowancePolicy.Disabled;
    }

    public static float VoidRescueY => Blocks.FlatMinY - VoidRescueMargin;

    public void Tick(GameClock clock, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        if (online.Count == 0)
        {
            _violations.Clear();
            return;
        }
        _dirtyPose.Clear();
        _dirtyFlags.Clear();
        _swing.Clear();

        foreach (var player in online)
        {
            // A disconnected player can still be present in this tick's snapshot. Its last
            // AuthInput must not move, kill, or otherwise mutate authoritative state.
            if (!player.IsInGame)
            {
                _violations.Remove(player.RuntimeId);
                player.CompleteTeleport();
                _ = player.Intents.TryConsumeMovementInput(out _);
                _ = player.Intents.TryConsumeRespawn();
                continue;
            }

            if (player.IsDead)
            {
                _violations.Remove(player.RuntimeId);
                // Process the input tick while on the death screen without applying pose.
                if (player.Intents.TryConsumeMovementInput(out var deadInput))
                    player.RecordProcessedInputTick(deadInput.InputTick);
                if (player.Intents.TryConsumeRespawn())
                {
                    ApplyRespawn(player, online);
                    if (IsPoseDirty(player))
                        _dirtyPose.Add(player);
                    if (IsFlagsDirty(player))
                        _dirtyFlags.Add(player);
                }
                continue;
            }

            if (player.RidingEntityId is not null)
            {
                _violations.Remove(player.RuntimeId);
                // Phase XX narrow vehicle-control path: while mounted, position is driven by the
                // vehicle's own system (currently MinecartSystem), not by client-reported AuthInput
                // — the client's local position while camera-locked to a vehicle is not
                // authoritative. Pitch/Yaw are still applied, though (ADR §136): the rider keeps
                // looking around freely while riding (Bedrock does not lock the camera), and
                // ApplyRiderSteering reads Yaw every tick to steer — discarding it here would freeze
                // steering at whatever direction the player faced at the moment of mounting, and
                // would also feed a stale Yaw into MinecartSystem's dismount teleport (found via a
                // live-client bug report: exiting a vehicle left the player unable to act).
                if (player.Intents.TryConsumeMovementInput(out var ridingInput))
                {
                    player.RecordProcessedInputTick(ridingInput.InputTick);
                    player.Pitch = ridingInput.Pitch;
                    player.Yaw = ridingInput.Yaw;
                    player.HeadYaw = ridingInput.Yaw;
                    player.RiderForward = ridingInput.Forward; // a minecart's rider nudges it forward (ADR §405)
                }
                continue;
            }

            if (!player.Intents.TryConsumeMovementInput(out var input)) continue;

            if (player.AwaitingTeleport)
            {
                if (!input.HandledTeleport) continue;
                player.CompleteTeleport();
                _violations.Remove(player.RuntimeId);
            }

            var prevInputTick = player.LastProcessedInputTick;
            player.RecordProcessedInputTick(input.InputTick);

            var wasOnGround = player.IsOnGround;
            var (fromX, fromY, fromZ) = (player.PositionX, player.PositionY, player.PositionZ);

            if (_allowance.Enabled && player.GameMode != GameMode.Creative)
            {
                var dx = input.X - fromX;
                var dz = input.Z - fromZ;
                var step = MathF.Sqrt(dx * dx + dz * dz);
                var nonFinite = !float.IsFinite(input.X) || !float.IsFinite(input.Y) || !float.IsFinite(input.Z);
                var allowed = nonFinite
                    ? 0f
                    : MovementAllowance.MaxHorizontalStep(
                        player, in input, prevInputTick, clock.CurrentTick, _allowance.ToleranceMultiplier);

                if (nonFinite || step > allowed)
                {
                    var threshold = Math.Max(1, _allowance.StrikesBeforeCorrection);
                    var existing = _violations.TryGetValue(player.RuntimeId, out var v) && v.Strikes > 0
                        ? v with { Strikes = v.Strikes + 1 }
                        : new ViolationState(1, fromX, fromY, fromZ, wasOnGround);

                    if (nonFinite || existing.Strikes >= threshold)
                    {
                        _violations.Remove(player.RuntimeId);
                        player.World.Logger?.Warning(
                            $"movement allowance exceeded (strike {existing.Strikes}/{threshold}, correcting): " +
                            $"player='{player.Username}' step={step:F3} allowed={allowed:F3}");

                        player.PositionX = existing.AnchorX;
                        player.PositionY = existing.AnchorY;
                        player.PositionZ = existing.AnchorZ;
                        player.IsOnGround = existing.AnchorOnGround;
                        player.FallPeakY = existing.AnchorY;
                        if (float.IsFinite(input.Pitch) && float.IsFinite(input.Yaw))
                        {
                            player.Pitch = input.Pitch;
                            player.Yaw = input.Yaw;
                            player.HeadYaw = input.Yaw;
                        }

                        player.BeginTeleport();
                        player.Client.Entity.SendMovePlayerTeleport(
                            entityRuntimeId: (ulong)player.RuntimeId,
                            x: player.PositionX,
                            y: player.PositionY,
                            z: player.PositionZ,
                            pitch: player.Pitch,
                            yaw: player.Yaw,
                            headYaw: player.HeadYaw,
                            tick: input.InputTick,
                            onGround: existing.AnchorOnGround);

                        if (IsPoseDirty(player))
                            _dirtyPose.Add(player);
                        if (IsFlagsDirty(player))
                            _dirtyFlags.Add(player);
                        continue;
                    }

                    _violations[player.RuntimeId] = existing;
                    player.World.Logger?.Warning(
                        $"movement allowance exceeded (strike {existing.Strikes}/{threshold}): " +
                        $"player='{player.Username}' step={step:F3} allowed={allowed:F3}");
                }
                else if (_violations.TryGetValue(player.RuntimeId, out var v))
                {
                    if (v.Strikes <= 1)
                        _violations.Remove(player.RuntimeId);
                    else
                        _violations[player.RuntimeId] = v with { Strikes = v.Strikes - 1 };
                }
            }
            else
            {
                _violations.Remove(player.RuntimeId);
            }

            player.PositionX = input.X;
            player.PositionY = input.Y;
            player.PositionZ = input.Z;
            player.Pitch = input.Pitch;
            player.Yaw = input.Yaw;
            player.HeadYaw = input.Yaw;
            player.IsOnGround = input.OnGround;

            ApplyPoseModes(player, in input);
            player.IsSwimming = SubmersionProbe.IsSwimming(player);
            AccrueMovementExhaustion(player, fromX, fromY, fromZ, wasOnGround);

            if (input.MissedSwing)
                _swing.Add(player);

            ApplyFallDamage(player, wasOnGround, online, clock.CurrentTick);

            if (!player.IsDead && player.PositionY < VoidRescueY)
                BeginVoidDeath(player, online, clock.CurrentTick);

            if (IsPoseDirty(player))
                _dirtyPose.Add(player);
            if (IsFlagsDirty(player))
                _dirtyFlags.Add(player);
        }

        if (_dirtyPose.Count == 0 && _dirtyFlags.Count == 0 && _swing.Count == 0)
            return;

        foreach (var peer in online)
        {
            if (!peer.IsInGame) continue;

            if (_dirtyPose.Count > 0)
            {
                _posesForPeer.Clear();
                foreach (var mover in _dirtyPose)
                {
                    if (ReferenceEquals(mover, peer)) continue;
                    _posesForPeer.Add(new AbsoluteActorPose
                    {
                        ActorRuntimeId = (ulong)mover.RuntimeId,
                        X = mover.PositionX,
                        Y = mover.PositionY,
                        Z = mover.PositionZ,
                        Pitch = mover.Pitch,
                        Yaw = mover.Yaw,
                        HeadYaw = mover.HeadYaw,
                        OnGround = mover.IsOnGround
                    });
                }

                peer.Client.Entity.SendMoveAbsolutes(_posesForPeer);
            }

            foreach (var mover in _dirtyFlags)
            {
                if (ReferenceEquals(mover, peer)) continue;
                peer.Client.Entity.SendActorFlags(
                    (ulong)mover.RuntimeId,
                    mover.IsSneaking,
                    mover.IsSprinting, mover.FoodUse.HasValue, mover.IsSwimming, mover.BurnTicks > 0);
            }

            foreach (var mover in _swing)
            {
                if (ReferenceEquals(mover, peer)) continue;
                peer.Client.Entity.SendAnimateSwingArm((ulong)mover.RuntimeId, ArmSwing.Attack);
            }
        }

        foreach (var mover in _dirtyPose)
            RememberReplicatedPose(mover);
        foreach (var mover in _dirtyFlags)
            RememberReplicatedFlags(mover);
    }

    /// <summary>A step longer than this is a teleport or a correction, not walking: it costs nothing.</summary>
    private const float MaxWalkedStep = 5f;

    /// <summary>
    /// Hunger paid for the step just taken (survival only): sprinting by the metre, swimming by the metre, and a jump when the
    /// feet leave the ground rising (the input carries no jump bit, so a rise from the ground is the jump).
    /// </summary>
    private static void AccrueMovementExhaustion(global::Zenith.Player.Player player, float fromX, float fromY, float fromZ, bool wasOnGround)
    {
        var dx = player.PositionX - fromX;
        var dz = player.PositionZ - fromZ;
        var metres = MathF.Sqrt(dx * dx + dz * dz);
        if (metres < MaxWalkedStep)
        {
            if (player.IsSwimming) HungerSystem.Exhaust(player, metres * HungerSystem.SwimExhaustionPerMetre);
            else if (player.IsSprinting) HungerSystem.Exhaust(player, metres * HungerSystem.SprintExhaustionPerMetre);
        }

        if (wasOnGround && !player.IsOnGround && player.PositionY - fromY > 0.1f && player.PositionY - fromY < 1f)
            HungerSystem.Exhaust(player, player.IsSprinting ? HungerSystem.SprintJumpExhaustion : HungerSystem.JumpExhaustion);
    }

    /// <summary>Continuous sneak + sprint edges; mutual exclusion (§53 / Dragonfly).</summary>
    private static void ApplyPoseModes(global::Zenith.Player.Player player, in MovementInputState input)
    {
        var sneak = input.Sneaking;
        var sprint = player.IsSprinting;

        if (input.SprintStart)
            sprint = true;
        if (input.SprintStop)
            sprint = false;

        if (sneak)
            sprint = false;
        else if (sprint)
            sneak = false;

        player.IsSneaking = sneak;
        player.IsSprinting = sprint;
    }

    private static bool IsPoseDirty(global::Zenith.Player.Player player) =>
        player.PositionX != player.Replicated.X ||
        player.PositionY != player.Replicated.Y ||
        player.PositionZ != player.Replicated.Z ||
        player.Pitch != player.Replicated.Pitch ||
        player.Yaw != player.Replicated.Yaw ||
        player.HeadYaw != player.Replicated.HeadYaw ||
        player.IsOnGround != player.Replicated.OnGround;

    private static bool IsFlagsDirty(global::Zenith.Player.Player player) =>
        player.IsSneaking != player.Replicated.Sneaking ||
        player.IsSprinting != player.Replicated.Sprinting ||
        player.IsSwimming != player.Replicated.Swimming;

    private static void RememberReplicatedPose(global::Zenith.Player.Player player)
    {
        player.Replicated.X = player.PositionX;
        player.Replicated.Y = player.PositionY;
        player.Replicated.Z = player.PositionZ;
        player.Replicated.Pitch = player.Pitch;
        player.Replicated.Yaw = player.Yaw;
        player.Replicated.HeadYaw = player.HeadYaw;
        player.Replicated.OnGround = player.IsOnGround;
    }

    private static void RememberReplicatedFlags(global::Zenith.Player.Player player)
    {
        player.Replicated.Sneaking = player.IsSneaking;
        player.Replicated.Sprinting = player.IsSprinting;
        player.Replicated.Swimming = player.IsSwimming;
    }

    /// <summary>Void fall → death screen + Survival death loot (ADR §73). Creative keeps inventory.</summary>
    private void BeginVoidDeath(
        global::Zenith.Player.Player player,
        IReadOnlyList<global::Zenith.Player.Player> online,
        ulong currentTick) =>
        ApplyDamage(player, online, DamageSource.Void, player.MaxHealth, currentTick);

    /// <summary>
    /// The gameplay owner applies health, then owns the single fatal transition if necessary.
    /// Survival death loot is all-or-nothing: when the floor cannot accept the complete plan,
    /// the player still dies but keeps every source slot for the respawn inventory resync.
    /// </summary>
    private void ApplyDamage(
        global::Zenith.Player.Player player,
        IReadOnlyList<global::Zenith.Player.Player> online,
        DamageSource source,
        float amount,
        ulong currentTick) =>
        PlayerDamage.ApplyCore(player, _players, source, amount, currentTick).Conclude(online);

    /// <summary>
    /// Landing after a fall &gt; <see cref="SafeFallDistance"/> deals 1 damage per started block beyond
    /// that (ceil, as vanilla and PocketMine) (vanilla-parity, ADR §96). Creative is immune — matches vanilla's creative fall
    /// immunity and Zenith's existing Creative-keeps-inventory convention on death.
    /// </summary>
    private const float SafeFallDistance = FallDamage.SafeDistance;

    private void ApplyFallDamage(
        global::Zenith.Player.Player player,
        bool wasOnGround,
        IReadOnlyList<global::Zenith.Player.Player> online,
        ulong currentTick)
    {
        // Falling into a liquid or powder snow, or gliding under Slow Falling, ends the fall.
        if (SubmersionProbe.AtFeet(player) != FluidType.None ||
            SubmersionProbe.InPowderSnow(player) ||
            player.Effects.Active.ContainsKey(EffectType.SlowFalling))
        {
            player.FallPeakY = player.PositionY;
            return;
        }

        if (!wasOnGround && player.IsOnGround)
        {
            var fallDistance = player.FallPeakY - player.PositionY;
            player.FallPeakY = player.PositionY;

            if (fallDistance > 1f)
            {
                var bx = (int)MathF.Floor(player.PositionX);
                var by = (int)MathF.Floor(player.PositionY - 0.2f);
                var bz = (int)MathF.Floor(player.PositionZ);
                if (Blocks.IsFarmland(player.World.GetBlock(bx, by, bz)))
                    _ = player.Intents.SubmitBlockEdit(BlockEditIntent.Trample(bx, by, bz));
            }

            if (fallDistance <= SafeFallDistance || player.GameMode == GameMode.Creative ||
                !player.Level.Rules.FallDamage)
                return;

            // Jump Boost and the block landed on soften the fall (ADR §217).
            var landing = player.World.GetBlock(
                (int)MathF.Floor(player.PositionX), (int)MathF.Floor(player.PositionY - 0.2f), (int)MathF.Floor(player.PositionZ));
            var damage = FallDamage.Of(fallDistance, player.Effects.LevelOf(EffectType.JumpBoost),
                Blocks.TryGetName(landing, out var landingName) ? landingName : null);
            if (damage <= 0) return;

            ApplyDamage(player, online, DamageSource.Fall, damage, currentTick);
            return;
        }

        if (player.IsOnGround)
            player.FallPeakY = player.PositionY;
        else if (player.PositionY > player.FallPeakY)
            player.FallPeakY = player.PositionY;
    }

    private static void ApplyRespawn(
        global::Zenith.Player.Player player,
        IReadOnlyList<global::Zenith.Player.Player> online)
    {
        // The world spawn's centre (ADR §219); beds and respawn anchors do not exist yet. It is the overworld's: a player who died in
        // another dimension is moved back with ChangeDimension, respawn set, and the move is pinned when its client is done (ADR §303).
        var overworld = player.Level.Overworld;
        var crosses = !player.IsIn(overworld);
        player.Pitch = 0f;
        player.CompleteRespawn();
        if (crosses)
        {
            var (sx, sy, sz) = overworld.SpawnFeet;
            Zenith.Gameplay.WorldInteraction.Portals.DimensionTravel.Begin(player, overworld, sx, sy, sz, online, respawn: true);
        }
        else
        {
            (player.PositionX, player.PositionY, player.PositionZ) = overworld.SpawnFeet;
            player.BeginTeleport();
        }

        var entity = player.Client.Entity;
        var rid = (ulong)player.RuntimeId;
        var eyeX = player.PositionX;
        var eyeY = player.PositionY + Blocks.PlayerEyeHeight;
        var eyeZ = player.PositionZ;

        entity.SendPlayerAttributes(player);
        entity.SendFreezingEffect(rid, 0f);
        PlayerVisibility.RelayHealth(player, online);
        if (!crosses)
            entity.SendMovePlayerTeleport(
                entityRuntimeId: rid,
                x: player.PositionX,
                y: player.PositionY,
                z: player.PositionZ,
                pitch: player.Pitch,
                yaw: player.Yaw,
                headYaw: player.HeadYaw);
        entity.SendRespawnReady(eyeX, eyeY, eyeZ, rid);

        // Client clears bag UI on death — resync like join (SpawnResponse).
        player.Client.Inventory.SendInventoryContent(player.Inventory);
        player.Client.Inventory.SendUiInventoryContent(player);
        player.Client.Inventory.SendArmorContent(player.Inventory);
        player.Client.Inventory.SendOffhandContent(player.Inventory);
    }
}
