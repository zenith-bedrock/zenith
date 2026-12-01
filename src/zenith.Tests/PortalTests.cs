using Xunit;
using Zenith.Binary;
using Zenith.Gameplay.WorldInteraction.Portals;
using Zenith.Packets;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §303: portals carry players between dimensions, and the client is moved with ChangeDimension.</summary>
public sealed class PortalTests
{
    private const int Base = Blocks.FlatSpawnY; // the frame stands on the flat ground

    private sealed record Rig(IntentTestFixture Fx, World.World Nether, World.World End);

    private static Rig Build()
    {
        var fx = new IntentTestFixture();
        var nether = new World.World(new InMemoryChunkStorage(), terrain: new NetherTerrainProvider(11), level: fx.World.Level,
            dimensionId: Dimension.NetherWireId);
        var end = new World.World(new InMemoryChunkStorage(), terrain: new EndTerrainProvider(11), level: fx.World.Level,
            dimensionId: Dimension.EndWireId);
        return new Rig(fx, nether, end);
    }

    /// <summary>A 4×5 obsidian frame without corners, along x from x 2 to 5, at z 3: the inside is x 3..4, y Base+1..Base+3.</summary>
    private static void BuildFrame(World.World world, int baseY)
    {
        foreach (var x in new[] { 3, 4 })
        {
            world.SetBlock(x, baseY, 3, Blocks.Obsidian);
            world.SetBlock(x, baseY + 4, 3, Blocks.Obsidian);
        }

        for (var y = baseY + 1; y <= baseY + 3; y++)
        {
            world.SetBlock(2, y, 3, Blocks.Obsidian);
            world.SetBlock(5, y, 3, Blocks.Obsidian);
        }
    }

    [Fact]
    public void ChangeDimension_is_the_dimension_the_feet_the_respawn_flag_and_no_loading_screen()
    {
        var bytes = new ChangeDimensionPacket { Dimension = 1, PositionX = 2.5f, PositionY = 40f, PositionZ = -3.5f }.Encode().ToArray();

        var stream = new BinaryStream(bytes);
        Assert.Equal(0x3d, stream.ReadUnsignedVarInt());
        Assert.Equal(1, stream.ReadVarInt());
        Assert.Equal(2.5f, stream.ReadFloat(BinaryStream.Endianess.Little));
        Assert.Equal(40f, stream.ReadFloat(BinaryStream.Endianess.Little));
        Assert.Equal(-3.5f, stream.ReadFloat(BinaryStream.Endianess.Little));
        Assert.False(stream.ReadBool());
        Assert.False(stream.ReadBool()); // no loading screen id
        Assert.Equal(1 + 1 + 12 + 1 + 1, bytes.Length);

        var again = new BinaryStream(new ChangeDimensionPacket { Dimension = 2, Respawn = true, LoadingScreenId = 7 }.Encode().ToArray());
        _ = again.ReadUnsignedVarInt();
        var decoded = new ChangeDimensionPacket();
        decoded.Decode(ref again);
        Assert.Equal(2, decoded.Dimension);
        Assert.True(decoded.Respawn);
        Assert.Equal(7u, decoded.LoadingScreenId);
    }

    [Fact]
    public void A_fire_inside_a_frame_fills_it_with_portal_blocks_along_its_axis()
    {
        var rig = Build();
        BuildFrame(rig.Fx.World, Base);

        var cells = NetherPortals.TryLight(rig.Fx.World, 3, Base + 1, 3);

        Assert.Equal(6, cells.Count);
        Assert.All(cells, c => Assert.Equal(PortalAxis.X, Blocks.PortalAxisOf(c.Block)));
        Assert.Equal(new[] { 3, 4 }, cells.Select(c => c.X).Distinct().Order());
        Assert.Equal(new[] { Base + 1, Base + 2, Base + 3 }, cells.Select(c => c.Y).Distinct().Order());
    }

