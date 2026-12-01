using Zenith.World;

namespace Zenith.Gameplay.WorldInteraction.Portals;

/// <summary>
/// Nether portals as the game shapes them (ADR §303), a port of Falcon's <c>ObsidianBlock::tryLightPortal</c> and <c>PortalBlock</c>:
/// a fire lit inside an obsidian frame fills it with portal blocks, a portal needs its frame, and a player crossing finds the nearest
/// portal around the scaled destination or builds one. Read-only against the world: it reports the cells to write and the gameplay
/// tick commits them.
/// </summary>
static class NetherPortals
{
    /// <summary>A frame's largest outer size along either axis.</summary>
    public const int MaxSize = 23;

    /// <summary>Ticks a survival player stands in a portal before it carries them (Creative: at once).</summary>
    public const int DelayTicks = 80;

    /// <summary>Ticks after a crossing before any portal carries the player again.</summary>
    public const int CooldownTicks = 300;

    /// <summary>How far around the destination an existing portal is looked for, in blocks.</summary>
    public const int SearchRadius = 128;

    /// <summary>A portal into the Nether is never built above this, under the bedrock roof.</summary>
    public const int NetherRoofLimit = 115;

    /// <summary>One block in the Nether is eight in the overworld.</summary>
    public const int CoordinateScale = 8;

    /// <summary>
    /// The portal cells a fire at (<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>) would fill: the inside of the obsidian
    /// frame around it, standing on the obsidian below. Empty when there is no complete frame, or in the End.
    /// </summary>
    public static List<(int X, int Y, int Z, int Block)> TryLight(World.World world, int x, int y, int z)
    {
        if (world.Dimension.WireId == World.Dimension.EndWireId) return [];
        var base0 = LightAtBase(world, x, y, z);
        if (base0.Count > 0) return base0;
        for (var offset = 0; offset < MaxSize; offset++)
        {
            var below = y - offset;
            var block = world.GetBlock(x, below, z);
            if (block == Blocks.Obsidian) return LightAtBase(world, x, below, z);
            if (!Blocks.IsAir(block)) return [];
        }

        return [];
    }

    private static bool IsObsidian(World.World world, int x, int y, int z) => world.GetBlock(x, y, z) == Blocks.Obsidian;

    private static bool IsAir(World.World world, int x, int y, int z) => Blocks.IsAir(world.GetBlock(x, y, z));

    private static List<(int X, int Y, int Z, int Block)> LightAtBase(World.World world, int x, int y, int z)
    {
        if (!IsObsidian(world, x, y, z)) return [];
        for (var i = 1; i < 4; i++)
            if (!IsAir(world, x, y + i, z)) return [];

        int Run(int dx, int dz)
        {
            var size = 0;
            for (var i = 1; i < MaxSize; i++)
            {
                if (!IsObsidian(world, x + dx * i, y, z + dz * i)) break;
                size++;
            }

            return size;
        }

        var posX = Run(1, 0);
        var negX = Run(-1, 0);
        var posZ = Run(0, 1);
        var negZ = Run(0, -1);
        var sizeX = posX + negX + 1;
        var sizeZ = posZ + negZ + 1;
        if (sizeX is >= 2 and <= MaxSize) return Fill(world, x, y, z, posX, alongX: true);
        if (sizeZ is >= 2 and <= MaxSize) return Fill(world, x, y, z, posZ, alongX: false);
        return [];
    }

