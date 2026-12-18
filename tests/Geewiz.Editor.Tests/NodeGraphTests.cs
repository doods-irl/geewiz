using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The reusable node graph: what the pointer and keys do, frame by frame, with nothing but a description of nodes and links.</summary>
public class NodeGraphTests
{
    // A at (100,50), B at (500,50) and C at (500,250), 200 wide. At zoom 1 and no pan, A's output port is at (300,95), B's input at (500,95).
    readonly GraphNode _a = new("a", "A", new Vector2(100, 50));
    readonly GraphNode _b = new("b", "B", new Vector2(500, 50));
    readonly GraphNode _c = new("c", "C", new Vector2(500, 250));
    readonly NodeGraphState _state = new();
    readonly FakeGui _gui = new();
    readonly List<GraphLink> _links = [];
    NodeGraphOptions _options = new() { Minimap = false };

    static readonly Vector2 AOut = new(300, 95), BIn = new(500, 95), BOut = new(700, 95), COut = new(700, 295);

    public NodeGraphTests()
    {
        _a.Outputs.Add(new GraphPort("out", "out", PortSide.Output));
        _a.Inputs.Add(new GraphPort("in", "in", PortSide.Input));
        _b.Inputs.Add(new GraphPort("in", "in", PortSide.Input));
        _b.Outputs.Add(new GraphPort("out", "out", PortSide.Output));
        _c.Inputs.Add(new GraphPort("in", "in", PortSide.Input));
        _c.Outputs.Add(new GraphPort("out", "out", PortSide.Output));
        Draw(default); // the first draw frames everything; then the camera is put back where these numbers expect it
        _state.Pan = Vector2.Zero;
        _state.Zoom = 1;
    }

    NodeGraphResult Draw(CanvasInput input)
    {
        _gui.Interaction = input;
        return NodeGraph.Draw(_gui, "g", 600, _state, [_a, _b, _c], _links, _options);
    }

    static CanvasInput Over(Vector2 at, bool left = false, bool pressed = false, bool released = false, KeyModifiers modifiers = KeyModifiers.None, Vector2 delta = default) =>
        new(true, at, delta, left, false, false, 0, modifiers) { LeftPressed = pressed, LeftReleased = released };

    /// <summary>A drag with the left button: down at <paramref name="from"/>, a step half way, up at <paramref name="to"/>. Returns the result of the last frame and the ones before.</summary>
    List<NodeGraphResult> Drag(Vector2 from, Vector2 to, KeyModifiers modifiers = KeyModifiers.None)
    {
        var middle = (from + to) / 2;
        return
        [
            Draw(Over(from, left: true, pressed: true, modifiers: modifiers)),
            Draw(Over(middle, left: true, modifiers: modifiers, delta: middle - from)),
            Draw(Over(to, left: true, modifiers: modifiers, delta: to - middle)),
            Draw(Over(to, released: true, modifiers: modifiers)),
        ];
    }

    static T Only<T>(IEnumerable<NodeGraphResult> results, Func<NodeGraphResult, T?> pick) where T : class => results.Select(pick).OfType<T>().Single();

    // ---------------------------------------------------------------- camera

    [Fact]
    public void TheWheelZoomsAroundThePointer_AndNeverFurtherThanItsLimits()
    {
        var pointer = new Vector2(300, 200);
        var world = _state.ScreenToWorld(pointer);

        Draw(new CanvasInput(true, pointer, default, false, false, false, 3, KeyModifiers.None));

        Assert.True(_state.Zoom > 1);
        Assert.True(Vector2.Distance(world, _state.ScreenToWorld(pointer)) < .01f); // the point under the pointer stays under it

        for (var i = 0; i < 80; i++) Draw(new CanvasInput(true, pointer, default, false, false, false, -3, KeyModifiers.None));
        Assert.Equal(.25f, _state.Zoom, 3);
        for (var i = 0; i < 80; i++) Draw(new CanvasInput(true, pointer, default, false, false, false, 3, KeyModifiers.None));
        Assert.Equal(2.5f, _state.Zoom, 3);
    }

    [Fact]
    public void TheWheelDoesNothingWhenThePointerIsNotOverTheGraph()
    {
        Draw(new CanvasInput(false, new Vector2(300, 200), default, false, false, false, 5, KeyModifiers.None));
        Assert.Equal(1, _state.Zoom);
    }

