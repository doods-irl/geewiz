using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Builds the sample project's <b>Game Feel Demo</b> scene from code: a row of things, each with one of the ready-made feedbacks. Runs only with GEEWIZ_BUILD_FEELDEMO set to a project's folder.</summary>
public class FeelDemoSceneBuilder
{
    const string Show = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Numerics;
        using Geewiz;

        /// <summary>The Game Feel Demo: plays each thing's Feedback in turn. Click one to play it yourself, and press F to see the same without any feel.</summary>
        public class FeelShow : Script
        {
            [Range(0.3f, 5), Tooltip("Seconds between one and the next")] public float every = 1.3f;
            [Tooltip("Seconds without a click before it goes on by itself")] public float restAfterClick = 5;

            List<Feedback> _all = new();
            bool _feel = true;
            float _next = 0.6f;
            int _turn;

            void Start()
            {
                _all = Find("Things").Children.Select(e => e.Get<Feedback>()).Where(f => f != null).ToList();
                Say("Click anything");
            }

            void Update()
            {
                if (Input.Pressed(Key.F))
                {
                    _feel = !_feel;
                    foreach (var feedback in _all) { feedback.Stop(); feedback.Enabled = _feel; }
                    Say(_feel ? "Feel on" : "Feel off");
                }
                if (Input.MousePressed(0) && !Input.PointerOverUI && Physics.Raycast(Camera.Main.ScreenPointToRay(Input.MousePosition), out var hit) && hit.Entity.Get<Feedback>() is { } clicked)
                {
                    Hit(clicked, hit.Point);
                    _next = restAfterClick;
                }
                // Real time, so the slow motion doesn't hold up the next one.
                if ((_next -= Time.UnscaledDelta) > 0) return;
                _next = every;
                var thing = _all[_turn++ % _all.Count];
                Hit(thing, thing.Entity.Transform.Position + new Vector3(0, 0.3f, 0.6f));
            }

            // One call does all of it: how strong, where, and what the number says.
            void Hit(Feedback feedback, Vector3 where)
            {
                var name = feedback.Entity.Name;
                Say(name);
                if (name == "Hit") feedback.Play(at: where, text: Random.Shared.Next(8, 20).ToString());
                else if (name == "Heavy Hit") feedback.Play(at: where, text: Random.Shared.Next(80, 200) + "!");
                else feedback.Play();
            }

