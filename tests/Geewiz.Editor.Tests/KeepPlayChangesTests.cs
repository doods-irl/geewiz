using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Game;
using Geewiz.Editor.Host.Scripting;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

/// <summary>Play mode throws everything away on Stop, which is what makes tuning there so painful: these keep what is wanted.</summary>
[Collection("Prefabs")]
public class KeepPlayChangesTests : IDisposable
{
    readonly EditorContext _editor = new();
    readonly ScriptHost _scripts;
    readonly GameRuntime _game;

    public KeepPlayChangesTests()
    {
        _scripts = new ScriptHost(new ExtensionHost(_editor), ScriptCompilerTests.Compiler(),
            new ScriptCompiler([typeof(Core.Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game));
        _game = new GameRuntime(_editor, _scripts, keyboard: null);
    }

    public void Dispose()
    {
        _editor.PlayMode.Stop();
        _scripts.Dispose();
    }

    [Fact]
    public void KeepPlayDistinguishesRepeatedComponentsAndRetainsLayer()
    {
        var lamp = Lamp();
        var first = lamp.Add<Collider>();
        var second = lamp.Add<Collider>();
        second.Radius = 2;
        _editor.PlayMode.Play();
        var live = Running(lamp);
        var shapes = live.Components.OfType<Collider>().ToArray();
        shapes[1].Radius = 7;
        _editor.Scenes.KeepPlayComponent(live, shapes[1]);
        Assert.Same(first, lamp.Get<Collider>());
        live.Layer = 4;
        live.Add<Collider>().Radius = 9;
        _editor.Scenes.KeepPlayObject(live);
        _editor.PlayMode.Stop();
        Assert.Equal(4, lamp.Layer);
        Assert.Equal(new[] { first.Radius, 7f, 9f }, lamp.Components.OfType<Collider>().Select(c => c.Radius));
        _editor.Undo.Undo();
        Assert.Equal(0, lamp.Layer);
        Assert.Equal(new[] { first, second }, lamp.Components.OfType<Collider>());
        _editor.Undo.Redo();
        Assert.Equal(new[] { first.Radius, 7f, 9f }, lamp.Components.OfType<Collider>().Select(c => c.Radius));
    }

    Entity Lamp() => _editor.Scenes.CreateEntity("Lamp", null, e => { e.Add(new Light { Intensity = 2 }); e.Add(new Rigidbody { Mass = 3 }); });

    Entity Running(Entity edited) => _editor.Scenes.Active.Find(edited.Id)!;

    [Fact]
    public void WithoutKeeping_WhatYouTunedInPlayIsGone()
    {
        var lamp = Lamp();
        _editor.PlayMode.Play();
        Running(lamp).Get<Light>()!.Intensity = 50;
        _editor.PlayMode.Stop();
        Assert.Equal(2f, lamp.Get<Light>()!.Intensity);
    }

    [Fact]
    public void AKeptComponent_IsInTheEditedSceneAfterStop_AndNothingElseChanged()
    {
        var lamp = Lamp();
        _editor.PlayMode.Play();
        var running = Running(lamp);
        running.Get<Light>()!.Intensity = 50;
        running.Get<Rigidbody>()!.Mass = 99;

        Assert.True(_editor.Scenes.KeepPlayComponent(running, running.Get<Light>()!));
        _editor.PlayMode.Stop();

        Assert.Equal(50f, lamp.Get<Light>()!.Intensity);
        Assert.Equal(3f, lamp.Get<Rigidbody>()!.Mass);                       // not asked for
        Assert.True(_editor.Scenes.HasUnsavedChanges);                        // the scene has to be saved to keep it
        Assert.Equal([typeof(Light), typeof(Rigidbody)], lamp.Components.Select(c => c.GetType()).ToArray());
    }

    [Fact]
    public void Keeping_IsOneUndoStepAfterStop()
    {
        var lamp = Lamp();
        _editor.PlayMode.Play();
        var running = Running(lamp);
        running.Get<Light>()!.Intensity = 50;
        running.Get<Rigidbody>()!.Mass = 99;
        _editor.Scenes.KeepPlayComponent(running, running.Get<Light>()!);
        _editor.Scenes.KeepPlayComponent(running, running.Get<Rigidbody>()!);
        _editor.PlayMode.Stop();

        Assert.Equal((50f, 99f), (lamp.Get<Light>()!.Intensity, lamp.Get<Rigidbody>()!.Mass));
        _editor.Undo.Undo();
        Assert.Equal((2f, 3f), (lamp.Get<Light>()!.Intensity, lamp.Get<Rigidbody>()!.Mass));
        _editor.Undo.Redo();
        Assert.Equal((50f, 99f), (lamp.Get<Light>()!.Intensity, lamp.Get<Rigidbody>()!.Mass));
    }

    [Fact]
    public void KeepingTheTransform_MovesTheEditedObject()
    {
        var lamp = Lamp();
        _editor.PlayMode.Play();
        var running = Running(lamp);
        running.Transform.Position = new Vector3(1, 2, 3);
        running.Transform.Scale = new Vector3(2);
        Assert.True(_editor.Scenes.KeepPlayTransform(running));
        _editor.PlayMode.Stop();
        Assert.Equal((new Vector3(1, 2, 3), new Vector3(2)), (lamp.Transform.Position, lamp.Transform.Scale));
        _editor.Undo.Undo();
        Assert.Equal((Vector3.Zero, Vector3.One), (lamp.Transform.Position, lamp.Transform.Scale));
    }

    [Fact]
    public void KeepingTheWholeObject_TakesNameActiveTransformAndEveryComponent()
    {
        var lamp = Lamp();
        _editor.PlayMode.Play();
        var running = Running(lamp);
        running.Name = "Tuned";
        running.Active = false;
        running.Transform.Position = new Vector3(4, 0, 0);
        running.Get<Light>()!.Range = 77;
        running.Get<Rigidbody>()!.Mass = 8;
        Assert.True(_editor.Scenes.KeepPlayObject(running));
        _editor.PlayMode.Stop();

        Assert.Equal(("Tuned", false, 77f, 8f), (lamp.Name, lamp.Active, lamp.Get<Light>()!.Range, lamp.Get<Rigidbody>()!.Mass));
        Assert.Equal(4f, lamp.Transform.Position.X);
    }

    [Fact]
    public void AComponentAddedWhilePlaying_IsAddedToTheEditedObject_AndUndoRemovesIt()
    {
        var lamp = Lamp();
        _editor.PlayMode.Play();
        var running = Running(lamp);
        running.Add(new Outline { Width = 6 });
        Assert.True(_editor.Scenes.KeepPlayComponent(running, running.Get<Outline>()!));
        _editor.PlayMode.Stop();

        Assert.Equal(6f, lamp.Get<Outline>()!.Width);
        _editor.Undo.Undo();
        Assert.Null(lamp.Get<Outline>());
    }

    [Fact]
    public void AnObjectMadeWhilePlaying_HasNothingToKeepItIn()
    {
        Lamp();
        _editor.PlayMode.Play();
        var born = new Entity { Name = "Born in play" };
        born.Add(new Light());
        _editor.Scenes.Active.Attach(born, null);
        Assert.False(_editor.Scenes.KeepPlayComponent(born, born.Get<Light>()!));
        Assert.False(_editor.Scenes.KeepPlayObject(born));
        _editor.PlayMode.Stop();
    }

    [Fact]
    public void OutsidePlayMode_ThereIsNothingToKeep()
    {
        var lamp = Lamp();
        Assert.False(_editor.Scenes.KeepPlayComponent(lamp, lamp.Get<Light>()!));
        Assert.False(_editor.Scenes.KeepPlayTransform(lamp));
    }

    // ---------------------------------------------------------------- the menus

    [Fact]
    public void TheMenus_OfferToKeepOnlyWhilePlaying()
    {
        var lamp = Lamp();
        var idle = new FakeGui();
        idle.OpenContextMenus.Add("##componentMenu");
        idle.OpenContextMenus.Add("##transformMenu");
        EntityInspector.Draw(idle, _editor, lamp, new MemberEditor());
        Assert.DoesNotContain("Keep Light After Stop", idle.Drawn);

        _editor.PlayMode.Play();
        var running = Running(lamp);
        running.Get<Light>()!.Intensity = 31;
        var gui = new FakeGui();
        gui.OpenContextMenus.Add("##componentMenu");
        gui.OpenContextMenus.Add("##transformMenu");
        gui.Click.Add("Keep Light After Stop");
        EntityInspector.Draw(gui, _editor, running, new MemberEditor());
        Assert.Contains("Keep Light After Stop", gui.Drawn);
        Assert.Contains("Keep Transform After Stop", gui.Drawn);
        Assert.Contains("Keep Everything on This Object After Stop", gui.Drawn);
        _editor.PlayMode.Stop();
        Assert.Equal(31f, lamp.Get<Light>()!.Intensity);
    }
}
