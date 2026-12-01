using Xunit;
using Zenith.Binary;
using Zenith.Packets;

namespace Zenith.Tests;

/// <summary>
/// The four small join packets must encode to exactly the bodies stock BDS 1.26.63.1 sent (captured in
/// bds-reference/out/join: <c>026_set_difficulty</c> = 01, <c>027_set_commands_enabled</c> = 00,
/// <c>045_player_hotbar</c> = 00 00 01, <c>053_set_health</c> = 28).
/// </summary>
public class JoinSmallPacketsBdsGoldenTests
{
    private static byte[] Body(IEncodable packet, int id)
    {
        var encoded = packet.Encode().ToArray();
        var stream = new BinaryStream(encoded);
        Assert.Equal(id, stream.ReadUnsignedVarInt());
        var body = stream.ReadRemaining().ToArray();
        stream.Dispose();
        return body;
    }

    [Fact]
    public void SetDifficulty_matches_bds() =>
        Assert.Equal(new byte[] { 0x01 }, Body(new SetDifficultyPacket { Difficulty = 1 }, (int)ProtocolInfo.SET_DIFFICULTY_PACKET));

    [Fact]
    public void SetCommandsEnabled_matches_bds() =>
        Assert.Equal(new byte[] { 0x00 }, Body(new SetCommandsEnabledPacket { Enabled = false }, (int)ProtocolInfo.SET_COMMANDS_ENABLED_PACKET));

    [Fact]
    public void PlayerHotbar_matches_bds() =>
        Assert.Equal(new byte[] { 0x00, 0x00, 0x01 },
            Body(new PlayerHotbarPacket { SelectedSlot = 0, WindowId = 0, SelectSlot = true }, (int)ProtocolInfo.PLAYER_HOTBAR_PACKET));

    /// <summary>ADR §209: a player with no spawn point of their own is told so with BDS's INT_MIN sentinel and dimension 3.</summary>
    [Fact]
    public void SetSpawnPosition_without_a_player_spawn_point_matches_bds() =>
        Assert.Equal(StartGameBdsGoldenTests.Fixture("024_set_spawn_position.bin"),
            Body(SetSpawnPositionPacket.NoPlayerSpawnPoint(), (int)ProtocolInfo.SET_SPAWN_POSITION_PACKET));

    /// <summary>ADR §209: BDS sends name tags off and auto-jump on.</summary>
    [Fact]
    public void UpdateAdventureSettings_matches_bds() =>
        Assert.Equal(StartGameBdsGoldenTests.Fixture("028_update_adventure_settings.bin"),
            Body(UpdateAdventureSettingsPacket.CreateLanDefaults(), (int)ProtocolInfo.UPDATE_ADVENTURE_SETTINGS_PACKET));

    /// <summary>
    /// ADR §209: the survival abilities of a member, all 20 marked set and the values 0x3F, for BDS's own unique id
    /// (<c>01 00 00 00 f5 ff ff ff</c>).
    /// </summary>
    [Fact]
    public void UpdateAbilities_for_survival_matches_bds() =>
        Assert.Equal(StartGameBdsGoldenTests.Fixture("029_update_abilities.bin"),
            Body(UpdateAbilitiesPacket.Create(unchecked((long)0xFFFFFFF5_00000001UL), wireGameMode: AbilityBits.WireGameModeSurvival),
                (int)ProtocolInfo.UPDATE_ABILITIES_PACKET));

    /// <summary>ADR §209: every string parameter in BDS's AvailableCommands (capture 047) has type 0x100038, never 0x10003A.</summary>
    [Fact]
    public void Command_string_parameters_use_the_bds_type() =>
        Assert.Equal(0x38u, Zenith.Session.BedrockCommandAdapter.String);

    /// <summary>ADR §212: the spawn status is a big-endian int32, 3.</summary>
    [Fact]
    public void PlayStatus_player_spawn_matches_bds() =>
        Assert.Equal(StartGameBdsGoldenTests.Fixture("054_play_status.bin"),
            Body(new PlayStatusPacket { Status = PlayStatusPacket.PlayerSpawn }, (int)ProtocolInfo.PLAY_STATUS_PACKET));

