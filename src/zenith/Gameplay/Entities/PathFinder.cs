using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// One path search's question (ADR §231): from where, to where, for which species' navigation, with a body of how many cells, and the
/// facts of the moment the species' options depend on (whether it starts in water, whether the sun is to be avoided now).
/// </summary>
readonly record struct PathRequest(
    float StartX, float StartY, float StartZ, float TargetX, float TargetY, float TargetZ,
    NavigationProfile Navigation, int BodyCells, bool StartsInWater, bool AvoidSunNow, int MaxExpansions);

/// <summary>
/// Falcon's <c>PathFinder</c> and <c>NodeEvaluator</c> for the walking navigations (<c>navigation.walk</c> and <c>navigation.climb</c>)
/// over Zenith's body rules (ADR §231):
/// <list type="bullet">
/// <item>A* over block cells: four straight moves (cost 10) and four diagonals (cost 14, only with both straight moves open and no
/// height change), a straight move stepping up one block or dropping up to the species' fall limit, and for a climber straight up and
/// down beside a wall. The heuristic is the octile distance plus the height difference.</item>
/// <item>Each search expands at most <see cref="PathRequest.MaxExpansions"/> nodes; a search that does not reach the target ends at the
/// closed node nearest to it (a partial path).</item>
/// <item>The cells a search reads are classified once per search in a stamped open-addressing cache, and the classification of each
/// block state once per finder. Nodes, the heap, the node index and the chain are arrays allocated once and reused: a search allocates
/// nothing.</item>
/// <item>The node chain is smoothed into waypoints: from each waypoint the farthest of the next eight nodes reachable in a straight,
/// walkable line.</item>
/// <item>A finder allows <see cref="MaxSearchesPerTick"/> searches a tick (<see cref="TryReserveSearch"/>); a straight walkable line to
/// the target (<see cref="IsWalkableLine"/>) needs no search.</item>
/// </list>
/// Not thread-safe: the game loop owns it, and the species that share it tick one after another.
/// </summary>
sealed class PathFinder
{
    /// <summary>Falcon's <c>MAX_SEARCHES_PER_TICK</c>: the searches the whole world may start in one tick.</summary>
    public const int MaxSearchesPerTick = 4;

    /// <summary>Falcon's node index size; a search holds at most half of it as nodes.</summary>
    public const int IndexCapacity = 2048;

    public const int MaxNodes = IndexCapacity / 2;

    /// <summary>One block of walk in the search's cost units (Falcon's <c>BLOCK_COST</c>).</summary>
    public const int BlockCost = 10;

    private const int ObliqueCost = 14;
    /// <summary>Falcon's <c>LIQUID_EXTRA_COST</c> and <c>HAZARD_EXTRA_COST</c>.</summary>
    private const int LiquidExtraCost = 20;
    private const int HazardExtraCost = 80;
    private const int NoOffset = int.MinValue;
    private const int MaxSmoothLookahead = 8;
    private const float BarrierSamplesPerBlock = 4f;
    private const int CacheCapacity = 8192;

    /// <summary>The blocks Falcon's <c>getPathHazard</c> calls damaging: avoided with <c>avoid_damage_blocks</c>, costly otherwise.</summary>
    private static readonly HashSet<string> DamagingBlocks = new(StringComparer.Ordinal)
    {
        "minecraft:cactus", "minecraft:magma", "minecraft:sweet_berry_bush", "minecraft:fire", "minecraft:soul_fire"
    };

    private static readonly int[] StraightX = [1, 0, -1, 0];
    private static readonly int[] StraightZ = [0, 1, 0, -1];

    private readonly World.World _world;

    // The search: nodes, a binary heap of node indices, and an open-addressing index from cell to node, invalidated by a stamp.
    private readonly Node[] _nodes = new Node[MaxNodes];
    private int _nodeCount;
    private readonly int[] _heap = new int[MaxNodes];
    private int _heapCount;
    private readonly long[] _indexKeys = new long[IndexCapacity];
    private readonly int[] _indexValues = new int[IndexCapacity];
    private readonly uint[] _indexStamps = new uint[IndexCapacity];
    private uint _searchStamp;
    private readonly int[] _chain = new int[MaxNodes];

