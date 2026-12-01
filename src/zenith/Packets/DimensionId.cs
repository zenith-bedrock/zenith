namespace Zenith.Packets;

/// <summary>Bedrock wire dimension ids (StartGame / LevelChunk / SetSpawnPosition).</summary>
static class DimensionId
{
    public const int Overworld = 0;
    public const int Nether = 1;
    public const int End = 2;

    /// <summary>No dimension: what BDS sends with a spawn point that is not set (capture 024).</summary>
    public const int Undefined = 3;
}