    [Fact]
    public void An_open_frame_lights_nothing_and_the_end_lights_nothing()
    {
        var rig = Build();
        BuildFrame(rig.Fx.World, Base);
        rig.Fx.World.SetBlock(5, Base + 2, 3, Blocks.Air);
        Assert.Empty(NetherPortals.TryLight(rig.Fx.World, 3, Base + 1, 3));

        BuildFrame(rig.End, 120);
        Assert.Empty(NetherPortals.TryLight(rig.End, 3, 121, 3));
    }

    [Fact]
    public void A_portal_block_needs_its_frame()
    {
        var rig = Build();
        BuildFrame(rig.Fx.World, Base);
        foreach (var (x, y, z, block) in NetherPortals.TryLight(rig.Fx.World, 3, Base + 1, 3)) rig.Fx.World.SetBlock(x, y, z, block);
        var portal = rig.Fx.World.GetBlock(3, Base + 1, 3);

        Assert.True(NetherPortals.CanSurvive(rig.Fx.World, 3, Base + 1, 3, portal));
        rig.Fx.World.SetBlock(2, Base + 1, 3, Blocks.Air);
        Assert.False(NetherPortals.CanSurvive(rig.Fx.World, 3, Base + 1, 3, portal));
    }

    [Fact]
    public void The_crossing_scales_by_eight_and_truncates_toward_zero()
    {
        Assert.Equal((-2, 1), NetherPortals.ScaledTarget(-17, 9, toNether: true));
        Assert.Equal((24, -40), NetherPortals.ScaledTarget(3, -5, toNether: false));
    }

    [Fact]
    public async Task Standing_in_a_portal_carries_a_player_to_the_nether_through_ChangeDimension()
    {
        var rig = Build();
        var fx = rig.Fx;
        BuildFrame(fx.World, Base);
        foreach (var (x, y, z, block) in NetherPortals.TryLight(fx.World, 3, Base + 1, 3)) fx.World.SetBlock(x, y, z, block);
        var player = fx.AddInGamePlayer("traveller", GameMode.Creative);
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        (player.PositionX, player.PositionY, player.PositionZ) = (3.5f, Base + 1, 3.5f);
        var portals = new PortalSystem(new Zenith.Gameplay.Policy.EnvironmentChangePolicies());

        portals.Tick(fx.Clock, [player]);
        Assert.True(portals.IsCrossing(player)); // waiting on the Nether's columns, off the loop
        Assert.Same(fx.World, player.World);

        for (var cx = -1; cx <= 1; cx++)
        for (var cz = -1; cz <= 1; cz++)
            _ = await rig.Nether.GetOrCreateColumnAsync(cx, cz);
        portals.Tick(fx.Clock, [player]);

        Assert.Same(rig.Nether, player.World);
        Assert.True(player.AwaitingDimensionChange);
        var change = Assert.Single(client.Of("SendChangeDimension"));
        Assert.Equal(Dimension.NetherWireId, change[0]);
        Assert.False((bool)change[4]!);
        Assert.Equal(Blocks.NetherPortal(PortalAxis.X),
            rig.Nether.GetBlock((int)MathF.Floor(player.PositionX), (int)MathF.Floor(player.PositionY), (int)MathF.Floor(player.PositionZ)));

        player.Intents.SubmitDimensionChangeDone();
        portals.Tick(fx.Clock, [player]);
        Assert.False(player.AwaitingDimensionChange);
        Assert.Equal(1, client.Count("SendMovePlayerTeleport"));
    }

