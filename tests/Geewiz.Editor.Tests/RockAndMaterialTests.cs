using System.Net;
using System.Numerics;
using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

/// <summary>Rocks and dead wood made by <see cref="RockMaker"/>, where a Living Land puts them, and the scanned materials that can be fetched.</summary>
[Collection("Prefabs")]
public class RockAndMaterialTests
{
    [Theory]
    [InlineData(RockKind.Boulder)]
    [InlineData(RockKind.Shard)]
    [InlineData(RockKind.Slab)]
    [InlineData(RockKind.Cobble)]
    [InlineData(RockKind.Outcrop)]
    public void ARock_IsWhole_FacesOutwards_AndNoTwoAreAlike(RockKind kind)
    {
        var rock = RockMaker.Make(kind, 1, 3);
        Assert.Equal(1280, rock.TriangleCount);
        Assert.All(rock.Positions, p => Assert.True(float.IsFinite(p.X + p.Y + p.Z) && p.Length() < 4));
        // The space inside is positive only if the faces look out of it.
        double inside = 0;
        for (var t = 0; t < rock.Indices.Count; t += 3)
            inside += Vector3.Dot(rock.Positions[(int)rock.Indices[t]], Vector3.Cross(rock.Positions[(int)rock.Indices[t + 1]], rock.Positions[(int)rock.Indices[t + 2]])) / 6;
        Assert.True(inside > .1, inside.ToString());
        Assert.Equal(rock.Positions, RockMaker.Make(kind, 1, 3).Positions);
        Assert.NotEqual(rock.Positions, RockMaker.Make(kind, 2, 3).Positions);
    }

    [Fact]
    public void ALog_ComesBackFromItsFile_WithItsMapping()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".obj");
        try
        {
            var log = RockMaker.Timber(1, false);
            RockMaker.SaveObj(log, file);
            var read = Models.Load(file)!.Combined;
            Assert.Equal(log.TriangleCount, read.TriangleCount);
            Assert.NotNull(read.UVs);
            Assert.InRange(Vector3.Distance(log.Bounds.Size, read.Bounds.Size), 0, .01f);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Stones_LieWhereTheyWould_AndPaintAddsUp()
    {
        var s = LivingLandSettings.For(LivingLandStart.Ranges, 3);
        (s.Resolution, s.Rounds, s.Width) = (129, 40, 1200);
        var land = LivingLand.Run(s);
        var site = new LivingLandSite(land, 3);
        var stones = LivingLandStones.Lay(land, site, false, 3, 1);
        Assert.Equal(stones, LivingLandStones.Lay(land, site, false, 3, 1));
        Assert.Empty(LivingLandStones.Lay(land, site, false, 3, 0));
        Assert.All(stones.Where(r => r.Kind == RockKind.Cobble), r => Assert.True(site.Smoothly(site.Water, LivingLandSite.Grid, r.X, r.Z) > .4f));
        Assert.True(stones.Count(r => r.Size < .6f) > stones.Count(r => r.Size > 2) * 3);      // many small, few large

        var plants = LivingLandFlora.Fill(land, site, stones, false, s.Temperature, s.LapseRate, 3, 1);
        var terrain = new Terrain();
        LivingLand.Apply(terrain, land, LivingLand.Materials(s.Start));
        LivingLandPaint.Apply(terrain, land, site, plants, stones, false, 3);
        Assert.Equal(16, terrain.Layers.Count);
        Span<float> w = stackalloc float[16];
        for (var i = 0; i < 400; i++)
        {
            w.Clear();
            terrain.WeightsAtLocal(i * 2.9f - 580, i * 1.7f - 340, w);
            var sum = 0f;
            foreach (var v in w) sum += v;
            Assert.InRange(sum, .96f, 1.04f);
        }
        var cover = terrain.Coverage();
        foreach (var name in new[] { "Leaf Litter", "River Pebbles", "Scree", "Moss" }) Assert.True(cover[terrain.Layers.FindIndex(l => l.Name == name)] > .0005f, name);
    }

    sealed class Answers(Func<string, byte[]> of) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(of(request.RequestUri!.ToString())) });
    }

    [Fact]
    public async Task AMaterialThatIsNotTheOneExpected_IsNeverKept()
    {
        var old = MaterialLibrary.Folder;
        MaterialLibrary.Folder = Directory.CreateTempSubdirectory("geewiz").FullName;
        try
        {
            Assert.Equal(MaterialLibrary.Entries.Count, MaterialLibrary.Missing().Count);
            Assert.All(MaterialLibrary.Entries, e => Assert.All(e.Files, f => Assert.Equal(64, f.Sha256.Length)));
            var asked = new System.Collections.Concurrent.ConcurrentBag<string>();
            await Assert.ThrowsAsync<InvalidDataException>(() => MaterialLibrary.Download(null, default, new Answers(url => { asked.Add(url); return [1, 2, 3]; })));
            Assert.All(asked, url => Assert.StartsWith("https://raw.githubusercontent.com/zuujis-cc0/", url));
            Assert.Empty(Directory.EnumerateFiles(MaterialLibrary.Folder, "*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(MaterialLibrary.Folder, true); MaterialLibrary.Folder = old; }
    }
}
