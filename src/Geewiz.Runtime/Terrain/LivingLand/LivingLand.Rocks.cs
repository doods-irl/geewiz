using System.Numerics;

namespace Geewiz;

/// <summary>A rock the land itself made, and how it came to lie where it does.</summary>
/// <param name="X">Where it lies, in the terrain's own space (with <paramref name="Z"/>).</param>
/// <param name="Size">Metres from its middle to its sides.</param>
/// <param name="Buried">How far its foot is under the ground, in metres.</param>
/// <param name="Worn">How round water has rolled it: 0 as it broke, 1 a cobble.</param>
/// <param name="Travelled">Metres it has come from the bedrock it was part of; 0 for rock still in its place.</param>
public readonly record struct LivingRock(RockKind Kind, float X, float Z, float Size, float Buried, float Worn, float Travelled);

public static partial class LivingLand
{
    sealed partial class World
    {
        // Rocks too big to be part of the gravel are followed one by one, from the round they come loose until they have worn away. They live in metres on the map, not on the grid, so a
        // finer grid carries them over as they are. The ground knows them only as shelter: their bulk is a few parts in ten thousand of the gravel they come down with, and is counted there.
        struct Block
        {
            public float X, Z, Foot;             // map metres from the kept corner; the height of its underside
            public float Size, Worn, Far;
            public uint Id;
            public bool Flat, Lost;
        }

        const float Smallest = .42f, Largest = 4.2f;
        List<Block> _blocks = [];
        float[] _fell = [], _core = [];          // metres of rock that broke away, and that rotted where it was, this round
        float[] _shelter = [];                   // share of the ground big rocks lie on, which water has to go round
        uint _made;

        void AllocateRocks() => (_fell, _core, _shelter) = (new float[N * N], new float[N * N], new float[N * N]);

        /// <summary>The most rocks followed: about one to every hundred square metres, and never more than can be drawn.</summary>
        int MostBlocks => (int)Math.Clamp(_s.Width * _s.Width / 110 * MathF.Min(_s.Rocks, 1.5f), 200, 45_000);

        int CellOf(float x, float z) => Math.Clamp((int)MathF.Round(z / Cell) + _margin, 0, N - 1) * N + Math.Clamp((int)MathF.Round(x / Cell) + _margin, 0, N - 1);

        /// <summary>The ground's height and fall at a place in map metres, blended between points.</summary>
        float GroundAt(float x, float z, out float gx, out float gz)
        {
            float px = Math.Clamp(x / Cell + _margin, 0, N - 1.001f), pz = Math.Clamp(z / Cell + _margin, 0, N - 1.001f);
            int ix = (int)px, iz = (int)pz, i = iz * N + ix;
            float fx = px - ix, fz = pz - iz, a = H[i], b = H[i + 1], c = H[i + N], d = H[i + N + 1];
            gx = ((b - a) * (1 - fz) + (d - c) * fz) / Cell;
            gz = ((c - a) * (1 - fx) + (d - b) * fx) / Cell;
            return (a * (1 - fx) + b * fx) * (1 - fz) + (c * (1 - fx) + d * fx) * fz;
        }