    /// <summary>The frame check and fill along one axis, as the game scans it: from the far corner back along the axis, then up.</summary>
    private static List<(int X, int Y, int Z, int Block)> Fill(World.World world, int x, int y, int z, int positiveRun, bool alongX)
    {
        // a position along the axis: a = x for alongX, a = z otherwise
        int At(int a, int b) => alongX ? world.GetBlock(a, b, z) : world.GetBlock(x, b, a);
        var origin = alongX ? x : z;
        var scan = origin;
        var scanY = y + 1;
        for (var i = 0; i < positiveRun + 1; i++)
        {
            if (!Blocks.IsAir(At(scan + i, scanY))) return [];
            if (At(scan + i + 1, scanY) == Blocks.Obsidian)
            {
                scan += i;
                break;
            }
        }

        if (At(scan + 1, scanY) != Blocks.Obsidian) return [];

        var innerWidth = 0;
        for (var i = 0; i < MaxSize - 2; i++)
        {
            var block = At(scan - i, scanY);
            if (Blocks.IsAir(block)) { innerWidth++; continue; }
            if (block == Blocks.Obsidian) break;
            return [];
        }

        var innerHeight = 0;
        for (var i = 0; i < MaxSize - 2; i++)
        {
            var block = At(scan, scanY + i);
            if (Blocks.IsAir(block)) { innerHeight++; continue; }
            if (block == Blocks.Obsidian) break;
            return [];
        }

        if (innerWidth is < 2 or > MaxSize - 2 || innerHeight is < 3 or > MaxSize - 2) return [];

        for (var height = 0; height < innerHeight + 1; height++)
        {
            if (height == innerHeight)
            {
                for (var width = 0; width < innerWidth; width++)
                    if (At(scan - width, scanY + height) != Blocks.Obsidian) return [];
                continue;
            }

            if (At(scan + 1, scanY + height) != Blocks.Obsidian || At(scan - innerWidth, scanY + height) != Blocks.Obsidian) return [];
            for (var width = 0; width < innerWidth; width++)
                if (!Blocks.IsAir(At(scan - width, scanY + height))) return [];
        }

        var portal = Blocks.NetherPortal(alongX ? PortalAxis.X : PortalAxis.Z);
        var cells = new List<(int X, int Y, int Z, int Block)>(innerWidth * innerHeight);
        for (var height = 0; height < innerHeight; height++)
        for (var width = 0; width < innerWidth; width++)
            cells.Add(alongX ? (scan - width, scanY + height, z, portal) : (x, scanY + height, scan - width, portal));
        return cells;
    }

    /// <summary>Whether a portal block still has its frame: the block rule the block updates apply (<see cref="NetherPortalShape"/>).</summary>
    public static bool CanSurvive(World.World world, int x, int y, int z, int portal) => BlockShapes.CanExist(world, x, y, z, portal);

    /// <summary>The column a crossing lands in: the source scaled by 8 (into the Nether: divided, truncating toward zero), as the game.</summary>
    public static (int X, int Z) ScaledTarget(int x, int z, bool toNether) =>
        toNether ? (x / CoordinateScale, z / CoordinateScale) : (x * CoordinateScale, z * CoordinateScale);

    /// <summary>
    /// The nearest portal block (its lowest cell) within <see cref="SearchRadius"/> of the target in the destination's resident columns,
    /// nearest horizontally first, then nearest in height; false when there is none.
    /// </summary>
    public static bool TryFindNearest(World.World world, int originX, int originY, int originZ, out (int X, int Y, int Z) found)
    {
        found = default;
        var any = false;
        long bestDistance = 0, bestHeight = 0;
        var height = world.Height;
        for (var chunkX = (originX - SearchRadius) >> 4; chunkX <= (originX + SearchRadius) >> 4; chunkX++)
        for (var chunkZ = (originZ - SearchRadius) >> 4; chunkZ <= (originZ + SearchRadius) >> 4; chunkZ++)
        {
            if (!world.TryGetLoadedColumn(chunkX, chunkZ, out var column)) continue;
            for (var localX = 0; localX < 16; localX++)
            {
                var x = (chunkX << 4) + localX;
                if (x < originX - SearchRadius || x > originX + SearchRadius) continue;
                for (var localZ = 0; localZ < 16; localZ++)
                {
                    var z = (chunkZ << 4) + localZ;
                    if (z < originZ - SearchRadius || z > originZ + SearchRadius) continue;
                    var distance = (long)(x - originX) * (x - originX) + (long)(z - originZ) * (z - originZ);
                    if (any && distance > bestDistance) continue;
                    for (var y = height.MinY; y <= height.MaxY; y++)
                    {
                        if (!Blocks.IsNetherPortal(column.Get(x, y, z))) continue;
                        if (y > height.MinY && Blocks.IsNetherPortal(column.Get(x, y - 1, z))) continue;
                        var heightDistance = (long)(originY - y) * (originY - y);
                        if (!any || distance < bestDistance || (distance == bestDistance && heightDistance < bestHeight))
                        {
                            any = true;
                            bestDistance = distance;
                            bestHeight = heightDistance;
                            found = (x, y, z);
                        }
                    }
                }
            }
        }

        return any;
    }

