using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The rocks and dead wood of a Living Land, each where it would come to be: bedrock breaking through where soil is thin, blocks under the cliffs they fell from, rounded stones in and
/// beside rivers, now and then a boulder left in a meadow by ice, trunks where trees stand and where floods left them. The models are made by <see cref="RockMaker"/> and saved in the project.
/// </summary>
public static class LivingLandStones
{
    public const string Folder = LivingLandDressing.Folder + "Rocks/";
    public const string RocksName = "Living Land Rocks", RubbleName = "Living Land Rubble", DeadwoodName = "Living Land Deadwood";

    /// <summary>What a thing is, which of its shapes, where it lies (the terrain's own space), how big, and whether it is damp enough there for moss.</summary>
    public readonly record struct Stone(RockKind Kind, int Shape, float X, float Z, float Size, bool Mossy);

    /// <summary>A fallen trunk or a stump: where, how long, and which way it lies.</summary>
    public readonly record struct Timber(bool Stump, int Shape, float X, float Z, float Size, float Turn);

    static int Shapes(RockKind kind) => kind is RockKind.Boulder or RockKind.Outcrop ? 4 : 3;
    static bool Small(RockKind kind) => kind is RockKind.Shard or RockKind.Cobble;
    static string Model(RockKind kind, int shape) => $"{Folder}{kind} {shape + 1}.obj";
    static string Model(bool stump, int shape) => $"{Folder}{(stump ? "Stump" : "Log")} {shape + 1}.obj";

    /// <summary>Makes the models a project does not have yet.</summary>
    internal static void Install(string root)
    {
        var wanted = new List<(string File, Func<Mesh> Make)>();
        foreach (var kind in Enum.GetValues<RockKind>())
            for (var s = 0; s < Shapes(kind); s++)
            {
                var (k, shape) = (kind, s);
                wanted.Add((Model(kind, s), () => RockMaker.Make(k, shape + 1, k == RockKind.Outcrop ? 5 : k is RockKind.Boulder or RockKind.Slab ? 4 : 3)));
            }
        for (var s = 0; s < 3; s++)
        {
            var shape = s;
            wanted.Add((Model(false, s), () => RockMaker.Timber(shape + 1, false)));
            wanted.Add((Model(true, s), () => RockMaker.Timber(shape + 1, true)));
        }
        Jobs.ParallelFor(0, wanted.Count, i =>
        {
            if (Path.Combine(root, wanted[i].File) is var file && !File.Exists(file)) RockMaker.SaveObj(wanted[i].Make(), file);
        });
    }

