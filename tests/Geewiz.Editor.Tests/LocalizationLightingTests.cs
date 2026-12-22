using System.Numerics;

namespace Geewiz.Editor.Tests;

public sealed class LocalizationLightingTests
{
    [Fact]
    public void Localization_switches_languages_falls_back_and_formats_values()
    {
        Localization.Use(new LocalizationTable
        {
            DefaultLanguage = "en",
            Languages = new()
            {
                ["en"] = new() { ["greeting"] = "Hello {name}", ["onlyEnglish"] = "Fallback" },
                ["fr"] = new() { ["greeting"] = "Bonjour {name}" },
            },
        }, "fr-NZ");

        Assert.Equal("Bonjour Max", Localization.Get("greeting", ("name", "Max")));
        Assert.Equal("Fallback", Localization.Get("onlyEnglish"));
        Assert.Equal("missing", Localization.Get("missing"));
    }

    [Fact]
    public void LocalizedText_updates_UI_when_language_changes()
    {
        Localization.Use(new LocalizationTable { Languages = new() { ["en"] = new() { ["play"] = "Play" }, ["mi"] = new() { ["play"] = "Tākaro" } } }, "mi");
        var scene = new Scene();
        var entity = scene.Create("Label");
        var text = (UIText)entity.Add(new UIText());
        entity.Add(new LocalizedText { Key = "play" });

        using var runner = new ScriptRunner(scene);
        runner.Tick(0.01f);
        Assert.Equal("Tākaro", text.Text);
    }

    [Fact]
    public void Decals_round_trip_and_a_scene_with_the_old_baked_lighting_still_opens()
    {
        var scene = new Scene();
        scene.Create("Mark").Add(new Decal { Texture = "Assets/mark.png", Size = new Vector3(2, 1, 3), Opacity = 0.5f });

        var copy = SceneFile.Copy(scene);
        Assert.Equal("Assets/mark.png", copy.All().Single(e => e.Name == "Mark").Get<Decal>()!.Texture);

        var old = SceneFile.Deserialize(SceneFile.Serialize(scene).Replace("\"type\": \"Decal\"", "\"type\": \"BakedLighting\", \"mixRealtimeLighting\": false"));
        for (var i = 0; i < 2; i++)                                                 // and still once it has been saved again
        {
            var left = old.All().Single(e => e.Name == "Mark").Get<MissingScript>()!;
            Assert.Equal("BakedLighting", left.ScriptName);
            Assert.False(left.Fields.GetProperty("mixRealtimeLighting").GetBoolean());
            old = SceneFile.Copy(old);
        }
    }
}
