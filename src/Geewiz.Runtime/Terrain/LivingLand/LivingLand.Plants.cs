namespace Geewiz;

/// <summary>
/// How a kind of tree lives. The ranges are the middle of what it likes and how far it stands to be from it: yearly mean temperature (°C) and dampness (0 dry to 1 waterlogged).
/// </summary>
public sealed record LivingSpecies(string Name, float Warm, float WarmRange, float Damp, float DampRange, float MaxSlope, float NeedsSoil, float Shade, float Height, float Crown, float Growth, float Lives);

public static partial class LivingLand
{
    /// <summary>
    /// The trees that can grow, named for the engine's built-in ones. Pine stands cold and thin soil, oak wants depth and warmth and bears shade, birch is quick, thirsty for light and
    /// first onto bare ground, bushes live anywhere a little, best under others and along the treeline, and palms take over where it is hot.
    /// </summary>
    public static IReadOnlyList<LivingSpecies> Species { get; } =
    [
        new("Pine", 5.5f, 7, .42f, .3f, 54, .1f, .35f, 24, 2.6f, .028f, 240),
        new("Oak", 12, 5.5f, .5f, .24f, 42, .45f, .6f, 19, 4.2f, .02f, 320),
        new("Birch", 8, 6.5f, .62f, .26f, 48, .2f, .12f, 16, 2.3f, .055f, 90),
        new("Bush", 12, 13, .38f, .38f, 56, .06f, .75f, 2.2f, 1.2f, .12f, 45),
        new("Palm", 24, 7, .52f, .3f, 34, .25f, .3f, 10, 2.4f, .05f, 70),
    ];

    sealed partial class World
    {
        // Grown trees are one to a point at most, each with its own kind and height. Seedlings are too many for that: each point has a share of each kind, as a crowd.
        const byte None = 255;
        byte[] _tree = [];
        float[] _tall = [], _age = [], _grass = [], _light = [];
        float[][] _young = [], _seed = [];
        public float[] Cover = [];                   // how much roots and leaves protect the ground, 0..1

        void AllocatePlants()
        {
            var n = N * N;
            (_tree, _tall, _age, _grass, _light, Cover) = (new byte[n], new float[n], new float[n], new float[n], new float[n], new float[n]);
            Array.Fill(_tree, None);
            _young = Species.Select(_ => new float[n]).ToArray();
            _seed = Species.Select(_ => new float[n]).ToArray();
        }

        float[][] SavePlants()
        {
            // Trees go to the finer grid as the seedlings that would come up round them; there is time for those to grow.
            for (var i = 0; i < H.Length; i++) if (_tree[i] != None) _young[_tree[i]][i] = MathF.Min(1, _young[_tree[i]][i] + .7f);
            return [_grass, Cover, .. _young];
        }

        void LoadPlants(Func<float[], int, int, float> read, float[][] was) => Rows(z =>
        {
            for (var x = 0; x < N; x++)
            {
                var i = z * N + x;
                _grass[i] = read(was[0], x, z);
                Cover[i] = read(was[1], x, z);
                for (var k = 0; k < Species.Count; k++) _young[k][i] = read(was[2 + k], x, z);
            }
        });

        float Warmth(int i) => _s.Temperature - _s.LapseRate * H[i] / 1000;

        /// <summary>How well a kind could do here, 0..1: held back by whichever thing it is shortest of, not by the average.</summary>
        float Suits(LivingSpecies s, int i, float slope, float soil)
        {
            if (Lake[i] > 0 || _marine[i] || H[i] < _sea + .8f) return 0;
            var steep = MathF.Atan(slope) * 180 / MathF.PI;
            float Like(float value, float middle, float range) { var t = (value - middle) / range; return MathF.Exp(-t * t); }
            var warm = Like(Warmth(i), s.Warm, s.WarmRange);
            var damp = Like(Wet[i], s.Damp, s.DampRange);
            var ground = Maths.SmoothStep(0, s.NeedsSoil, soil);
            var stand = 1 - Maths.SmoothStep(s.MaxSlope * .7f, s.MaxSlope, steep);
            return MathF.Min(MathF.Min(warm, damp), MathF.Min(ground, stand)) * MathF.Min(1, _s.PlantVigour);
        }

        /// <summary>Some seasons of growth after a round of weather. The land changes slowly and trees quickly, so a round only needs enough of them to keep the cover true.</summary>
        void Grow(int round, float years)
        {
            const int steps = 2;
            for (var k = 0; k < steps; k++) Season(Seed(round * 64 + k, 0x7EE), Math.Clamp(years / steps, 5, 25));
            Rows(z =>
            {
                for (var i = z * N; i < (z + 1) * N; i++) Shock[i] *= .3f;
            });
        }

