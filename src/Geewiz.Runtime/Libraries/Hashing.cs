using System.Text;

namespace Geewiz;

/// <summary>
/// Fast, stable hashing for procedural content: the same inputs give the same number on every machine and every run, so a seed plus a cell
/// coordinate can stand in for "a random number that never changes" (noise, scattering, loot rolls, per-tile variation).
/// </summary>
public static class Hashing
{
    /// <summary>Scrambles 32 bits so that nearby inputs give unrelated outputs (the "lowbias32" mixer).</summary>
    public static uint Mix(uint x)
    {
        x ^= x >> 16;
        x *= 0x7feb352dU;
        x ^= x >> 15;
        x *= 0x846ca68bU;
        x ^= x >> 16;
        return x;
    }

    /// <summary>A hash of up to three integer coordinates and a seed.</summary>
    public static uint Hash(int x, int y = 0, int z = 0, uint seed = 0) =>
        Mix(Mix(Mix(seed ^ 0x9e3779b9U) + (uint)x * 0x85ebca6bU) + (uint)y * 0xc2b2ae35U ^ (uint)z * 0x27d4eb2fU);

    /// <summary>A number in [0, 1) from a hash.</summary>
    public static float Unit(uint hash) => (hash >> 8) * (1f / (1 << 24));

    /// <summary>A repeatable number in [0, 1) for a cell and seed.</summary>
    public static float Hash01(int x, int y = 0, int z = 0, uint seed = 0) => Unit(Hash(x, y, z, seed));

    /// <summary>A repeatable number in [-1, 1) for a cell and seed.</summary>
    public static float Signed(int x, int y = 0, int z = 0, uint seed = 0) => Hash01(x, y, z, seed) * 2 - 1;

    /// <summary>Joins two hashes into one (order matters).</summary>
    public static uint Combine(uint a, uint b) => Mix(a ^ (b + 0x9e3779b9U + (a << 6) + (a >> 2)));

    /// <summary>A stable 64-bit hash of text (FNV-1a): unlike <c>string.GetHashCode()</c> it never changes between runs, so it is safe to save or send.</summary>
    public static ulong Stable(string text)
    {
        var hash = 14695981039346656037UL;
        foreach (var b in Encoding.UTF8.GetBytes(text)) { hash ^= b; hash *= 1099511628211UL; }
        return hash;
    }

    /// <summary>A stable seed from text ("level-3" always gives the same seed).</summary>
    public static int SeedFrom(string text) => (int)(Stable(text) & 0x7fffffff);
}
