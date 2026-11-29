using System.Security.Cryptography;
using Xunit;
using Zenith.Binary;
using Zenith.Packets;

namespace Zenith.Tests;

/// <summary>
/// ADR §185: every vanilla join packet Zenith sends from data equals, byte for byte, the body a stock BDS 1.26.63.1 sent (captured
/// under <c>bds-reference/out/join</c>, identified by its sha256). No packet is replayed opaquely: each is built from a typed model or
/// an NBT tree and encoded by the server.
/// </summary>
public sealed class JoinDataGoldenTests
{
    private static readonly JoinData Data = JoinData.LoadEmbedded();

    private static string BodyHash(DataPacket packet)
    {
        var encoded = packet.Encode().ToArray();
        var stream = new BinaryStream(encoded);
        Assert.Equal(packet.Id, stream.ReadUnsignedVarInt());
        return Convert.ToHexStringLower(SHA256.HashData(encoded.AsSpan(stream.Offset)));
    }

    [Fact] public void Jigsaw_structure_data() => Assert.Equal("61b1f6a0f292f9f618f72f91e971cedf959eb8c414f37ac80328fd09c8b78e61", BodyHash(Data.JigsawStructures));
    [Fact] public void Voxel_shapes() => Assert.Equal("7cd81b39d20489d703c5ca0319ff8793a3b225e49a701edf504516a12fffc406", BodyHash(Data.VoxelShapes));
    [Fact] public void Biome_definitions() => Assert.Equal("6c444ef1401a2a7f0dcd1de4eb744b9235b8bd578035f626562e48f732a0fb69", BodyHash(Data.BiomeDefinitions));
    [Fact] public void Entity_identifiers() => Assert.Equal("5f01f36caa4ea927e62a544b9e887415bdc43c3d4a7a3e994299871d589036bb", BodyHash(Data.EntityIdentifiers));
    [Fact] public void Player_fog() => Assert.Equal("6e340b9cffb37a989ca544e6bb780a2c78901d3fb33738768511a30617afa01d", BodyHash(Data.PlayerFog));
    [Fact] public void Camera_presets() => Assert.Equal("5cea450cbd4b48de442512d6efa3889d85c538f24e101371528fa3ebc566d0df", BodyHash(Data.CameraPresets));
    [Fact] public void Camera_aim_assist_presets() => Assert.Equal("6e98c043f457b00a43ef28b91e018d1b43d7bd159d9de1168c833209b9c12b5a", BodyHash(Data.CameraAimAssistPresets));
    [Fact] public void Camera_spline() => Assert.Equal("6e340b9cffb37a989ca544e6bb780a2c78901d3fb33738768511a30617afa01d", BodyHash(Data.CameraSpline));
    [Fact] public void Trim_data() => Assert.Equal("db0fdab6ea1618b6fd634b7865d9f5856ad7b04c8b1959cdac2ca0ac4cbd5bed", BodyHash(Data.TrimData));

    [Fact]
    public void Entity_properties_in_bds_order()
    {
        string[] captured =
        [
            "4fdc87469b16a58df5c9aa4b3f852c2475d12f26308fc3780c252d056dbd2b1c", "daf23d8a3ce85ba8148060442c678c16a2e2a7444698b9fb1650ed163f142577",
            "43cf230b76aeebe4823b1f114fb3eedbd6a7f39f032609ef5cd9870579a67dd3", "52c560eae348926b02794d983e2200477c2b96d96c8903e4f3b3abd88d5192cd",
            "562761075fdc3404e3b3db22b16be3f4d02c5a5c6a6a2683f9ffd8eaf22ea715", "6acf6b4b2826edfe640f8738ed42f016409aebd127fb4eaf51aa07d77a001c03",
            "874960e948d4eb70508e366cd24c3a4e1deff8dbe8e1352605128ef09a367c94", "e93bbf05d30a6c9797dadce9307408be4aea18509f2a9e7cef569e93f36ab02e",
            "4801ccca87f0f042f53b1519ec991e1e355428ab5457a06f9535608fd5128c27", "c77ecbcdd0c33fd5e0fb4b248dd0ea4fa6100bfa6e3fa61f2e1199f0c599ffa8",
            "c8cf9b5ecf12b43e87339cd067467305e61213fbd68fabc37b15d6db6c559966", "668e0a2d30746d799f8f97060364fae7b6be4629cdbdc5f798bca7a457dcd57f",
            "53dcb0b9d61a1a1790c04e032ab6f2ebc42869f64393fbc165728292858f7388",
        ];
        Assert.Equal(captured, Data.EntityProperties.Select(BodyHash).ToArray());
    }
}