    [Fact]
    public void MiddleAndRightDragAndSpaceDragPan_ButSidewaysScrollDoesNothing()
    {
        Draw(new CanvasInput(true, new Vector2(200, 200), new Vector2(10, -4), false, false, true, 0, KeyModifiers.None));
        Assert.Equal(new Vector2(10, -4), _state.Pan);

        Draw(new CanvasInput(true, new Vector2(200, 200), default, false, true, false, 0, KeyModifiers.None) { RightPressed = true });
        Draw(new CanvasInput(true, new Vector2(210, 200), new Vector2(7, 0), false, true, false, 0, KeyModifiers.None));
        Assert.Equal(new Vector2(17, -4), _state.Pan);
        Draw(new CanvasInput(true, new Vector2(210, 200), default, false, false, false, 0, KeyModifiers.None) { RightReleased = true });

        Draw(new CanvasInput(true, new Vector2(200, 200), default, true, false, false, 0, KeyModifiers.None) { LeftPressed = true, SpaceHeld = true });
        Draw(new CanvasInput(true, new Vector2(200, 230), new Vector2(0, 30), true, false, false, 0, KeyModifiers.None) { SpaceHeld = true });
        Assert.Equal(new Vector2(17, 26), _state.Pan);
        Draw(new CanvasInput(true, new Vector2(200, 230), default, false, false, false, 0, KeyModifiers.None) { LeftReleased = true });

        Draw(new CanvasInput(true, new Vector2(200, 200), default, false, false, false, 0, KeyModifiers.None) { ScrollH = 1 });
        Draw(new CanvasInput(true, new Vector2(200, 200), default, false, false, false, 0, KeyModifiers.None) { ScrollH = -3 });
        Assert.Equal(new Vector2(17, 26), _state.Pan);  // the wheel is for zooming; sideways scrolling is ignored
        Assert.Empty(_state.SelectedNodes); // none of it selected or moved anything
    }

    [Fact]
    public void TheFirstDrawFramesEverything_AndFrameAllDoesItAgain()
    {
        var state = new NodeGraphState();
        NodeGraph.Draw(_gui, "g2", 600, state, [_a, _b, _c], [], new NodeGraphOptions { Minimap = false });
        foreach (var node in new[] { _a, _b, _c })
        {
            var min = state.WorldToScreen(node.Position);
            var max = state.WorldToScreen(node.Position + new Vector2(node.Width, node.Height));
            Assert.True(min.X >= 0 && min.Y >= 0 && max.X <= 1000 && max.Y <= 600);
        }

        state.Pan = new Vector2(5000, 5000);
        _gui.Interaction = new CanvasInput(true, new Vector2(10, 10), default, false, false, false, 0, KeyModifiers.None) { Keys = CanvasKeys.Frame };
        NodeGraph.Draw(_gui, "g2", 600, state, [_a, _b, _c], [], new NodeGraphOptions { Minimap = false });
        Assert.True(state.Pan.X < 1000);
    }

    // ---------------------------------------------------------------- joining

    [Fact]
    public void DraggingFromAnOutputToAnInputMakesALink()
    {
        var results = Drag(AOut, BIn);

        var link = Only(results, r => r.Connect);
        Assert.Equal(new GraphConnect("a", "out", "b", "in"), link);
        Assert.All(results, r => Assert.Null(r.DroppedOnEmpty));
    }

    [Fact]
    public void DraggingFromAnInputToAnOutputMakesTheSameLinkTheOtherWayRound()
    {
        var link = Only(Drag(BIn, AOut), r => r.Connect);

        Assert.Equal(new GraphConnect("a", "out", "b", "in"), link);
    }

    [Fact]
    public void AnythingElseDoesNotConnect_AndTheViewCanRefuseWithAReason()
    {
        // Output to output, and a node to itself.
        Assert.DoesNotContain(Drag(AOut, BOut), r => r.Connect is not null);
        Assert.DoesNotContain(Drag(AOut, new Vector2(100, 95)), r => r.Connect is not null);

        _options = new NodeGraphOptions { Minimap = false, Validate = (from, to) => to.NodeId == "c" ? "C takes nothing" : null };
        var refused = Drag(AOut, new Vector2(500, 295));
        Assert.DoesNotContain(refused, r => r.Connect is not null);
        Assert.Contains("C takes nothing", _gui.OverlayTexts); // shown by the cursor while it's over

        Assert.NotNull(Only(Drag(AOut, BIn), r => r.Connect));
    }

