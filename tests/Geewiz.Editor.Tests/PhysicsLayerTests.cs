using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Layers: which objects collide, report touches and show up in queries.</summary>
[Collection("Prefabs")]
public class PhysicsLayerTests : IDisposable
{
    readonly PhysicsSettings _saved = Physics.Settings;

    public PhysicsLayerTests() => Physics.Settings = Settings();

    public void Dispose() => Physics.Settings = _saved;

    static PhysicsSettings Settings(params (int A, int B)[] noCollision)
    {
        var settings = new PhysicsSettings();
        settings.LayerNames[1] = "Player";
        settings.LayerNames[2] = "Ground";
        settings.LayerNames[3] = "Wall";
        foreach (var (a, b) in noCollision) settings.SetCollides(a, b, false);
        return settings;
    }

    static Entity Add(Scene scene, string name, Vector3 position, int layer, params Component[] components)
    {
        var entity = new Entity { Name = name, Layer = layer };
        entity.Transform.Position = position;
        foreach (var component in components) entity.Add(component);
        scene.Attach(entity, null);
        return entity;
    }

    static void Run(ScriptRunner runner, float seconds)
    {
        for (var t = 0f; t < seconds; t += 1 / 60f) runner.Tick(1 / 60f);
    }

    static Collider Slab(float width = 20) => new() { Shape = ColliderShape.Box, Size = new Vector3(width, 1, width) };

    // ---------------------------------------------------------------- the settings

    [Fact]
    public void EveryPairCollides_UntilItIsSwitchedOff()
    {
        var settings = new PhysicsSettings();
        Assert.True(settings.Collides(0, 0));
        Assert.True(settings.Collides(1, 2));
        settings.SetCollides(2, 1, false);                        // either way round
        Assert.False(settings.Collides(1, 2));
        Assert.False(settings.Collides(2, 1));
        Assert.True(settings.Collides(1, 1));                     // other pairs are untouched
        settings.SetCollides(1, 2, true);
        Assert.True(settings.Collides(2, 1));
        Assert.Empty(settings.NoCollision);
    }

    [Fact]
    public void ALayerCanBeSwitchedOffAgainstItself()
    {
        var settings = new PhysicsSettings();
        settings.SetCollides(3, 3, false);
        Assert.False(settings.Collides(3, 3));
        Assert.Equal(uint.MaxValue ^ (1u << 3), settings.CollisionMasks()[3]);
    }

    [Fact]
    public void TheMasks_HaveABitForEveryLayerALayerCollidesWith()
    {
        var settings = Settings((1, 2), (1, 3));
        var masks = settings.CollisionMasks();
        Assert.Equal(uint.MaxValue & ~(1u << 2) & ~(1u << 3), masks[1]);
        Assert.Equal(uint.MaxValue & ~(1u << 1), masks[2]);   // symmetric
        Assert.Equal(uint.MaxValue, masks[0]);
    }

    [Fact]
    public void TheSettingsFile_NamesLayersAndListsOnlyWhatDiffersFromTheDefault_InAStableOrder()
    {
        var settings = new PhysicsSettings();
        settings.LayerNames[3] = "Wall";
        settings.LayerNames[1] = "Player";
        settings.SetCollides(3, 1, false);
        settings.SetCollides(0, 2, false);
        var json = settings.ToJson();
        Assert.True(json.IndexOf("\"1\": \"Player\"", StringComparison.Ordinal) < json.IndexOf("\"3\": \"Wall\"", StringComparison.Ordinal));
        Assert.Contains("\"noCollision\"", json);

        var clone = settings.Clone();
        Assert.Equal(json, clone.ToJson());
        Assert.False(clone.Collides(1, 3));
        Assert.False(clone.Collides(2, 0));
        Assert.Equal("Player", clone.LayerNames[1]);

        // Written in a different order, the same set gives the same file.
        var other = new PhysicsSettings();
        other.LayerNames[1] = "Player";
        other.LayerNames[3] = "Wall";
        other.SetCollides(0, 2, false);
        other.SetCollides(1, 3, false);
        Assert.Equal(json, other.ToJson());
    }