    /// <summary>Where the stones lie. The same land and settings give the same stones. <paramref name="amount"/> 1 is about what such country has.</summary>
    public static List<Stone> Lay(LivingLandResult land, LivingLandSite site, bool dry, int seed, float amount)
    {
        var stones = new List<Stone>();
        if (amount <= 0) return stones;
        float width = land.Map.Size.X, half = width / 2;
        var salt = (uint)seed * 4211 + 77;
        var drift = seed * 91.3f;
        void Try(RockKind kind, float cell, int pass, float smallest, float largest, float falling, Func<float, float, float, float> chance)
        {
            var n = (int)(width / cell);
            var rows = new List<Stone>[n];
            Jobs.ParallelFor(0, n, j =>
            {
                var row = rows[j] = [];
                for (var i = 0; i < n; i++)
                {
                    float x = (i + Hashing.Hash01(i, j, pass, salt)) * cell - half, z = (j + Hashing.Hash01(i, j, pass + 1, salt)) * cell - half;
                    if (land.SeaLevel > 0 && site.Height(x, z) < land.SeaLevel - .3f || site.Deep(x, z) > .5f) continue;
                    var slope = site.Slope(x, z);
                    if (slope > 62 || Hashing.Hash01(i, j, pass + 2, salt) >= chance(x, z, slope) * amount) continue;
                    // Many small and few large, as broken stone always is.
                    var size = Math.Clamp(smallest * MathF.Pow(MathF.Max(.004f, Hashing.Hash01(i, j, pass + 3, salt)), -falling), smallest, largest);
                    if (size > .5f && site.Smoothly(site.Trail, LivingLandSite.Fine, x, z) > .1f) continue;
                    var damp = site.Wet(x, z) * .7f + site.Shaded(x, z) * .5f + Hashing.Hash01(i, j, pass + 5, salt) * .3f;
                    row.Add(new(kind, (int)(Hashing.Hash01(i, j, pass + 4, salt) * Shapes(kind)), x, z, size, !dry && damp > .62f));
                }
            });
            foreach (var row in rows) stones.AddRange(row);
        }
        float Water(float x, float z) => site.Smoothly(site.Water, LivingLandSite.Grid, x, z);
        float Fallen(float x, float z) => site.Smoothly(site.Scree, LivingLandSite.Grid, x, z);
        // Stones come in company: thick in some places, none in most.
        float Patch(float x, float z, float size) => Maths.SmoothStep(.48f, .72f, .5f + .85f * Noise.Perlin(x / size + drift, z / size - drift));

        Try(RockKind.Outcrop, 21, 10, 1.7f, 6.5f, .42f, (x, z, slope) => Water(x, z) > .9f ? 0 :
            (1 - Maths.SmoothStep(.08f, .4f, site.Soil(x, z))) * Maths.SmoothStep(8, 24, slope) * (.12f + .5f * Patch(x, z, 60)) + .05f * Patch(x, z, 140) * Maths.SmoothStep(5, 16, slope));
        // Rock the river has washed bare, along the banks it cuts.
        float Cut(float x, float z) => site.Smoothly(site.Shore, LivingLandSite.Fine, x, z) * (1 - site.Smoothly(site.Bar, LivingLandSite.Fine, x, z)) * Maths.SmoothStep(-1.5f, 0, site.Smoothly(site.Edge, LivingLandSite.Fine, x, z));
        Try(RockKind.Slab, 13, 20, .9f, 3.2f, .4f, (x, z, slope) => .55f * Cut(x, z) * Patch(x, z, 34) + (Water(x, z) > 1 ? 0 : .22f * (1 - Maths.SmoothStep(.1f, .5f, site.Soil(x, z))) * Patch(x, z, 45) + .1f * Fallen(x, z)));
        Try(RockKind.Boulder, 6.5f, 30, .45f, 3.6f, .46f, (x, z, slope) => .55f * Fallen(x, z) * (.35f + .65f * Patch(x, z, 26)) + .3f * Cut(x, z) * Patch(x, z, 22) + .012f + .07f * Patch(x, z, 75));
        Try(RockKind.Shard, 3.1f, 40, .16f, .95f, .42f, (x, z, slope) => .7f * Fallen(x, z) * (.3f + .7f * Patch(x, z, 15)) + .004f);
        Try(RockKind.Cobble, 2.3f, 50, .13f, .85f, .4f, (x, z, slope) => Maths.SmoothStep(.4f, .9f, site.Smoothly(site.Shore, LivingLandSite.Fine, x, z)) * (.06f + .75f * Patch(x, z, 13)));

        // What broke off the big ones lies round them.
        var count = stones.Count;
        for (var i = 0; i < count; i++)
        {
            var big = stones[i];
            if (big.Size < 1.3f || Small(big.Kind)) continue;
            var pieces = (int)(Hashing.Hash01(i, 1, 60, salt) * 7 * MathF.Min(1, amount));
            for (var k = 0; k < pieces; k++)
            {
                float turn = Hashing.Hash01(i, k, 61, salt) * MathF.Tau, far = big.Size * (.9f + 1.3f * Hashing.Hash01(i, k, 62, salt));
                float x = big.X + MathF.Cos(turn) * far, z = big.Z + MathF.Sin(turn) * far;
                if (MathF.Abs(x) > half || MathF.Abs(z) > half || site.Slope(x, z) > 58) continue;
                stones.Add(new(k % 3 == 0 ? RockKind.Boulder : RockKind.Shard, (int)(Hashing.Hash01(i, k, 63, salt) * 3), x, z, big.Size * (.1f + .26f * Hashing.Hash01(i, k, 64, salt)), big.Mossy));
            }
        }
        const int most = 60_000;
        if (stones.Count > most)
        {
            var keep = most / (float)stones.Count;
            var at = 0;
            stones = [.. stones.Where(s => s.Size > .9f || Hashing.Hash01(at++, 7, 65, salt) < keep)];
        }
        return stones;
    }

