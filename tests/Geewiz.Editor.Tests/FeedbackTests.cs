using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Notes what it sees each Update, and what is called on it.</summary>
public sealed class FeedbackWatcher : Script
{
    public readonly List<(Vector3 Position, Vector3 Scale, float Delta)> Seen = [];
    public int Calls;
    void Update() => Seen.Add((Position, Transform.Scale, Time.Delta));
    void Ouch() => Calls++;
}

public class FeedbackTests
{
    sealed class Game : IDisposable
    {
        public readonly Scene Scene = new();
        public readonly Entity Thing;
        public readonly Feedback Feedback = new();
        public readonly FeedbackWatcher Watcher = new();
        public readonly Camera Camera = new();
        ScriptRunner? _runner;

        public Game(params FeedbackEffect[] effects)
        {
            var eye = Scene.Create("Camera");
            eye.Transform.Position = new(0, 1, 6);
            eye.Add(Camera);
            Thing = Scene.Create("Thing");
            Thing.Transform.Position = new(1, 2, 0);
            Thing.Transform.Scale = new(1, 2, 1);
            Thing.Add(new MeshRenderer { Shader = "PBR" });
            Thing.Add(Watcher);
            Feedback.Effects = [.. effects];
            Thing.Add(Feedback);
        }

        public ScriptRunner Runner => _runner ??= new ScriptRunner(Scene);
        public Game Started() { Runner.Tick(1 / 60f); return this; }
        public void Run(float seconds, float frame = 1 / 60f, Action? each = null)
        {
            for (var i = 0; i < (int)MathF.Round(seconds / frame); i++) { Runner.Tick(frame); each?.Invoke(); }
        }

        /// <summary>The largest something gets over a while.</summary>
        public float Most(float seconds, Func<float> what) { var most = float.MinValue; Run(seconds, each: () => most = MathF.Max(most, what())); return most; }

        public void Dispose()
        {
            _runner?.Dispose();
            (Feedback.Shaking, Feedback.Flashing, Time.Scale) = (1, 1, 1);
        }
    }

    public static TheoryData<FeedbackPreset> Presets => [.. Enum.GetValues<FeedbackPreset>()];

    [Theory]
    [MemberData(nameof(Presets))]
    public void EverySet_Shows_AndLeavesTheSceneAsItWas(FeedbackPreset preset)
    {
        using var game = new Game();
        game.Scene.Create("Volume").Add(new Volume());
        game.Feedback.Use(preset);
        game.Started();
        var before = SceneFile.Serialize(game.Scene);
        Assert.True(game.Feedback.Play());
        var changed = false;
        game.Run(0.4f, each: () => changed |= SceneFile.Serialize(game.Scene) != before);
        Assert.True(changed);
        game.Run(6);
        Assert.False(game.Feedback.IsPlaying);
        Assert.Equal(before, SceneFile.Serialize(game.Scene));
    }

    [Fact]
    public void Scripts_NeverSeeIt_AndMovingMeanwhile_IsKept()
    {
        using var game = new Game(new MoveEffect { Amount = new(0, 0, 1) }, new SquashEffect()).Started();
        game.Feedback.Play();
        float moved = 0, squashed = 0;
        game.Run(0.2f, each: () =>
        {
            moved = MathF.Max(moved, MathF.Abs(game.Thing.Transform.Position.Z));
            squashed = MathF.Max(squashed, MathF.Abs(game.Thing.Transform.Scale.X - 1));
        });
        Assert.True(moved > 0.4f && squashed > 0.1f, $"moved {moved}, squashed {squashed}");
        Assert.All(game.Watcher.Seen, s => Assert.Equal((new Vector3(1, 2, 0), new Vector3(1, 2, 1)), (s.Position, s.Scale)));
        // Something else puts it elsewhere between frames: that stays.
        game.Thing.Transform.Position = new(5, 5, 5);
        game.Run(1);
        Assert.Equal(new(5, 5, 5), game.Thing.Transform.Position);
        Assert.Equal(new(1, 2, 1), game.Thing.Transform.Scale);
    }