    [Fact]
    public void AnOlderPhysicsFile_HasNoLayersAndEverythingCollides()
    {
        using var dir = new TempDir();
        dir.Write("ProjectSettings/Physics.json", "{ \"gravity\": { \"x\": 0, \"y\": -5, \"z\": 0 } }");
        var settings = PhysicsSettings.Load(dir.Path);
        Assert.Empty(settings.LayerNames);
        Assert.True(settings.Collides(4, 9));
    }

    // ---------------------------------------------------------------- an object's layer

    [Fact]
    public void ALayerIsClamped_AndOnlyWrittenToTheSceneWhenItIsNotDefault()
    {
        var scene = new Scene { Name = "S" };
        var plain = Add(scene, "Plain", Vector3.Zero, 0);
        var onLayer = Add(scene, "OnLayer", Vector3.Zero, 3);
        Assert.Equal(31, new Entity { Layer = 99 }.Layer);
        Assert.Equal(0, new Entity { Layer = -4 }.Layer);

        var json = SceneFile.Serialize(scene);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "\"layer\""));   // old scenes don't change
        var loaded = SceneFile.Deserialize(json);
        Assert.Equal((0, 3), (loaded.Find(plain.Id)!.Layer, loaded.Find(onLayer.Id)!.Layer));
    }

    [Fact]
    public void TheNamesAndMasks_ComeFromTheProjectsLayers()
    {
        Assert.Equal("Default", Layers.Name(0));
        Assert.Equal("Player", Layers.Name(1));
        Assert.Equal("Layer 9", Layers.Name(9));                       // no name given
        Assert.Equal(2, Layers.Index("ground"));                       // case doesn't matter
        Assert.Equal(0, Layers.Index("Default"));
        Assert.Equal(-1, Layers.Index("Nope"));
        Assert.Equal((1 << 1) | (1 << 3), Layers.Mask("Player", "Wall"));
        Assert.Equal(1 << 2, Layers.Mask("Ground", "Missing"));        // an unknown name adds nothing (and is reported)
        Assert.True(Layers.Contains(Layers.Mask("Wall"), 3));
        Assert.False(Layers.Contains(Layers.Mask("Wall"), 2));
        Assert.Equal(int.MaxValue | int.MinValue, Layers.All);
    }

    // ---------------------------------------------------------------- collisions

    static float DropOnto(PhysicsSettings settings, int ballLayer, int floorLayer)
    {
        var scene = new Scene { Name = "Drop" };
        Add(scene, "Floor", new Vector3(0, -0.5f, 0), floorLayer, Slab());
        var ball = Add(scene, "Ball", new Vector3(0, 3, 0), ballLayer, Collider.Sphere(), new Rigidbody());
        using var runner = new ScriptRunner(scene, settings);
        Run(runner, 2);
        return ball.Transform.Position.Y;
    }

    [Fact]
    public void ABallRestsOnAFloorItCollidesWith_ButFallsThroughOneItDoesNot()
    {
        Assert.InRange(DropOnto(Settings(), 1, 2), 0.4f, 0.6f);          // the default: they collide
        Assert.True(DropOnto(Settings((1, 2)), 1, 2) < -2f);             // switched off: straight through
        Assert.InRange(DropOnto(Settings((1, 3)), 1, 2), 0.4f, 0.6f);    // another pair off: no effect
    }

    [Fact]
    public void ALayerCanPassThroughItself()
    {
        Entity Lower(PhysicsSettings settings)
        {
            var scene = new Scene { Name = "Stack" };
            Add(scene, "Floor", new Vector3(0, -0.5f, 0), 2, Slab());
            Add(scene, "Lower", new Vector3(0, 0.5f, 0), 1, Collider.Sphere(), new Rigidbody());
            var upper = Add(scene, "Upper", new Vector3(0, 3, 0), 1, Collider.Sphere(), new Rigidbody());
            using var runner = new ScriptRunner(scene, settings);
            Run(runner, 2);
            return upper;
        }
        Assert.InRange(Lower(Settings()).Transform.Position.Y, 1.3f, 1.7f);       // rests on the other ball
        Assert.InRange(Lower(Settings((1, 1))).Transform.Position.Y, 0.4f, 0.6f);   // through it, onto the floor
    }

    [Fact]
    public void TriggersFollowTheMatrixToo()
    {
        List<string> Enters(PhysicsSettings settings)
        {
            var scene = new Scene { Name = "Zone" };
            var counter = new TriggerCounter();
            Add(scene, "Zone", new Vector3(0, 1, 0), 2, new Collider { Shape = ColliderShape.Box, Size = new Vector3(4, 4, 4), IsTrigger = true }, counter);
            Add(scene, "Ball", new Vector3(0, 6, 0), 1, Collider.Sphere(), new Rigidbody());
            using var runner = new ScriptRunner(scene, settings);
            Run(runner, 2);
            return counter.Events;
        }
        Assert.Contains("enter Ball", Enters(Settings()));
        Assert.DoesNotContain("enter Ball", Enters(Settings((1, 2))));
    }

    [Fact]
    public void HitEventsAreNotSentBetweenLayersThatPassThrough()
    {
        var scene = new Scene { Name = "Hits" };
        Add(scene, "Floor", new Vector3(0, -0.5f, 0), 2, Slab());
        var recorder = new HitRecorder();
        Add(scene, "Ball", new Vector3(0, 2, 0), 1, Collider.Sphere(), new Rigidbody(), recorder);
        using var runner = new ScriptRunner(scene, Settings((1, 2)));
        Run(runner, 2);
        Assert.Empty(recorder.Hits);
    }

    // ---------------------------------------------------------------- queries

    (Scene Scene, Entity Ground, Entity Wall) Arena() 
    {
        var scene = new Scene { Name = "Arena" };
        var ground = Add(scene, "Ground", new Vector3(0, -0.5f, 0), 2, Slab(40));
        var wall = Add(scene, "Wall", new Vector3(0, 1, 5), 3, new Collider { Shape = ColliderShape.Box, Size = new Vector3(10, 4, 1) });
        return (scene, ground, wall);
    }

    [Fact]
    public void ARaycast_SeesOnlyTheLayersInItsMask()
    {
        var (scene, ground, wall) = Arena();
        using var runner = new ScriptRunner(scene, Settings());
        runner.Tick(1 / 60f);

        Assert.True(Physics.Raycast(new Vector3(0, 1, 0), Vector3.UnitZ, out var any));
        Assert.Same(wall, any.Entity);
        Assert.False(Physics.Raycast(new Vector3(0, 1, 0), Vector3.UnitZ, out _, layerMask: Layers.Mask("Ground")));   // the wall is on another layer
        Assert.True(Physics.Raycast(new Vector3(0, 1, 0), Vector3.UnitZ, out var onlyWall, layerMask: Layers.Mask("Wall")));
        Assert.Same(wall, onlyWall.Entity);
        Assert.True(Physics.Raycast(new Vector3(0, 1, 0), -Vector3.UnitY, out var down, layerMask: Layers.Mask("Ground", "Wall")));
        Assert.Same(ground, down.Entity);
        Assert.Null(Physics.Raycast(new Vector3(0, 1, 0), -Vector3.UnitY, 100, Layers.Mask("Player")));
        Assert.Same(wall, Physics.Raycast(new Vector3(0, 1, 0), Vector3.UnitZ, 100, Layers.Mask("Wall")));
    }

    [Fact]
    public void TheOtherQueries_TakeTheSameMask()
    {
        var (scene, ground, wall) = Arena();
        using var runner = new ScriptRunner(scene, Settings());
        runner.Tick(1 / 60f);
        var wallOnly = Layers.Mask("Wall");
        var groundOnly = Layers.Mask("Ground");

        Assert.Equal([wall], Physics.RaycastAll(new Vector3(0, 1, 0), Vector3.UnitZ, layerMask: wallOnly).Select(h => h.Entity));
        Assert.Empty(Physics.RaycastAll(new Vector3(0, 1, 0), Vector3.UnitZ, layerMask: groundOnly));

        Assert.True(Physics.SphereCast(new Vector3(0, 1, 0), 0.3f, Vector3.UnitZ, out var sphere, layerMask: wallOnly));
        Assert.Same(wall, sphere.Entity);
        Assert.False(Physics.SphereCast(new Vector3(0, 1, 0), 0.3f, Vector3.UnitZ, out _, layerMask: groundOnly));

        Assert.Equal([wall], Physics.OverlapSphere(new Vector3(0, 2, 5), 0.5f, layerMask: wallOnly));
        Assert.Empty(Physics.OverlapSphere(new Vector3(0, 2, 5), 0.5f, layerMask: groundOnly));
        Assert.Equal([ground], Physics.OverlapBox(new Vector3(0, 0, 0), new Vector3(1, 1, 1), layerMask: groundOnly));
        Assert.Empty(Physics.OverlapBox(new Vector3(0, 0, 0), new Vector3(1, 1, 1), layerMask: wallOnly));

        Assert.True(Physics.CapsuleCast(new Vector3(0, 1, 0), 0.3f, 1.8f, Vector3.UnitZ, out var capsule, layerMask: wallOnly));
        Assert.Same(wall, capsule.Entity);
        Assert.False(Physics.CapsuleCast(new Vector3(0, 1, 0), 0.3f, 1.8f, Vector3.UnitZ, out _, layerMask: groundOnly));
        Assert.Empty(Physics.OverlapCapsule(new Vector3(0, 1, 5), 0.3f, 1.8f, layerMask: groundOnly));
        Assert.Equal([wall], Physics.OverlapCapsule(new Vector3(0, 1, 5), 0.3f, 1.8f, layerMask: wallOnly));
    }

    // ---------------------------------------------------------------- a character

    static float WalkIntoWall(PhysicsSettings settings)
    {
        var scene = new Scene { Name = "Walk" };
        Add(scene, "Floor", new Vector3(0, -0.5f, 0), 2, Slab(40));
        Add(scene, "Wall", new Vector3(0, 1, 3), 3, new Collider { Shape = ColliderShape.Box, Size = new Vector3(10, 4, 1) });
        var controller = new CharacterController();
        var player = Add(scene, "Player", new Vector3(0, 0.95f, 0), 1, controller);
        using var runner = new ScriptRunner(scene, settings);
        for (var t = 0f; t < 3; t += 1 / 60f)
        {
            runner.Tick(1 / 60f);
            controller.SimpleMove(new Vector3(0, 0, 3));
        }
        return player.Transform.Position.Z;
    }

    [Fact]
    public void ACharacterIsStoppedByTheLayersItCollidesWith_AndWalksThroughTheRest()
    {
        Assert.InRange(WalkIntoWall(Settings()), 1.5f, 2.6f);             // stopped by the wall
        Assert.True(WalkIntoWall(Settings((1, 3))) > 5f);                 // through it
        Assert.InRange(WalkIntoWall(Settings((1, 2))), -1f, 10f);         // the floor is on layer 2: it falls through instead of walking, but never crashes
    }
}

