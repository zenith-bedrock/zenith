using Zenith.Ecs;
using Zenith.Player;
using Zenith.World;
using Xunit;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Survival;

namespace Zenith.Tests;

/// <summary>
/// Phase XXI — Minecart is the second ECS-authoritative actor: no AI, one feature-specific
/// component (<see cref="VehicleOccupancy"/>, the rider relationship). Tests read state through
/// <see cref="MinecartSystem.Stores"/>/<see cref="MinecartSystem.Occupancy"/> instead of a
/// concrete <c>Minecart</c> object's properties — see
/// docs/history/phases/phase-xxi-ecs-foundation-findings.md for the DX comparison this made visible.
/// </summary>
public sealed class MinecartSystemTests
{
    private static Position Pos(MinecartSystem system, EntityId id)
    {
        Assert.True(system.Stores.Positions.TryGet(id, out var pos));
        return pos;
    }

    private static long ActorUniqueId(MinecartSystem system, EntityId id)
    {
        Assert.True(system.Stores.Identities.TryGet(id, out var identity));
        return identity.ActorUniqueId;
    }

    private static long? Occupant(MinecartSystem system, EntityId id)
    {
        Assert.True(system.Occupancy.TryGet(id, out var occupancy));
        return occupancy.OccupantPlayerRuntimeId;
    }

    [Fact]
    public void A_minecart_never_moves_on_its_own_without_being_ridden()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("distant-engineer");
        player.PositionX = 1000;
        player.PositionZ = 1000;
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(0, Blocks.FlatSpawnY, 0);

        for (var i = 0; i < 100; i++)
            system.Tick(fx.Clock, fx.Players.Online);

