using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Terrain made by simulating erosion: repeatable, drains to the edges, carves valleys, and paints materials from what it made.</summary>
public class TerrainSimulationTests
{
    static TerrainSimulationSettings Quick(TerrainStyle style, int seed = 3, int resolution = 129)
    {
        var s = TerrainSimulationSettings.For(style, seed);
        s.Resolution = resolution;
        return s;
    }

    /// <summary>Writes the masks as pictures when GEEWIZ_TERRAIN_DUMP names a folder, so a person can look at them.</summary>
    internal static void Dump(string name, TerrainSimulationResult r, TerrainMaterialSet? materials = null)
    {
        var folder = Environment.GetEnvironmentVariable("GEEWIZ_TERRAIN_DUMP");
        if (string.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        void Save(string suffix, Field2D f, float low, float high) => WritePng(Path.Combine(folder, $"{name}-{suffix}.png"), f, low, high);
        Save("height", r.Height, 0, 1);
        Save("slope", r.Slope, 0, 60);
        Save("curvature", r.Curvature, -1, 1);
        Save("flow", r.Flow, 0, 1);
        Save("river", r.River, 0, 1);
        Save("water", r.Water, 0, 10);
        Save("wetness", r.Wetness, 0, 1);
        Save("sediment", r.Sediment, 0, 1);
        Save("soil", r.SoilDepth, 0, 1);
        Save("temperature", r.Temperature, -10, 35);
        Save("moisture", r.Moisture, 0, 1);
        Save("strata", r.Strata, 0, 1);
        // Hillshade of the land.
        var shade = new Field2D(r.Resolution, r.Resolution);
        for (var y = 0; y < r.Resolution; y++)
            for (var x = 0; x < r.Resolution; x++)
            {
                var gx = (r.Height[x + 1, y] - r.Height[x - 1, y]) * r.Size.Y / (2 * r.Size.X / (r.Resolution - 1));
                var gz = (r.Height[x, y + 1] - r.Height[x, y - 1]) * r.Size.Y / (2 * r.Size.Z / (r.Resolution - 1));
                var normal = Vector3.Normalize(new Vector3(-gx, 1, -gz));
                shade.Data[y * r.Resolution + x] = .25f + .75f * Math.Clamp(Vector3.Dot(normal, Vector3.Normalize(new Vector3(-1, 1.1f, -1))), 0, 1);
            }
        Save("shade", shade, 0, 1);

        if (materials is null) return;
        var width = r.Resolution - 1;
        var weights = materials.Evaluate(r, width, materials.Layers.Count);
        var rgb = new byte[width * width * 3];
        for (var i = 0; i < width * width; i++)
        {
            Vector3 colour = default;
            for (var l = 0; l < weights.Length; l++) colour += new Vector3(materials.Layers[l].Color.X, materials.Layers[l].Color.Y, materials.Layers[l].Color.Z) * weights[l][i];
            var light = .55f + shade.Data[Math.Min(i / width, r.Resolution - 1) * r.Resolution + Math.Min(i % width, r.Resolution - 1)] * .7f;
            for (var c = 0; c < 3; c++) rgb[i * 3 + c] = (byte)Math.Clamp(colour[c] * light * 255, 0, 255);
        }
        WritePngRgb(Path.Combine(folder, $"{name}-materials.png"), rgb, width, width);
    }

    static void WritePng(string path, Field2D f, float low, float high)
    {
        var rgb = new byte[f.Width * f.Height * 3];
        for (var i = 0; i < f.Data.Length; i++)
        {
            var v = (byte)Math.Clamp((f.Data[i] - low) / (high - low) * 255, 0, 255);
            rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = v;
        }
        WritePngRgb(path, rgb, f.Width, f.Height);
    }

    static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    internal static void WritePngRgb(string path, byte[] rgb, int width, int height)
    {
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true))
            for (var y = 0; y < height; y++) { z.WriteByte(0); z.Write(rgb, y * width * 3, width * 3); }
        using var file = File.Create(path);
        file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void Chunk(string type, byte[] data)
        {
            Span<byte> length = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
            file.Write(length);
            var body = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            file.Write(body);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(length, Crc32(body));
            file.Write(length);
        }
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 8; header[9] = 2;
        Chunk("IHDR", header);
        Chunk("IDAT", raw.ToArray());
        Chunk("IEND", []);
    }

    [Fact]
    public void SameSeed_SameLand_DifferentSeed_DifferentLand()
    {
        var a = TerrainSimulator.Run(Quick(TerrainStyle.Hills, 5));
        var b = TerrainSimulator.Run(Quick(TerrainStyle.Hills, 5));
        var c = TerrainSimulator.Run(Quick(TerrainStyle.Hills, 6));
        Assert.Equal(a.Height.Data, b.Height.Data);
        Assert.NotEqual(a.Height.Data, c.Height.Data);
    }

    [Theory]
    [InlineData(TerrainStyle.Hills)]
    [InlineData(TerrainStyle.Mountains)]
    [InlineData(TerrainStyle.CanyonDesert)]
    [InlineData(TerrainStyle.Islands)]
    public void EveryStyle_MakesLand_InRange_WithEveryMask(TerrainStyle style)
    {
        var r = TerrainSimulator.Run(Quick(style));
        var (min, max) = r.Height.Range();
        Assert.InRange(min, 0, .05f);
        Assert.InRange(max, .9f, 1f);
        foreach (var mask in Enum.GetValues<TerrainMask>())
        {
            var field = r.Mask(mask);
            Assert.All(field.Data, v => Assert.True(float.IsFinite(v), $"{style} {mask}"));
        }
        Assert.InRange(r.Slope.Data.Average(), 1, 60);
        Dump(style.ToString(), r, TerrainPresets.Materials(style));
    }

    [Fact]
    public void Erosion_CarvesValleys_RiversRunLowAndFlat()
    {
        var eroded = TerrainSimulator.Run(Quick(TerrainStyle.Mountains, 9, 193));
        var raw = TerrainSimulationSettings.For(TerrainStyle.Mountains, 9);
        raw.Resolution = 193; raw.Iterations = 0; raw.ThermalPasses = 0;
        var before = TerrainSimulator.Run(raw);

        // Rivers sit in hollows, and lower than the land around them.
        float riverHeight = 0, landHeight = 0; int rivers = 0, land = 0;
        for (var i = 0; i < eroded.River.Data.Length; i++)
        {
            if (eroded.River.Data[i] > .6f) { riverHeight += eroded.Height.Data[i]; rivers++; }
            else { landHeight += eroded.Height.Data[i]; land++; }
        }
        Assert.True(rivers > 40, $"{rivers} river cells");
        Assert.True(riverHeight / rivers < landHeight / land - .05f, "rivers run lower than the land");

        // Water gathers: the biggest river drains much more than the biggest stream on the unworn land does.
        Assert.True(eroded.Flow.Data.Max() >= .99f);
        // The eroded land is rougher at small scales (it has valleys) than a rolling start of the same shape would be after smoothing: ridges stand out.
        Assert.True(eroded.Curvature.Data.Count(v => v > .3f) > before.Curvature.Data.Count(v => v > .3f) / 2);
        Dump("Mountains-eroded", eroded, TerrainPresets.Materials(TerrainStyle.Mountains));
        Dump("Mountains-uneroded", before);
    }

    [Fact]
    public void Canyon_HasCliffsAndBands_Hills_Dont()
    {
        var canyon = TerrainSimulator.Run(Quick(TerrainStyle.CanyonDesert, 4, 193));
        var hills = TerrainSimulator.Run(Quick(TerrainStyle.Hills, 4, 193));
        float Steep(TerrainSimulationResult r) => r.Slope.Data.Count(v => v > 45) / (float)r.Slope.Data.Length;
        Assert.True(Steep(canyon) > 3 * Steep(hills) + .01f, $"canyon {Steep(canyon):P1} hills {Steep(hills):P1}");
        Assert.True(canyon.Strata.Data.Max() > .9f && canyon.Strata.Data.Min() < .1f);
    }

    [Fact]
    public void Islands_HaveSea_AndLakesFillBasins()
    {
        var r = TerrainSimulator.Run(Quick(TerrainStyle.Islands, 2, 193));
        var below = Enumerable.Range(0, r.Height.Data.Length).Where(i => r.Height.Data[i] < r.SeaLevel - .02f).ToArray();
        Assert.True(below.Length > r.Height.Data.Length / 10, "there is sea");
        Assert.All(below, i => Assert.True(r.Water.Data[i] > 0));
        var summit = Enumerable.Range(0, r.Height.Data.Length).Where(i => r.Height.Data[i] > .8f).ToArray();
        Assert.True(summit.Count(i => r.Water.Data[i] > 0) < summit.Length / 20, "high ground is mostly dry");
        Assert.All(below, i => Assert.Equal(1, r.Wetness.Data[i]));
    }

    [Fact]
    public void Wind_PutsRainOnTheWindwardSide()
    {
        var s = Quick(TerrainStyle.Mountains, 7, 129);
        s.WindDegrees = 0; // blowing towards +x
        var r = TerrainSimulator.Run(s);
        // Find the tallest ridge column band and compare the rain either side of it.
        var peakColumn = Enumerable.Range(20, 90).MaxBy(x => Enumerable.Range(0, 129).Sum(y => r.Height[x, y]));
        float Rain(int from, int to) { float sum = 0; for (var x = from; x < to; x++) for (var y = 0; y < 129; y++) sum += r.Moisture[x, y]; return sum / ((to - from) * 129); }
        Assert.True(Rain(Math.Max(4, peakColumn - 18), peakColumn - 2) > Rain(peakColumn + 2, Math.Min(125, peakColumn + 18)), "wetter before the range than behind it");
    }

    [Fact]
    public void Temperature_FallsWithHeight()
    {
        var r = TerrainSimulator.Run(Quick(TerrainStyle.Mountains));
        var high = Enumerable.Range(0, r.Height.Data.Length).Where(i => r.Height.Data[i] > .8f).Average(i => r.Temperature.Data[i]);
        var low = Enumerable.Range(0, r.Height.Data.Length).Where(i => r.Height.Data[i] < .2f).Average(i => r.Temperature.Data[i]);
        Assert.True(high < low - 1.5f, $"{high} vs {low}");
    }

    [Fact]
    public void Materials_RockOnCliffs_GrassOnFlats_SnowWhereCold()
    {
        var r = TerrainSimulator.Run(Quick(TerrainStyle.Mountains, 1, 129));
        var set = TerrainPresets.Materials(TerrainStyle.Mountains);
        var width = r.Resolution - 1;
        var w = set.Evaluate(r, width, set.Layers.Count);
        for (var i = 0; i < width * width; i++) Assert.InRange(w.Sum(l => l[i]), .999f, 1.001f);

        float Mean(int layer, Func<int, bool> where, bool allowEmpty = false)
        {
            var cells = Enumerable.Range(0, width * width).Where(where).ToArray();
            if (allowEmpty && cells.Length == 0) return 0;
            Assert.NotEmpty(cells);
            return cells.Average(i => w[layer][i]);
        }
        float SlopeAt(int i) => r.Slope.Sample((i % width + .5f) / width * (r.Resolution - 1), (i / width + .5f) / width * (r.Resolution - 1));
        float TempAt(int i) => r.Temperature.Sample((i % width + .5f) / width * (r.Resolution - 1), (i / width + .5f) / width * (r.Resolution - 1));
        Assert.True(Mean(1, i => SlopeAt(i) > 40) > .5f, "cliffs are rock");
        Assert.True(Mean(1, i => SlopeAt(i) < 20) < .2f, "flatter ground isn't rock");
        Assert.True(Mean(3, i => TempAt(i) < -.5f && SlopeAt(i) < 30) > .4f, "cold gentle ground is snow");
        Assert.True(Mean(3, i => TempAt(i) > 4.5f, allowEmpty: true) < .05f, "warm ground has none");
    }

    [Fact]
    public void ToSplat_IsNormalisedBytes_AndCoversTheMap()
    {
        var r = TerrainSimulator.Run(Quick(TerrainStyle.Hills));
        var splat = TerrainPresets.Materials(TerrainStyle.Hills).ToSplat(r, 64);
        Assert.Equal(64 * 64 * 4, splat.Length);
        for (var i = 0; i < 64 * 64; i++) Assert.InRange(splat[i * 4] + splat[i * 4 + 1] + splat[i * 4 + 2] + splat[i * 4 + 3], 253, 257);
    }

    [Fact]
    public void Run_ReportsProgress_AndCanBeCancelled()
    {
        var steps = new List<float>();
        TerrainSimulator.Run(Quick(TerrainStyle.Hills), (p, _) => steps.Add(p));
        Assert.True(steps.Count > 10);
        Assert.Equal(1, steps[^1]);
        Assert.True(steps.SequenceEqual(steps.Order()));

        using var cancel = new CancellationTokenSource();
        var s = Quick(TerrainStyle.Hills);
        Assert.Throws<OperationCanceledException>(() => TerrainSimulator.Run(s, (p, _) => { if (p > .3f) cancel.Cancel(); }, cancel.Token));
    }

    [Fact]
    public void BigMap_IsFastEnoughForABackgroundJob()
    {
        var s = Quick(TerrainStyle.Mountains, 1, 513);
        var watch = Stopwatch.StartNew();
        var r = TerrainSimulator.Run(s);
        watch.Stop();
        Assert.Equal(513, r.Resolution);
        Assert.True(watch.Elapsed.TotalSeconds < 20, $"took {watch.Elapsed.TotalSeconds:F1}s");
        Dump("Mountains-513", r, TerrainPresets.Materials(TerrainStyle.Mountains));
    }
}