    [Fact]
    public void DroppingALinkOnEmptySpaceAsksForSomethingThereInsteadOfDoingNothing()
    {
        var drop = Only(Drag(AOut, new Vector2(400, 500)), r => r.DroppedOnEmpty);

        Assert.Equal(new GraphPortRef("a", "out", PortSide.Output), drop.From);
        Assert.Equal(new Vector2(400, 500), drop.World);
    }

    [Fact]
    public void EscapeDropsALinkInProgress()
    {
        Draw(Over(AOut, left: true, pressed: true));
        Draw(Over(new Vector2(400, 300), left: true) with { Keys = CanvasKeys.Cancel });
        var done = Draw(Over(BIn, released: true));

        Assert.Null(done.Connect);
        Assert.Null(done.DroppedOnEmpty);
    }

    // ---------------------------------------------------------------- moving and selecting

    [Fact]
    public void DraggingANodeMovesItAndSnapsToTheGrid_UntilOptionIsHeld()
    {
        var results = Drag(new Vector2(150, 60), new Vector2(203, 107)); // a drag of (53, 47) starting on A's header

        Assert.Equal(["a"], Only(results, r => r.Moved.Count > 0 ? r.Moved : null));
        Assert.Equal(new Vector2(150, 100), _state.Positions["a"]); // 153,97 snapped to tens

        Drag(new Vector2(250, 110), new Vector2(263, 123), KeyModifiers.Alt);
        Assert.Equal(new Vector2(163, 113), _state.Positions["a"]);
    }

    [Fact]
    public void AClickMovesNothingAndSelectsTheNode()
    {
        var results = new[] { Draw(Over(new Vector2(150, 60), left: true, pressed: true)), Draw(Over(new Vector2(150, 60), released: true)) };

        Assert.All(results, r => Assert.Empty(r.Moved));
        Assert.False(_state.Positions.ContainsKey("a"));
        Assert.Equal(["a"], _state.SelectedNodes);
    }

    [Fact]
    public void DraggingOneOfSeveralSelectedNodesMovesThemAll()
    {
        _state.SelectedNodes.Add("a");
        _state.SelectedNodes.Add("b");

        Drag(new Vector2(150, 60), new Vector2(150, 160));

        Assert.Equal(new Vector2(100, 150), _state.Positions["a"]);
        Assert.Equal(new Vector2(500, 150), _state.Positions["b"]);
        Assert.False(_state.Positions.ContainsKey("c"));
    }

    [Fact]
    public void APinnedNodeStaysPut()
    {
        _a.Movable = false;
        Drag(new Vector2(150, 60), new Vector2(250, 160));
        Assert.False(_state.Positions.ContainsKey("a"));
    }

    [Fact]
    public void ShiftClickAddsAndRemoves_AndClickingEmptySpaceClears()
    {
        Draw(Over(new Vector2(150, 60), left: true, pressed: true));
        Draw(Over(new Vector2(150, 60), released: true));
        Draw(Over(new Vector2(550, 60), left: true, pressed: true, modifiers: KeyModifiers.Shift));
        Draw(Over(new Vector2(550, 60), released: true));
        Assert.Equal(["a", "b"], _state.SelectedNodes.Order());

        Draw(Over(new Vector2(150, 60), left: true, pressed: true, modifiers: KeyModifiers.Shift));
        Draw(Over(new Vector2(150, 60), released: true));
        Assert.Equal(["b"], _state.SelectedNodes);

        Draw(Over(new Vector2(20, 500), left: true, pressed: true));
        Draw(Over(new Vector2(20, 500), released: true));
        Assert.Empty(_state.SelectedNodes);
    }

    [Fact]
    public void ADragOnEmptySpaceSelectsWhatTheBoxTouches_ShiftKeepsWhatWasThere()
    {
        _state.Tool = NodeGraphTool.Select;
        // From the top left across A and into the gap before B.
        Drag(new Vector2(20, 50), new Vector2(350, 200));
        Assert.Equal(["a"], _state.SelectedNodes);

        // A second box, with shift, over C.
        Drag(new Vector2(450, 230), new Vector2(760, 400), KeyModifiers.Shift);
        Assert.Equal(["a", "c"], _state.SelectedNodes.Order());

        // Without shift it starts again.
        Drag(new Vector2(450, 20), new Vector2(760, 200));
        Assert.Equal(["b"], _state.SelectedNodes);
    }

