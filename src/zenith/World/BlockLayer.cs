namespace Zenith.World;

/// <summary>
/// The two block layers of a cell, as Bedrock stores and sends them (ADR §189): the block itself, and the liquid it holds (a waterlogged
/// fence, a campfire in water). The liquid layer holds water or nothing.
/// </summary>
enum BlockLayer : byte
{
    Main = 0,
    Liquid = 1
}