    // The cells a search reads, classified once each.
    private readonly long[] _cellKeys = new long[CacheCapacity];
    private readonly CellFlags[] _cellFlags = new CellFlags[CacheCapacity];
    private readonly int[] _cellBlocks = new int[CacheCapacity];
    private readonly uint[] _cellStamps = new uint[CacheCapacity];
    // Whether the sky shines on the cell: 0 not known yet, 1 no, 2 yes.
    private readonly byte[] _cellSun = new byte[CacheCapacity];
    private uint _cellStamp;
    // Each block state classified once.
    private readonly Dictionary<int, CellFlags> _blockFlags = [];

    // The current search.
    private NavigationProfile _navigation = null!;
    private int _bodyCells;
    private bool _startsInWater;
    private bool _avoidSunNow;
    private float _startY;
    private int _targetX, _targetY, _targetZ;

    // The searches of the current tick.
    private ulong _budgetTick = ulong.MaxValue;
    private int _searchesThisTick;

    public PathFinder(World.World world) => _world = world;

    /// <summary>How many searches ran in all; how many nodes they expanded (for diagnostics and the benchmark).</summary>
    public long Searches { get; private set; }

    public long Expansions { get; private set; }

    /// <summary>Takes one of the tick's <see cref="MaxSearchesPerTick"/> searches; false when they are spent.</summary>
    public bool TryReserveSearch(ulong tick)
    {
        if (tick != _budgetTick)
        {
            _budgetTick = tick;
            _searchesThisTick = 0;
        }

        if (_searchesThisTick >= MaxSearchesPerTick) return false;
        _searchesThisTick++;
        return true;
    }

    /// <summary>
    /// Searches a path and writes it, smoothed, into <paramref name="path"/>. False when no step at all is possible (the path is empty).
    /// A path that ends short of the target (the budget ran out, or the target cannot be reached) has
    /// <see cref="MobPath.ReachesTarget"/> false and ends at the reached cell nearest to the target.
    /// </summary>
    public bool FindPath(in PathRequest request, ref MobPath path)
    {
        path.Clear();
        Prepare(request);
        Searches++;
        _nodeCount = 0;
        _heapCount = 0;
        if (++_searchStamp == 0)
        {
            Array.Clear(_indexStamps);
            _searchStamp = 1;
        }

        _targetX = Floor(request.TargetX);
        _targetY = Floor(request.TargetY);
        _targetZ = Floor(request.TargetZ);
        Offer(Floor(request.StartX), Floor(request.StartY), Floor(request.StartZ), 0, -1);
        var current = HeapPop();
        _nodes[current].Closed = true;

        var budget = request.MaxExpansions;
        var reached = false;
        while (true)
        {
            ref var node = ref _nodes[current];
            if (node.X == _targetX && node.Y == _targetY && node.Z == _targetZ)
            {
                reached = true;
                break;
            }

            Expand(current);
            Expansions++;
            if (_heapCount == 0 || budget-- <= 0) break;
            current = HeapPop();
            _nodes[current].Closed = true;
        }

        var end = current;
        if (!reached)
        {
            var nearest = long.MaxValue;
            for (var i = 0; i < _nodeCount; i++)
            {
                ref var node = ref _nodes[i];
                if (!node.Closed) continue;
                long dx = node.X - _targetX, dy = node.Y - _targetY, dz = node.Z - _targetZ;
                var distance = dx * dx + dy * dy + dz * dz;
                if (distance < nearest)
                {
                    nearest = distance;
                    end = i;
                }
            }
        }

        BuildPath(end, reached, request, ref path);
        return path.Count > 0;
    }

    /// <summary>
    /// Whether a body can walk from (<paramref name="fromX"/>, <paramref name="fromY"/>, <paramref name="fromZ"/>) to the target in a
    /// straight line, every quarter block on solid footing and clear (Falcon's <c>hasBarrier</c>, negated): the chase needs no search
    /// then.
    /// </summary>
    public bool IsWalkableLine(in PathRequest request)
    {
        Prepare(request);
        return !HasBarrier(request.StartX, request.StartY, request.StartZ, request.TargetX, request.TargetY, request.TargetZ);
    }

    /// <summary>Whether a climber at the cell may hold on to a wall there: the body fits and a solid block is beside it.</summary>
    public bool CanClimbAt(float x, float y, float z, int bodyCells)
    {
        _bodyCells = bodyCells;
        NewCellStamp();
        return CanClimb(Floor(x), Floor(y), Floor(z));
    }