        /// <summary>
        /// The rocks' round: those already lying are buried, uncovered, undermined, split by frost or rolled on by floods, as the ground and the water now are; then what the cliffs shed this
        /// round comes down, and hard kernels are left in rock that rotted where it was.
        /// </summary>
        void Tumble(int round, float years)
        {
            var salt = Seed(round, 0xB10C);
            var blocks = _blocks.ToArray();
            Jobs.ParallelFor(0, blocks.Length, k => Settle(ref blocks[k], years, salt));
            _blocks = [.. blocks.Where(b => !b.Lost)];

            var born = new List<Block>();
            for (var i = 0; i < H.Length; i++)
            {
                // Few pieces of a fall come down whole; the rest is the gravel the slide already moved. In hard rock the joints are further apart, so more of it does.
                if (_fell[i] > .02f) Shed(i, _fell[i] * (.002f + .005f * Maths.SmoothStep(1, 2.6f, Hardness(i, _rock[i]))), false);
                if (_core[i] > 0) Shed(i, _core[i] * .0016f * Maths.SmoothStep(1.25f, 2.4f, Hardness(i, _rock[i])), true);
                (_fell[i], _core[i]) = (0, 0);
            }
            void Shed(int i, float metres, bool core)
            {
                const float bulk = 5.5f;                                          // cubic metres in the usual block, over the sizes below
                var expect = MathF.Min(metres * CellArea / bulk * _s.Rocks, core ? 2 : 14);
                var count = (int)(expect + Hashing.Hash01(i, core ? 1 : 0, 0, salt));
                for (var k = 0; k < count; k++)
                {
                    uint id = ++_made;
                    float Lot(int n) => Hashing.Hash01(i, k, core ? n + 20 : n, salt);
                    // Many small and few large, as broken rock always is.
                    var size = MathF.Min(Largest, .55f * MathF.Pow(MathF.Max(.003f, Lot(1)), -.36f));
                    var block = new Block { X = (i % N - _margin + Lot(2) - .5f) * Cell, Z = (i / N - _margin + Lot(3) - .5f) * Cell, Size = size, Id = id, Flat = Lot(4) < (core ? .35f : .16f) };
                    block.Foot = core ? _rock[i] - size * (.3f + .5f * Lot(5)) : GroundAt(block.X, block.Z, out _, out _);
                    born.Add(block);
                }
            }
            var falling = born.ToArray();
            Jobs.ParallelFor(0, falling.Length, k => { ref var b = ref falling[k]; if (GroundAt(b.X, b.Z, out _, out _) <= b.Foot + 1e-3f) Roll(ref b, 6, salt); });
            _blocks.AddRange(falling.Where(b => !b.Lost));

            // Past what can be followed, the small go before the large, and evenly from everywhere.
            if (_blocks.Count > MostBlocks)
                _blocks = [.. _blocks.Select((b, at) => (b, at)).OrderByDescending(p => p.b.Size * (.35f + Hashing.Unit(Hashing.Mix(p.b.Id * 31 + 5)))).ThenBy(p => p.at).Take(MostBlocks).OrderBy(p => p.at).Select(p => p.b)];
            Shade();
        }

        /// <summary>How much of each point's ground lies under rocks standing out of it.</summary>
        void Shade()
        {
            Array.Clear(_shelter);
            foreach (var b in _blocks)
            {
                var i = CellOf(b.X, b.Z);
                if (H[i] - b.Foot < b.Size) _shelter[i] = MathF.Min(.6f, _shelter[i] + 2.6f * b.Size * b.Size / CellArea);
            }
        }

        /// <summary>One lying rock's round.</summary>
        void Settle(ref Block b, float years, uint salt)
        {
            var id = b.Id;
            float Lot(uint n) => Hashing.Unit(Hashing.Mix(id * 2654435761u ^ salt + n * 40503u));
            // Weather takes the skin off, and now and then frost splits one.
            b.Size *= MathF.Exp(-years / 150_000);
            if (Lot(1) < years / 60_000) b.Size *= .45f + .35f * Lot(2);
            var i = CellOf(b.X, b.Z);
            var ground = GroundAt(b.X, b.Z, out var gx, out var gz);
            if (b.Size < Smallest || Edge(i) || ground - b.Foot > 8 + b.Size) { b.Lost = true; return; }
            // Soil keeps moving under a rock, so it works down to a seat; ground washed from under it lets it down.
            if (ground < b.Foot + .08f * b.Size) b.Foot = ground - b.Size * (.1f + .15f * Lot(3));
            var showing = b.Foot + 1.3f * b.Size - ground;
            if (showing < .35f * b.Size || _marine[i]) return;
            var fall = MathF.Sqrt(gx * gx + gz * gz);
            if (Lake[i] <= 0 && _water[i] > 9000)
            {
                // The biggest stone a flood moves goes by how deep it is and how steeply it runs (Shields' measure of it); floods run several times deeper than the river does.
                var to = _to[i];
                var deep = 3.2f * .055f * MathF.Pow(_water[i] * 1e-4f, .38f);
                var slope = to < 0 ? 0 : MathF.Max(0, H[i] - H[to]) / Cell;
                if (13 * deep * MathF.Min(slope, .2f) > 2 * b.Size)
                {
                    var go = 15 + 110 * Lot(4);
                    var at = i;
                    for (var far = 0f; far < go && _to[at] >= 0 && !_marine[at] && Lake[at] <= 0; far += Cell) at = _to[at];
                    if (Edge(at)) { b.Lost = true; return; }
                    if (at != i)
                    {
                        // One flood of many in these years, so it is well rolled by the end of them. Left at the side of the channel as often as in it.
                        b.X = (at % N - _margin) * Cell + (Lot(5) - .5f) * MathF.Max(Cell, 5);
                        b.Z = (at / N - _margin) * Cell + (Lot(6) - .5f) * MathF.Max(Cell, 5);
                    }
                    b.Far += go;
                    b.Worn = 1 - (1 - b.Worn) * MathF.Exp(-go / 180);
                    b.Size *= MathF.Exp(-go / 3500);
                    b.Foot = GroundAt(b.X, b.Z, out _, out _) - b.Size * (.15f + .25f * Lot(7));
                    return;
                }
            }
            // Undermined on a steep place, it goes again.
            if (fall > .8f && ground - b.Foot < .45f * b.Size) Roll(ref b, 2, salt + 1);
        }

