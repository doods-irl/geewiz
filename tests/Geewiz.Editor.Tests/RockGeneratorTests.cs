using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The rock generator: faceted rocks with flat bottoms, the same for the same seed, saved as .obj model files a project can use.</summary>
public class RockGeneratorTests
{
    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 80)]
    [InlineData(2, 320)]
    [InlineData(3, 1280)]
    public void ARock_HasAsManyTrianglesAsItsSubdivisions_EachFlatShaded(int subdivisions, int triangles)
    {
        var rock = RockGenerator.Generate(3, subdivisions: subdivisions);
        Assert.Equal(triangles, rock.TriangleCount);
        Assert.Equal(triangles * 3, rock.Positions.Count);                                   // every triangle its own vertices: flat shading
        for (var i = 0; i < rock.Indices.Count; i += 3)
        {
            var (a, b, c) = ((int)rock.Indices[i], (int)rock.Indices[i + 1], (int)rock.Indices[i + 2]);
            Assert.Equal(rock.Normals[a], rock.Normals[b]);
            Assert.Equal(rock.Normals[a], rock.Normals[c]);
            Assert.InRange(rock.Normals[a].Length(), 0.999f, 1.001f);
        }
    }

    [Fact]
    public void ARock_IsAboutAMetreAcross_SitsFlatOnItsBottom_AndFacesOutwards()
    {
        var rock = RockGenerator.Generate(5, roughness: 0.35f, flatness: 0.7f);
        var size = rock.Bounds.Size;
        Assert.InRange(MathF.Max(size.X, size.Z), 0.6f, 1.6f);
        Assert.InRange(size.Y, 0.2f, 1.2f);
        Assert.True(size.Y < MathF.Max(size.X, size.Z), "a flat rock is wider than it is tall");
        // Cut flat: the lowest vertices are all at the same height, and there are plenty.
        var low = rock.Positions.Min(p => p.Y);
        Assert.True(rock.Positions.Count(p => MathF.Abs(p.Y - low) < 1e-4f) >= 6, "a flat bottom to stand on");
        Assert.InRange(low, -0.6f, -0.05f);
        // Normals point away from the middle of each face's neighbourhood (outwards), apart from the flat bottom's.
        var centre = rock.Bounds.Center;
        var outward = Enumerable.Range(0, rock.Positions.Count).Count(i => Vector3.Dot(rock.Normals[i], Vector3.Normalize(rock.Positions[i] - centre)) > 0);
        Assert.True(outward > rock.Positions.Count * 0.85f, $"{outward} of {rock.Positions.Count} face outwards");
    }

    [Fact]
    public void TheSameSeedMakesTheSameRock_AndAnotherSeedAnother_AndRoughnessMakesItRougher()
    {
        Assert.Equal(RockGenerator.Generate(7).Positions, RockGenerator.Generate(7).Positions);
        Assert.NotEqual(RockGenerator.Generate(7).Positions, RockGenerator.Generate(8).Positions);
        float Spread(Mesh m) { var radii = m.Positions.Where(p => p.Y > -0.1f).Select(p => p.Length()).ToList(); return radii.Max() - radii.Min(); }
        Assert.True(Spread(RockGenerator.Generate(7, roughness: 0.7f)) > Spread(RockGenerator.Generate(7, roughness: 0.1f)) * 1.8f);
    }

    [Fact]
    public void ARock_CanBeSavedAsAnObjFile_AndReadBackAsTheSameShape()
    {
        var rock = RockGenerator.Generate(9, 0.4f, 0.8f, 1);
        var folder = Path.Combine(Path.GetTempPath(), "geewiz-rocks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "Rock.obj");
            File.WriteAllText(file, RockGenerator.ToObj(rock, "Rock"));
            var model = Models.Load(file);
            Assert.NotNull(model);
            var read = model!.Combined;
            Assert.Equal(rock.TriangleCount, read.TriangleCount);
            Assert.Equal(rock.Bounds.Size.X, read.Bounds.Size.X, 2);
            Assert.Equal(rock.Bounds.Size.Y, read.Bounds.Size.Y, 2);
            Assert.Equal(rock.Bounds.Min.Y, read.Bounds.Min.Y, 2);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void TheDetailShader_CanBeGrainedForBoulders()
    {
        var shader = Shaders.Find("Detail")!;
        Assert.Null(shader.Error);
        Assert.NotNull(shader.Find("Grain"));
        Assert.Contains("* Grain", shader.Surface);
    }
}