    private void Prepare(in PathRequest request)
    {
        _navigation = request.Navigation;
        _bodyCells = Math.Max(1, request.BodyCells);
        _startsInWater = request.StartsInWater;
        _avoidSunNow = request.AvoidSunNow;
        _startY = request.StartY;
        NewCellStamp();
    }

    private void NewCellStamp()
    {
        if (++_cellStamp != 0) return;
        Array.Clear(_cellStamps);
        _cellStamp = 1;
    }

    // ---- the search -------------------------------------------------------------------------------------------------------------

    private void Expand(int nodeIndex)
    {
        var node = _nodes[nodeIndex];
        var selfOffset = AvailableOffset(node.X, node.Y, node.Z);
        if (selfOffset != NoOffset && selfOffset != 0) Offer(node.X, node.Y + selfOffset, node.Z, node.G, nodeIndex);

        if (_navigation.Climbs)
        {
            if (CanClimb(node.X, node.Y + 1, node.Z)) Offer(node.X, node.Y + 1, node.Z, node.G + BlockCost, nodeIndex);
            if (CanClimb(node.X, node.Y - 1, node.Z)) Offer(node.X, node.Y - 1, node.Z, node.G + BlockCost, nodeIndex);
        }

        Span<bool> open = stackalloc bool[4];
        for (var direction = 0; direction < 4; direction++)
        {
            var x = node.X + StraightX[direction];
            var z = node.Z + StraightZ[direction];
            var offset = AvailableOffset(x, node.Y, z);
            open[direction] = offset != NoOffset;
            if (!open[direction]) continue;
            // A step up needs headroom over the cell it leaves too (the mover's step-up rule).
            if (offset > 0 && !Fits(node.X, node.Y + 1, node.Z))
            {
                open[direction] = false;
                continue;
            }

            var y = node.Y + offset;
            var jump = offset > 0 ? JumpCost() : 0;
            Offer(x, y, z, node.G + BlockCost + ExtraCost(x, y, z) + jump, nodeIndex);
        }

        for (var direction = 0; direction < 4; direction++)
        {
            var next = (direction + 1) & 3;
            if (!open[direction] || !open[next]) continue;
            var x = node.X + StraightX[direction] + StraightX[next];
            var z = node.Z + StraightZ[direction] + StraightZ[next];
            // A diagonal stays level, and both straight moves it cuts across must be level too: no corner is cut.
            if (AvailableOffset(x, node.Y, z) != 0 ||
                AvailableOffset(node.X + StraightX[direction], node.Y, node.Z + StraightZ[direction]) != 0 ||
                AvailableOffset(node.X + StraightX[next], node.Y, node.Z + StraightZ[next]) != 0)
                continue;
            Offer(x, node.Y, z, node.G + ObliqueCost + ExtraCost(x, node.Y, z), nodeIndex);
        }
    }

    private void Offer(int x, int y, int z, int g, int parent)
    {
        var existing = FindNode(x, y, z);
        if (existing >= 0)
        {
            ref var node = ref _nodes[existing];
            if (node.Closed || g >= node.G) return;
            node.G = g;
            node.Parent = parent;
            SiftUp(node.HeapIndex);
            return;
        }

        if (_nodeCount >= MaxNodes) return;
        var index = _nodeCount++;
        _nodes[index] = new Node { X = x, Y = y, Z = z, G = g, H = Heuristic(x, y, z), Parent = parent, HeapIndex = -1 };

        var key = Pack(x, y, z);
        var slot = Hash(key) & (IndexCapacity - 1);
        while (_indexStamps[slot] == _searchStamp) slot = (slot + 1) & (IndexCapacity - 1);
        _indexStamps[slot] = _searchStamp;
        _indexKeys[slot] = key;
        _indexValues[slot] = index;
        HeapPush(index);
    }

    private int FindNode(int x, int y, int z)
    {
        var key = Pack(x, y, z);
        var slot = Hash(key) & (IndexCapacity - 1);
        for (var probe = 0; probe < IndexCapacity; probe++)
        {
            if (_indexStamps[slot] != _searchStamp) return -1;
            if (_indexKeys[slot] == key) return _indexValues[slot];
            slot = (slot + 1) & (IndexCapacity - 1);
        }
        return -1;
    }

    private int Heuristic(int x, int y, int z)
    {
        var dx = Math.Abs(_targetX - x);
        var dz = Math.Abs(_targetZ - z);
        var diagonal = Math.Min(dx, dz);
        var straight = Math.Max(dx, dz) - diagonal;
        return diagonal * ObliqueCost + straight * BlockCost + Math.Abs(_targetY - y) * BlockCost;
    }