    // ---------------------------------------------------------------- the Grab and Select tools

    static readonly Vector2 GrabButton = new(24, 24), SelectButton = new(56, 24);

    [Fact]
    public void GrabIsTheDefaultTool_AndDraggingEmptySpaceMovesTheView()
    {
        Assert.Equal(NodeGraphTool.Grab, new NodeGraphState().Tool);
        Drag(new Vector2(20, 500), new Vector2(120, 460));

        Assert.Equal(new Vector2(100, -40), _state.Pan);   // the view followed the pointer
        Assert.Equal(1, _state.Zoom);
        Assert.Empty(_state.SelectedNodes);                // and no box was drawn
    }

    [Fact]
    public void Grabbing_KeepsTheSelection_ButAClickOnEmptySpaceClearsIt()
    {
        _state.SelectedNodes.Add("a");
        Drag(new Vector2(20, 500), new Vector2(160, 480));
        Assert.Equal(["a"], _state.SelectedNodes);          // moving the view isn't a click

        var result = new List<NodeGraphResult> { Draw(Over(new Vector2(300, 520), left: true, pressed: true)), Draw(Over(new Vector2(300, 520), released: true)) };
        Assert.Empty(_state.SelectedNodes);
        Assert.Contains(result, r => r.SelectionChanged);
    }

    [Fact]
    public void WithGrab_NodesAndPortsAreStillWorked()
    {
        // A node moves when dragged, and a click selects it.
        var results = Drag(new Vector2(150, 60), new Vector2(190, 90));
        Assert.Contains("a", Only(results, r => r.Moved.Count > 0 ? r.Moved : null));
        Assert.Equal(["a"], _state.SelectedNodes);
        Assert.Equal(Vector2.Zero, _state.Pan);            // the view stayed where it was
    }

    [Fact]
    public void TheSelectTool_DrawsABoxAndDoesNotMoveTheView()
    {
        _state.Tool = NodeGraphTool.Select;
        Drag(new Vector2(20, 500), new Vector2(760, 200));
        Assert.Equal(Vector2.Zero, _state.Pan);
        Assert.NotEmpty(_state.SelectedNodes);
    }

    [Fact]
    public void WithSelect_SpaceStillGrabs()
    {
        _state.Tool = NodeGraphTool.Select;
        Draw(new CanvasInput(true, new Vector2(300, 520), default, true, false, false, 0, KeyModifiers.None) { LeftPressed = true, SpaceHeld = true });
        Draw(new CanvasInput(true, new Vector2(340, 500), new Vector2(40, -20), true, false, false, 0, KeyModifiers.None) { SpaceHeld = true });
        Draw(new CanvasInput(true, new Vector2(340, 500), default, false, false, false, 0, KeyModifiers.None) { LeftReleased = true, SpaceHeld = true });
        Assert.Equal(new Vector2(40, -20), _state.Pan);
        Assert.Empty(_state.SelectedNodes);
    }

    [Fact]
    public void TheButtonsInTheCorner_SwitchTools_WithoutDoingAnythingElse()
    {
        _state.SelectedNodes.Add("a");

        Draw(Over(SelectButton, left: true, pressed: true));
        Draw(Over(SelectButton, released: true));
        Assert.Equal(NodeGraphTool.Select, _state.Tool);
        Assert.Equal(["a"], _state.SelectedNodes);          // the click wasn't on empty space
        Assert.Equal(Vector2.Zero, _state.Pan);

        Draw(Over(GrabButton, left: true, pressed: true));
        Draw(Over(GrabButton, released: true));
        Assert.Equal(NodeGraphTool.Grab, _state.Tool);
    }

    [Fact]
    public void DraggingFromTheButtons_DoesNotPan()
    {
        Drag(GrabButton, GrabButton + new Vector2(80, 80));
        Assert.Equal(Vector2.Zero, _state.Pan);
    }

    [Fact]
    public void TheSwitch_CanBeTurnedOff()
    {
        _options = new NodeGraphOptions { ToolSwitch = false };
        Draw(Over(SelectButton, left: true, pressed: true));
        Draw(Over(SelectButton, released: true));
        Assert.Equal(NodeGraphTool.Grab, _state.Tool);       // that was just empty space
    }

