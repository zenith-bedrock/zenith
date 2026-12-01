namespace Zenith.World.Noise;

/// <summary>
/// The 32-bit Mersenne twister (MT19937) the game seeds its Nether and End terrain from, as C++'s <c>std::mt19937</c>: seeded with an
/// unsigned 32-bit value, one draw per call (ADR §302). Falcon draws its terrain noises from the same generator in the same order.
/// </summary>
sealed class MersenneTwister
{
    private const int N = 624;
    private const int M = 397;
    private readonly uint[] _state = new uint[N];
    private int _index;

    public MersenneTwister(uint seed)
    {
        _state[0] = seed;
        for (var i = 1; i < N; i++)
            _state[i] = unchecked(1812433253u * (_state[i - 1] ^ (_state[i - 1] >> 30)) + (uint)i);
        _index = N;
    }

    public uint Next()
    {
        if (_index >= N) Twist();
        var y = _state[_index++];
        y ^= y >> 11;
        y ^= (y << 7) & 0x9D2C5680u;
        y ^= (y << 15) & 0xEFC60000u;
        y ^= y >> 18;
        return y;
    }

    /// <summary>The game's bounded draw: one raw value modulo the bound (0 for a bound of 0).</summary>
    public int NextInt(int bound) => bound != 0 ? (int)(Next() % (uint)bound) : 0;

    /// <summary>One raw draw scaled to [0, 1), as the game's float draw.</summary>
    public float NextUnit() => (float)(Next() * 2.3283064365386963e-10);

    private void Twist()
    {
        for (var i = 0; i < N; i++)
        {
            var y = (_state[i] & 0x8000_0000u) | (_state[(i + 1) % N] & 0x7FFF_FFFFu);
            var next = _state[(i + M) % N] ^ (y >> 1);
            if ((y & 1) != 0) next ^= 0x9908_B0DFu;
            _state[i] = next;
        }

        _index = 0;
    }
}

/// <summary>
/// One octave of the game's legacy Perlin noise, in float throughout, as Falcon's port of the Nether and End terrain noise (ADR §302).
/// The array fill visits x, then z, then y, and writes into an array ordered the same way.
/// </summary>
sealed class LegacyPerlinOctave
{
    private static readonly float[,] Gradients =
    {
        { 1, 1, 0 }, { -1, 1, 0 }, { 1, -1, 0 }, { -1, -1, 0 }, { 1, 0, 1 }, { -1, 0, 1 }, { 1, 0, -1 }, { -1, 0, -1 },
        { 0, 1, 1 }, { 0, -1, 1 }, { 0, 1, -1 }, { 0, -1, -1 }, { 1, 1, 0 }, { 0, -1, 1 }, { -1, 1, 0 }, { 0, -1, -1 },
    };

    private readonly int[] _p = new int[512];

    public LegacyPerlinOctave(MersenneTwister random)
    {
        XCoord = random.NextUnit() * 256f;
        YCoord = random.NextUnit() * 256f;
        ZCoord = random.NextUnit() * 256f;
        for (var i = 0; i < 256; i++) _p[i] = i;
        for (var i = 0; i < 256; i++)
        {
            var swap = (int)(random.Next() % (uint)(256 - i)) + i;
            (_p[i], _p[swap]) = (_p[swap], _p[i]);
            _p[i + 256] = _p[i];
        }
    }

    public float XCoord { get; }
    public float YCoord { get; }
    public float ZCoord { get; }

    private static float Grad(int hash, float x, float y, float z)
    {
        var g = hash & 15;
        return Gradients[g, 2] * z + (Gradients[g, 1] * y + Gradients[g, 0] * x);
    }

    private static float Fade(float value) => ((value * 6f + -15f) * value + 10f) * (value * value * value);

    /// <summary>Lattice coordinate as the game takes it: the floor truncated to int, then to its low byte.</summary>
    private static int Lattice(float floor) => (byte)(int)floor;

