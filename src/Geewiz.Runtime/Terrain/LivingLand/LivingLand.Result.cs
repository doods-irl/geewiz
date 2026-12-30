using System.Numerics;

namespace Geewiz;

public static partial class LivingLand
{
    /// <summary>
    /// The layers and rules that paint this land: from what the ground really is (which layer lies on top, what grows there), rather than guessed from height and slope.
    /// The first four are the engine's usual ones in their usual places, so images already set on a terrain's layers still fit.
    /// </summary>
    public static TerrainMaterialSet Materials(LivingLandStart start)
    {
        var dry = start == LivingLandStart.Drylands;
        TerrainLayer Layer(string name, float r, float g, float b, float tiling = 4) => new() { Name = name, Color = new Vector4(r, g, b, 1), Tiling = tiling };
        MaskRange R(TerrainMask mask, float min, float max, float soft) => new(mask, min, max, soft);
        return new()
        {
            Layers =
            [
                dry ? Layer("Dry Grass", .56f, .52f, .3f) : Layer("Grass", .33f, .47f, .2f),
                dry ? Layer("Red Rock", .6f, .34f, .23f, 6) : Layer("Rock", .43f, .42f, .4f, 6),
                dry ? Layer("Sand", .85f, .66f, .43f) : Layer("Sand", .74f, .66f, .48f),
                Layer("Silt", .4f, .32f, .23f), Layer("Gravel", .55f, .53f, .5f), Layer("Forest Floor", .24f, .25f, .13f), Layer("Snow", .93f, .95f, .98f),
            ],
            Rules =
            [
                new("Bare rock", 1, 1.6f, R(TerrainMask.RockExposure, 1, 1, 1)),
                new("Loose stones", 4, 1.1f, R(TerrainMask.Gravel, 1, 1, 1)),
                new("Sand", 2, 1.2f, R(TerrainMask.Sand, 1, 1, 1)),
                new("Silt", 3, .8f, R(TerrainMask.Silt, 1, 1, 1)),
                new("Grass", 0, 2.6f, R(TerrainMask.Habitat, .9f, 1, .9f), R(TerrainMask.Canopy, 0, .3f, .7f)),
                new("Forest floor", 5, 2.2f, R(TerrainMask.Canopy, .8f, 1, .7f)),
                new("Snow", 6, 4, R(TerrainMask.Temperature, -60, -1.5f, 1.8f), R(TerrainMask.Slope, 0, 36, 10)),
                new("Plain", 3, .02f, R(TerrainMask.Slope, 0, 90, 0)),
            ],
        };
    }

