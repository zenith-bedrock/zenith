namespace Zenith.World;

/// <summary>
/// One Bedrock dimension within a <see cref="World"/> (ADR §71 — Serenity/DF-shaped seam; ADR §301 for the three of them).
/// Holds terrain generator, wire id and height. Not a Serenity Entity/Feature container.
/// </summary>
sealed class Dimension
{
    /// <summary>Wire ids — equal to <c>Packets.DimensionId</c>, BDS's.</summary>
    public const int OverworldWireId = 0;
    public const int NetherWireId = 1;
    public const int EndWireId = 2;

    public string Identifier { get; }
    public int WireId { get; }
    public ITerrainProvider Terrain { get; }

    /// <summary>The vertical range of this dimension's columns.</summary>
    public DimensionHeight Height { get; }

    public Dimension(string identifier, int wireId, ITerrainProvider terrain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        ArgumentNullException.ThrowIfNull(terrain);
        Identifier = identifier;
        WireId = wireId;
        Terrain = terrain;
        Height = DimensionHeight.Of(wireId);
    }

    public static Dimension CreateOverworld(ITerrainProvider terrain) =>
        new("overworld", OverworldWireId, terrain);

    public static Dimension CreateNether(ITerrainProvider terrain) =>
        new("nether", NetherWireId, terrain);

    public static Dimension CreateEnd(ITerrainProvider terrain) =>
        new("the_end", EndWireId, terrain);
}