    private void HeapPush(int nodeIndex)
    {
        _nodes[nodeIndex].HeapIndex = _heapCount;
        _heap[_heapCount++] = nodeIndex;
        SiftUp(_heapCount - 1);
    }

    private int HeapPop()
    {
        var top = _heap[0];
        var last = _heap[--_heapCount];
        _nodes[top].HeapIndex = -1;
        if (_heapCount > 0)
        {
            _heap[0] = last;
            _nodes[last].HeapIndex = 0;
            SiftDown(0);
        }
        return top;
    }

    private void SiftUp(int heapIndex)
    {
        while (heapIndex > 0)
        {
            var parent = (heapIndex - 1) / 2;
            if (!Less(_heap[heapIndex], _heap[parent])) return;
            Swap(heapIndex, parent);
            heapIndex = parent;
        }
    }

    private void SiftDown(int heapIndex)
    {
        while (true)
        {
            var left = heapIndex * 2 + 1;
            var right = left + 1;
            var smallest = heapIndex;
            if (left < _heapCount && Less(_heap[left], _heap[smallest])) smallest = left;
            if (right < _heapCount && Less(_heap[right], _heap[smallest])) smallest = right;
            if (smallest == heapIndex) return;
            Swap(heapIndex, smallest);
            heapIndex = smallest;
        }
    }

    private void Swap(int a, int b)
    {
        (_heap[a], _heap[b]) = (_heap[b], _heap[a]);
        _nodes[_heap[a]].HeapIndex = a;
        _nodes[_heap[b]].HeapIndex = b;
    }

    private bool Less(int left, int right)
    {
        ref var a = ref _nodes[left];
        ref var b = ref _nodes[right];
        var fa = a.G + a.H;
        var fb = b.G + b.H;
        return fa != fb ? fa < fb : a.H < b.H;
    }

    private void BuildPath(int endIndex, bool reached, in PathRequest request, ref MobPath path)
    {
        var count = 0;
        for (var index = endIndex; index > 0; index = _nodes[index].Parent) _chain[count++] = index;
        // Already on the target's cell: the path is that cell alone.
        if (count == 0 && reached) _chain[count++] = 0;
        Array.Reverse(_chain, 0, count);

        // From each anchor, the farthest of the next nodes reachable in a straight walkable line (Falcon's smoothing).
        float anchorX = request.StartX, anchorY = request.StartY, anchorZ = request.StartZ;
        var i = 0;
        while (i < count && path.Count < MobPath.Capacity)
        {
            var furthest = i;
            var limit = Math.Min(count - 1, i + MaxSmoothLookahead);
            while (furthest < limit)
            {
                ref var candidate = ref _nodes[_chain[furthest + 1]];
                if (HasBarrier(anchorX, anchorY, anchorZ, candidate.X + 0.5f, candidate.Y, candidate.Z + 0.5f)) break;
                furthest++;
            }

            ref var chosen = ref _nodes[_chain[furthest]];
            anchorX = chosen.X + 0.5f;
            anchorY = chosen.Y;
            anchorZ = chosen.Z + 0.5f;
            path.Add(anchorX, anchorY, anchorZ);
            i = furthest + 1;
        }

        // A path cut at the waypoint capacity does not reach the target yet: it is planned again from its end.
        path.ReachesTarget = reached && i >= count;
    }

    // ---- the cells (Falcon's NodeEvaluator) ---------------------------------------------------------------------------------------

    /// <summary>
    /// The offset from <paramref name="feetY"/> to where a body standing in the column would have its feet: +1 for a step up, 0 level,
    /// down to minus the fall limit for a drop; <see cref="NoOffset"/> when nothing in reach is standable. A climber holds on at the
    /// same height beside a wall.
    /// </summary>
    private int AvailableOffset(int x, int feetY, int z)
    {
        if (_navigation.Climbs && CanClimb(x, feetY, z)) return 0;
        var lowest = feetY - _navigation.MaxFallBlocks - 1;
        for (var y = feetY; y >= lowest; y--)
        {
            if (!IsStandable(x, y, z)) continue;
            var offset = y - feetY + 1;
            return offset > 0 && !_navigation.CanJump ? NoOffset : offset;
        }
        return NoOffset;
    }