    [Fact]
    public void TheSwitchIsDrawn_WithTheActiveToolLit()
    {
        var before = _gui.OverlayShapes;
        Draw(Over(new Vector2(600, 500)));
        Assert.True(_gui.OverlayShapes > before);
        Assert.DoesNotContain(_gui.OverlayTexts, l => l.StartsWith("Select:") || l.StartsWith("Grab:"));
        Draw(Over(SelectButton));                            // hovering says what it does
        Assert.Contains(_gui.OverlayTexts, l => l.StartsWith("Select:"));
    }

    [Fact]
    public void SelectAllAndEscape()
    {
        Draw(Over(new Vector2(20, 500)) with { Keys = CanvasKeys.SelectAll });
        Assert.Equal(3, _state.SelectedNodes.Count);

        var result = Draw(Over(new Vector2(20, 500)) with { Keys = CanvasKeys.Cancel });
        Assert.Empty(_state.SelectedNodes);
        Assert.True(result.SelectionChanged);
    }

    // ---------------------------------------------------------------- links

    [Fact]
    public void ReturnLinkCanBeSelectedSeparatelyFromTheForwardLink()
    {
        _links.Add(new GraphLink("forward", "a", "out", "b", "in"));
        _links.Add(new GraphLink("back", "b", "out", "a", "in") { RouteBelow = true, Dashed = true });
        var lane = new Vector2(400, 50 + _a.Height + 36);
        Draw(Over(lane, left: true, pressed: true));
        Draw(Over(lane, released: true));
        Assert.Equal("back", _state.SelectedLink);
        Assert.Equal(["back"], Draw(Over(lane) with { Keys = CanvasKeys.Delete }).DeleteLinks);
    }

    [Fact]
    public void ClickingALinkSelectsIt_AndDeleteAsksToRemoveItUnlessItIsFixed()
    {
        _links.Add(new GraphLink("l1", "a", "out", "b", "in"));
        _links.Add(new GraphLink("l2", "b", "out", "c", "in") { Deletable = false });
        var curve = new Vector2(400, 95); // half way along the first link

        Draw(Over(curve, left: true, pressed: true));
        Draw(Over(curve, released: true));
        Assert.Equal("l1", _state.SelectedLink);
        Assert.Equal(["l1"], Draw(Over(curve) with { Keys = CanvasKeys.Delete }).DeleteLinks);

        _state.SelectedLink = "l2";
        Assert.Empty(Draw(Over(curve) with { Keys = CanvasKeys.Delete }).DeleteLinks);
    }

    [Fact]
    public void DeleteAsksToRemoveSelectedNodesThatMayBeRemoved()
    {
        _b.Deletable = false;
        _state.SelectedNodes.Add("a");
        _state.SelectedNodes.Add("b");

        var result = Draw(Over(new Vector2(20, 500)) with { Keys = CanvasKeys.Delete });

        Assert.Equal(["a"], result.DeleteNodes);
    }

    [Fact]
    public void ReadOnlyGraphsOnlySelectAndPan()
    {
        _options = new NodeGraphOptions { Minimap = false, ReadOnly = true };
        var made = Drag(AOut, BIn);
        Assert.DoesNotContain(made, r => r.Connect is not null);
        Drag(new Vector2(150, 60), new Vector2(250, 160));
        Assert.False(_state.Positions.ContainsKey("a"));
        _state.SelectedNodes.Add("a");
        Assert.Empty(Draw(Over(new Vector2(20, 500)) with { Keys = CanvasKeys.Delete }).DeleteNodes);
    }

    // ---------------------------------------------------------------- menus, activation, drawing

    [Fact]
    public void ARightClickThatIsNotADragAsksForAMenu_WithWhatWasUnderIt()
    {
        var node = new Vector2(150, 60);
        Draw(new CanvasInput(true, node, default, false, true, false, 0, KeyModifiers.None) { RightPressed = true });
        var result = Draw(new CanvasInput(true, node, default, false, false, false, 0, KeyModifiers.None) { RightReleased = true });

        Assert.Equal(new GraphContext(node, "a", null), result.Context);
        Assert.Equal(["a"], _state.SelectedNodes);

        // Over empty space: no node.
        Draw(new CanvasInput(true, new Vector2(30, 450), default, false, true, false, 0, KeyModifiers.None) { RightPressed = true });
        var empty = Draw(new CanvasInput(true, new Vector2(30, 450), default, false, false, false, 0, KeyModifiers.None) { RightReleased = true });
        Assert.Equal(new GraphContext(new Vector2(30, 450), null, null), empty.Context);
    }

