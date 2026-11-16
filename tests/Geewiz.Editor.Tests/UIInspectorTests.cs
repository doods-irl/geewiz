using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The UI Inspectors: the layout drawing and its anchor dots, text alignment, the button's method list, the canvas scale diagram.</summary>
public class UIInspectorTests
{
    static (Scene Scene, Entity Canvas) SceneWithCanvas(float referenceHeight = 1080, UIScaleMode mode = UIScaleMode.ScaleWithScreen)
    {
        var scene = new Scene();
        var canvas = new Entity { Name = "Canvas" };
        canvas.Add(new Canvas { ReferenceHeight = referenceHeight, Scale = mode });
        scene.Attach(canvas, null);
        return (scene, canvas);
    }

    static T Add<T>(Scene scene, Entity parent, T element, string name = "Element") where T : UIElement
    {
        var entity = new Entity { Name = name };
        entity.Add(element);
        scene.Attach(entity, parent);
        return element;
    }

    static (EditorContext Editor, T Element) Make<T>(T element) where T : UIElement
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var canvas = editor.Scenes.CreateEntity("Canvas", setup: e => e.Add(new Canvas()));
        var entity = editor.Scenes.CreateEntity("Element", parent: canvas, e => e.Add(element));
        editor.Selection.Select(entity);
        return (editor, element);
    }

    static FakeGui Draw(EditorContext editor, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        var panel = editor.Panels.OpenPanels.FirstOrDefault(p => p.Descriptor.Id == "geewiz.inspector") ?? editor.Panels.Open("geewiz.inspector");
        panel.OnGui(gui);
        return gui;
    }

    // ---------------------------------------------------------------- the layout maths

    [Fact]
    public void Preview_PlacesTheElementWhereTheGameDoes_AndFindsItsNeighbours()
    {
        var (scene, canvas) = SceneWithCanvas();
        var corner = Add(scene, canvas, new UIPanel { Anchor = UIAnchor.TopRight, Offset = new Vector2(-20, 20), Size = new Vector2(100, 50) }, "Corner");
        Add(scene, canvas, new UIPanel { Anchor = UIAnchor.Center, Size = new Vector2(200, 100) }, "Middle");

        var preview = UIDiagrams.Preview(corner)!;
        Assert.Equal(new Vector2(1920, 1080), preview.Screen);
        Assert.Equal(new UIRect(Vector2.Zero, new Vector2(1920, 1080)), preview.Parent);
        Assert.Equal(new UIRect(new Vector2(1920 - 20 - 100, 20), new Vector2(100, 50)), preview.Own);
        Assert.Single(preview.Siblings);
        Assert.Equal(new UIRect(new Vector2(860, 490), new Vector2(200, 100)), preview.Siblings[0]);

        // It agrees with the real layout at the reference size.
        UISystem.Layout(scene, new Vector2(1920, 1080));
        Assert.Equal((corner.ScreenPosition, corner.ScreenSize), (preview.Own.Min, preview.Own.Size));
    }

    [Fact]
    public void Preview_ForAChild_IsInsideItsParentElement_AndFollowsAStretch()
    {
        var (scene, canvas) = SceneWithCanvas(540);
        var frame = Add(scene, canvas, new UIPanel { Anchor = UIAnchor.Center, Size = new Vector2(400, 200) }, "Frame");
        var label = Add(scene, frame.Entity!, new UIText { Anchor = UIAnchor.Stretch, Margin = 10 }, "Label");
        var preview = UIDiagrams.Preview(label)!;
        Assert.Equal(new Vector2(960, 540), preview.Screen);                          // 16:9 at the canvas's own reference height
        Assert.Equal(new UIRect(new Vector2(280, 170), new Vector2(400, 200)), preview.Parent);
        Assert.Equal(new UIRect(new Vector2(290, 180), new Vector2(380, 180)), preview.Own);

        var parentPreview = UIDiagrams.Preview(frame)!;
        Assert.Single(parentPreview.Children);                                          // the label, laid out inside the frame
        Assert.Equal(preview.Own, parentPreview.Children[0]);
    }

    [Fact]
    public void Preview_IsNull_OutsideACanvas_AndChangesNothing()
    {
        var scene = new Scene();
        var loose = Add(scene, null!, new UIPanel());
        Assert.Null(UIDiagrams.Preview(loose));

        var (scene2, canvas) = SceneWithCanvas();
        var panel = Add(scene2, canvas, new UIPanel());
        panel.ScreenPosition = new Vector2(7, 7);
        UIDiagrams.Preview(panel);
        Assert.Equal(new Vector2(7, 7), panel.ScreenPosition);                          // reading it doesn't lay the UI out
    }

    [Fact]
    public void ConstantPixelCanvases_ArePreviewedOnA1080Screen()
    {
        var (_, canvas) = SceneWithCanvas(720, UIScaleMode.ConstantPixelSize);
        Assert.Equal(new Vector2(1920, 1080), UIDiagrams.ReferenceScreen(canvas.Get<Canvas>()!));
    }

    [Fact]
    public void Anchors_HaveTheirPivots_AndAreFoundByTheirDots()
    {
        Assert.Equal(Vector2.Zero, UIDiagrams.Pivot(UIAnchor.TopLeft));
        Assert.Equal(new Vector2(0.5f, 0), UIDiagrams.Pivot(UIAnchor.Top));
        Assert.Equal(new Vector2(1, 0.5f), UIDiagrams.Pivot(UIAnchor.Right));
        Assert.Equal(Vector2.One, UIDiagrams.Pivot(UIAnchor.BottomRight));
        Assert.Equal(9, UIDiagrams.Grid.Length);
        Assert.DoesNotContain(UIAnchor.Stretch, UIDiagrams.Grid);

        // A 1920 × 1080 parent drawn at 0.1 from (20, 10): dots at the corners, edge middles and centre.
        var (min, size, scale) = (new Vector2(20, 10), new Vector2(1920, 1080), 0.1f);
        Assert.Equal(UIAnchor.TopLeft, UIDiagrams.AnchorAt(new Vector2(22, 12), min, size, scale, 14));
        Assert.Equal(UIAnchor.Center, UIDiagrams.AnchorAt(new Vector2(20 + 96 + 3, 10 + 54), min, size, scale, 14));
        Assert.Equal(UIAnchor.BottomRight, UIDiagrams.AnchorAt(new Vector2(20 + 192, 10 + 108), min, size, scale, 14));
        Assert.Null(UIDiagrams.AnchorAt(new Vector2(20 + 48, 10 + 27), min, size, scale, 14)); // between dots
    }

    [Fact]
    public void Reanchoring_CanSnapToTheAnchor_OrKeepTheElementWhereItIs()
    {
        var (scene, canvas) = SceneWithCanvas();
        var panel = Add(scene, canvas, new UIPanel { Anchor = UIAnchor.Center, Offset = new Vector2(100, -50), Size = new Vector2(200, 100) });
        var parent = new Vector2(1920, 1080);

        Assert.Equal((UIAnchor.BottomRight, Vector2.Zero), UIDiagrams.Reanchor(panel, UIAnchor.BottomRight, keepPlace: false, parent));

        // Kept: the same place on screen, whatever the anchor.
        var before = UISystem.Place(panel, Vector2.Zero, parent, 1);
        foreach (var anchor in UIDiagrams.Grid)
        {
            var (a, offset) = UIDiagrams.Reanchor(panel, anchor, keepPlace: true, parent);
            var moved = new UIPanel { Anchor = a, Offset = offset, Size = panel.Size };
            Assert.Equal(before, UISystem.Place(moved, Vector2.Zero, parent, 1));
        }
    }

    [Fact]
    public void TheGrid_FindsTheCellUnderThePointer()
    {
        var origin = new Vector2(10, 5);
        Assert.Equal((0, 0), UIDiagrams.CellAt(new Vector2(12, 7), origin, 22));
        Assert.Equal((1, 1), UIDiagrams.CellAt(new Vector2(10 + 30, 5 + 30), origin, 22));
        Assert.Equal((2, 2), UIDiagrams.CellAt(new Vector2(10 + 65, 5 + 65), origin, 22));
        Assert.Null(UIDiagrams.CellAt(new Vector2(10 + 67, 20), origin, 22));
        Assert.Null(UIDiagrams.CellAt(new Vector2(5, 20), origin, 22));
    }

    [Fact]
    public void Fit_CentresAndScalesToTheTighterSide()
    {
        var (min, scale) = UIDiagrams.Fit(new Vector2(300, 100), new Vector2(200, 100), 10);
        Assert.Equal(0.8f, scale, 4);                                                    // room is 80 high: 100 → 80
        Assert.Equal(new Vector2(70, 10), min);
    }

    [Fact]
    public void Describe_NamesAnchorsInWords()
    {
        Assert.Equal("Top right", UIDiagrams.Describe(UIAnchor.TopRight));
        Assert.Equal("Bottom left", UIDiagrams.Describe(UIAnchor.BottomLeft));
        Assert.Equal("Middle", UIDiagrams.Describe(UIAnchor.Center));
        Assert.Equal("Left", UIDiagrams.Describe(UIAnchor.Left));
        Assert.Equal("Stretched", UIDiagrams.Describe(UIAnchor.Stretch));
    }

    [Fact]
    public void Place_ReadsOutWhereItIs()
    {
        var (scene, canvas) = SceneWithCanvas();
        var panel = Add(scene, canvas, new UIPanel { Anchor = UIAnchor.TopLeft, Offset = new Vector2(30, 40), Size = new Vector2(100, 50) });
        Assert.Equal("Top left. At 1920 × 1080: x 30, y 40, 100 × 50 px", UIDiagrams.Place(UIDiagrams.Preview(panel)!, panel));
        panel.Anchor = UIAnchor.Stretch;
        panel.Margin = 25;
        Assert.Equal("Fills its parent, 25 px in. At 1920 × 1080: 1870 × 1030 px", UIDiagrams.Place(UIDiagrams.Preview(panel)!, panel));
    }

    // ---------------------------------------------------------------- button methods

    sealed class MenuScripts : Script
    {
        public void StartGame() { }
        public void Pressed(UIButton button) { }
        public void Quit() { }
        public void WithNumber(int n) { }
        void Hidden() { }
        public int Score { get; set; }
        void Update() { }
        public void OnCollisionEnter() { }
    }

    [Fact]
    public void ButtonMethods_ListWhatAClickCanCall_NotCallbacksOrOddSignatures()
    {
        var (scene, canvas) = SceneWithCanvas();
        var button = Add(scene, canvas, new UIButton());
        Assert.Empty(UIDiagrams.ButtonMethods(button));

        button.Entity!.Add(new MenuScripts());
        Assert.Equal(["Hidden", "Pressed", "Quit", "StartGame"], UIDiagrams.ButtonMethods(button));

        // On another object, if that is the target.
        var other = new Entity { Name = "Other" };
        scene.Attach(other, null);
        button.Target = other;
        Assert.Empty(UIDiagrams.ButtonMethods(button));
        other.Add(new MenuScript());
        Assert.Equal(["Pressed", "StartGame"], UIDiagrams.ButtonMethods(button));
    }

    // ---------------------------------------------------------------- the Inspectors

    [Fact]
    public void AnElement_ShowsItsLayoutDrawing_AndItsFields_ButNotAPictureOfItself()
    {
        var (editor, _) = Make(new UIButton { Text = "Go" });
        var gui = Draw(editor);
        Assert.Equal(["Anchored", "Stretch"], gui.SegmentOptions["Fit"]);
        Assert.Contains(gui.CanvasButtons, b => b.Id == "##uiLayout");
        Assert.DoesNotContain("##uiLook", gui.Canvases);                                  // the Game view shows how it looks
        Assert.Contains(gui.Drawn, d => d.StartsWith("Middle. At 1920"));
        foreach (var name in new[] { "Offset", "Size", "Text", "Font Size", "Hover Color", "Pressed Color", "Corner Radius", "On Click", "Method" })
            Assert.Contains(name, gui.Drawn);
        Assert.DoesNotContain("Margin", gui.Drawn);                                       // only when stretched
    }

    [Fact]
    public void AStretchedElement_ShowsMarginInsteadOfOffsetAndSize()
    {
        var (editor, _) = Make(new UIPanel { Anchor = UIAnchor.Stretch, Margin = 12 });
        var gui = Draw(editor);
        Assert.Contains("Margin", gui.Drawn);
        Assert.DoesNotContain("Offset", gui.Drawn);
        Assert.DoesNotContain("Size", gui.Drawn);
    }

    [Fact]
    public void TheFitChoice_StretchesAndAnchors_Undoably()
    {
        var (editor, panel) = Make(new UIPanel { Anchor = UIAnchor.BottomLeft, Offset = new Vector2(20, -20) });
        Draw(editor, g => g.Segments["Fit"] = 1);
        Assert.Equal(UIAnchor.Stretch, panel.Anchor);
        editor.Undo.Undo();
        Assert.Equal((UIAnchor.BottomLeft, new Vector2(20, -20)), (panel.Anchor, panel.Offset));

        panel.Anchor = UIAnchor.Stretch;
        Draw(editor, g => g.Segments["Fit"] = 0);
        Assert.Equal((UIAnchor.Center, Vector2.Zero), (panel.Anchor, panel.Offset));
    }

    [Fact]
    public void ClickingAnAnchorDot_AnchorsThere_Undoably()
    {
        var (editor, panel) = Make(new UIPanel { Anchor = UIAnchor.Center, Offset = new Vector2(10, 10), Size = new Vector2(200, 100) });

        // The drawing is 400 wide and 150 high in the fake, with a 16 px margin round the parent.
        var (min, scale) = UIDiagrams.Fit(new Vector2(400, 150), new Vector2(1920, 1080), 16);
        var bottomRight = min + new Vector2(1920, 1080) * scale;
        Draw(editor, g => { g.CanvasClicks.Add("##uiLayout"); g.Pointer = min + new Vector2(2, 1); });
        Assert.Equal((UIAnchor.TopLeft, Vector2.Zero), (panel.Anchor, panel.Offset));        // snapped to the corner
        editor.Undo.Undo();
        Assert.Equal((UIAnchor.Center, new Vector2(10, 10)), (panel.Anchor, panel.Offset));

        Draw(editor, g => { g.CanvasClicks.Add("##uiLayout"); g.Pointer = bottomRight; g.HeldModifiers = KeyModifiers.Shift; });
        Assert.Equal(UIAnchor.BottomRight, panel.Anchor);
        Assert.NotEqual(Vector2.Zero, panel.Offset);                                          // Shift keeps it where it was
        var placed = UISystem.Place(panel, Vector2.Zero, new Vector2(1920, 1080), 1);
        Assert.Equal(new Vector2(960 + 10 - 100, 540 + 10 - 50), placed.Position);

        // A click that is not on a dot does nothing.
        var anchor = panel.Anchor;
        Draw(editor, g => { g.CanvasClicks.Add("##uiLayout"); g.Pointer = min + new Vector2(1920, 1080) * scale * 0.25f; });
        Assert.Equal(anchor, panel.Anchor);
    }

    [Fact]
    public void AnElementOutsideACanvas_IsWarnedAbout()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var entity = editor.Scenes.CreateEntity("Loose", setup: e => e.Add(new UIText()));
        editor.Selection.Select(entity);
        var gui = Draw(editor);
        Assert.Contains(gui.Callouts, c => c.Tone == TextTone.Warning && c.Text.Contains("Canvas"));
        Assert.DoesNotContain(gui.CanvasButtons, b => b.Id == "##uiLayout");
    }

    [Fact]
    public void Text_ShowsTheAlignmentGrid_AndClickingACellSetsBothAlignments_Undoably()
    {
        var (editor, text) = Make(new UIText());
        var gui = Draw(editor);
        Assert.Contains(gui.CanvasButtons, b => b.Id == "##uiAlign");
        Assert.Contains("Wrap", gui.Drawn);

        // Bottom-right cell: the grid starts at (10, 4), cells 22 px.
        Draw(editor, g => { g.CanvasClicks.Add("##uiAlign"); g.Pointer = new Vector2(10 + 22 * 2 + 5, 4 + 22 * 2 + 5); });
        Assert.Equal((TextAlign.Right, VerticalAlign.Bottom), (text.Align, text.VerticalAlign));
        editor.Undo.Undo();
        Assert.Equal((TextAlign.Center, VerticalAlign.Middle), (text.Align, text.VerticalAlign));
    }

    [Fact]
    public void TheMethodChoice_ListsTheScripts_AndCallsOutAMissingOne()
    {
        var (editor, button) = Make(new UIButton());
        var empty = Draw(editor);
        Assert.Contains(empty.Callouts, c => c.Tone == TextTone.Muted && c.Text.Contains("No script"));

        button.Entity!.Add(new MenuScript());
        button.Method = "Missing";
        var missing = Draw(editor);
        Assert.Contains(missing.Callouts, c => c.Tone == TextTone.Warning && c.Text.Contains("Missing()"));

        button.Method = "StartGame";
        var fine = Draw(editor);
        Assert.DoesNotContain(fine.Callouts, c => c.Tone == TextTone.Warning);
    }

    [Fact]
    public void ASlider_ShowsItsValueWithinItsRange_AndWarnsOnAnEmptyRange()
    {
        var (editor, slider) = Make(new UISlider());
        var gui = Draw(editor);
        Assert.Contains("Value", gui.Drawn);
        Assert.DoesNotContain(gui.Callouts, c => c.Tone == TextTone.Warning);
        slider.Max = slider.Min;
        Assert.Contains(Draw(editor).Callouts, c => c.Tone == TextTone.Warning);
    }

    [Fact]
    public void TheCanvas_ShowsItsScaleChoice_AndReferenceHeightOnlyWhenScalingWithTheScreen()
    {
        var editor = new EditorContext();
        new Host.Extensions.ExtensionHost(editor).LoadBuiltin(typeof(SceneViewPanel).Assembly, "Standard");
        var canvas = editor.Scenes.CreateEntity("Canvas", setup: e => e.Add(new Canvas()));
        editor.Selection.Select(canvas);
        var gui = Draw(editor);
        Assert.Empty(gui.Canvases);
        Assert.Contains("Reference Height", gui.Drawn);
        Assert.Contains(gui.Callouts, c => c.Text.Contains("Nothing to draw"));

        canvas.Get<Canvas>()!.Scale = UIScaleMode.ConstantPixelSize;
        Assert.DoesNotContain("Reference Height", Draw(editor).Drawn);
    }
}