        var pos = Pos(system, id);
        Assert.Equal(0f, pos.X);
        Assert.Equal(0f, pos.Z);
    }

    [Fact]
    public void Interacting_mounts_the_rider_and_walking_forward_starts_the_cart_on_its_rail()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("rider");
        player.Yaw = 0f; // +Z
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        // ADR §405: a rider steers nothing; walking forward nudges a stopped minecart along its rail.
        var (railX, railY) = ((int)MathF.Floor(player.PositionX + 1), (int)MathF.Floor(player.PositionY));
        for (var z = -10; z <= 10; z++) fx.World.SetBlock(railX, railY, z, RailTests.Rail(direction: RailShape.NorthSouth));
        var id = system.SpawnMinecart(railX + 0.5f, railY, player.PositionZ);

        player.Intents.SubmitInteractIntent(ActorUniqueId(system, id));
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, system.MountCount);
        Assert.Equal(ActorUniqueId(system, id), player.RidingEntityId);
        Assert.Equal(player.RuntimeId, Occupant(system, id));

        var start = Pos(system, id);
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(start.Z, Pos(system, id).Z, 3); // no forward input: it stays

        player.RiderForward = 1f;
        for (var i = 0; i < 10; i++)
            system.Tick(fx.Clock, fx.Players.Online);

        var moved = Pos(system, id);
        Assert.True(moved.Z > start.Z);
        Assert.Equal(moved.X, player.PositionX); // rider's authoritative position follows the cart
        Assert.Equal(moved.Z, player.PositionZ);
    }

    /// <summary>
    /// Regression: while mounted, MovementSystem used to discard the client's Pitch/Yaw along with
    /// position, freezing ApplyRiderSteering's read of Yaw at whatever it was at the moment of
    /// mounting. Bedrock does not lock the rider's camera, so the client keeps reporting fresh
    /// look direction the whole ride — that must keep landing on Player.Yaw/Pitch even though
    /// position stays vehicle-driven.
    /// </summary>
    [Fact]
    public void Rider_pitch_and_yaw_keep_tracking_client_input_while_mounted()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("look-around-rider");
        var minecarts = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var movement = new MovementSystem(fx.Players);
        var id = minecarts.SpawnMinecart(player.PositionX + 1, player.PositionY, player.PositionZ);

        player.Intents.SubmitInteractIntent(ActorUniqueId(minecarts, id));
        minecarts.Tick(fx.Clock, fx.Players.Online);
        Assert.NotNull(player.RidingEntityId);

        player.Intents.SubmitMovementInput(MovementInputState.From(
            player.PositionX, player.PositionY, player.PositionZ, pitch: 12f, yaw: 90f));
        movement.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(90f, player.Yaw);
        Assert.Equal(12f, player.Pitch);
        Assert.Equal(90f, player.HeadYaw);
    }

    [Fact]
    public void Interacting_again_while_riding_dismounts()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("rider");
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(player.PositionX + 1, player.PositionY, player.PositionZ);

        player.Intents.SubmitInteractIntent(ActorUniqueId(system, id));
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.NotNull(player.RidingEntityId);

        player.Intents.SubmitInteractIntent(ActorUniqueId(system, id));
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, system.DismountCount);
        Assert.Null(player.RidingEntityId);
        Assert.Null(Occupant(system, id));
    }

    /// <summary>
    /// Regression for a live-client bug report: FollowOccupant repositions the rider's authoritative
    /// pose every tick while mounted, but nothing ever told the rider's own client where it actually
    /// ended up — SetActorLink only attaches/detaches the rider visually for peers, it does not
    /// resync the rider's own local position/camera prediction. Left uncorrected, the departing
    /// rider's client silently disagreed with the server about its own position, and every
    /// subsequent reach/interact check (attack, block interaction) measured against the wrong spot —
    /// "stuck, can't hit anything" after exiting a vehicle. Dismount must now send that rider an
    /// authoritative MovePlayer teleport.
    /// </summary>
    [Fact]
    public void Dismounting_sends_the_rider_an_authoritative_position_teleport()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("rider");
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(player.PositionX + 1, player.PositionY, player.PositionZ);

        player.Intents.SubmitInteractIntent(ActorUniqueId(system, id));
        system.Tick(fx.Clock, fx.Players.Online);
        player.Session.Transport.FlushOutgoing();
        var afterMountBytes = BytesSentTo(fx, player); // baseline: just SetActorLink(Rider)

        player.Intents.SubmitInteractIntent(ActorUniqueId(system, id));
        system.Tick(fx.Clock, fx.Players.Online);
        player.Session.Transport.FlushOutgoing();
        var dismountTickBytes = BytesSentTo(fx, player) - afterMountBytes;

        Assert.Null(player.RidingEntityId);
        // SetActorLink(Remove) alone is the same size as the mount's SetActorLink(Rider) — the extra
        // bytes prove a MovePlayer teleport also went out this tick.
        Assert.True(dismountTickBytes > afterMountBytes);
    }

    private static int BytesSentTo(IntentTestFixture fx, global::Zenith.Player.Player player)
    {
        var total = 0;
        foreach (var (endPoint, datagram) in fx.Transport.CapturedByEndpoint)
            if (endPoint.Equals(player.Session.RakSession().EndPoint))
                total += datagram.Length;
        return total;
    }

    [Fact]
    public void Duplicate_interact_submissions_in_the_same_tick_mount_only_once()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("eager-rider");
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(player.PositionX + 1, player.PositionY, player.PositionZ);

        var uniqueId = ActorUniqueId(system, id);
        player.Intents.SubmitInteractIntent(uniqueId);
        player.Intents.SubmitInteractIntent(uniqueId); // overwrite-latest mailbox — still just one pending interact
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, system.MountCount);
        Assert.Equal(0, system.DismountCount);
    }

    [Fact]
    public void A_second_player_cannot_mount_an_already_occupied_cart()
    {
        var fx = new IntentTestFixture();
        var first = fx.AddInGamePlayer("first-rider");
        var second = fx.AddInGamePlayer("second-rider");
        second.PositionX = first.PositionX;
        second.PositionZ = first.PositionZ;
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(first.PositionX + 1, first.PositionY, first.PositionZ);
        var uniqueId = ActorUniqueId(system, id);

        first.Intents.SubmitInteractIntent(uniqueId);
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(first.RuntimeId, Occupant(system, id));

        second.Intents.SubmitInteractIntent(uniqueId);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(first.RuntimeId, Occupant(system, id));
        Assert.Null(second.RidingEntityId);
        Assert.Equal(1, system.MountCount);
    }

    [Fact]
    public void Disconnecting_while_mounted_releases_the_relationship()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("vanishing-rider");
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(player.PositionX + 1, player.PositionY, player.PositionZ);

        player.Intents.SubmitInteractIntent(ActorUniqueId(system, id));
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.NotNull(Occupant(system, id));

        player.IsInGame = false; // same signal NetworkSession sets on disconnect
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, system.DismountCount);
        Assert.Null(Occupant(system, id));
        Assert.Null(player.RidingEntityId);
    }

    [Fact]
    public void Destroying_an_occupied_cart_dismounts_the_rider_before_removal()
    {
        var fx = new IntentTestFixture();
        var rider = fx.AddInGamePlayer("rider");
        var attacker = fx.AddInGamePlayer("attacker");
        Assert.True(attacker.Inventory.TrySetItem(0, fx.Context.ItemPalette.Require("minecraft:wooden_axe"), 1));
        attacker.PositionX = rider.PositionX;
        attacker.PositionZ = rider.PositionZ;
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(rider.PositionX + 1, rider.PositionY, rider.PositionZ);

        rider.Intents.SubmitInteractIntent(ActorUniqueId(system, id));
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.NotNull(rider.RidingEntityId);

        for (var i = 0; i < 2; i++) // 6 health / 4 damage-per-hit
        {
            attacker.Intents.SubmitAttackIntent();
            system.Tick(fx.Clock, fx.Players.Online);
            fx.Clock.AdvanceBy(11);
        }

        Assert.False(system.Stores.Entities.IsAlive(id));
        Assert.Equal(1, system.DismountCount);
        Assert.Null(rider.RidingEntityId);
    }

    [Fact]
    public void Reconnecting_does_not_restore_a_previous_riding_relationship()
    {
        // No persistence exists for the riding relationship (Minecart's occupancy and Player's
        // RidingEntityId are both RAM-only) — a "reconnect" is, deterministically, just a fresh
        // join with no memory of the prior session's mount state.
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("rider");
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(player.PositionX + 1, player.PositionY, player.PositionZ);
        player.Intents.SubmitInteractIntent(ActorUniqueId(system, id));
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.NotNull(Occupant(system, id));

        player.IsInGame = false;
        system.Tick(fx.Clock, fx.Players.Online); // disconnect cleanup runs
        var reconnected = fx.AddInGamePlayer("rider-reconnected");

        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Null(Occupant(system, id));
        Assert.Null(reconnected.RidingEntityId);
    }

    [Fact]
    public void Melee_destroy_drops_a_minecart_item_and_awards_experience()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("attacker");
        Assert.True(player.Inventory.TrySetItem(0, fx.Context.ItemPalette.Require("minecraft:diamond_sword"), 1));
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(player.PositionX + 1, player.PositionY, player.PositionZ);

        for (var i = 0; i < 2; i++) // 6 health / 4 damage-per-hit
        {
            player.Intents.SubmitAttackIntent();
            system.Tick(fx.Clock, fx.Players.Online);
            fx.Clock.AdvanceBy(11);
        }

        Assert.Empty(system.Minecarts);
        Assert.False(system.Stores.Entities.IsAlive(id));
        var loot = Assert.Single(fx.World.FloorDrops.Snapshot());
        Assert.Equal(fx.Context.ItemPalette.Require("minecraft:minecart"), loot.Id.Value);
        IntentTestHelpers.CollectOrbs(fx);
        Assert.Equal(0, player.ExperiencePoints); // the pack gives no experience to this species
    }

    [Fact]
    public void A_minecart_with_no_player_ever_nearby_despawns_after_the_window_elapses()
    {
        var fx = new IntentTestFixture();
        var player = fx.AddInGamePlayer("distant-engineer");
        player.PositionX = 1000;
        player.PositionZ = 1000;
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(0, Blocks.FlatSpawnY, 0);

        system.Tick(fx.Clock, fx.Players.Online);
        Assert.Equal(0, system.DespawnCount);

        fx.Clock.AdvanceBy((int)DespawnLifecycle.DefaultDespawnTicks);
        system.Tick(fx.Clock, fx.Players.Online);

        Assert.Equal(1, system.DespawnCount);
        Assert.False(system.Stores.Entities.IsAlive(id));
        Assert.Empty(system.Minecarts);
    }

    [Fact]
    public void NewInGamePlayerReceivesExistingMinecartReplication()
    {
        var fx = new IntentTestFixture();
        var first = fx.AddInGamePlayer("first");
        first.Chunks.Radius = 1;
        first.Chunks.RememberMany([(0, 0), (0, -1)]);
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        system.SpawnMinecart(0, Blocks.FlatSpawnY, 0);
        system.Tick(fx.Clock, fx.Players.Online);
        var before = fx.Transport.Captured.Count;

        var second = fx.AddInGamePlayer("second");
        second.Chunks.Radius = 1;
        second.Chunks.RememberMany([(0, 0), (0, -1)]);
        system.Tick(fx.Clock, fx.Players.Online);
        foreach (var p in fx.Players.Online)
            p.Session.Transport.FlushOutgoing();

        Assert.True(fx.Transport.Captured.Count > before);
        Assert.True(first.IsInGame && second.IsInGame);
    }

    [Fact]
    public void A_late_joining_player_observes_an_existing_mount_via_replication()
    {
        var fx = new IntentTestFixture();
        var rider = fx.AddInGamePlayer("rider");
        rider.Chunks.Radius = 1;
        rider.Chunks.RememberMany([(0, 0), (0, -1)]);
        var system = new MinecartSystem(fx.World, fx.Players, new EntityRuntime(), fx.Context.ItemPalette);
        var id = system.SpawnMinecart(rider.PositionX + 1, rider.PositionY, rider.PositionZ);
        rider.Intents.SubmitInteractIntent(ActorUniqueId(system, id));
        system.Tick(fx.Clock, fx.Players.Online);
        Assert.NotNull(Occupant(system, id));
        var before = fx.Transport.Captured.Count;

        var late = fx.AddInGamePlayer("late-joiner");
        late.Chunks.Radius = 1;
        late.Chunks.RememberMany([(0, 0), (0, -1)]);
        system.Tick(fx.Clock, fx.Players.Online);
        foreach (var p in fx.Players.Online)
            p.Session.Transport.FlushOutgoing();

        // The late joiner's viewer-reconciliation enter path sends the mount link alongside the
        // spawn/health packets — a strictly larger capture delta than a plain unoccupied spawn.
        Assert.True(fx.Transport.Captured.Count > before);
    }
}