/// <summary>Choosing an object's layer, and naming layers and picking what collides in Project Settings.</summary>
[Collection("Prefabs")]
public class LayerEditorTests : IDisposable
{
    readonly TempDir _dir = new();
    readonly Geewiz.Editor.Host.EditorContext _editor = new();
    readonly PhysicsSettings _saved = Physics.Settings;

    public LayerEditorTests()
    {
        new Geewiz.Editor.Host.Extensions.ExtensionHost(_editor).LoadBuiltin(typeof(Geewiz.Editor.Builtins.SceneViewPanel).Assembly, "Standard");
        _editor.Project.Session = Geewiz.Editor.Host.ProjectSession.Open(_dir.Path, Path.Combine(_dir.Path, "..", "wc-" + Guid.NewGuid()));
        Physics.Settings = new PhysicsSettings();
        Physics.Settings.LayerNames[1] = "Player";
        Physics.Settings.LayerNames[3] = "Wall";
    }

    public void Dispose()
    {
        Physics.Settings = _saved;
        _dir.Dispose();
    }

    [Fact]
    public void TheInspectorOffersDefaultAndTheNamedLayers_AndChoosingOneIsUndoable()
    {
        var entity = _editor.Scenes.CreateEntity("Thing");
        var gui = new FakeGui();
        Builtins.EntityInspector.Draw(gui, _editor, entity, new Builtins.MemberEditor());
        Assert.Equal(["Default", "Player", "Wall"], gui.DropdownOptions["Layer"]);

        var choose = new FakeGui();
        choose.DropdownChoice["Layer"] = 2;
        choose.EndGestures = true;
        Builtins.EntityInspector.Draw(choose, _editor, entity, new Builtins.MemberEditor());
        Assert.Equal(3, entity.Layer);
        _editor.Undo.Undo();
        Assert.Equal(0, entity.Layer);
    }