    /// <summary>Trunks that fell where trees stand, stumps, and drift left along the water.</summary>
    public static List<Timber> Fall(LivingLandResult land, LivingLandSite site, IReadOnlyList<LivingLandFlora.Plant> plants, int seed, float amount)
    {
        var timber = new List<Timber>();
        var salt = (uint)seed * 733 + 9;
        float half = land.Map.Size.X / 2 - 4;
        for (var i = 0; i < plants.Count; i++)
        {
            var plant = plants[i];
            if (!LivingLandFlora.IsTall(plant.Kind)) continue;
            var lot = Hashing.Hash01(i, 0, 1, salt) / MathF.Max(amount, .01f);
            if (lot > .06f) continue;
            float turn = Hashing.Hash01(i, 0, 2, salt) * MathF.Tau, far = 2.2f + 3.5f * Hashing.Hash01(i, 0, 3, salt);
            float x = plant.X + MathF.Cos(turn) * far, z = plant.Z + MathF.Sin(turn) * far;
            if (MathF.Abs(x) > half || MathF.Abs(z) > half || site.Slope(x, z) > 34 || site.Smoothly(site.Trail, LivingLandSite.Fine, x, z) > .1f) continue;
            var stump = lot > .043f;
            timber.Add(new(stump, (int)(Hashing.Hash01(i, 0, 4, salt) * 3), x, z, stump ? .55f + .5f * Hashing.Hash01(i, 0, 5, salt) : 1.7f + 2.4f * Hashing.Hash01(i, 0, 5, salt), Hashing.Hash01(i, 0, 6, salt) * MathF.Tau));
        }
        foreach (var river in land.Rivers)
            for (var k = 2; k < river.Points.Count - 1; k++)
            {
                if (Hashing.Hash01(k, river.Points.Count, 8, salt) > .13f * amount) continue;
                var along = Vector3.Normalize(river.Points[k + 1] - river.Points[k - 1]);
                var side = Hashing.Hash01(k, river.Points.Count, 9, salt) < .5f ? -1 : 1;
                var off = river.Widths[k] * (.38f + .3f * Hashing.Hash01(k, river.Points.Count, 10, salt)) * side;
                float x = river.Points[k].X - along.Z * off, z = river.Points[k].Z + along.X * off;
                if (MathF.Abs(x) > half || MathF.Abs(z) > half) continue;
                timber.Add(new(false, k % 3, x, z, 1.4f + 1.6f * Hashing.Hash01(k, river.Points.Count, 11, salt), MathF.Atan2(-along.Z, along.X) + (Hashing.Hash01(k, river.Points.Count, 12, salt) - .5f) * 1.1f));
            }
        return timber;
    }