    /// <summary>Whether a body can stand with its feet at <paramref name="groundY"/> + 1, on the block at <paramref name="groundY"/>.</summary>
    private bool IsStandable(int x, int groundY, int z)
    {
        var ground = Cell(x, groundY, z);
        if ((ground & CellFlags.Fence) != 0 || IsForbidden(ground)) return false;
        if ((ground & CellFlags.Lava) != 0) return false;
        if ((ground & CellFlags.Water) != 0 && _navigation.AvoidWater && !_startsInWater) return false;
        // Feet in water: Zenith's walkers float up to the surface (GroundMobMovement.ResolveVertical), so a body stands in water only with
        // its feet in the top water cell, and that is water to a species that avoids it.
        var feet = Cell(x, groundY + 1, z);
        if ((feet & CellFlags.Water) != 0)
        {
            if ((Cell(x, groundY + 2, z) & CellFlags.Water) != 0) return false;
            if (_navigation.AvoidWater && !_startsInWater) return false;
        }
        if (_startsInWater && groundY + 1 - _startY > 1f) return false;
        if ((ground & (CellFlags.Solid | CellFlags.Water)) == 0) return false;
        return Fits(x, groundY + 1, z);
    }

    /// <summary>Whether the body's cells from <paramref name="feetY"/> up are all free: not solid, not lava, not forbidden, not in the sun.</summary>
    private bool Fits(int x, int feetY, int z)
    {
        for (var y = feetY; y < feetY + _bodyCells; y++)
        {
            var cell = Cell(x, y, z);
            if ((cell & (CellFlags.Solid | CellFlags.Lava)) != 0 || IsForbidden(cell)) return false;
        }

        return !_avoidSunNow || !IsExposed(x, feetY, z);
    }

    private bool CanClimb(int x, int feetY, int z)
    {
        if (!Fits(x, feetY, z)) return false;
        for (var direction = 0; direction < 4; direction++)
            if ((Cell(x + StraightX[direction], feetY, z + StraightZ[direction]) & CellFlags.Solid) != 0)
                return true;
        return false;
    }

    private bool IsForbidden(CellFlags cell) =>
        ((cell & CellFlags.Damaging) != 0 && _navigation.AvoidDamageBlocks) ||
        ((cell & CellFlags.Door) != 0 && !_navigation.CanPassDoors);

    private int ExtraCost(int x, int feetY, int z)
    {
        var feet = Cell(x, feetY, z);
        var ground = Cell(x, feetY - 1, z);
        var cost = 0;
        // A body that neither paths over water nor swims wades through it, at a cost.
        var wades = !_navigation.CanPathOverWater && !_navigation.SwimsThroughWater;
        if (wades && (feet & CellFlags.Water) != 0) cost += LiquidExtraCost;
        if (wades && (ground & CellFlags.Water) != 0) cost += LiquidExtraCost;
        if (((feet | ground) & CellFlags.Damaging) != 0) cost += HazardExtraCost;
        if (_navigation.Preferred is { } preferred) cost += GroundCost(preferred, x, feetY - 1, z);
        return cost;
    }

    private int JumpCost() => _navigation.Preferred is { } preferred ? (int)(preferred.JumpCost * BlockCost) : 0;

    private int GroundCost(PreferredPath preferred, int x, int groundY, int z)
    {
        Cell(x, groundY, z);
        var block = _cellBlocks[_lastSlot];
        var cost = Blocks.TryGetName(block, out var name) && preferred.BlockCosts.TryGetValue(name, out var listed) ? listed : preferred.DefaultBlockCost;
        return (int)(cost * BlockCost);
    }

    /// <summary>Falcon's <c>hasBarrier</c>: some quarter-block sample of the straight line has no footing or no room for the body.</summary>
    private bool HasBarrier(float fromX, float fromY, float fromZ, float toX, float toY, float toZ)
    {
        float dx = toX - fromX, dy = toY - fromY, dz = toZ - fromZ;
        if (dx == 0f && dy == 0f && dz == 0f) return false;
        var distance = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        var samples = Math.Max(1, (int)MathF.Ceiling(distance * BarrierSamplesPerBlock));
        var keepsGround = _navigation.Preferred is not null;
        var allowed = keepsGround
            ? Math.Max(GroundCost(_navigation.Preferred!, Floor(fromX), Floor(fromY) - 1, Floor(fromZ)),
                GroundCost(_navigation.Preferred!, Floor(toX), Floor(toY) - 1, Floor(toZ)))
            : 0;

        for (var i = 0; i <= samples; i++)
        {
            var progress = (float)i / samples;
            float x = fromX + dx * progress, y = fromY + dy * progress, z = fromZ + dz * progress;
            int cx = Floor(x), cy = Floor(y), cz = Floor(z);
            var supported = IsStandable(cx, Floor(y - 1f), cz) || (_navigation.Climbs && CanClimb(cx, cy, cz));
            if (!supported) return true;
            // A shortcut must not cross ground costlier than both of its ends: it would leave the preferred path.
            if (keepsGround && GroundCost(_navigation.Preferred!, cx, cy - 1, cz) > allowed) return true;
        }
        return false;
    }