        /// <summary>
        /// A rock on its way down: it gathers speed on what is steep, loses it on what is not, keeps some of its direction, and stops where it has none left. Small ones catch on the ground
        /// sooner than large, which is why the biggest lie furthest out from a cliff.
        /// </summary>
        void Roll(ref Block b, float energy, uint salt)
        {
            var step = MathF.Max(1.5f, Cell * .5f);
            var id = b.Id;
            float Lot(uint n) => Hashing.Unit(Hashing.Mix(id * 2246822519u ^ salt + n * 7919u));
            var grip = Maths.Lerp(.68f, .46f, Maths.SmoothStep(.5f, 2.6f, b.Size)) * (.82f + .36f * Lot(1));
            var turn = Lot(2) * MathF.Tau;
            float dx = MathF.Cos(turn) * .3f, dz = MathF.Sin(turn) * .3f;
            var was = GroundAt(b.X, b.Z, out var gx, out var gz);
            for (var k = 0u; k < 400; k++)
            {
                var fall = MathF.Sqrt(gx * gx + gz * gz);
                if (fall > 1e-5f) { dx = dx * .65f - gx / fall; dz = dz * .65f - gz / fall; }
                var veer = (Lot(10 + k) - .5f) * .7f;
                (dx, dz) = (dx - dz * veer, dz + dx * veer);
                var length = MathF.Sqrt(dx * dx + dz * dz);
                if (length < 1e-5f) break;
                (dx, dz) = (dx / length, dz / length);
                float x = b.X + dx * step, z = b.Z + dz * step;
                var i = CellOf(x, z);
                if (Edge(i)) { b.Lost = true; return; }
                var now = GroundAt(x, z, out gx, out gz);
                // Trees and deep soil take the speed out of it.
                energy = MathF.Min(energy + 9.8f * (was - now - step * (grip + .3f * Cover[i])), 420);
                if (energy <= 0) break;
                (b.X, b.Z, was) = (x, z, now);
                b.Far += step;
                if (_marine[i] || Lake[i] > 1.5f) break;
            }
            b.Foot = was - b.Size * (.1f + .22f * Lot(3));
        }

        /// <summary>Rocks may lean on each other and lie in heaps, but not one inside another: where two share a place the larger has it.</summary>
        static List<LivingRock> Apart(List<LivingRock> rocks)
        {
            const float room = 8;
            var taken = new Dictionary<(int, int), List<LivingRock>>();
            var kept = new List<LivingRock>(rocks.Count);
            foreach (var r in rocks.Select((r, at) => (r, at)).OrderByDescending(p => p.r.Size).ThenBy(p => p.at).Select(p => p.r))
            {
                var (cx, cz) = ((int)MathF.Floor(r.X / room), (int)MathF.Floor(r.Z / room));
                var free = true;
                for (var z = cz - 1; z <= cz + 1 && free; z++)
                    for (var x = cx - 1; x <= cx + 1 && free; x++)
                        if (taken.TryGetValue((x, z), out var there))
                            foreach (var o in there)
                                if ((o.X - r.X) * (o.X - r.X) + (o.Z - r.Z) * (o.Z - r.Z) < (o.Size * .8f + r.Size * .45f) * (o.Size * .8f + r.Size * .45f)) { free = false; break; }
                if (!free) continue;
                if (!taken.TryGetValue((cx, cz), out var here)) taken[(cx, cz)] = here = [];
                here.Add(r);
                kept.Add(r);
            }
            return kept;
        }

