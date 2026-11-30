using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;
using Zenith.Packets;

namespace Zenith.Tests;

/// <summary>
/// ADR §194: a packet implements <see cref="IEncodable"/>, <see cref="IDecodable"/> or both, as far as it really models them. The base
/// gives neither, and no packet pretends: no empty encoding, no decoder that throws because it was never written.
/// </summary>
public partial class PacketCapabilityTests
{
    [Fact]
    public void The_base_packet_neither_encodes_nor_decodes()
    {
        var members = typeof(DataPacket).GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(m => m.Name).ToHashSet();
        Assert.DoesNotContain("Encode", members);
        Assert.DoesNotContain("Decode", members);
    }

    [Fact]
    public void Every_packet_encodes_decodes_or_both()
    {
        var packets = typeof(DataPacket).Assembly.GetTypes()
            .Where(t => typeof(DataPacket).IsAssignableFrom(t) && !t.IsAbstract)
            .ToList();
        Assert.True(packets.Count > 80, $"found only {packets.Count} packet types");
        var neither = packets.Where(t => !typeof(IEncodable).IsAssignableFrom(t) && !typeof(IDecodable).IsAssignableFrom(t)).Select(t => t.Name);
        Assert.Empty(neither);
    }

    [GeneratedRegex(@"Span<byte> Encode\(\)\s*(=>\s*Array\.Empty<byte>\(\)|\{\s*return\s+Array\.Empty<byte>\(\);\s*\})")]
    private static partial Regex EmptyEncode();

    [GeneratedRegex(@"void Decode\(ref (?:Zenith\.Binary\.)?BinaryStream \w+\)\s*(=>\s*throw new (NotSupportedException|InvalidOperationException)|\{\s*throw new (NotSupportedException|InvalidOperationException)[^;]*;\s*\})")]
    private static partial Regex ThrowingDecode();

    // An empty decoder is honest only for a packet with no fields, and says so on the same line.
    [GeneratedRegex(@"void Decode\(ref (?:Zenith\.Binary\.)?BinaryStream \w+\)\s*\{(?:\s|//[^\n]*)*\}(?![^\n]*no fields)")]
    private static partial Regex SilentEmptyDecode();

    [Fact]
    public void No_packet_pretends_to_encode_or_decode()
    {
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src", "zenith", "Packets"), "*.cs"))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);
            if (EmptyEncode().IsMatch(text)) problems.Add($"{name}: an Encode that returns no bytes");
            if (ThrowingDecode().IsMatch(text)) problems.Add($"{name}: a Decode that only throws");
            if (SilentEmptyDecode().IsMatch(text)) problems.Add($"{name}: an empty Decode on a packet that has fields");
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }
}
