using Xunit;
using Zenith.Binary;
using Zenith.Packets;

namespace Zenith.Tests;

/// <summary>ADR §211: CommandOutput's layout is Falcon's 2225 codec, and the permission level follows the principal.</summary>
public sealed class CommandOutputPacketTests
{
    [Fact]
    public void CommandOutput_encodes_the_origin_type_count_messages_and_absent_data()
    {
        var uuid = Guid.NewGuid();
        var bytes = new CommandOutputPacket
        {
            Origin = new CommandOriginData { Origin = CommandOriginData.OriginPlayer, Uuid = uuid, RequestId = "r1", PlayerUniqueId = -5 },
            SuccessCount = 1,
            Messages = [new CommandOutputMessage("Done.", true, ["a"])]
        }.Encode().ToArray();

        var stream = new BinaryStream(bytes);
        Assert.Equal(0x4F, stream.ReadUnsignedVarInt());
        var origin = CommandOriginData.Read(ref stream);
        Assert.Equal(("player", uuid, "r1", -5L), (origin.Origin, origin.Uuid, origin.RequestId, origin.PlayerUniqueId));
        Assert.Equal("alloutput", stream.ReadVarString());
        Assert.Equal(1u, stream.ReadUInt(BinaryStream.Endianess.Little));
        Assert.Equal(1, stream.ReadUnsignedVarInt());
        Assert.Equal("Done.", stream.ReadVarString());
        Assert.True(stream.ReadBool());
        Assert.Equal(1, stream.ReadUnsignedVarInt());
        Assert.Equal("a", stream.ReadVarString());
        Assert.False(stream.ReadBool()); // data absent
        Assert.True(stream.IsEndOfFile);
    }

    [Fact]
    public void Only_a_listed_trusted_identity_is_told_it_is_an_operator()
    {
        var fx = new IntentTestFixture();
        var op = fx.AddOperator("op");
        var member = fx.AddInGamePlayer("member");

        Assert.True(fx.Context.Permissions.IsOperator(op.Principal));
        Assert.False(fx.Context.Permissions.IsOperator(member.Principal));

        // An ephemeral identity with the operator's uuid is not an operator: privilege needs a trust the policy accepts.
        var impostor = op.Principal with { Trust = Zenith.Gameplay.Permissions.IdentityTrust.Ephemeral };
        Assert.False(fx.Context.Permissions.IsOperator(impostor));

        Assert.Equal(AbilityBits.PlayerPermissionMember, new StartGamePacket().PlayerPermissions);
        Assert.Equal(AbilityBits.PlayerPermissionOperator, UpdateAbilitiesPacket.Create(1, 0, isOperator: true).PlayerPermission);
        Assert.Equal(AbilityBits.PlayerPermissionMember, UpdateAbilitiesPacket.Create(1, 0).PlayerPermission);
    }
}