        /// <summary>
        /// The rocks of the finished land: every one that was followed and stands out of the ground, and the bedrock itself where it comes through. Outcrops go by the beds: a hard one shows
        /// as a line of crags along the slope, a soft one as a bench of soil between.
        /// </summary>
        List<LivingRock> Rocks()
        {
            var rocks = new List<LivingRock>();
            if (_s.Rocks <= 0) return rocks;
            float half = _s.Width / 2, width = _s.Width;
            foreach (var b in _blocks)
            {
                if (b.X < 0 || b.Z < 0 || b.X > width || b.Z > width) continue;
                var ground = GroundAt(b.X, b.Z, out _, out _);
                var kind = b.Worn > .45f && b.Size < 1 ? RockKind.Cobble : b.Flat ? RockKind.Slab : b.Worn < .2f && b.Size < .6f ? RockKind.Shard : RockKind.Boulder;
                var buried = MathF.Max(ground - b.Foot, .1f * b.Size);
                var tall = kind is RockKind.Slab ? .6f : 1.25f;
                if (buried > tall * .72f * b.Size) continue;
                rocks.Add(new(kind, b.X - half, b.Z - half, b.Size, buried, b.Worn, b.Far));
            }

            const float apart = 9;
            var n = (int)(width / apart);
            var salt = (uint)_s.Seed * 5101 + 3;
            var rows = new List<LivingRock>[n];
            Jobs.ParallelFor(0, n, j =>
            {
                var row = rows[j] = [];
                for (var k = 0; k < n; k++)
                {
                    float x = (k + Hashing.Hash01(k, j, 1, salt)) * apart, z = (j + Hashing.Hash01(k, j, 2, salt)) * apart;
                    var i = CellOf(x, z);
                    if (_marine[i] || Lake[i] > 0) continue;
                    var ground = GroundAt(x, z, out var gx, out var gz);
                    var slope = MathF.Sqrt(gx * gx + gz * gz);
                    if (slope > 1.7f) continue;                                    // a face that steep is the rock, and needs none stood on it
                    var bare = 1 - Maths.SmoothStep(.08f, .55f, LooseDepth(i));
                    if (bare <= 0) continue;
                    var hard = Maths.SmoothStep(1.1f, 2.3f, Hardness(i, ground));
                    var washed = Maths.SmoothStep(20_000, 90_000, _water[i]);
                    var chance = bare * (hard * Maths.SmoothStep(.1f, .45f, slope) * .5f + .02f + .3f * washed) * _s.Rocks;
                    if (Hashing.Hash01(k, j, 3, salt) >= chance) continue;
                    var size = Math.Clamp(1.5f * MathF.Pow(MathF.Max(.004f, Hashing.Hash01(k, j, 4, salt)), -.4f) * (.75f + .5f * hard), 1.3f, 6.5f);
                    var flat = washed > .4f || slope < .18f;
                    if (flat) size = MathF.Min(size, 3.4f);
                    // Its foot goes down to the lowest ground it reaches over, or the open side of it would hang in the air.
                    var lowest = ground;
                    for (var a = 0; a < 8; a++)
                    {
                        var (sin, cos) = MathF.SinCos(a * MathF.Tau / 8);
                        lowest = MathF.Min(lowest, GroundAt(x + cos * size * 1.1f, z + sin * size * 1.1f, out _, out _));
                    }
                    var seat = Math.Clamp((ground - lowest) * .6f / size + (flat ? .1f : .22f), flat ? .2f : .36f, flat ? .45f : .82f);
                    row.Add(new(flat ? RockKind.Slab : RockKind.Outcrop, x - half, z - half, size, size * seat, washed * .4f, 0));
                }
            });
            foreach (var row in rows) rocks.AddRange(row);
            return Apart(rocks);
        }
    }
}