    private int _lastSlot;

    /// <summary>The cell's classification, read from the world once per search.</summary>
    private CellFlags Cell(int x, int y, int z)
    {
        var key = Pack(x, y, z);
        var slot = Hash(key) & (CacheCapacity - 1);
        for (var probe = 0; probe < CacheCapacity; probe++)
        {
            if (_cellStamps[slot] != _cellStamp)
            {
                var block = Read(x, y, z);
                _cellStamps[slot] = _cellStamp;
                _cellKeys[slot] = key;
                _cellBlocks[slot] = block;
                _cellFlags[slot] = Classify(block);
                _cellSun[slot] = 0;
                _lastSlot = slot;
                return _cellFlags[slot];
            }

            if (_cellKeys[slot] == key)
            {
                _lastSlot = slot;
                return _cellFlags[slot];
            }
            slot = (slot + 1) & (CacheCapacity - 1);
        }

        // The cache is full (a search reads at most a few thousand cells): read straight from the world.
        var direct = Read(x, y, z);
        _cellBlocks[slot] = direct;
        _cellSun[slot] = 0;
        _lastSlot = slot;
        return Classify(direct);
    }

    /// <summary>
    /// The block at a cell of a resident column; a column that is not resident reads as the unknown edge (solid, ADR §183), so a path
    /// never enters it and a search never loads it.
    /// </summary>
    private int Read(int x, int y, int z) => _world.TryGetBlock(x, y, z, out var block) ? block : World.World.UnknownEdgeRuntimeId;

    /// <summary>Whether the sky shines on the cell: no block that dims light above it (the undead burn there). Read once per search.</summary>
    private bool IsExposed(int x, int y, int z)
    {
        Cell(x, y, z);
        var slot = _lastSlot;
        if (_cellSun[slot] == 0) _cellSun[slot] = LightModel.SeesSky(_world, x, y, z) ? (byte)2 : (byte)1;
        return _cellSun[slot] == 2;
    }

    private CellFlags Classify(int block)
    {
        if (_blockFlags.TryGetValue(block, out var known)) return known;
        var flags = CellFlags.None;
        if (Blocks.BlocksMovement(block)) flags |= CellFlags.Solid;
        var fluid = Blocks.FluidOf(block);
        if (fluid == FluidType.Water) flags |= CellFlags.Water;
        if (fluid == FluidType.Lava) flags |= CellFlags.Lava | CellFlags.Damaging;
        var named = Blocks.TryGetName(block, out var name);
        if (Blocks.IsFire(block) || (named && DamagingBlocks.Contains(name))) flags |= CellFlags.Damaging;
        var kind = Blocks.Catalog.KindOf(block);
        if (kind == BlockKind.Door) flags |= CellFlags.Door;
        // Fences, fence gates and walls stand 1.5 blocks tall: nothing walks on top of them.
        if (kind is BlockKind.Wall or BlockKind.FenceGate || (named && name.EndsWith("_fence", StringComparison.Ordinal)))
            flags |= CellFlags.Fence;
        _blockFlags[block] = flags;
        return flags;
    }

    private static int Floor(float value) => (int)MathF.Floor(value);

    private static long Pack(int x, int y, int z) =>
        ((long)(x & 0x3FFFFFF) << 38) | ((long)(z & 0x3FFFFFF) << 12) | (long)(y & 0xFFF);

    private static int Hash(long key) => (int)(((ulong)key * 0x9E3779B97F4A7C15ul) >> 32);

    private struct Node
    {
        public int X, Y, Z, G, H, Parent, HeapIndex;
        public bool Closed;
    }

    [Flags]
    private enum CellFlags : byte
    {
        None = 0,
        Solid = 1,
        Water = 2,
        Lava = 4,
        Damaging = 8,
        Fence = 16,
        Door = 32
    }
}
