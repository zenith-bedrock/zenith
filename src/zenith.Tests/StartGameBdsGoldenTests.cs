using Xunit;
using Zenith.Binary;
using Zenith.Packets;

namespace Zenith.Tests;

/// <summary>
/// ADR §195: Zenith's StartGame models every field BDS sends. The captured BDS body decodes, consumes every byte and re-encodes to
/// exactly the same bytes, so a field Zenith misreads, skips or writes differently fails here.
/// </summary>
public class StartGameBdsGoldenTests
{
    internal static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "bds-join", name));

    internal static T DecodeBody<T>(byte[] body) where T : DataPacket, IDecodable, new()
    {
        var stream = new BinaryStream(body);
        var packet = new T();
        packet.Decode(ref stream);
        Assert.Equal(body.Length, stream.Offset); // every byte is modelled
        return packet;
    }

    internal static byte[] EncodeBody(IEncodable packet)
    {
        var encoded = packet.Encode().ToArray();
        var stream = new BinaryStream(encoded);
        Assert.Equal(packet.Id, stream.ReadUnsignedVarInt());
        return encoded[stream.Offset..];
    }

    [Fact]
    public void The_BDS_start_game_decodes_and_re_encodes_to_the_same_bytes()
    {
        var body = Fixture("009_start_game.bin");
        var packet = DecodeBody<StartGamePacket>(body);
        Assert.Equal(body, EncodeBody(packet));
    }

    [Fact]
    public void The_decoded_fields_are_the_values_BDS_sent()
    {
        var packet = DecodeBody<StartGamePacket>(Fixture("009_start_game.bin"));

        Assert.Equal("Bedrock level", packet.LevelName);
        Assert.Equal("minecraft:plains", packet.BiomeName);
        Assert.Equal(39, packet.GameRules.Count);
        Assert.Equal(1, packet.Difficulty);
        Assert.True(packet.AchievementsDisabled);
        Assert.False(packet.CommandsEnabled);
        Assert.Equal(32767, packet.SpawnBlockY); // BDS's "no world spawn yet" sentinel, a signed varint like X and Z
        // BDS defines 98 data-driven vanilla blocks in StartGame; Zenith sends none (see ADR §195).
        Assert.Equal(98, packet.Blocks.Count);
        Assert.Contains(packet.Blocks, b => b.Name == "minecraft:light_gray_concrete_stairs");
    }

    [Fact]
    public void The_BDS_player_list_decodes_and_re_encodes_to_the_same_bytes()
    {
        var body = Fixture("005_player_list.bin");
        var packet = DecodeBody<PlayerListPacket>(body);
        Assert.Equal(body, EncodeBody(packet));

        var entry = Assert.Single(packet.Entries);
        Assert.Equal(PlayerListPacket.TypeAdd, packet.Type);
        Assert.Equal("Diff", entry.Username); // the capture-join-diff client's player
        // BDS sends light grey, bytes ED ED ED FF: alpha is the last byte, as Zenith's little-endian ARGB write puts it. Red, green and
        // blue are equal here, so their order is still unproven (ADR §92).
        Assert.Equal(0xFFEDEDEDu, entry.Color);
    }

    [Fact]
    public void Zenith_sends_the_data_driven_block_definitions_BDS_sends()
    {
        var bds = DecodeBody<StartGamePacket>(Fixture("009_start_game.bin")).Blocks;
        var zenith = JoinData.LoadEmbedded().StartGameBlocks; // ADR §201

        Assert.Equal(bds.Select(b => b.Name), zenith.Select(b => b.Name));
        for (var i = 0; i < bds.Count; i++)
            Assert.Equal(Encode(bds[i].Properties), Encode(zenith[i].Properties));

        static byte[] Encode(Zenith.Nbt.NbtCompound properties) =>
            Zenith.Nbt.NbtCodec.Encode(new Zenith.Nbt.NbtNamedTag("", Zenith.Nbt.NbtTag.Compound(properties)), Zenith.Nbt.NbtEncoding.Network);
    }
}