    /// <summary>Adds this octave, divided by <paramref name="weight"/>, to <paramref name="noise"/> (ordered x, z, y).</summary>
    public void AddOctave(Span<float> noise, float px, float py, float pz, int xSize, int ySize, int zSize,
        float scaleX, float scaleY, float scaleZ, float weight)
    {
        var p = _p;
        var inverseWeight = 1f / weight;

        // the layer at the noise origin keeps its own fraction, the others snap down to a multiple of the y scale
        var originY = (int)YCoord;
        var originFraction = YCoord - originY;

        Span<float> lanes = stackalloc float[4];
        var cachedLattice = -1;
        var index = 0;
        for (var ix = 0; ix < xSize; ix++)
        {
            var x = (ix + px) * scaleX + XCoord;
            var floorX = MathF.Floor(x);
            var latticeX = Lattice(floorX);
            var fractionX = x - floorX;
            var fadeX = Fade(fractionX);

            for (var iz = 0; iz < zSize; iz++)
            {
                var z = (iz + pz) * scaleZ + ZCoord;
                var floorZ = MathF.Floor(z);
                var latticeZ = Lattice(floorZ);
                var fractionZ = z - floorZ;
                var fadeZ = Fade(fractionZ);

                for (var iy = 0; iy < ySize; iy++)
                {
                    var y = (iy + py) * scaleY + YCoord;
                    var floorY = MathF.Floor(y);
                    var latticeY = Lattice(floorY);
                    var fractionY = y - floorY;

                    var refresh = true;
                    var gradientY = originFraction;
                    if (originY != (int)y)
                    {
                        refresh = latticeY != cachedLattice;
                        gradientY = fractionY - MathF.Floor(fractionY / scaleY) * scaleY;
                    }

                    if (refresh)
                    {
                        cachedLattice = latticeY;
                        var a = latticeY + p[latticeX];
                        var b = latticeY + p[latticeX + 1];
                        var aa = latticeZ + p[a];
                        var ab = latticeZ + p[a + 1];
                        var ba = latticeZ + p[b];
                        var bb = latticeZ + p[b + 1];
                        var x1 = fractionX + -1f;
                        var y1 = gradientY + -1f;
                        var z1 = fractionZ + -1f;

                        var low0 = Grad(p[ab], fractionX, y1, fractionZ);
                        var low1 = Grad(p[aa + 1], fractionX, gradientY, z1);
                        var low2 = Grad(p[aa], fractionX, gradientY, fractionZ);
                        var low3 = Grad(p[ab + 1], fractionX, y1, z1);
                        var high0 = Grad(p[bb], x1, y1, fractionZ);
                        var high1 = Grad(p[ba + 1], x1, gradientY, z1);
                        var high2 = Grad(p[ba], x1, gradientY, fractionZ);
                        var high3 = Grad(p[bb + 1], x1, y1, z1);
                        lanes[0] = (high0 - low0) * fadeX + low0;
                        lanes[1] = (high1 - low1) * fadeX + low1;
                        lanes[2] = (high2 - low2) * fadeX + low2;
                        lanes[3] = (high3 - low3) * fadeX + low3;
                    }

                    var fadeY = fractionY * fractionY * fractionY * ((fractionY * 6f + -15f) * fractionY + 10f);
                    var far = fadeY * (lanes[3] - lanes[1]) + lanes[1];
                    var near = fadeY * (lanes[0] - lanes[2]) + lanes[2];
                    noise[index] = ((far - near) * fadeZ + near) * inverseWeight + noise[index];
                    index++;
                }
            }
        }
    }
}

/// <summary>A stack of <see cref="LegacyPerlinOctave"/>s, each half the weight and frequency of the one before (ADR §302).</summary>
sealed class LegacyPerlinNoise
{
    private readonly LegacyPerlinOctave[] _octaves;

    public LegacyPerlinNoise(MersenneTwister random, int octaves)
    {
        _octaves = new LegacyPerlinOctave[octaves];
        for (var i = 0; i < octaves; i++) _octaves[i] = new LegacyPerlinOctave(random);
    }

    /// <summary>Fills <paramref name="noise"/> (ordered x, z, y; must start zeroed) over a grid starting at the given position.</summary>
    public void Generate(Span<float> noise, float px, float py, float pz, int xSize, int ySize, int zSize, float xzScale, float yScale)
    {
        var weight = 1f;
        foreach (var octave in _octaves)
        {
            octave.AddOctave(noise, px, py, pz, xSize, ySize, zSize, weight * xzScale, weight * yScale, weight * xzScale, weight);
            weight *= 0.5f;
        }
    }
}

/// <summary>The game's legacy 2D simplex noise, in float, as the End uses for its outer islands (ADR §302).</summary>
sealed class LegacySimplexNoise
{
    private static readonly float F2 = (float)(0.5 * (Math.Sqrt(3.0) - 1.0));
    private static readonly float G2 = (float)((3.0 - Math.Sqrt(3.0)) / 6.0);

    private static readonly float[,] Gradients =
    {
        { 1, 1 }, { -1, 1 }, { 1, -1 }, { -1, -1 }, { 1, 0 }, { -1, 0 }, { 1, 0 }, { -1, 0 }, { 0, 1 }, { 0, -1 }, { 0, 1 }, { 0, -1 },
    };

    private readonly int[] _p = new int[512];

    public LegacySimplexNoise(MersenneTwister random)
    {
        for (var i = 0; i < 3; i++) random.Next();
        for (var i = 0; i < 256; i++) _p[i] = i;
        for (var i = 0; i < 256; i++)
        {
            var swap = (int)(random.Next() % (uint)(256 - i)) + i;
            (_p[i], _p[swap]) = (_p[swap], _p[i]);
            _p[i + 256] = _p[i];
        }
    }

    private static int FastFloor(float value) => value > 0f ? (int)value : (int)value - 1;

    private static float Contribution(int gradient, float x, float z)
    {
        var falloff = 0.5f - x * x - z * z;
        if (falloff < 0f) return 0f;
        var g = gradient % 12;
        return (Gradients[g, 1] * z + Gradients[g, 0] * x) * (falloff * falloff * falloff * falloff);
    }

    public float GetValue(float x, float z)
    {
        var skew = (z + x) * F2;
        var i = FastFloor(skew + x);
        var j = FastFloor(skew + z);
        var unskew = (i + j) * G2;
        var x0 = x - (i - unskew);
        var z0 = z - (j - unskew);
        var stepX = x0 > z0 ? 1 : 0;
        var stepZ = 1 - stepX;
        var x1 = G2 + (x0 - stepX);
        var z1 = G2 + (z0 - stepZ);
        var x2 = (G2 + G2) + (x0 + -1f);
        var z2 = (G2 + G2) + (z0 + -1f);
        var latticeX = i & 255;
        var latticeZ = j & 255;
        var p = _p;
        var first = Contribution(p[latticeX + p[latticeZ]], x0, z0);
        var second = Contribution(p[stepX + latticeX + p[stepZ + latticeZ]], x1, z1);
        var third = Contribution(p[p[latticeZ + 1] + latticeX + 1], x2, z2);
        return (first + second + third) * 70f;
    }
}