    [Theory]
    [InlineData(FeedbackWhenPlaying.Restart, 1)]
    [InlineData(FeedbackWhenPlaying.Overlap, 3)]
    [InlineData(FeedbackWhenPlaying.Ignore, 1)]
    public void PlayedOverAndOver_ItNeverDrifts(FeedbackWhenPlaying when, int most)
    {
        using var game = new Game(new MoveEffect { Amount = new(0, 0, 1), Duration = 0.5f, Motion = FeedbackMotion.Curve, Path = Curve.Constant() }) { Feedback = { WhenPlaying = when } }.Started();
        for (var i = 0; i < 3; i++) Assert.Equal(when != FeedbackWhenPlaying.Ignore || i == 0, game.Feedback.Play());
        game.Run(1 / 60f);
        Assert.Equal(most, game.Thing.Transform.Position.Z, 3);
        game.Run(1);
        Assert.Equal(new(1, 2, 0), game.Thing.Transform.Position);
    }

    [Fact]
    public void Stop_PutsEverythingBack()
    {
        using var game = new Game(new TurnEffect(), new FlashEffect(), new LightEffect(), new FlashScreenEffect(), new FloatingTextEffect(), new SlowMotionEffect()).Started();
        var before = SceneFile.Serialize(game.Scene);
        game.Feedback.Play();
        game.Run(0.05f);
        Assert.NotEqual(before, SceneFile.Serialize(game.Scene));
        game.Feedback.Stop();
        game.Run(1 / 60f);
        Assert.Equal(before, SceneFile.Serialize(game.Scene));
        game.Run(1 / 60f);
        Assert.Equal(1 / 60f, Time.Delta, 5);
    }