        /// <summary>The land is done moving: the last three centuries or so belong to the forest alone, so its trees are as old as they look.</summary>
        public void Settle(CancellationToken cancel)
        {
            for (var k = 0; k < 40; k++) Slide(0);
            Drain();
            Flood();
            Damp();
            if (!_s.Plants) return;
            Array.Clear(Shock);
            for (var k = 0; k < 32; k++)
            {
                cancel.ThrowIfCancellationRequested();
                Season(Seed(k, 0x5E7), 10);
            }
        }

        /// <summary>
        /// One season of <paramref name="years"/>: light under the crowns, seed falling round grown trees, seedlings competing for the light, some becoming trees where there is a gap,
        /// trees growing towards what the place allows, and dying of age, want, floods and landslides.
        /// </summary>
        void Season(uint salt, float years)
        {
            var reach = Math.Clamp((int)MathF.Ceiling(4.2f / Cell), 1, 3);
            Rows(z =>
            {
                for (var x = 0; x < N; x++)
                {
                    var i = z * N + x;
                    var shade = 0f;
                    for (var dz = -reach; dz <= reach; dz++)
                        for (var dx = -reach; dx <= reach; dx++)
                        {
                            int px = x + dx, pz = z + dz;
                            if ((uint)px >= (uint)N || (uint)pz >= (uint)N) continue;
                            var j = pz * N + px;
                            if (_tree[j] == None) continue;
                            var s = Species[_tree[j]];
                            var grown = _tall[j] / s.Height;
                            var spread = MathF.Max(s.Crown * (.3f + .7f * grown), .5f * Cell);
                            var far = MathF.Sqrt(dx * dx + dz * dz) * Cell;
                            if (_tree[j] != 3) shade += .85f * grown * Math.Clamp(1.4f - far / spread, 0, 1);
                        }
                    _light[i] = MathF.Exp(-shade * 1.1f);
                }
            });

            // Seed falls mostly near its tree; a little of it, everywhere, is what the wind and the birds bring.
            for (var k = 0; k < Species.Count; k++)
            {
                var (kind, seed) = ((byte)k, _seed[k]);
                Rows(z => { for (var i = z * N; i < (z + 1) * N; i++) seed[i] = _tree[i] == kind ? _tall[i] / Species[kind].Height : 0; });
                new Smooth(seed, N).Blur(Math.Clamp((int)MathF.Round(22 / Cell), 1, 12));
            }

            Rows(z =>
            {
                Span<float> suits = stackalloc float[Species.Count];
                for (var x = 0; x < N; x++)
                {
                    var i = z * N + x;
                    float slope = SlopeAt(i), soil = LooseDepth(i);
                    var crowd = 0f;
                    for (var k = 0; k < Species.Count; k++) { suits[k] = Suits(Species[k], i, slope, soil); crowd += _young[k][i]; }
                    var kill = MathF.Min(1, Shock[i] * .5f);
                    for (var k = 0; k < Species.Count; k++)
                    {
                        var s = Species[k];
                        // A seedling's light, against what its kind can bear.
                        var lit = Maths.SmoothStep(0, 1 - .85f * s.Shade, _light[i]);
                        var want = suits[k] * lit;
                        var y = _young[k][i];
                        y += (.006f + 1.6f * _seed[k][i]) * want * (years / 10) * (1 - MathF.Min(1, crowd));
                        y += y * (want * 1.1f - .35f - .45f * crowd) * MathF.Min(s.Growth * 2, .1f) * years;
                        _young[k][i] = Math.Clamp(y * (1 - kill), 0, 1);
                    }
                    // Grass takes what light is left on ground neither too dry, cold, steep nor bare.
                    var fit = Lake[i] > 0 || _marine[i] || H[i] < _sea + .6f ? 0 : Maths.SmoothStep(-3, 3, Warmth(i)) * Maths.SmoothStep(.08f, .3f, Wet[i]) * (1 - Maths.SmoothStep(.9f, 1.4f, slope)) * Maths.SmoothStep(.01f, .14f, soil)
                        * (1 - .75f * Maths.SmoothStep(20_000, 90_000, _water[i]));
                    _grass[i] = Math.Clamp(_grass[i] + (fit * (.25f + .75f * _light[i]) - _grass[i]) * (1 - MathF.Exp(-years / 8)), 0, 1) * (1 - kill);
                }
            });

            // New trees. Neighbours may both be ready, so the one with the higher number of the two goes first: the same answer whichever core looks.
            var born = new byte[H.Length];
            Rows(z =>
            {
                for (var x = 0; x < N; x++)
                {
                    var i = z * N + x;
                    born[i] = None;
                    if (_tree[i] != None && _tree[i] != 3) continue;
                    var (best, most) = (-1, .1f);
                    for (var k = 0; k < Species.Count; k++)
                    {
                        var chance = _young[k][i] * (.55f + .9f * Hashing.Hash01(x, z, k, salt)) * (k == 3 ? .35f : 1);
                        if (chance > most) (best, most) = (k, chance);
                    }
                    if (best < 0 || best == 3 && _tree[i] == 3 || Hashing.Hash01(x, z, 9, salt) > most * .5f) continue;
                    var mine = Hashing.Hash(x, z, 17, salt);
                    var s = Species[best];
                    var room = Math.Clamp((int)MathF.Ceiling(s.Crown * 1.7f / Cell), 1, 6);
                    var free = true;
                    for (var dz = -room; dz <= room && free; dz++)
                        for (var dx = -room; dx <= room; dx++)
                        {
                            int px = x + dx, pz = z + dz;
                            if ((dx | dz) == 0 || (uint)px >= (uint)N || (uint)pz >= (uint)N) continue;
                            var j = pz * N + px;
                            var far = MathF.Sqrt(dx * dx + dz * dz) * Cell;
                            // A bush gives way to a tree, not the other way round.
                            if (_tree[j] != None && (_tree[j] != 3 || best == 3))
                            {
                                var other = Species[_tree[j]];
                                if (far < (s.Crown + other.Crown * (.35f + .65f * _tall[j] / other.Height)) * .8f) { free = false; break; }
                            }
                            else if (far < s.Crown * 1.5f && Hashing.Hash(px, pz, 17, salt) > mine && Ready(j)) { free = false; break; }
                        }
                    if (free) born[i] = (byte)best;
                }
            });
            bool Ready(int j)
            {
                for (var k = 0; k < Species.Count; k++) if (_young[k][j] > .15f) return true;
                return false;
            }

            Rows(z =>
            {
                for (var x = 0; x < N; x++)
                {
                    var i = z * N + x;
                    if (born[i] != None) (_tree[i], _tall[i], _age[i]) = (born[i], Species[born[i]].Height * .12f, 0);
                    else if (_tree[i] != None)
                    {
                        var s = Species[_tree[i]];
                        var well = Suits(s, i, SlopeAt(i), LooseDepth(i));
                        var lit = _tree[i] == 3 ? .35f + .65f * _light[i] : 1;
                        _tall[i] += MathF.Max(0, s.Height * (.3f + .7f * well) * lit - _tall[i]) * (1 - MathF.Exp(-s.Growth * well * years));
                        _age[i] += years;
                        // Dying: a small chance always, more when old, and much more where it does badly.
                        var risk = (.0018f + .02f * MathF.Max(0, _age[i] / s.Lives - .8f) + .05f * MathF.Pow(1 - well, 5)) * years + MathF.Min(1, Shock[i] * .6f);
                        if (Hashing.Hash01(x, z, 23, salt) < risk || well < .02f) (_tree[i], _tall[i], _age[i]) = (None, 0, 0);
                    }
                    var young = 0f;
                    for (var k = 0; k < Species.Count; k++) young += _young[k][i];
                    // Under crowns there are roots, whether or not the trunk stands on this point.
                    var roots = MathF.Max(1 - _light[i], MathF.Min(1, young) * .55f);
                    Cover[i] = Math.Clamp(1 - (1 - .55f * _grass[i]) * (1 - .85f * roots), 0, 1);
                }
            });
        }
    }

    /// <summary>A box blur in two passes each way, a row per task.</summary>
    readonly struct Smooth(float[] data, int n)
    {
        readonly float[] _data = data;
        readonly int _n = n;

        public void Blur(int radius)
        {
            var (a, b, side) = (_data, new float[_data.Length], _n);
            // Each pass blurs along rows and writes turned on its side, so two make both directions.
            void Pass(float[] from, float[] to) => Jobs.ParallelFor(0, side, z =>
            {
                var row = z * side;
                var sum = 0f;
                for (var x = 0; x <= Math.Min(radius, side - 1); x++) sum += from[row + x];
                for (var x = 0; x < side; x++)
                {
                    to[x * side + z] = MathF.Max(0, sum) / (2 * radius + 1);
                    if (x + radius + 1 < side) sum += from[row + x + radius + 1];
                    if (x - radius >= 0) sum -= from[row + x - radius];
                }
            });
            for (var k = 0; k < 2; k++) { Pass(a, b); Pass(b, a); }
        }
    }
}
