namespace Bbt.OpenTui.PostProcessing;

// Pinned Core's shuffled 3-D Perlin gradients and octave weighting.
internal sealed class PerlinNoise
{
    private readonly byte[] permutation = new byte[512];

    internal PerlinNoise(int? seed)
    {
        Random random = seed is { } value ? new(value) : Random.Shared;
        for (int i = 0; i < 256; i++) permutation[i] = (byte)i;
        for (int i = 255; i > 0; i--)
        {
            int index = random.Next(i + 1);
            (permutation[i], permutation[index]) = (permutation[index], permutation[i]);
        }
        permutation.AsSpan(0, 256).CopyTo(permutation.AsSpan(256));
    }

    internal double Layered(double x, double y, double drift, double z, int octaves)
    {
        double amplitude = 1, sum = 0, total = 0;
        for (int i = 0; i < octaves; i++)
        {
            sum += Sample(x + drift, y, z) * amplitude;
            total += amplitude;
            amplitude *= .5;
            x *= 2;
            y *= 2;
        }
        return (sum / total + 1) * .5;
    }

    private double Sample(double x, double y, double z)
    {
        // The lookup repeats every 256 lattice cells. Wrap before converting to int.
        x %= 256;
        y %= 256;
        z %= 256;
        double floorX = Math.Floor(x), floorY = Math.Floor(y), floorZ = Math.Floor(z);
        int gridX = (int)floorX & 255, gridY = (int)floorY & 255, gridZ = (int)floorZ & 255;
        x -= floorX;
        y -= floorY;
        z -= floorZ;

        int a = permutation[gridX] + gridY, b = permutation[gridX + 1] + gridY;
        int aa = permutation[a] + gridZ, ab = permutation[a + 1] + gridZ;
        int ba = permutation[b] + gridZ, bb = permutation[b + 1] + gridZ;
        double u = Fade(x), v = Fade(y);
        double lower = Mix(Mix(Dot(aa, x, y, z), Dot(ba, x - 1, y, z), u),
            Mix(Dot(ab, x, y - 1, z), Dot(bb, x - 1, y - 1, z), u), v);
        double upper = Mix(Mix(Dot(aa + 1, x, y, z - 1), Dot(ba + 1, x - 1, y, z - 1), u),
            Mix(Dot(ab + 1, x, y - 1, z - 1), Dot(bb + 1, x - 1, y - 1, z - 1), u), v);
        return Mix(lower, upper, Fade(z));
    }

    private double Dot(int hash, double x, double y, double z) => (permutation[hash] % 12) switch
    {
        0 => x + y, 1 => -x + y, 2 => x - y, 3 => -x - y,
        4 => x + z, 5 => -x + z, 6 => x - z, 7 => -x - z,
        8 => y + z, 9 => -y + z, 10 => y - z, _ => -y - z
    };

    private static double Mix(double a, double b, double t) => a + (b - a) * t;
    private static double Fade(double t) => t * t * t * (t * (t * 6 - 15) + 10);
}