    /// <summary>Puts them on the terrain as painted layers. Part of the caller's undo step.</summary>
    internal static void Stand(IEditorContext editor, Terrain terrain, Entity ground, string root, List<Stone> stones, List<Timber> timber, bool dry)
    {
        var world = ground.Transform.WorldMatrix();
        string? There(string name) => File.Exists(Path.Combine(root, LivingLandDressing.Folder, name)) ? LivingLandDressing.Folder + name : null;
        var rock = terrain.Layers.FirstOrDefault(l => l.Name is "Rock" or "Red Rock");
        var mossy = terrain.Layers.FirstOrDefault(l => l.Name == "Moss" && l.Texture is not null) ?? terrain.Layers.FirstOrDefault(l => l.IsMeadow);
        var moss = mossy?.Texture;
        float[] mossTint = mossy is { Color: var green } ? [green.X, green.Y, green.Z, 1] : [1, 1, 1, 1];
        Dictionary<string, string> Pictures(params (string Slot, string? File)[] all) => all.Where(p => p.File is not null).ToDictionary(p => p.Slot, p => p.File!);

        foreach (var small in new[] { false, true })
        {
            var palette = new List<ScatterBrush>();
            var number = new Dictionary<(RockKind, int, bool), int>();
            foreach (var kind in Enum.GetValues<RockKind>().Where(k => Small(k) == small))
                foreach (var damp in dry ? [false] : new[] { false, true })
                    for (var s = 0; s < Shapes(kind); s++)
                    {
                        number[(kind, s, damp)] = palette.Count;
                        var tint = rock?.Color ?? Vector4.One;
                        var shade = kind == RockKind.Cobble ? .86f : 1;
                        palette.Add(new ScatterBrush
                        {
                            Name = $"{(damp ? "Mossy " : "")}{kind} {s + 1}", Model = Model(kind, s), Shader = "Rock", AlignToSlope = kind != RockKind.Outcrop, Sink = kind switch { RockKind.Outcrop => .3f, RockKind.Cobble => .12f, _ => .16f },
                            Tilt = kind == RockKind.Outcrop ? 4 : 14, MinScale = 1, MaxScale = 1, Spacing = .6f,
                            Levels = kind == RockKind.Outcrop ? [new() { Distance = 45, Detail = .22f }, new() { Distance = 120, Detail = .06f }, new() { Distance = 330, Detail = .015f }] : small ? [new() { Distance = 12, Detail = .25f }, new() { Distance = 32, Detail = .07f }] : [new() { Distance = 22, Detail = .22f }, new() { Distance = 65, Detail = .06f }, new() { Distance = 200, Detail = .02f }],
                            Properties = new()
                            {
                                ["Color"] = [tint.X * shade, tint.Y * shade, tint.Z * shade, 1], ["Size"] = [kind == RockKind.Outcrop ? 3.4f : small ? 1.3f : 2.2f],
                                ["MossTint"] = mossTint, ["Mossy"] = [damp ? .72f : dry || kind == RockKind.Cobble ? 0 : .2f], ["Lichen"] = [kind == RockKind.Cobble ? .08f : dry ? .15f : .4f], ["Variation"] = [kind == RockKind.Cobble ? .55f : .3f],
                            },
                            Textures = Pictures(("Stone", rock?.Texture), ("Relief", rock?.NormalMap), ("Packed", rock?.SurfaceMap), ("Moss", moss)),
                        });
                    }
            var random = new RandomStream(small ? 21ul : 20ul);
            var items = new List<ScatterInstance>();
            foreach (var stone in stones)
            {
                if (Small(stone.Kind) != small) continue;
                var at = new Vector3(stone.X, 0, stone.Z);
                var (point, normal) = (Vector3.Transform(at with { Y = terrain.HeightAtLocal(stone.X, stone.Z) }, world), Vector3.UnitY);
                if (terrain.TryGround(point, out _, out var up)) normal = Vector3.Normalize(Vector3.Lerp(Vector3.UnitY, up, .7f));
                var index = number[(stone.Kind, stone.Shape, stone.Mossy && !dry)];
                var placed = palette[index].Place(index, point, normal, random);
                items.Add(placed with { Scale = stone.Size, Position = point - normal * (palette[index].Sink * stone.Size) });
            }
            Add(editor, ground, small ? RubbleName : RocksName, palette, items, small ? 130 : 1500);
        }

        var logs = new List<ScatterBrush>();
        for (var s = 0; s < 6; s++)
            logs.Add(new ScatterBrush
            {
                Name = s < 3 ? $"Log {s + 1}" : $"Stump {s - 2}", Model = Model(s >= 3, s % 3), Shader = "Rock", AlignToSlope = true, Sink = s < 3 ? .05f : .02f, RandomYaw = false, MinScale = 1, MaxScale = 1,
                Levels = [new() { Distance = 30, Detail = .4f }, new() { Distance = 80, Detail = .15f }],
                Properties = new() { ["Color"] = [.78f, .72f, .66f, 1], ["Wrapped"] = [1], ["MossTint"] = mossTint, ["Mossy"] = [dry ? 0 : .62f], ["Lichen"] = [.3f], ["Variation"] = [.5f] },
                Textures = Pictures(("Stone", There("jolcham_oak_bark_01_diff_2k.jpg")), ("Relief", There("jolcham_oak_bark_01_nor_gl_1k.jpg")), ("Moss", moss)),
            });
        var chance = new RandomStream(22);
        var fallen = new List<ScatterInstance>();
        foreach (var log in timber)
        {
            var point = Vector3.Transform(new Vector3(log.X, terrain.HeightAtLocal(log.X, log.Z), log.Z), world);
            var normal = terrain.TryGround(point, out _, out var up) ? up : Vector3.UnitY;
            if (log.Stump) normal = Vector3.UnitY;
            var index = log.Shape + (log.Stump ? 3 : 0);
            var placed = logs[index].Place(index, point, normal, chance);
            fallen.Add(placed with { Scale = log.Size, Position = point - normal * (logs[index].Sink * log.Size), Rotation = Quaternion.Normalize(placed.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, log.Turn)) });
        }
        Add(editor, ground, DeadwoodName, logs, fallen, 260);
    }

    static void Add(IEditorContext editor, Entity ground, string name, List<ScatterBrush> palette, List<ScatterInstance> items, float distance)
    {
        if (items.Count == 0) return;
        var layer = editor.Scenes.CreateEntity(name, ground, e => e.Add(new PaintedInstances { Palette = palette, DrawDistance = distance })).Get<PaintedInstances>()!;
        NatureTools.EnsureFile(editor, layer);
        void Swap(List<ScatterInstance> add, List<ScatterInstance> remove)
        {
            layer.Apply(add, remove);
            layer.Save();
            editor.Scenes.MarkDirty();
        }
        editor.Undo.Execute("Lay Living Land Stones", () => Swap(items, []), () => Swap([], items));
    }
}
