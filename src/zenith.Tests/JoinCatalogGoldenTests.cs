using System.Security.Cryptography;
using Xunit;
using Zenith.Binary;
using Zenith.Gameplay.Inventory;
using Zenith.Packets;
using Zenith.Protocol;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §185: the catalogs Zenith sends at join equal, byte for byte, what a stock BDS 1.26.63.1 sent (the captured packet bodies
/// under <c>bds-reference/out/join</c>). The capture is not copied into the repository: its sha256 is the oracle. When a test fails,
/// decode the capture with <c>bedrock-data catalogs</c> and diff it against what Zenith encodes.
/// </summary>
public sealed class JoinCatalogGoldenTests
{
    private const string ItemRegistryCapture = "fe1db2e3fda96a46db4c29c5fb08b91f7744cdd2058b4a09545da9a16bc01fff"; // 023_item_registry.bin
    private const string CreativeContentCapture = "3a1daef717fca2a507dd74074eccb6d5e35942ad7382b830179ff8c10f704f0a"; // 039_creative_content.bin

    public JoinCatalogGoldenTests() => Blocks.EnsureLoaded();

    /// <summary>The packet body as a capture stores it: the encoded packet without its leading id.</summary>
    private static string BodyHash(DataPacket packet)
    {
        var encoded = packet.Encode().ToArray();
        var stream = new BinaryStream(encoded);
        Assert.Equal(packet.Id, stream.ReadUnsignedVarInt());
        return Convert.ToHexStringLower(SHA256.HashData(encoded.AsSpan(stream.Offset)));
    }

    [Fact]
    public void The_item_registry_equals_the_one_bds_sent() =>
        Assert.Equal(ItemRegistryCapture, BodyHash(ItemRegistryBuilder.Build(ItemPalette.Current)));

    [Fact]
    public void The_creative_content_equals_the_one_bds_sent()
    {
        var palette = ItemPalette.Current;
        Assert.Equal(CreativeContentCapture, BodyHash(CreativeContentBuilder.Build(CreativeCatalog.CreateDefault(palette), palette)));
    }
}