    [Fact]
    public void AnObjectOnAnUnnamedLayer_StillShowsIt()
    {
        var entity = _editor.Scenes.CreateEntity("Thing");
        entity.Layer = 9;
        var gui = new FakeGui();
        Builtins.EntityInspector.Draw(gui, _editor, entity, new Builtins.MemberEditor());
        Assert.Equal(["Default", "Player", "Wall", "Layer 9"], gui.DropdownOptions["Layer"]);
    }

    FakeGui Page(Action<FakeGui>? setup = null)
    {
        var panel = _editor.Panels.Open("geewiz.projectSettings");
        var gui = new FakeGui();
        setup?.Invoke(gui);
        panel.OnGui(gui);
        return gui;
    }

    [Fact]
    public void ProjectSettings_ListsTheLayers_AndTheCollisionTriangleOfTheNamedOnes()
    {
        var gui = Page();
        Assert.Contains("Layer 1", gui.ItemIds.Select(i => i.Split('/').Last().Split("##")[0]));
        Assert.Contains("Layer 3", gui.ItemIds.Select(i => i.Split('/').Last().Split("##")[0]));
        // Layers 0, 1 and 3: six pairs, each once.
        var pairs = gui.ItemIds.Where(i => i.Contains("##c")).Select(i => i[(i.IndexOf("##c", StringComparison.Ordinal) + 3)..]).ToList();
        Assert.Equal(["0-0", "1-0", "1-1", "3-0", "3-1", "3-3"], pairs);
        Assert.Contains("1  Player", gui.Drawn);
    }