    [Fact]
    public void ARightDragPansAndDoesNotAskForAMenu()
    {
        Draw(new CanvasInput(true, new Vector2(30, 450), default, false, true, false, 0, KeyModifiers.None) { RightPressed = true });
        Draw(new CanvasInput(true, new Vector2(80, 450), new Vector2(50, 0), false, true, false, 0, KeyModifiers.None));
        var result = Draw(new CanvasInput(true, new Vector2(80, 450), default, false, false, false, 0, KeyModifiers.None) { RightReleased = true });

        Assert.Null(result.Context);
        Assert.Equal(new Vector2(50, 0), _state.Pan);
    }

    [Fact]
    public void DoubleClickingANodeAsksToOpenIt_ButNotOnAPort()
    {
        Assert.Equal("a", Draw(Over(new Vector2(150, 60), left: true, pressed: true) with { LeftDoubleClicked = true }).Activated);
        Draw(Over(new Vector2(150, 60), released: true));
        Assert.Null(Draw(Over(AOut, left: true, pressed: true) with { LeftDoubleClicked = true }).Activated);
    }

    [Fact]
    public void NodesAreDrawnWithTheirTitlesAndPortLabels_AndLinksWithTheirLabels()
    {
        _a.Subtitle = "SCENE";
        _links.Add(new GraphLink("l1", "a", "out", "b", "in") { Label = "on click" });

        Draw(Over(new Vector2(20, 500)));

        foreach (var text in new[] { "A", "SCENE", "out", "in", "on click" }) Assert.Contains(text, _gui.OverlayTexts);
    }

    [Fact]
    public void AGraphWithNoNodesShowsItsHint()
    {
        var gui = new FakeGui();
        NodeGraph.Draw(gui, "empty", 400, new NodeGraphState(), [], [], new NodeGraphOptions { EmptyHint = "Nothing here yet" });
        Assert.Contains("Nothing here yet", gui.OverlayTexts);
    }

    [Fact]
    public void TheMinimapRecentresTheViewWhereItIsClicked()
    {
        _options = new NodeGraphOptions { Minimap = true };
        var panBefore = _state.Pan;
        // The minimap sits in the bottom right of the canvas (200 wide here, 600 tall): click a spot in it.
        var inMap = new Vector2(200 - 12 - 40, 600 - 12 - 40);
        Draw(Over(inMap, left: true, pressed: true));
        Draw(Over(inMap, released: true));

        Assert.NotEqual(panBefore, _state.Pan);
        Assert.Empty(_state.SelectedNodes);
    }

    [Fact]
    public void PositionsOfTheStateWinOverTheNodes_AndSelectionOnlyHoldsWhatExists()
    {
        _state.Positions["a"] = new Vector2(900, 900);
        _state.SelectedNodes.Add("gone");
        _state.SelectedLink = "nothing";

        Draw(Over(new Vector2(20, 500)));

        Assert.Equal(new Vector2(900, 900), _state.PositionOf(_a));
        Assert.Empty(_state.SelectedNodes);
        Assert.Null(_state.SelectedLink);
    }

    [Fact]
    public void GraphNodesKnowTheirSizeAndWherePortsAre()
    {
        var node = new GraphNode("n", "N", default) { Width = 180 };
        var input = new GraphPort("i", "i", PortSide.Input);
        var output1 = new GraphPort("o1", "o1", PortSide.Output);
        var output2 = new GraphPort("o2", "o2", PortSide.Output);
        node.Inputs.Add(input);
        node.Outputs.Add(output1);
        node.Outputs.Add(output2);
        node.Lines.Add("a line");

        Assert.Equal(new Vector2(0, GraphNode.HeaderHeight + GraphNode.RowHeight / 2), node.PortOffset(input));
        Assert.Equal(new Vector2(180, GraphNode.HeaderHeight + GraphNode.RowHeight * 1.5f), node.PortOffset(output2));
        Assert.True(node.Height > GraphNode.HeaderHeight + 2 * GraphNode.RowHeight);
        Assert.Same(output1, node.Port("o1"));
        Assert.Null(node.Port("zz"));
    }
}