    /// <summary>
    /// ADR §212: the three Respawn bodies BDS sent (searching twice, then ready). The position is BDS's world, so the test reads it from
    /// the capture and checks that Zenith lays the same values out the same way.
    /// </summary>
    [Theory]
    [InlineData("048_respawn.bin")]
    [InlineData("049_respawn.bin")]
    [InlineData("052_respawn.bin")]
    public void Respawn_matches_bds(string fixture)
    {
        var body = StartGameBdsGoldenTests.Fixture(fixture);
        var packet = new RespawnPacket
        {
            PositionX = BitConverter.ToSingle(body, 0),
            PositionY = BitConverter.ToSingle(body, 4),
            PositionZ = BitConverter.ToSingle(body, 8),
            State = body[12],
            EntityRuntimeId = body[13]
        };
        Assert.True(packet.State <= RespawnPacket.StateClientReadyToSpawn);
        Assert.Equal(body, Body(packet, (int)ProtocolInfo.RESPAWN_PACKET));
    }

    /// <summary>ADR §212: BDS's 39 game rules decode, consume every byte and re-encode to the same bytes.</summary>
    [Fact]
    public void GameRulesChanged_round_trips_the_bds_rules()
    {
        var body = StartGameBdsGoldenTests.Fixture("030_game_rules_changed.bin");
        var packet = StartGameBdsGoldenTests.DecodeBody<GameRulesChangedPacket>(body);
        Assert.Equal(39, packet.Rules.Count);
        Assert.Equal(body, StartGameBdsGoldenTests.EncodeBody(packet));
    }

    [Fact]
    public void SetHealth_matches_bds() =>
        Assert.Equal(new byte[] { 0x28 }, Body(new SetHealthPacket { Health = 20 }, (int)ProtocolInfo.SET_HEALTH_PACKET));

    /// <summary>Both captured clock packets decode and re-encode to the exact captured bytes (the state one and the registry one).</summary>
    [Fact]
    public void SyncWorldClocks_round_trips_both_captured_payloads()
    {
        var captured = Zenith.Reference.JoinStaticData.Named(Zenith.Reference.JoinStaticNames.WorldClocks).ToArray();
        Assert.Equal(2, captured.Length);
        foreach (var entry in captured)
        {
            var stream = new BinaryStream(entry.Body);
            var packet = new SyncWorldClocksPacket();
            packet.Decode(ref stream);
            Assert.True(stream.IsEndOfFile);
            stream.Dispose();

            Assert.Equal(entry.Body, Body(packet, (int)ProtocolInfo.SYNC_WORLD_CLOCKS_PACKET));
        }
    }

    [Fact]
    public void The_overworld_registry_keeps_bds_ids_and_markers_and_takes_our_time()
    {
        var packet = WorldClockRegistry.RegistryPacket(1234);
        var clock = Assert.Single(packet.Clocks);

        Assert.Equal("minecraft:overworld", clock.Name);
        Assert.Equal(1234, clock.Time);
        Assert.Equal(7194480507151251734, clock.Id);
        Assert.Equal(["minecraft:sunrise", "minecraft:night", "minecraft:noon", "minecraft:midnight", "minecraft:day", "minecraft:sunset"],
            clock.Markers.Select(m => m.Name));
        Assert.All(clock.Markers, m => Assert.Equal(24000, m.Period));
        Assert.Equal(clock.Id, Assert.Single(WorldClockRegistry.StatePacket(1234).States).ClockId);
    }

    [Fact]
    public void UnlockedRecipes_round_trips_the_captured_book_byte_for_byte()
    {
        var captured = Zenith.Reference.JoinStaticData.Named(Zenith.Reference.JoinStaticNames.InitialRecipes).Single();
        var stream = new BinaryStream(captured.Body);
        var packet = new UnlockedRecipesPacket();
        packet.Decode(ref stream);
        stream.Dispose();

        Assert.Equal(UnlockedRecipesPacket.InitiallyUnlocked, packet.UnlockType);
        Assert.Equal(20, packet.RecipeIds.Count);
        Assert.Equal(captured.Body, Body(packet, (int)ProtocolInfo.UNLOCKED_RECIPES_PACKET));
    }

    /// <summary>Zenith exposes every registered grid recipe until progressive discovery exists (ADR §156).</summary>
    [Fact]
    public void The_initial_book_exposes_every_registered_recipe()
    {
        Zenith.World.Blocks.EnsureLoaded();
        var fx = new IntentTestFixture();
        var packet = Zenith.Protocol.InventoryProtocol.BuildInitiallyUnlockedRecipes(fx.Context.Recipes);
        Assert.Equal(fx.Context.Recipes.Recipes.Select(r => r.Id), packet.RecipeIds);
        Assert.True(packet.RecipeIds.Count > 3000);
        var body = Body(packet, (int)ProtocolInfo.UNLOCKED_RECIPES_PACKET);
        var stream = new BinaryStream(body);
        var decoded = new UnlockedRecipesPacket(); decoded.Decode(ref stream); stream.Dispose();
        Assert.Equal(packet.RecipeIds, decoded.RecipeIds);
    }
}