    /// <summary>
    /// Where a new portal stands at the scaled target: the highest cell (under the Nether's roof limit) with solid ground and five cells
    /// of air above it, never on lava, on the Nether's bedrock or on water in the overworld; the feet cell above that ground.
    /// </summary>
    public static (int X, int Y, int Z) FindLanding(World.World destination, int x, int z, bool toNether)
    {
        var height = destination.Height;
        var top = toNether ? Math.Min(height.MaxY - 1, NetherRoofLimit) : HighestSolid(destination, x, z);
        var y = top;
        for (var i = top; i > height.MinY + 2; i--)
        {
            var ground = destination.GetBlock(x, i - 1, z);
            var space = true;
            for (var up = 0; up < 5 && space; up++) space = Blocks.IsAir(destination.GetBlock(x, i + up, z));
            if (!space || !Blocks.CanSupportGroundActor(ground) || Blocks.FluidOf(ground) == FluidType.Lava) continue;
            if (toNether ? ground == Blocks.Bedrock : Blocks.FluidOf(ground) == FluidType.Water) continue;
            y = i;
            break;
        }

        return (x, Math.Clamp(y, height.MinY, height.MaxY) + 1, z);
    }

    private static int HighestSolid(World.World world, int x, int z)
    {
        var height = world.Height;
        for (var y = height.MaxY; y > height.MinY; y--)
            if (!Blocks.IsAir(world.GetBlock(x, y, z))) return y;
        return height.MinY;
    }

    /// <summary>
    /// A new 4×5 obsidian frame with a 2×3 portal at <paramref name="at"/>, along x, its surroundings cleared to air (bedrock is kept), as
    /// the game builds one at a destination without a portal. Returns the writes and where the arriving player stands.
    /// </summary>
    public static (List<(int X, int Y, int Z, int Block)> Writes, (float X, float Y, float Z) Arrival) Build(World.World world, (int X, int Y, int Z) at)
    {
        var writes = new List<(int X, int Y, int Z, int Block)>();
        var height = world.Height;
        void Write(int bx, int by, int bz, int block)
        {
            if (height.Contains(by)) writes.Add((bx, by, bz, block));
        }

        var (x, y, z) = at;
        for (var dx = -2; dx <= 4; dx++)
        for (var dy = -1; dy <= 5; dy++)
        for (var dz = -1; dz <= 1; dz++)
            if (height.Contains(y + dy) && world.GetBlock(x + dx, y + dy, z + dz) != Blocks.Bedrock)
                Write(x + dx, y + dy, z + dz, Blocks.Air);

        var portal = Blocks.NetherPortal(PortalAxis.X);
        x -= 1;
        z -= 1;
        Write(x + 1, y, z, Blocks.Obsidian);
        Write(x + 2, y, z, Blocks.Obsidian);
        z++;
        for (var dx = 0; dx < 4; dx++) Write(x + dx, y, z, Blocks.Obsidian);
        z++;
        Write(x + 1, y, z, Blocks.Obsidian);
        Write(x + 2, y, z, Blocks.Obsidian);
        z--;
        for (var i = 0; i < 3; i++)
        {
            y++;
            Write(x, y, z, Blocks.Obsidian);
            Write(x + 1, y, z, portal);
            Write(x + 2, y, z, portal);
            Write(x + 3, y, z, Blocks.Obsidian);
        }

        y++;
        for (var dx = 0; dx < 4; dx++) Write(x + dx, y, z, Blocks.Obsidian);
        return (writes, (at.X + 1f, at.Y + 1f, at.Z + 0.5f));
    }
}