    [Fact]
    public void AFreeze_StopsEverything_ThenLetsGo_AndLeavesTheScriptsOwnSpeedAlone()
    {
        using var game = new Game(new FreezeEffect { Seconds = 0.1f });
        var ball = game.Scene.Create("Ball");
        ball.Transform.Position = new(0, 50, 0);
        ball.Add(Collider.Sphere());
        ball.Add(new Rigidbody());
        game.Started();
        game.Run(0.5f);
        Time.Scale = 0.5f;
        game.Feedback.Play();
        game.Run(1 / 60f);
        var held = ball.Transform.Position;
        game.Run(4 / 60f, each: () => Assert.Equal(0, Time.Delta));
        Assert.Equal(held, ball.Transform.Position);
        Assert.Equal(0.5f, Time.Scale);
        game.Run(0.2f);
        Assert.True(ball.Transform.Position.Y < held.Y - 0.1f);
        Assert.Equal(0.5f / 60, Time.Delta, 5);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0.25f)]
    [InlineData(0)]
    public void Physics_GoesAtTheGamesSpeed_AndSmoothly(float scale)
    {
        using var game = new Game();
        var ball = game.Scene.Create("Ball");
        ball.Transform.Position = new(0, 100, 0);
        ball.Add(Collider.Sphere());
        ball.Add(new Rigidbody { Drag = 0 });
        game.Started();
        Time.Scale = scale;
        // (It has fallen for one frame already.)
        var (still, last, from, speed) = (0, ball.Transform.Position.Y, ball.Transform.Position.Y, 9.81f / 60);
        game.Run(2, each: () => { if (ball.Transform.Position.Y == last) still++; last = ball.Transform.Position.Y; });
        var seconds = 2 * scale;
        Assert.Equal(from - speed * seconds - 9.81f / 2 * seconds * seconds, ball.Transform.Position.Y, 0.2f * scale * scale + 0.01f);
        if (scale > 0) Assert.True(still < 30, $"stood still in {still} of 120 frames");
    }

    [Fact]
    public void SlowMotion_EasesInAndOut_InRealTime()
    {
        using var game = new Game(new SlowMotionEffect { Speed = 0.2f, Seconds = 1, EaseIn = 0.1f, EaseOut = 0.4f }).Started();
        game.Feedback.Play();
        game.Run(0.3f);
        Assert.Equal(0.2f / 60, Time.Delta, 4);
        game.Run(0.5f);
        Assert.InRange(Time.Delta * 60, 0.3f, 0.95f);
        game.Run(0.3f);
        Assert.Equal(1 / 60f, Time.Delta, 5);
    }

    [Fact]
    public void Waits_Delays_AndRepeats_KeepTheirTimes()
    {
        var feedback = new Feedback
        {
            Effects =
            [
                new SquashEffect { Duration = 0.5f }, new MoveEffect { Duration = 0.2f, Delay = 0.1f, Repeat = 3, Interval = 0.1f },     // to 0.9
                new WaitEffect { Seconds = 0.1f }, new FlashEffect { Duration = 0.3f },                                                     // from 1
                new WaitEffect { Seconds = 0.05f, ForThoseAbove = false }, new ShakeCameraEffect(), new BlinkEffect { Enabled = false, Duration = 9 },
            ],
        };
        var starts = FeedbackPlay.Plan(feedback, null).Select(p => MathF.Round(p.Start, 3)).ToArray();
        Assert.Equal([0, 0.1f, 0.4f, 0.7f, 1, 1.05f], starts);
        Assert.Equal(1.3f, feedback.Duration, 3);
    }

    [Fact]
    public void Chance_Cooldown_AndOff()
    {
        using var game = new Game(new CallScriptEffect { Method = "Ouch", Chance = 0 }, new CallScriptEffect { Method = "Ouch" }) { Feedback = { Cooldown = 0.5f } }.Started();
        Assert.True(game.Feedback.Play());
        game.Run(0.1f);
        Assert.Equal(1, game.Watcher.Calls);
        Assert.False(game.Feedback.Play());
        game.Run(0.5f);
        Assert.True(game.Feedback.Play());
        game.Run(0.6f);
        game.Feedback.Enabled = false;
        Assert.False(game.Feedback.Play());
        Assert.Equal(2, game.Watcher.Calls);
    }

    [Fact]
    public void Chance_IsAsOftenAsItSays()
    {
        var feedback = new Feedback { Effects = [new SquashEffect { Chance = 30 }] };
        var dice = new Random(5);
        Assert.InRange(Enumerable.Range(0, 2000).Count(_ => FeedbackPlay.Plan(feedback, dice).Count == 1), 520, 680);
    }

    [Fact]
    public void ItActsOn_WhatItIsPlayedOn_OrTheObjectAnEffectNames()
    {
        using var game = new Game(new MoveEffect { Motion = FeedbackMotion.Curve, Path = Curve.Constant(), Amount = new(1, 0, 0) }, new MoveEffect { Motion = FeedbackMotion.Curve, Path = Curve.Constant(), Amount = new(0, 1, 0) });
        Entity enemy = game.Scene.Create("Enemy"), named = game.Scene.Create("Named");
        game.Feedback.Effects[1].On(named);
        game.Started();
        game.Feedback.Play(2, on: enemy);
        game.Run(1 / 60f);
        Assert.Equal((new Vector3(2, 0, 0), new Vector3(0, 2, 0), new Vector3(1, 2, 0)), (enemy.Transform.Position, named.Transform.Position, game.Thing.Transform.Position));
    }

    [Fact]
    public void TheFlash_GlowsAndGoes_AndTheTextSaysWhatItIsTold()
    {
        using var game = new Game(new FlashEffect { Color = new(1, 0, 0, 1), Glow = 3 }, new FloatingTextEffect { Spread = 0 }).Started();
        var renderer = game.Thing.Get<MeshRenderer>()!;
        var plain = renderer.Color;
        game.Feedback.Play(at: new(0, 1, 0), text: "42");
        game.Run(2 / 60f);
        Assert.True(renderer.Color.X > 0.9f && renderer.Color.Y < 0.2f && renderer.Get("EmissionIntensity")!.Value.X > 2.5f);
        var text = game.Scene.Active<UIText>().Single();
        Assert.Equal("42", text.Text);
        Assert.InRange(text.Offset.X, -2, 2);                       // straight ahead of the camera
        Assert.True(text.Offset.Y < 0 && text.Color.W > 0.9f);      // half a metre above the middle
        game.Run(1);
        Assert.Equal(plain, renderer.Color);
        Assert.Empty(renderer.Properties);
        Assert.Empty(game.Scene.Active<UIText>());
    }

    [Theory, InlineData(false), InlineData(true)]
    public void AMaterialsNumber_Moves_AndGoesBack_UnlessItStays(bool stays)
    {
        using var game = new Game(new MaterialEffect { Setting = "Amount", Duration = .5f, Stays = stays }).Started();
        var renderer = game.Thing.Get<MeshRenderer>()!;
        renderer.Shader = "Dissolve";
        game.Feedback.Play();
        game.Run(.25f);
        Assert.InRange(renderer.Get("Amount")!.Value.X, .3f, .7f);
        game.Run(1);
        if (stays) Assert.Equal(1, renderer.Get("Amount")!.Value.X);
        else Assert.Empty(renderer.Properties);
    }

    [Fact]
    public void ThePlayersSettings_TurnShakingAndFlashingDown()
    {
        FeedbackEffect[] effects = [new ShakeCameraEffect { Amount = 1 }, new KickCameraEffect { Degrees = new(10, 0, 0) }, new ZoomEffect(), new FlashEffect(), new FlashScreenEffect(), new LightEffect()];
        using var game = new Game(effects).Started();
        (Feedback.Shaking, Feedback.Flashing) = (0, 0);
        game.Feedback.Play();
        game.Run(0.1f, each: () =>
        {
            Assert.Equal((0, Vector3.Zero, 0), (game.Camera.Shake.Trauma, game.Camera.Entity!.Transform.Rotation, game.Camera.FieldOfViewOffset));
            Assert.Empty(game.Thing.Get<MeshRenderer>()!.Properties);
            Assert.All(game.Scene.Active<UIPanel>(), p => Assert.Equal(0, p.Color.W));
            Assert.All(game.Scene.Active<Light>(), l => Assert.Equal(0, l.Intensity));
        });
        (Feedback.Shaking, Feedback.Flashing) = (1, 1);
        game.Feedback.Play();
        game.Run(0.07f);
        Assert.True(game.Camera.Shake.Trauma > 0.5f && game.Camera.Entity!.Transform.Rotation.X > 5 && game.Camera.FieldOfViewOffset < -3);
        Assert.True(game.Scene.Active<UIPanel>().Single().Color.W > 0.1f && game.Scene.Active<Light>().Single().Intensity > 3);
    }

    [Fact]
    public void TheZoom_WorksOnACameraWithARealLens()
    {
        using var game = new Game(new ZoomEffect { Degrees = -10, Path = Curve.Constant() });
        (game.Camera.PhysicalLens, game.Camera.FocalLength) = (true, 35);
        game.Started();
        var plain = game.Camera.VerticalFieldOfView;
        game.Feedback.Play();
        game.Run(1 / 60f);
        Assert.Equal(plain - 10, game.Camera.VerticalFieldOfView, 2);
        game.Run(1);
        Assert.Equal(plain, game.Camera.VerticalFieldOfView);
    }

    [Fact]
    public void Shake_FallsOffWithDistance()
    {
        using var game = new Game(new ShakeCameraEffect { Amount = 1, Reach = 20 }).Started();
        game.Feedback.Play(at: new(0, 1, -100));
        game.Run(1 / 60f);
        Assert.Equal(0, game.Camera.Shake.Trauma);
        game.Feedback.Play(at: new(0, 1, 0));
        game.Run(1 / 60f);
        Assert.InRange(game.Camera.Shake.Trauma, 0.7f, 0.9f);
    }

    [Fact]
    public void AScreenPulse_KeepsTheScenesOwnGrading()
    {
        using var game = new Game(new ScreenPulseEffect { Edges = 0.7f, Saturation = -50, Duration = 1 });
        game.Scene.Create("Look").Add(new Volume { ColorAdjustments = new() { Active = true, Contrast = 20, Saturation = 10 } });
        game.Started();
        game.Feedback.Play();
        game.Run(0.12f);
        var look = PostSettings.Blend(game.Scene, Vector3.Zero);
        Assert.Equal(20, look.Contrast, 2);
        Assert.InRange(look.Saturation, -50, -25);
        Assert.InRange(look.VignetteIntensity, 0.4f, 0.7f);
        game.Run(1);
        Assert.Equal((10, 0), (PostSettings.Blend(game.Scene, Vector3.Zero).Saturation, PostSettings.Blend(game.Scene, Vector3.Zero).VignetteIntensity));
    }

    [Fact]
    public void WhatIsPickedUpAndDestroyed_StillFinishesItsFeedback()
    {
        using var game = new Game(new LightEffect { Duration = 0.4f }, new CallScriptEffect { Method = "Ouch", Delay = 0.2f }, new ParticlesEffect()).Started();
        game.Feedback.Play();
        ScriptRunner.QueueDestroy(game.Thing);
        game.Run(0.1f);
        Assert.Null(game.Thing.Scene);
        Assert.Equal(new(1, 2, 0), game.Scene.Active<Light>().Single().Entity!.Transform.Position);
        Assert.Equal(20, game.Scene.Active<ParticleSystem>().Single().ParticleCount);
        game.Run(3);
        Assert.Empty(game.Scene.Active<Light>());
        Assert.Empty(game.Scene.Active<ParticleSystem>());
    }

    [Fact]
    public void PlayOnStart_Loop_AndTwoThatPlayEachOther()
    {
        using var game = new Game(new SquashEffect { Duration = 0.1f }) { Feedback = { PlayOnStart = true, Loop = true } };
        var other = game.Scene.Create("Other");
        var (a, b) = (new Feedback(), new Feedback());
        var first = game.Scene.Create("First");
        first.Add(a);
        other.Add(b);
        a.Effects = [new PlayFeedbackEffect().On(other)];
        b.Effects = [new PlayFeedbackEffect().On(first)];
        game.Started();
        game.Run(1);
        Assert.True(game.Feedback.IsPlaying);
        a.Play();
        game.Run(1);
        Assert.False(a.IsPlaying || b.IsPlaying);        // it peters out instead of going round for ever
        game.Feedback.Stop();
        game.Run(0.2f);
        Assert.False(game.Feedback.IsPlaying);
    }

    [Fact]
    public void UI_IsSquashedAboutItsMiddle()
    {
        using var game = new Game();
        var canvas = game.Scene.Create("Canvas");
        canvas.Add(new Canvas());
        var button = new UIButton { Anchor = UIAnchor.TopLeft, Offset = new(100, 50), Size = new(200, 60), FontSize = 30 };
        game.Scene.Create("Button", canvas).Add(button);
        game.Feedback.Effects = [new SquashEffect { Amount = new(0.5f, 1, 0), Motion = FeedbackMotion.Curve, Path = Curve.Constant() }.On(button.Entity)];
        Vector2 Middle() { UISystem.Layout(game.Scene, new(1920, 1080)); return button.ScreenPosition + button.ScreenSize / 2; }
        var before = Middle();
        game.Started();
        game.Feedback.Play();
        game.Run(1 / 60f);
        Assert.Equal((new Vector2(300, 120), 60f), (button.Size, button.FontSize));
        Assert.True(Vector2.Distance(before, Middle()) < 0.01f);
        game.Run(1);
        Assert.Equal((new Vector2(200, 60), new Vector2(100, 50), 30f), (button.Size, button.Offset, button.FontSize));
    }

    [Fact]
    public void EveryEffect_IsInTheMenu_CanBeCopied_AndIsSavedWithItsSettings()
    {
        var kinds = typeof(FeedbackEffect).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(FeedbackEffect)) && !t.IsAbstract).ToHashSet();
        Assert.Equal(kinds, FeedbackInspector.Kinds.Select(k => k.Type).ToHashSet());
        var scene = new Scene();
        var target = scene.Create("Target");
        var feedback = new Feedback { Loop = true, Cooldown = 2 };
        scene.Create("From").Add(feedback);
        foreach (var kind in kinds)
        {
            var effect = (FeedbackEffect)Activator.CreateInstance(kind)!;
            (effect.Delay, effect.Chance) = (0.25f, 40);
            effect.On(target);
            Assert.Equal((kind, 0.25f), (effect.Copy().GetType(), effect.Copy().Delay));
            feedback.Effects.Add(effect);
        }
        ((MotionEffect)feedback.Effects.First(e => e is MotionEffect)).Path = Curve.Linear(0.2f, 0.7f);
        var json = SceneFile.Serialize(scene);
        var back = SceneFile.Deserialize(json);
        Assert.Equal(json, SceneFile.Serialize(back));
        Assert.All(back.All().SelectMany(e => e.Components.OfType<Feedback>()).Single().Effects, e => Assert.Equal((target.Id, 40f), (e.TargetId, e.Chance)));
    }

    // ---------------------------------------------------------------- in the editor

    [Fact]
    public void Duplicated_ItsEffectsActOnTheCopies()
    {
        var editor = new EditorContext();
        var enemy = editor.Scenes.CreateEntity("Enemy", null);
        var part = editor.Scenes.CreateEntity("Part", enemy);
        enemy.Add(new Feedback { Effects = [new SquashEffect().On(part)] });
        editor.Selection.Select(enemy);
        editor.Scenes.CopyObjects([enemy]);
        var copy = editor.Scenes.PasteObjects().Single();
        Assert.Equal(copy.Children.Single().Id, copy.Get<Feedback>()!.Effects[0].TargetId);
    }

    [Fact]
    public void ThePreview_ShowsOnlyWhileThePictureIsMade()
    {
        var editor = new EditorContext();
        var made = SceneCommands.CreatePrimitive(editor, PrimitiveShape.Cube);
        var feedback = new Feedback();
        feedback.Use(FeedbackPreset.HeavyHit);
        made.Add(feedback);
        var scene = editor.Scenes.Active;
        var before = SceneFile.Serialize(scene);
        FeedbackPreview.Play(feedback);
        var shown = false;
        for (var i = 0; i < 60; i++)
        {
            FeedbackPreview.Tick(scene, playing: false, 1 / 60f);
            using (FeedbackPreview.Showing(scene)) shown |= SceneFile.Serialize(scene) != before;
            Assert.Equal(before, SceneFile.Serialize(scene));
        }
        Assert.True(shown);
        Assert.False(FeedbackPreview.IsPlaying(feedback));
    }

    [Fact]
    public void TheInspector_AddsEffects_AndUndoes()
    {
        var editor = new EditorContext();
        var entity = SceneCommands.CreateFeedback(editor);
        var feedback = entity.Get<Feedback>()!;
        var had = feedback.Effects.Count;
        var gui = new FakeGui();
        gui.FlyoutChoice[""] = FeedbackInspector.Kinds.ToList().FindIndex(k => k.Type == typeof(ShakeCameraEffect));
        FeedbackInspector.Draw(gui, editor, feedback, new MemberEditor());
        Assert.Equal(had + 1, feedback.Effects.Count);
        Assert.IsType<ShakeCameraEffect>(feedback.Effects[^1]);
        editor.Undo.Undo();
        Assert.Equal(had, feedback.Effects.Count);
    }
}