            void Say(string what) => Find("Now").Get<UIText>().Text = what;
        }
        """;

    [Fact]
    public void BuildTheFeelDemoScene()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_BUILD_FEELDEMO") is not { Length: > 0 } project) return;
        var scene = Scene.CreateNatural("Game Feel Demo");
        foreach (var e in scene.All().Where(e => e.Get<MeshRenderer>() is not null).ToList()) scene.Detach(e);
        scene.Environment.SunFromTimeOfDay = true;
        scene.Environment.TimeOfDay = 9.4f;
        Entity Put(string name, Vector3 at, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            entity.Transform.Position = at;
            scene.Attach(entity, parent);
            return entity;
        }
        MeshRenderer Solid(PrimitiveShape shape, Vector3 colour, float smooth = 0.45f)
        {
            var r = new MeshRenderer { Shape = shape, Shader = "PBR" };
            r.Properties["Color"] = [colour.X, colour.Y, colour.Z, 1];
            r.Properties["Smoothness"] = [smooth];
            return r;
        }
        Put("Floor", new(0, -0.5f, 0), null, Solid(PrimitiveShape.Cube, new(0.3f, 0.32f, 0.37f), 0.4f), Collider.Box()).Transform.Scale = new(60, 1, 60);
        Put("Back Wall", new(0, 2, -5), null, Solid(PrimitiveShape.Cube, new(0.38f, 0.41f, 0.5f), 0.2f), Collider.Box()).Transform.Scale = new(24, 5, 0.5f);

        var things = Put("Things", default, null);
        var stands = Put("Stands", default, null);
        (string Name, FeedbackPreset Set, PrimitiveShape Shape, Vector3 Size, Vector3 Colour, string? Sound, float Pitch)[] all =
        [
            ("Hit", FeedbackPreset.Hit, PrimitiveShape.Cube, new(0.9f), new(0.85f, 0.35f, 0.25f), "Thump", 1.5f),
            ("Heavy Hit", FeedbackPreset.HeavyHit, PrimitiveShape.Cube, new(1.1f), new(0.6f, 0.2f, 0.5f), "Thump", 1),
            ("Explosion", FeedbackPreset.Explosion, PrimitiveShape.Cylinder, new(0.8f, 0.55f, 0.8f), new(0.8f, 0.5f, 0.1f), "Thump", 0.6f),
            ("Gunshot", FeedbackPreset.Gunshot, PrimitiveShape.Cube, new(0.25f, 0.3f, 1.2f), new(0.2f, 0.21f, 0.23f), "Thump", 2.2f),
            ("Jump", FeedbackPreset.Jump, PrimitiveShape.Capsule, new(0.65f, 0.55f, 0.65f), new(0.25f, 0.6f, 0.9f), null, 1),
            ("Land", FeedbackPreset.Land, PrimitiveShape.Capsule, new(0.65f, 0.55f, 0.65f), new(0.2f, 0.7f, 0.6f), "Thump", 1.8f),
            ("Hurt", FeedbackPreset.Hurt, PrimitiveShape.Capsule, new(0.65f, 0.55f, 0.65f), new(0.85f, 0.75f, 0.65f), "Thump", 1.2f),
            ("Pickup", FeedbackPreset.Pickup, PrimitiveShape.Sphere, new(0.6f), new(1, 0.75f, 0.15f), "Beep", 1.6f),
            ("Level Up", FeedbackPreset.LevelUp, PrimitiveShape.Hexagon, new(0.8f), new(0.35f, 0.75f, 0.35f), "Beep", 1),
        ];
        for (var i = 0; i < all.Length; i++)
        {
            var (name, set, shape, size, colour, sound, pitch) = all[i];
            var back = i < 5;
            var x = back ? (i - 2) * 2.3f : (i - 6.5f) * 2.3f;
            var (z, stand) = back ? (-1.8f, 1.1f) : (0.9f, 0.4f);
            Put($"{name} Stand", new(x, stand / 2, z), stands, Solid(PrimitiveShape.Cube, new(0.62f, 0.62f, 0.66f), 0.3f), Collider.Box()).Transform.Scale = new(1.5f, stand, 1.5f);
            var half = shape is PrimitiveShape.Cylinder or PrimitiveShape.Capsule ? size.Y : size.Y / 2;
            var feedback = new Feedback();
            feedback.Use(set);
            if (sound is not null) feedback.Effects.Add(new SoundEffect { Clip = $"Assets/Sounds/{sound}.wav", PitchMin = pitch * 0.92f, PitchMax = pitch * 1.08f, Volume = 0.7f });
            Put(name, new(x, stand + half, z), things, Solid(shape, colour), Collider.Box(), feedback).Transform.Scale = size;
        }

        var canvas = Put("Words", default, null, new Canvas());
        Put("Now", default, canvas, new UIText { Anchor = UIAnchor.Top, Offset = new(0, 40), Size = new(900, 80), Text = "", FontSize = 56, OutlineWidth = 3, OutlineColor = new(0, 0, 0, 0.7f) });
        Put("Help", default, canvas, new UIText { Anchor = UIAnchor.Bottom, Offset = new(0, -30), Size = new(1200, 50), Text = "Click a thing to play it.  F turns the feel off, to compare.", FontSize = 26, OutlineWidth = 2, OutlineColor = new(0, 0, 0, 0.7f) });

        var camera = scene.Active<Camera>().Single();
        camera.Entity!.Transform.Position = new(0, 3.4f, 7.6f);
        camera.Entity.Transform.Rotation = new(-15, 0, 0);
        camera.Entity.Add(new FeelShowPlaceholder());

        var text = SceneFile.Serialize(scene).Replace("\"FeelShowPlaceholder\"", "\"FeelShow\"");
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Scripts"));
        Directory.CreateDirectory(Path.Combine(project, "Assets", "Scenes"));
        File.WriteAllText(Path.Combine(project, "Assets", "Scripts", "FeelShow.cs"), Show + "\n");
        File.WriteAllText(Path.Combine(project, "Assets", "Scenes", "Game Feel Demo.scene"), text);
        foreach (var made in new[] { "Scripts/FeelShow.cs", "Scenes/Game Feel Demo.scene" })
            Geewiz.Core.AssetDatabase.EditSettings(Path.Combine(project, "Assets", made), settings => settings);
    }
}

public sealed class FeelShowPlaceholder : Script;