    [Fact]
    public async Task An_end_portal_carries_a_player_to_the_end_platform_and_back_to_the_world_spawn()
    {
        var rig = Build();
        var fx = rig.Fx;
        fx.World.SetBlock(1, Base, 1, Blocks.EndPortal);
        var player = fx.AddInGamePlayer("explorer", GameMode.Creative);
        player.AttachClient(new RecordingClientChannel());
        (player.PositionX, player.PositionY, player.PositionZ) = (1.5f, Base, 1.5f);
        var portals = new PortalSystem(new Zenith.Gameplay.Policy.EnvironmentChangePolicies());

        portals.Tick(fx.Clock, [player]);
        for (var cx = 5; cx <= 7; cx++)
        for (var cz = -1; cz <= 1; cz++)
            _ = await rig.End.GetOrCreateColumnAsync(cx, cz);
        portals.Tick(fx.Clock, [player]);

        Assert.Same(rig.End, player.World);
        Assert.Equal((EndPlatform.X + 0.5f, (float)EndPlatform.Y, EndPlatform.Z + 0.5f), (player.PositionX, player.PositionY, player.PositionZ));
        Assert.Equal(Blocks.Obsidian, rig.End.GetBlock(EndPlatform.X + 2, EndPlatform.Y - 1, EndPlatform.Z - 2));
        Assert.Equal(Blocks.Air, rig.End.GetBlock(EndPlatform.X, EndPlatform.Y + 3, EndPlatform.Z));
    }

    private sealed class NoPortals : Zenith.Gameplay.Policy.IEnvironmentChangePolicy
    {
        public Zenith.Gameplay.Policy.PolicyDecision Evaluate(in Zenith.Gameplay.Policy.EnvironmentChangeProposal proposal) =>
            proposal.Cause == Zenith.Gameplay.Policy.EnvironmentCause.Portal
                ? Zenith.Gameplay.Policy.PolicyDecision.Deny("no portals here")
                : Zenith.Gameplay.Policy.PolicyDecision.Allow;
    }

    [Fact]
    public async Task A_refused_destination_builds_nothing_and_the_player_stays()
    {
        var rig = Build();
        var fx = rig.Fx;
        fx.World.SetBlock(1, Base, 1, Blocks.EndPortal);
        var player = fx.AddInGamePlayer("blocked", GameMode.Creative);
        var client = new RecordingClientChannel();
        player.AttachClient(client);
        (player.PositionX, player.PositionY, player.PositionZ) = (1.5f, Base, 1.5f);
        var policies = new Zenith.Gameplay.Policy.EnvironmentChangePolicies();
        policies.Register(new NoPortals());
        policies.Freeze();
        var portals = new PortalSystem(policies);

        portals.Tick(fx.Clock, [player]);
        for (var cx = 5; cx <= 7; cx++)
        for (var cz = -1; cz <= 1; cz++)
            _ = await rig.End.GetOrCreateColumnAsync(cx, cz);
        portals.Tick(fx.Clock, [player]);

        Assert.Same(fx.World, player.World);
        Assert.False(portals.IsCrossing(player));
        Assert.Equal(0, client.Count("SendChangeDimension"));
        Assert.NotEqual(Blocks.Obsidian, rig.End.GetBlock(EndPlatform.X + 2, EndPlatform.Y - 1, EndPlatform.Z - 2));
    }

    [Fact]
    public void A_portal_waits_eighty_ticks_for_a_survival_player()
    {
        var rig = Build();
        var fx = rig.Fx;
        BuildFrame(fx.World, Base);
        foreach (var (x, y, z, block) in NetherPortals.TryLight(fx.World, 3, Base + 1, 3)) fx.World.SetBlock(x, y, z, block);
        var player = fx.AddInGamePlayer("patient");
        player.AttachClient(new RecordingClientChannel());
        (player.PositionX, player.PositionY, player.PositionZ) = (3.5f, Base + 1, 3.5f);
        var portals = new PortalSystem(new Zenith.Gameplay.Policy.EnvironmentChangePolicies());

        for (var i = 0; i < NetherPortals.DelayTicks - 1; i++) portals.Tick(fx.Clock, [player]);
        Assert.False(portals.IsCrossing(player));
        portals.Tick(fx.Clock, [player]);
        Assert.True(portals.IsCrossing(player));
    }
}
