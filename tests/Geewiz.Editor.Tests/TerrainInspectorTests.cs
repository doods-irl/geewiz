using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The Terrain Inspector's templates: the map, brush profile, layer cards, and the generate / auto-paint previews.</summary>
[Collection("Prefabs")] // layer images come from the shared Textures.ProjectRoot
public class TerrainInspectorTests
{
    static (Scene Scene, Terrain Terrain) Make(Action<Terrain>? setup = null)
    {
        var scene = new Scene { Name = "Land" };
        var entity = new Entity { Name = "Terrain" };
        var terrain = new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) };
        setup?.Invoke(terrain);
        entity.Add(terrain);
        scene.Attach(entity, null);
        return (scene, terrain);
    }

    static void Ramp(Terrain t)
    {
        for (var z = 0; z < t.Resolution; z++)
            for (var x = 0; x < t.Resolution; x++) t.SetHeightAtGrid(x, z, t.Size.Y * x / (t.Resolution - 1));
        t.Refresh();
    }

    static (Terrain Terrain, EditorContext Editor, FakeGui Gui) Draw(Action<Terrain>? setup = null, Action<FakeGui>? gui = null, bool editing = false)
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 65, Size = new Vector3(64, 10, 64) }));
        var terrain = entity.Get<Terrain>()!;
        setup?.Invoke(terrain);
        TerrainTools.Active = editing;
        var fake = new FakeGui();
        gui?.Invoke(fake);
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(fake);
        TerrainTools.Active = false;
        return (terrain, editor, fake);
    }

    // ---------------------------------------------------------------- the maths behind the pictures

    [Fact]
    public void BrushFalloff_IsFullInTheCore_AndFadesToNothingAtTheEdge()
    {
        Assert.Equal(1f, Terrain.BrushFalloff(0, 0.4f));
        Assert.Equal(1f, Terrain.BrushFalloff(0.4f, 0.4f));
        Assert.Equal(0f, Terrain.BrushFalloff(1, 0.4f));
        Assert.Equal(0f, Terrain.BrushFalloff(1.5f, 0.4f));
        Assert.Equal(0.5f, Terrain.BrushFalloff(0.7f, 0.4f), 3); // halfway through the fade
        // Harder brushes keep more at full strength.
        Assert.True(Terrain.BrushFalloff(0.6f, 0.8f) > Terrain.BrushFalloff(0.6f, 0.2f));
    }

    [Fact]
    public void TheBrushItself_UsesThatSameFalloff()
    {
        var (_, terrain) = Make();
        // Raise with a soft brush: the middle rises further than a point halfway to the edge, and nothing past the edge moves.
        terrain.Brush(TerrainTool.Raise, Vector3.Zero, 16, 1, 0.2f, 0.1f);
        var middle = terrain.HeightAtLocal(0, 0);
        var halfway = terrain.HeightAtLocal(8, 0);
        Assert.True(middle > halfway && halfway > 0);
        Assert.Equal(0f, terrain.HeightAtLocal(18, 0), 4);
    }

    [Fact]
    public void Coverage_AddsToOne_AndFollowsThePaint()
    {
        var (_, terrain) = Make();
        Assert.Equal([1f, 0f, 0f, 0f], terrain.Coverage());
        terrain.Brush(TerrainTool.Paint, Vector3.Zero, 100000, 1, 1, 100, 2);
        var covered = terrain.Coverage();
        Assert.Equal(1f, covered.Sum(), 3);
        Assert.True(covered[2] > 0.99f);

        Ramp(terrain);
        terrain.AutoPaint();
        var split = terrain.Coverage();
        Assert.Equal(1f, split.Sum(), 3);
        Assert.True(split[2] > 0.05f && split[3] > 0.05f); // sand low, snow high
    }

    [Fact]
    public void CoverageText_NamesTinyAndEmptyAmounts()
    {
        Assert.Equal("none", TerrainInspector.CoverageText(0));
        Assert.Equal("under 1%", TerrainInspector.CoverageText(0.004f));
        Assert.Equal("62%", TerrainInspector.CoverageText(0.62f));
        Assert.Equal("100%", TerrainInspector.CoverageText(1));
    }

    [Fact]
    public void LayerWeightsAtLocal_MatchesTheWorldVersion()
    {
        var (_, terrain) = Make();
        terrain.Brush(TerrainTool.Paint, new Vector3(-16, 0, -16), 10, 1, 1, 10, 1);
        Assert.Equal(terrain.LayerWeightsAt(new Vector3(-16, 0, -16)), terrain.LayerWeightsAtLocal(-16, -16));
        Assert.True(terrain.LayerWeightsAtLocal(-16, -16).Y > 0.9f);
        Assert.True(terrain.LayerWeightsAtLocal(20, 20).X > 0.99f);
    }

    // ---------------------------------------------------------------- the map

    [Fact]
    public void Map_ShowsRisingGroundLighter_AndPaintAsItsColour()
    {
        var (_, terrain) = Make();
        Ramp(terrain);
        var height = TerrainMap.Pixels(terrain, 32, MapView.Height);
        // Row 16, left (low) vs right (high): the ramp climbs towards +X, so the right is lighter.
        int Brightness(byte[] px, int x, int y) => px[(y * 32 + x) * 4] + px[(y * 32 + x) * 4 + 1] + px[(y * 32 + x) * 4 + 2];
        Assert.True(Brightness(height, 30, 16) > Brightness(height, 1, 16) + 100);
        Assert.All(Enumerable.Range(0, 32 * 32), i => Assert.Equal(255, height[i * 4 + 3]));

        terrain.Layers[0].Color = new Vector4(1, 0, 0, 1);
        var paint = TerrainMap.Pixels(terrain, 8, MapView.Paint);
        Assert.Equal(255, paint[0]);   // pure red, flat (no shading in Paint view)
        Assert.Equal(0, paint[1]);
        Assert.Equal(0, paint[2]);
    }

    [Fact]
    public void Map_BlendsLayersByTheirPaint()
    {
        var (_, terrain) = Make();
        terrain.Layers[0].Color = new Vector4(1, 0, 0, 1);
        terrain.Layers[1].Color = new Vector4(0, 0, 1, 1);
        terrain.Brush(TerrainTool.Paint, new Vector3(-20, 0, 0), 10, 1, 1, 10, 1);
        var map = TerrainMap.Pixels(terrain, 32, MapView.Paint);
        var left = (16 * 32 + 5) * 4;    // over the painted patch (x -20 is about 5 of 32)
        var right = (16 * 32 + 28) * 4;
        Assert.True(map[left + 2] > 200 && map[left] < 60);   // blue where layer 2 is
        Assert.True(map[right] > 200 && map[right + 2] < 60); // red elsewhere
    }

    [Fact]
    public void Map_IsRedrawnOnlyWhenSomethingChanged_AndKeepsOneTexture()
    {
        var (_, terrain) = Make();
        var first = TerrainMap.Image(terrain, MapView.Both);
        var version = first.Version;
        Assert.Same(first, TerrainMap.Image(terrain, MapView.Both));
        Assert.Equal(version, first.Version);                           // nothing changed: not touched

        terrain.Brush(TerrainTool.Raise, Vector3.Zero, 10, 1, 0.5f, 0.2f);
        var raised = TerrainMap.Image(terrain, MapView.Both);
        Assert.Same(first, raised);                                     // same image object, new pixels
        Assert.True(raised.Version > version);

        var seen = raised.Version;
        terrain.Layers[0].Color = new Vector4(1, 0, 1, 1);
        TerrainMap.Image(terrain, MapView.Both);
        Assert.True(raised.Version > seen);                             // a layer's colour change shows too

        seen = raised.Version;
        TerrainMap.Image(terrain, MapView.Height);
        Assert.True(raised.Version > seen);                             // as does switching view
    }

    [Fact]
    public void HillsPreview_ShowsWhatGenerateWouldMake_WithoutChangingTheGround()
    {
        var (_, terrain) = Make();
        var preview = TerrainMap.Hills(terrain, 3, 3, 5, 0.6f);
        Assert.Equal(0f, terrain.HeightAtLocal(0, 0), 4);               // untouched
        var again = TerrainMap.Hills(terrain, 3, 3, 5, 0.6f);
        Assert.Same(preview, again);
        var before = preview.Pixels.Take(2000).ToArray();
        var other = TerrainMap.Hills(terrain, 9, 3, 5, 0.6f);
        Assert.NotEqual(before, other.Pixels.Take(2000).ToArray());     // another seed, other hills

        // And it matches the real thing.
        var scratch = new Terrain { Resolution = 65, Size = terrain.Size };
        scratch.Generate(9, 3, 5, 0.6f, 0.1f);
        Assert.Equal(TerrainMap.Pixels(scratch, TerrainMap.Resolution, MapView.Height), other.Pixels);
    }

    [Fact]
    public void ErodeButton_WeathersTheGround_AndCanBeUndone()
    {
        var (terrain, editor, _) = Draw(setup: t => t.Generate(4, 4, 6, .8f, .1f), gui: g => { g.SectionsOpen = true; g.Click.Add("Erode"); });
        var before = new Terrain { Resolution = 65, Size = terrain.Size };
        before.Generate(4, 4, 6, .8f, .1f);
        var changed = Enumerable.Range(0, 65 * 65).Any(i => terrain.HeightAtGrid(i % 65, i / 65) != before.HeightAtGrid(i % 65, i / 65));
        Assert.True(changed, "Erode should have changed the heights");
        Assert.True(editor.Scenes.HasUnsavedChanges);
        editor.Undo.Undo();
        Assert.Equal(before.HeightAtGrid(20, 20), terrain.HeightAtGrid(20, 20), 4);
    }

    [Fact]
    public void AutoPaintPreview_MatchesAutoPaint_AndLeavesThePaintAlone()
    {
        var (_, terrain) = Make();
        Ramp(terrain);
        var preview = TerrainMap.AutoPaint(terrain, 0.2f, 0.7f, 35);
        Assert.Equal([1f, 0f, 0f, 0f], terrain.Coverage());             // the real paint is untouched

        terrain.AutoPaint(0.2f, 0.7f, 35);
        Assert.Equal(TerrainMap.Pixels(terrain, TerrainMap.Resolution, MapView.Both), preview.Pixels);
        // Changing a limit changes the picture.
        var more = TerrainMap.AutoPaint(terrain, 0.5f, 0.9f, 35);
        Assert.NotEqual(TerrainMap.Pixels(terrain, TerrainMap.Resolution, MapView.Both), more.Pixels);
    }

    [Fact]
    public void Fit_KeepsTheTerrainsProportions_InsideTheBox()
    {
        var (min, max) = TerrainMap.Fit(new Vector2(300, 176), new Vector3(100, 10, 100));
        Assert.Equal(max.X - min.X, max.Y - min.Y, 3);                  // square ground, square map
        Assert.True(min.Y >= 0 && max.Y <= 176 && min.X >= 0 && max.X <= 300);
        Assert.Equal((300 - (max.X - min.X)) / 2, min.X, 3);            // centred

        var (wmin, wmax) = TerrainMap.Fit(new Vector2(300, 176), new Vector3(200, 10, 50));
        Assert.Equal(4f, (wmax.X - wmin.X) / (wmax.Y - wmin.Y), 3);     // a long strip stays long
        Assert.True(wmax.X <= 300);
    }

    [Fact]
    public void LayerTint_IsTheColourTimesTheImagesAverage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"terrain-tint-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(path, "Assets"));
        var pixels = new byte[4 * 4 * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = 255; pixels[i + 1] = 128; pixels[i + 2] = 0; pixels[i + 3] = 255; }
        Textures.AddEmbedded("terrain:test-tint", new Texture("tint", 4, 4, pixels));
        var layer = new TerrainLayer { Color = new Vector4(0.5f, 1, 1, 1), Texture = "terrain:test-tint" };
        var tint = TerrainMap.Tint(layer);
        Assert.Equal(0.5f, tint.X, 2);
        Assert.Equal(128 / 255f, tint.Y, 2);
        Assert.Equal(0f, tint.Z, 2);
        Assert.Equal(new Vector3(0.25f, 1, 1), TerrainMap.Tint(new TerrainLayer { Color = new Vector4(0.25f, 1, 1, 1) }));
        Directory.Delete(path, true);
    }

    // ---------------------------------------------------------------- the Inspector

    [Fact]
    public void Inspector_ShowsTheMap_TheLayerCards_AndTheResolutionChoice()
    {
        var (terrain, _, gui) = Draw();
        Assert.Contains("##terrainMap", gui.Canvases);
        Assert.Contains(gui.Pictures, p => p.Width == TerrainMap.Resolution);
        Assert.Equal(["Coarse", "Medium", "Fine"], gui.SegmentOptions["Resolution"]);
        Assert.Equal(["Both", "Paint", "Height"], gui.SegmentOptions["Map"]);
        Assert.Equal(4, gui.CanvasButtons.Count(b => b.Id.StartsWith("layer")));
        Assert.Contains(gui.Drawn, d => d.Contains("m between points"));
        Assert.Contains(gui.Drawn, d => d == "Name");                    // the chosen layer's own fields
        Assert.Contains("Texture", gui.Slots.Keys);
        Assert.Contains(gui.OverlayLabels, t => t == "Grass");            // drawn on its card
        Assert.Equal(4, terrain.Layers.Count);
    }

    [Fact]
    public void ChoosingAResolution_ResamplesTheGround_Undoably()
    {
        var raised = 0f;
        var (terrain, editor, _) = Draw(
            setup: t => { t.Brush(TerrainTool.Raise, Vector3.Zero, 10, 1, 0.5f, 0.3f); raised = t.HeightAtLocal(0, 0); },
            gui: g => g.Segments["Resolution"] = 2);
        Assert.True(raised > 0.1f);
        Assert.Equal(257, terrain.Resolution);
        Assert.Equal(raised, terrain.HeightAtLocal(0, 0), 1);           // the same hill, finer
        editor.Undo.Undo();
        Assert.Equal(65, terrain.Resolution);
    }

    [Fact]
    public void TheEditChoice_TurnsEditingOnAndOff_AndPicksTheBrush()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        editor.Scenes.CreateEntity("Land", setup: e => e.Add(new Terrain { Resolution = 65 }));
        TerrainTools.Active = false;
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");

        panel.OnGui(new FakeGui { Segments = { ["Edit Terrain"] = 3 } });   // Smooth
        Assert.True(TerrainTools.Active);
        Assert.Equal(TerrainTool.Smooth, TerrainTools.Tool);
        panel.OnGui(new FakeGui { Segments = { ["Edit Terrain"] = 0 } });   // Off
        Assert.False(TerrainTools.Active);
        TerrainTools.Tool = TerrainTool.Raise;
    }

    [Fact]
    public void BrushSettings_AreShownOnlyWhileEditing_AsPlainFields()
    {
        var off = Draw().Gui;
        Assert.DoesNotContain("Hardness", off.Drawn);
        var on = Draw(editing: true).Gui;
        foreach (var name in new[] { "Brush size (m)", "Strength", "Hardness" }) Assert.Contains(name, on.Drawn);
        Assert.DoesNotContain("##brushProfile", on.Canvases);
    }

    [Fact]
    public void ClickingALayerCard_ChoosesIt_AndSwitchesToPaintWhileEditing()
    {
        TerrainTools.PaintLayer = 0;
        TerrainTools.Tool = TerrainTool.Raise;
        Draw(gui: g => g.CanvasClicks.Add("layer2"));
        Assert.Equal(2, TerrainTools.PaintLayer);
        Assert.Equal(TerrainTool.Raise, TerrainTools.Tool);             // not editing: the brush is left alone

        Draw(gui: g => g.CanvasClicks.Add("layer1"), editing: true);
        Assert.Equal(1, TerrainTools.PaintLayer);
        Assert.Equal(TerrainTool.Paint, TerrainTools.Tool);

        var (_, _, gui) = Draw();                                         // the details follow the chosen layer
        Assert.Contains(gui.CanvasButtons, b => b.Id == "layer1" && b.Selected);
        Assert.Contains(gui.OverlayLabels, t => t == "Rock");
        TerrainTools.PaintLayer = 0;
        TerrainTools.Tool = TerrainTool.Raise;
    }

    [Fact]
    public void GenerateAndAutoPaint_ShowTheirPreviews_WhenOpen()
    {
        var gui = Draw().Gui;
        Assert.Contains("##hillsPreview", gui.Canvases);
        Assert.Contains("##autoPaintPreview", gui.Canvases);
        Assert.Contains("Sand and snow (m)", gui.Ranges.Keys);
        Assert.Equal((0f, 10f), gui.Ranges["Sand and snow (m)"]);        // in metres of the terrain's height
    }
}
