using Xunit;
using Zenith.Binary;
using Zenith.Packets;

namespace Zenith.Tests;

/// <summary>
/// ADR §210: wire values with no BDS capture follow Falcon's 2225 codec and the protocol schema: an attribute's default is its own,
/// an empty Text is one space, a transaction may carry 100 actions, and the name metadata keeps the using-item flag.
/// </summary>
public sealed class WireValuesFromReferenceTests
{
    [Fact]
    public void An_attribute_default_is_its_own_not_the_current_value()
    {
        var hurt = UpdateAttributesPacket.CreateHealth(1, health: 5f, maximum: 20f).Attributes[0];
        Assert.Equal(5f, hurt.Value);
        Assert.Equal(20f, hurt.Default);
        Assert.Equal(20f, hurt.DefaultMax);
        Assert.Equal(0f, hurt.DefaultMin);

        var spawn = UpdateAttributesPacket.CreateDefaults(1, health: 7f, hunger: 3f, experienceLevel: 4, saturation: 1f).Attributes;
        Assert.Equal(20f, spawn.Single(a => a.Name == "minecraft:player.hunger").Default);
        Assert.Equal(20f, spawn.Single(a => a.Name == "minecraft:player.saturation").Default);
        Assert.Equal(0f, spawn.Single(a => a.Name == "minecraft:player.level").Default);
        Assert.Equal(0.1f, spawn.Single(a => a.Name == "minecraft:movement").Default);
    }

    [Fact]
    public void An_empty_text_goes_out_as_one_space()
    {
        var bytes = new TextPacket { Type = TextPacket.TypeRaw, Message = "" }.Encode().ToArray();
        var stream = new BinaryStream(bytes);
        Assert.Equal((int)ProtocolInfo.TEXT_PACKET, stream.ReadUnsignedVarInt());
        _ = stream.ReadBool(); // needs translation
        _ = stream.ReadByte(); // category
        Assert.Equal(TextPacket.TypeRaw, stream.ReadByte());
        Assert.Equal(" ", stream.ReadVarString());
    }

    [Fact]
    public void A_transaction_may_carry_the_schemas_hundred_actions() =>
        Assert.Equal(100, InventoryTransactionPacket.MaxActions);

    [Fact]
    public void The_name_metadata_keeps_the_using_item_flag()
    {
        byte[] Encode(bool usingItem) =>
            new SetActorDataPacket { ActorRuntimeId = 2, Name = "steve", UsingItem = usingItem }.Encode().ToArray();

        Assert.NotEqual(Encode(false), Encode(true));
    }
}