    /// <summary>
    /// Puts the land on a terrain: its shape, size and paint, and what its plants need to know of soil and fresh water. Trees and rivers are lists in the result, for whoever builds the scene.
    /// Undo with <see cref="Terrain.Capture"/> and <see cref="Terrain.Restore"/>.
    /// </summary>
    /// <param name="fine">The same land built finer (see <see cref="TerrainDetailer"/>) to use as the ground; its own paint is used, and <paramref name="materials"/> is not.</param>
    public static void Apply(Terrain terrain, LivingLandResult land, TerrainMaterialSet? materials = null, TerrainDetailResult? fine = null)
    {
        if (fine is null) terrain.ApplySimulation(land.Map, materials);
        // A fork, so putting it on twice (or editing it) does not change the result it came from.
        else terrain.ApplyDetailed(new TerrainDetailResult { Data = fine.Data.Fork(), Size = fine.Size, Resolution = fine.Resolution, Layers = fine.Layers, Landscape = fine.Landscape });
        int n = land.Map.Resolution, side = Math.Min(n, 1025), step = (n - 1) / (side - 1);
        byte[] fresh = new byte[side * side], soil = new byte[side * side * 4];
        var map = land.Map;
        for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++)
            {
                int i = z * step * n + x * step, j = z * side + x;
                var water = map.Water.Data[i] > .05f || map.River.Data[i] > .6f;
                fresh[j] = water ? (byte)255 : (byte)(254 * Maths.SmoothStep(.72f, 1, map.Wetness.Data[i]));
                soil[j * 4] = (byte)(map.Mask(TerrainMask.Gravel).Data[i] * 255);
                soil[j * 4 + 1] = (byte)(map.Mask(TerrainMask.Sand).Data[i] * 255);
                soil[j * 4 + 2] = (byte)(map.Mask(TerrainMask.Silt).Data[i] * 255);
                soil[j * 4 + 3] = (byte)(map.Mask(TerrainMask.Groundwater).Data[i] * 255);
            }
        terrain.Banks = new RiparianMap(side, fresh) { Soil = soil, Extent = new Vector2(map.Size.X, map.Size.Z) };
    }

    sealed partial class World
    {
        int Inner(int x, int z) => (z + _margin) * N + x + _margin;

        /// <summary>Lowers a point's ground, layer by layer and then rock.</summary>
        void Dig(int i, float to)
        {
            var left = H[i] - to;
            if (left <= 0) return;
            _exported += left * CellArea;
            H[i] = to;
            while (left > Trace && _count[i] > 0) left -= TakeTop(i, left);
            if (left > 0) _rock[i] -= left;
        }

        /// <summary>
        /// The rivers of the finished land: the biggest stream reaching each outlet followed up to its spring, then the streams that join it, each a smooth line with a bed cut to the depth
        /// and width its water needs (which grow as the square root and a smaller power of it, as measured on real rivers).
        /// </summary>
        List<ErosionRiver> Rivers(float[] gathered)
        {
            const float least = 90_000;                      // nine hectares of rained-on land make a stream
            var into = new int[H.Length];                    // the biggest stream joining each point
            Array.Fill(into, -1);
            for (var o = _order.Length - 1; o >= 0; o--)
            {
                var i = _order[o];
                if (_to[i] is var t && t >= 0 && gathered[i] >= least && (into[t] < 0 || gathered[i] > gathered[into[t]])) into[t] = i;
            }
            bool Inside(int i) { int x = i % N - _margin, z = i / N - _margin; return x >= 0 && z >= 0 && x < _kept && z < _kept; }

            var mouths = new List<int>();
            foreach (var i in _order)
                if (gathered[i] >= least && !_marine[i] && (_to[i] < 0 || _marine[_to[i]] || into[_to[i]] != i)) mouths.Add(i);
            var rivers = new List<ErosionRiver>();
            foreach (var mouth in mouths.OrderByDescending(i => gathered[i]).ThenBy(i => i))
            {
                var path = new List<int>();
                if (_to[mouth] >= 0) path.Add(_to[mouth]);   // reach the river it joins, or the sea
                for (var i = mouth; i >= 0; i = into[i]) path.Add(i);
                path.Reverse();
                // The stretch on the map (a river may cross its corner twice; the longest stretch is kept).
                var (from, length) = (0, 0);
                for (var a = 0; a < path.Count;)
                {
                    if (!Inside(path[a])) { a++; continue; }
                    var b = a;
                    while (b < path.Count && Inside(path[b])) b++;
                    if (b - a > length) (from, length) = (a, b - a);
                    a = b;
                }
                if (length * Cell < MathF.Max(70, 12 * Cell)) continue;
                path = path.GetRange(from, length);

                // Rounded off: the grid only knows eight directions.
                var line = path.Select(i => new Vector2(i % N, i / N)).ToArray();
                var rounds = Math.Clamp((int)(18 / Cell), 3, 10);
                for (var k = 0; k < rounds; k++)
                {
                    var next = (Vector2[])line.Clone();
                    for (var i = 1; i < line.Length - 1; i++) next[i] = line[i] * .5f + (line[i - 1] + line[i + 1]) * .25f;
                    line = next;
                }
                var level = float.MaxValue;
                var stride = Math.Max(1, (int)MathF.Round(8 / Cell));
                var points = new List<Vector3>();
                List<float> widths = [], depths = [];
                for (var k = 0; k < line.Length; k++)
                {
                    var i = path[k];
                    var q = gathered[i];
                    var width = Math.Clamp(.0042f * MathF.Sqrt(q), 1, 60);
                    var depth = Math.Clamp(.055f * MathF.Pow(q * 1e-4f, .38f), .15f, 4);
                    var still = Lake[i] > 0;
                    var here = (int)(line[k].Y + .5f) * N + (int)(line[k].X + .5f);
                    level = MathF.Min(level, still ? _level[i] : MathF.Min(H[here], H[i]) - depth * .25f);
                    level = MathF.Max(level, _sea);
                    if (_s.CutRivers && !still && !_marine[i])
                    {
                        // The bed: a bowl as wide as the water, and always at least a point across so the water is not left standing on the ground.
                        var half = MathF.Max(width * .5f, Cell * 1.05f);
                        var reach = (int)MathF.Ceiling(half / Cell + 1.5f);
                        for (var dz = -reach; dz <= reach; dz++)
                            for (var dx = -reach; dx <= reach; dx++)
                            {
                                int x = (int)MathF.Round(line[k].X) + dx, z = (int)MathF.Round(line[k].Y) + dz;
                                if ((uint)x >= (uint)N || (uint)z >= (uint)N) continue;
                                var off = Vector2.Distance(new(x, z), line[k]) * Cell / half;
                                if (off < 1) Dig(z * N + x, level - depth * (1 - off * off * .8f));
                                // Banks slope up from the water rather than standing as walls.
                                else Dig(z * N + x, level + (off - 1) * half * .75f + .1f);
                            }
                    }
                    if (k % stride != 0 && k != line.Length - 1) continue;
                    points.Add(new Vector3((line[k].X - _margin) * Cell - _s.Width / 2, level, (line[k].Y - _margin) * Cell - _s.Width / 2));
                    widths.Add(width);
                    depths.Add(depth);
                }
                if (points.Count < 4) continue;
                rivers.Add(new ErosionRiver(points, widths, depths.Average(), Depths: depths));
                if (rivers.Count >= 24) break;
            }
            return rivers;
        }

        public LivingLandResult Finish(CancellationToken cancel)
        {
            var gathered = new float[H.Length];
            for (var i = 0; i < H.Length; i++) gathered[i] = _rain[i] * CellArea;
            for (var o = _order.Length - 1; o >= 0; o--) if (_to[_order[o]] is var t && t >= 0) gathered[t] += gathered[_order[o]];
            var rivers = Rivers(gathered);
            cancel.ThrowIfCancellationRequested();

            var n = _kept;
            var balance = new LivingLandBalance(_before, Volume(), _uplifted, _exported, _grown);
            // Without a sea the lowest ground is the terrain's base.
            var lowest = float.MaxValue;
            var highest = 0f;
            for (var z = 0; z < n; z++)
                for (var x = 0; x < n; x++) { var h = H[Inner(x, z)]; lowest = MathF.Min(lowest, h); highest = MathF.Max(highest, h); }
            var down = _s.SeaLevel > 0 || _s.Start == LivingLandStart.ThisTerrain ? MathF.Min(0, lowest) : lowest;
            var top = MathF.Ceiling(MathF.Max(highest - down, 1) + .5f);
            var size = new Vector3(_s.Width, top, _s.Width);

            float[] Kept(Func<int, float> value)
            {
                var part = new float[n * n];
                Jobs.ParallelFor(0, n, z => { for (var x = 0; x < n; x++) part[z * n + x] = value(Inner(x, z)); });
                return part;
            }
            var shares = Kept(i => Math.Clamp((H[i] - down) / top, 0, 1));
            var settled = Kept(i => { var sum = 0f; for (var l = 0; l < _count[i]; l++) if (_kind[i * Deep + l] is GroundKind.Sand or GroundKind.Silt) sum += _thick[i * Deep + l]; return sum; });
            var sea = _s.SeaLevel > 0 ? (_s.SeaLevel - down) / top : 0;
            var climate = new TerrainSimulationSettings
            {
                Seed = _s.Seed, Resolution = n, Size = size, SeaLevel = sea, Rain = MathF.Max(_s.Rain, .05f), WindDegrees = _s.WindDegrees, SeaTemperature = _s.Temperature, LapseRate = _s.LapseRate,
                BaseElevation = down, Iterations = 0, ThermalPasses = 0,
            };
            var map = TerrainSimulator.Describe(shares, n, size, climate, settled);

            // Everything the run knows for itself replaces what would otherwise be worked out from the shape.
            var ground = new float[n * n * 4];
            Field2D Field() => new(n, n);
            var (rockBare, gravel, sand, silt) = (Field(), Field(), Field(), Field());
            Jobs.ParallelFor(0, n, z =>
            {
                Span<float> seen = stackalloc float[4];
                for (var x = 0; x < n; x++)
                {
                    int i = Inner(x, z), j = z * n + x;
                    seen.Clear();
                    // What shows: the top hand's breadth of the stack, and rock through whatever is thinner than that.
                    var left = .12f;
                    for (var l = _count[i] - 1; l >= 0; l--)
                    {
                        var (kind, thick) = (_kind[i * Deep + l], _thick[i * Deep + l]);
                        ground[j * 4 + (int)kind] += thick;
                        var part = MathF.Min(left, thick);
                        seen[(int)kind] += part / .12f;
                        left -= part;
                    }
                    rockBare.Data[j] = left / .12f;
                    gravel.Data[j] = seen[0];
                    sand.Data[j] = seen[1];
                    silt.Data[j] = MathF.Min(1, seen[2] + seen[3]);
                    map.Wetness.Data[j] = Wet[i];
                    map.Sediment.Data[j] = Math.Clamp(settled[j] / 2, 0, 1);
                    map.SoilDepth.Data[j] = Math.Clamp(LooseDepth(i) / 1.5f, 0, 1);
                    map.Moisture.Data[j] = Math.Clamp(_rain[i] / 2, 0, 1);
                    map.River.Data[j] = 0;
                }
            });
            // Where rivers run, from the rivers themselves.
            foreach (var river in rivers)
                for (var k = 1; k < river.Points.Count; k++)
                {
                    var (a, b) = (river.Points[k - 1], river.Points[k]);
                    var steps = Math.Max(1, (int)(Vector3.Distance(a, b) / Cell * 2));
                    for (var q = 0; q <= steps; q++)
                    {
                        var p = Vector3.Lerp(a, b, q / (float)steps);
                        float gx = (p.X + _s.Width / 2) / Cell, gz = (p.Z + _s.Width / 2) / Cell, half = MathF.Max(river.Widths[k] * .5f / Cell, .7f);
                        var reach = (int)MathF.Ceiling(half + 1);
                        for (var z = (int)gz - reach; z <= (int)gz + reach + 1; z++)
                            for (var x = (int)gx - reach; x <= (int)gx + reach + 1; x++)
                            {
                                if ((uint)x >= (uint)n || (uint)z >= (uint)n) continue;
                                var off = MathF.Sqrt((x - gx) * (x - gx) + (z - gz) * (z - gz));
                                map.River.Data[z * n + x] = MathF.Max(map.River.Data[z * n + x], Math.Clamp(half + .5f - off, 0, 1));
                            }
                    }
                }

            var sun = Vector3.Normalize(new Vector3(-.4f, 1, .55f));
            var hard = new Field2D(n, n, Kept(i => Math.Clamp(Hardness(i, _rock[i]) / MathF.Max(1, _s.BedContrast * 1.5f), 0, 1)));
            var lit = Field().Fill((x, z) =>
            {
                var i = Inner(x, z);
                var normal = Vector3.Normalize(new Vector3((H[Math.Max(i - 1, 0)] - H[Math.Min(i + 1, H.Length - 1)]) / (2 * Cell), 1, (H[Math.Max(i - N, 0)] - H[Math.Min(i + N, H.Length - 1)]) / (2 * Cell)));
                return Math.Clamp(Vector3.Dot(normal, sun), 0, 1);
            });
            map.Geology = [hard, rockBare, lit, new(n, n, Kept(i => _grass[i])), new(n, n, Kept(i => 1 - _light[i]))];
            map.Subsoil = [gravel, sand, silt, new(n, n, Kept(i => Maths.SmoothStep(.5f, 1, Wet[i]))), Field()];

            var trees = new List<LivingTree>();
            for (var z = 0; z < n; z++)
                for (var x = 0; x < n; x++)
                {
                    int i = Inner(x, z), j = z * n + x;
                    if (_tree[i] == None || map.River.Data[j] > .15f || map.Water.Data[j] > .05f) continue;
                    var s = Species[_tree[i]];
                    var grown = _tall[i] / s.Height;
                    if (grown < .14f) continue;
                    // Off the grid, so rows of points do not show as rows of trees.
                    float jx = Hashing.Hash01(x, z, 1, (uint)_s.Seed + 9) - .5f, jz = Hashing.Hash01(x, z, 2, (uint)_s.Seed + 9) - .5f, half = _s.Width / 2;
                    trees.Add(new LivingTree(_tree[i], Math.Clamp((x + jx * .9f) * Cell - half, -half, half), Math.Clamp((z + jz * .9f) * Cell - half, -half, half), Math.Clamp(grown, 0, 1)));
                }
            if (trees.Count > _s.MostTrees)
            {
                // Too many to draw: bushes go first, then an even share of the trees from everywhere, so the shape of the woods stays.
                var tall = trees.Count(t => t.Species != 3);
                float keepTall = MathF.Min(1, _s.MostTrees * .85f / Math.Max(tall, 1)), keepLow = MathF.Min(1, (_s.MostTrees - tall * keepTall) / Math.Max(trees.Count - tall, 1));
                var at = 0;
                trees = trees.Where(t => Hashing.Unit(Hashing.Mix((uint)at++ + 4001u)) < (t.Species == 3 ? keepLow : keepTall)).Take(_s.MostTrees).ToList();
            }

            // The arrays the columns are read from stay alive with the result; nothing else of the run does.
            var (thick0, kind0, count0, inner, wide) = (_thick, _kind, _count, _margin, N);
            GroundLayer[] Column(int j)
            {
                var i = (j / n + inner) * wide + j % n + inner;
                return [.. Enumerable.Range(0, count0[i]).Select(l => new GroundLayer(kind0[i * Deep + l], thick0[i * Deep + l]))];
            }
            if (down != 0) rivers = [.. rivers.Select(r => r with { Points = [.. r.Points.Select(p => p with { Y = p.Y - down })] })];
            return new LivingLandResult
            {
                Map = map, Rocks = Rocks(), Stoniness = _s.Rocks, Trees = trees, Rivers = rivers, Balance = balance, Ground = ground, Discharge = Kept(i => _water[i]), SeaLevel = _s.SeaLevel > 0 ? _s.SeaLevel - down : -1, Columns = Column,
            };
        }
    }
}
