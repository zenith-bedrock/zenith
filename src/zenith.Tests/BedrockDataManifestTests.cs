using Xunit;
using Zenith.Server;
using Zenith.Server.Composition;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>ADR §185: one manifest lists every embedded data file; boot verifies it.</summary>
public class BedrockDataManifestTests
{
    private static readonly System.Reflection.Assembly Assembly = typeof(ItemPaletteLoader).Assembly;

    [Fact]
    public void Every_embedded_data_file_is_listed_with_its_hash_and_built_for_the_server_protocol()
    {
        var problems = DataManifest.Load(Assembly).Verify(Assembly, ServerIdentity.ProtocolVersion);
        Assert.Empty(problems);
    }

    [Fact]
    public void A_server_speaking_another_protocol_refuses_the_data()
    {
        var problems = DataManifest.Load(Assembly).Verify(Assembly, protocol: 2193);
        Assert.Contains(problems, p => p.Contains("item_palette.json was built for protocol 2225", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("legacy/item_ids_2193.json", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_file_records_where_it_came_from()
    {
        var manifest = DataManifest.Load(Assembly);
        Assert.All(manifest.Files, file => Assert.False(string.IsNullOrWhiteSpace(file.Value.Source), file.Key));
    }
}