    [Fact]
    public void Unticking_APair_SwitchesItOff_SavesItAndUndoes()
    {
        Page();   // the first draw notes what is saved
        Page(g => g.FlipToggles.Add("##c3-1"));
        Assert.False(Physics.Settings.Collides(1, 3));
        Assert.True(Physics.Settings.Collides(1, 1));
        Page();   // the file is written on the next draw
        Assert.Equal([1, 3], Assert.Single(PhysicsSettings.Load(_dir.Path).NoCollision));

        _editor.Undo.Undo();
        Assert.True(Physics.Settings.Collides(1, 3));
    }

    [Fact]
    public void NamingLayers_AddsRenamesAndRemoves_AndUndoes()
    {
        Page(g => g.Click.Add("Add Layer"));
        Assert.Equal("Layer 2", Physics.Settings.LayerNames[2]);                       // the lowest free one

        Page(g => g.Typed["Layer 2##name"] = "Ground");
        Assert.Equal("Ground", Physics.Settings.LayerNames[2]);

        Page(g => g.Click.Add("×"));                                                   // the first one in the list
        Assert.False(Physics.Settings.LayerNames.ContainsKey(1));
        _editor.Undo.Undo();
        Assert.Equal("Player", Physics.Settings.LayerNames[1]);
    }

    [Fact]
    public void ResetToDefaults_ClearsTheLayersToo_AndUndoPutsThemBack()
    {
        Physics.Settings.SetCollides(1, 3, false);
        Page(g => g.Click.Add("Reset to Defaults"));
        Assert.Empty(Physics.Settings.LayerNames);
        Assert.Empty(Physics.Settings.NoCollision);
        _editor.Undo.Undo();
        Assert.Equal("Player", Physics.Settings.LayerNames[1]);
        Assert.False(Physics.Settings.Collides(1, 3));
    }
}
