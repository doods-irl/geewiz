using System.Text.Json.Nodes;
using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>Merging two people's edits of one scene by what is in it, not by lines of text.</summary>
public class SceneMergeTests
{
    // ---------------------------------------------------------------- a scene to edit

    static string Base()
    {
        var scene = new Scene { Name = "Level" };
        Entity Add(string name, Entity? parent, params Component[] components)
        {
            var entity = new Entity { Name = name };
            foreach (var c in components) entity.Add(c);
            scene.Attach(entity, parent);
            return entity;
        }
        var rig = Add("Rig", null);
        Add("Wheel", rig, new MeshRenderer());
        Add("Door", rig, new Rigidbody { Mass = 5 }, new Collider());
        Add("Lamp", null, new Light { Intensity = 2 });
        Add("Crate", null, new MeshRenderer(), new Rigidbody());
        return SceneFile.Serialize(scene);
    }

    static JsonObject Doc(string json) => JsonNode.Parse(json)!.AsObject();

    static string Edit(string json, Action<JsonObject> change)
    {
        var doc = Doc(json);
        change(doc);
        return doc.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    /// <summary>The object called <paramref name="name"/>, anywhere in the file.</summary>
    static JsonObject Find(JsonObject doc, string name)
    {
        JsonObject? Look(JsonArray list)
        {
            foreach (var node in list.OfType<JsonObject>())
            {
                if (node["name"]?.GetValue<string>() == name) return node;
                if (Look(node["children"]!.AsArray()) is { } found) return found;
            }
            return null;
        }
        return Look(doc["roots"]!.AsArray()) ?? throw new KeyNotFoundException(name);
    }

    static JsonObject Component(JsonObject entity, string type) => entity["components"]!.AsArray().OfType<JsonObject>().First(c => c["type"]!.GetValue<string>() == type);

    static JsonArray ListOf(JsonObject doc, string parent) => parent == "" ? doc["roots"]!.AsArray() : Find(doc, parent)["children"]!.AsArray();

    static List<string?> Names(JsonArray list) => [.. list.OfType<JsonObject>().Select(n => n["name"]!.GetValue<string>())];

    static JsonObject Merged(string b, string o, string t, out IReadOnlyList<string> conflicts)
    {
        var result = SceneMerge.Merge(b, o, t);
        conflicts = result.Conflicts;
        SceneFile.Deserialize(result.Json);                       // whatever comes out is a scene the editor can open
        return Doc(result.Json);
    }

    static JsonObject Entity(string name) => new() { ["id"] = Guid.NewGuid().ToString(), ["name"] = name, ["active"] = true, ["components"] = new JsonArray(), ["children"] = new JsonArray() };

    // ---------------------------------------------------------------- nothing to merge

    [Fact]
    public void MergingAFileWithItself_ChangesNothing_ByteForByte()
    {
        var b = Base();
        var result = SceneMerge.Merge(b, b, b);
        Assert.True(result.IsClean);
        Assert.Equal(b, result.Json);
    }

    [Fact]
    public void EverySampleSceneAndPrefab_MergesWithItselfUnchanged()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var files = Directory.EnumerateFiles(Path.Combine(dir!, "samples/SampleProject/Assets"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".scene") || f.EndsWith(".prefab")).ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var result = SceneMerge.Merge(text, text, text);
            Assert.True(result.IsClean, file);
            Assert.True(JsonNode.DeepEquals(Doc(text), Doc(result.Json)), file);   // the same file (only spelling such as \u00b7 vs \u00B7 may differ)
            Assert.Equal(text.Split('\n').Length, result.Json.Split('\n').Length);
        }
    }

    [Fact]
    public void WhenOnlyOneSideChanged_ThatSideIsTheResult()
    {
        var b = Base();
        var edited = Edit(b, d => Find(d, "Lamp")["name"] = "Sun");
        Assert.Equal(edited, SceneMerge.Merge(b, edited, b).Json);
        Assert.Equal(edited, SceneMerge.Merge(b, b, edited).Json);
    }

    // ---------------------------------------------------------------- fields

    [Fact]
    public void DifferentFieldsOfTheSameObject_BothSurvive()
    {
        var b = Base();
        var o = Edit(b, d => Component(Find(d, "Lamp"), "Light")["intensity"] = 9);
        var t = Edit(b, d => Component(Find(d, "Lamp"), "Light")["range"] = 40);
        var m = Merged(b, o, t, out var conflicts);
        Assert.Empty(conflicts);
        var light = Component(Find(m, "Lamp"), "Light");
        Assert.Equal((9, 40), (light["intensity"]!.GetValue<int>(), light["range"]!.GetValue<int>()));
    }

    [Fact]
    public void OneVectorsDifferentAxes_BothSurvive()
    {
        var b = Base();
        var o = Edit(b, d => Find(d, "Crate")["transform"]!["position"]!["x"] = 4);
        var t = Edit(b, d => Find(d, "Crate")["transform"]!["position"]!["y"] = 7);
        var m = Merged(b, o, t, out var conflicts);
        Assert.Empty(conflicts);
        var position = Find(m, "Crate")["transform"]!["position"]!;
        Assert.Equal((4, 7), (position["x"]!.GetValue<int>(), position["y"]!.GetValue<int>()));
    }

    [Fact]
    public void TheSameFieldChangedTwoWays_IsAConflict_AndOursIsKept()
    {
        var b = Base();
        var o = Edit(b, d => Component(Find(d, "Lamp"), "Light")["intensity"] = 9);
        var t = Edit(b, d => Component(Find(d, "Lamp"), "Light")["intensity"] = 11);
        var m = Merged(b, o, t, out var conflicts);
        Assert.Equal(9, Component(Find(m, "Lamp"), "Light")["intensity"]!.GetValue<int>());
        var conflict = Assert.Single(conflicts);
        Assert.Contains("Lamp", conflict);
        Assert.Contains("intensity", conflict);
    }

    [Fact]
    public void TheSameChangeOnBothSides_IsNotAConflict()
    {
        var b = Base();
        var both = Edit(b, d => Find(d, "Lamp")["active"] = false);
        var result = SceneMerge.Merge(b, both, both);
        Assert.True(result.IsClean);
        Assert.Equal(both, result.Json);
    }

    [Fact]
    public void TheScenesOwnSettings_MergeToo()
    {
        var b = Base();
        var o = Edit(b, d => d["name"] = "Level One");
        var t = Edit(b, d => d["kind"] = "Menu");
        var m = Merged(b, o, t, out var conflicts);
        Assert.Empty(conflicts);
        Assert.Equal(("Level One", "Menu"), (m["name"]!.GetValue<string>(), m["kind"]!.GetValue<string>()));
    }

    [Fact]
    public void TwoShapeEditsMergeIntoTheirOwnSlots()
    {
        var scene = new Scene();
        var e = scene.Create("Body");
        e.Add<Collider>().Radius = 1;
        e.Add<Collider>().Radius = 2;
        var b = SceneFile.Serialize(scene);
        var o = Edit(b, d => Find(d, "Body")["components"]![0]!["radius"] = 3);
        var t = Edit(b, d => Find(d, "Body")["components"]![1]!["radius"] = 4);
        var result = SceneMerge.Merge(b, o, t);
        Assert.Empty(result.Conflicts);
        var body = SceneFile.Deserialize(result.Json).Roots.Single();
        Assert.Equal(new[] { 3f, 4f }, body.Components.OfType<Collider>().Select(c => c.Radius));
    }

    // ---------------------------------------------------------------- components

    [Fact]
    public void ComponentsAddedOnEachSide_AreBothThere_AndEditsMeetUp()
    {
        var b = Base();
        var o = Edit(b, d =>
        {
            Find(d, "Lamp")["components"]!.AsArray().Add(new JsonObject { ["type"] = "Outline", ["width"] = 4 });
            Component(Find(d, "Crate"), "Rigidbody")["mass"] = 20;
        });
        var t = Edit(b, d =>
        {
            Find(d, "Lamp")["components"]!.AsArray().Add(new JsonObject { ["type"] = "AudioListener" });
            Component(Find(d, "Crate"), "Rigidbody")["useGravity"] = false;
        });
        var m = Merged(b, o, t, out var conflicts);
        Assert.Empty(conflicts);
        Assert.Equal(["Light", "Outline", "AudioListener"], Find(m, "Lamp")["components"]!.AsArray().Select(c => c!["type"]!.GetValue<string>()));
        var body = Component(Find(m, "Crate"), "Rigidbody");
        Assert.Equal((20, false), (body["mass"]!.GetValue<int>(), body["useGravity"]!.GetValue<bool>()));
    }

    [Fact]
    public void ARemovedComponent_GoesWhenTheOtherSideLeftItAlone_ButIsAConflictIfTheyEditedIt()
    {
        var b = Base();
        var removed = Edit(b, d => Find(d, "Door")["components"]!.AsArray().Remove(Component(Find(d, "Door"), "Collider")));
        var m = Merged(b, removed, b, out var clean);
        Assert.Empty(clean);
        Assert.DoesNotContain("Collider", Find(m, "Door")["components"]!.AsArray().Select(c => c!["type"]!.GetValue<string>()));

        var edited = Edit(b, d => Component(Find(d, "Door"), "Collider")["isTrigger"] = true);
        var m2 = Merged(b, removed, edited, out var conflicts);
        Assert.Contains("Collider", Assert.Single(conflicts));
        Assert.Contains("Collider", Find(m2, "Door")["components"]!.AsArray().Select(c => c!["type"]!.GetValue<string>()));
    }

    // ---------------------------------------------------------------- the tree

    [Fact]
    public void ObjectsAddedOnEachSideUnderTheSameParent_AreBothThere()
    {
        var b = Base();
        var o = Edit(b, d => Find(d, "Rig")["children"]!.AsArray().Add(Entity("Seat")));
        var t = Edit(b, d => Find(d, "Rig")["children"]!.AsArray().Add(Entity("Mirror")));
        var m = Merged(b, o, t, out var conflicts);
        Assert.Empty(conflicts);
        Assert.Equal(["Wheel", "Door", "Seat", "Mirror"], Names(ListOf(m, "Rig")));
    }

    [Fact]
    public void ObjectsAddedAtTheTopLevel_OnBothSides_AreBothThere()
    {
        var b = Base();
        var o = Edit(b, d => d["roots"]!.AsArray().Add(Entity("Tree")));
        var t = Edit(b, d => d["roots"]!.AsArray().Add(Entity("Rock")));
        var m = Merged(b, o, t, out var conflicts);
        Assert.Empty(conflicts);
        Assert.Equal(["Rig", "Lamp", "Crate", "Tree", "Rock"], Names(ListOf(m, "")));
    }

    [Fact]
    public void ADeletion_StandsWhenTheOtherSideLeftTheObjectAlone()
    {
        var b = Base();
        var o = Edit(b, d => ListOf(d, "").Remove(Find(d, "Crate")));
        var t = Edit(b, d => Find(d, "Lamp")["name"] = "Sun");
        var m = Merged(b, o, t, out var conflicts);
        Assert.Empty(conflicts);
        Assert.Equal(["Rig", "Sun"], Names(ListOf(m, "")));
    }

    [Fact]
    public void ADeletionAgainstAnEdit_IsAConflict_AndTheObjectIsKept()
    {
        var b = Base();
        var o = Edit(b, d => ListOf(d, "").Remove(Find(d, "Crate")));
        var t = Edit(b, d => Component(Find(d, "Crate"), "Rigidbody")["mass"] = 50);
        var m = Merged(b, o, t, out var conflicts);
        Assert.Contains("Crate", Assert.Single(conflicts));
        Assert.Equal(50, Component(Find(m, "Crate"), "Rigidbody")["mass"]!.GetValue<int>());
    }

    [Fact]
    public void AnObjectMovedUnderAnotherParent_StillGetsTheOtherSidesEdits()
    {
        var b = Base();
        var o = Edit(b, d =>
        {
            var crate = Find(d, "Crate");
            ListOf(d, "").Remove(crate);
            Find(d, "Rig")["children"]!.AsArray().Add(crate);
        });
        var t = Edit(b, d => Component(Find(d, "Crate"), "Rigidbody")["mass"] = 50);
        var m = Merged(b, o, t, out var conflicts);
        Assert.Empty(conflicts);
        Assert.Contains("Crate", Names(ListOf(m, "Rig")));
        Assert.DoesNotContain("Crate", Names(ListOf(m, "")));
        Assert.Equal(50, Component(Find(m, "Crate"), "Rigidbody")["mass"]!.GetValue<int>());
    }

    [Fact]
    public void ReorderingOnOneSide_SurvivesEditsOnTheOther()
    {
        var b = Base();
        var o = Edit(b, d =>
        {
            var roots = ListOf(d, "");
            var crate = Find(d, "Crate");
            roots.Remove(crate);
            roots.Insert(0, crate);
        });
        var t = Edit(b, d => Find(d, "Lamp")["name"] = "Sun");
        var m = Merged(b, o, t, out var conflicts);
        Assert.Empty(conflicts);
        Assert.Equal(["Crate", "Rig", "Sun"], Names(ListOf(m, "")));

        var m2 = Merged(b, t, o, out _);   // the same, the other way round
        Assert.Equal(["Crate", "Rig", "Sun"], Names(ListOf(m2, "")));
    }

    [Fact]
    public void AChildAddedUnderAParentTheOtherSideDeleted_ComesToTheTopLevel_WithANote()
    {
        var b = Base();
        var o = Edit(b, d => ListOf(d, "").Remove(Find(d, "Rig")));
        var t = Edit(b, d => Find(d, "Rig")["children"]!.AsArray().Add(Entity("Seat")));
        var m = Merged(b, o, t, out var conflicts);
        Assert.Contains(conflicts, c => c.Contains("Seat") && c.Contains("parent was deleted"));
        Assert.Contains("Seat", Names(ListOf(m, "")));
    }

    [Fact]
    public void TwoMovesThatMakeALoop_AreBrokenInsteadOfLosingTheObjects()
    {
        var b = Base();
        // Ours puts Lamp under Crate; theirs puts Crate under Lamp.
        var o = Edit(b, d => { var lamp = Find(d, "Lamp"); ListOf(d, "").Remove(lamp); Find(d, "Crate")["children"]!.AsArray().Add(lamp); });
        var t = Edit(b, d => { var crate = Find(d, "Crate"); ListOf(d, "").Remove(crate); Find(d, "Lamp")["children"]!.AsArray().Add(crate); });
        var m = Merged(b, o, t, out var conflicts);
        Assert.Contains(conflicts, c => c.Contains("into each other"));
        var all = Names(ListOf(m, "")).Concat(Names(ListOf(m, "Lamp") is var l ? l : [])).Concat(Names(ListOf(m, "Crate")));
        Assert.Contains("Lamp", all);
        Assert.Contains("Crate", all);
    }

    // ---------------------------------------------------------------- prefabs and bad input

    [Fact]
    public void APrefab_MergesLikeAScene()
    {
        var scene = Base();   // one scene: its objects keep their ids in every version
        string Prefab(Action<JsonObject>? change = null)
        {
            var root = Doc(scene)["roots"]![0]!.AsObject();
            var doc = new JsonObject { ["format"] = 1, ["root"] = root.DeepClone() };
            change?.Invoke(doc["root"]!.AsObject());
            return doc.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n";
        }
        var b = Prefab();
        var o = Prefab(r => r["children"]![0]!["name"] = "Tyre");
        var t = Prefab(r => r["children"]!.AsArray().Add(Entity("Spoiler")));
        var result = SceneMerge.Merge(b, o, t);
        Assert.True(result.IsClean, string.Join("; ", result.Conflicts));
        var root2 = Doc(result.Json)["root"]!.AsObject();
        Assert.Equal(["Tyre", "Door", "Spoiler"], Names(root2["children"]!.AsArray()));
    }

    [Fact]
    public void FilesThatAreNotScenes_AreRefusedWithAReason()
    {
        var b = Base();
        Assert.Contains("not a scene", Assert.Throws<InvalidDataException>(() => SceneMerge.Merge(b, "[]", b)).Message);
        Assert.Contains("ours", Assert.Throws<InvalidDataException>(() => SceneMerge.Merge(b, "{ nope", b)).Message);
        var noId = Edit(b, d => Find(d, "Lamp").Remove("id"));
        Assert.Contains("no id", Assert.Throws<InvalidDataException>(() => SceneMerge.Merge(b, noId, b)).Message);
    }

    // ---------------------------------------------------------------- the command line (what git runs)

    [Fact]
    public void TheCommand_WritesTheMergeIntoOurs_AndExitsWithOneOnlyForConflicts()
    {
        using var dir = new TempDir();
        var b = Base();
        var o = Edit(b, d => Component(Find(d, "Lamp"), "Light")["intensity"] = 9);
        var t = Edit(b, d => Component(Find(d, "Lamp"), "Light")["range"] = 40);
        var (bf, of, tf) = (dir.Write("base.scene", b), dir.Write("ours.scene", o), dir.Write("theirs.scene", t));

        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, Cli.Run(["merge-scene", bf, of, tf, "Assets/Scenes/Level.scene"], output, error));
        var light = Component(Find(Doc(File.ReadAllText(of)), "Lamp"), "Light");
        Assert.Equal((9, 40), (light["intensity"]!.GetValue<int>(), light["range"]!.GetValue<int>()));
        Assert.Equal("", error.ToString());

        var clash = dir.Write("theirs2.scene", Edit(b, d => Component(Find(d, "Lamp"), "Light")["intensity"] = 11));
        var clashError = new StringWriter();
        Assert.Equal(1, Cli.Run(["merge-scene", bf, of, clash], output, clashError));
        Assert.Contains("conflict: Lamp", clashError.ToString());

        Assert.Equal(1, Cli.Run(["merge-scene", bf, of, dir.Write("junk.scene", "nope")], output, new StringWriter()));
    }
}

/// <summary>Telling git to use the merge: the repository's attributes and config, and what new projects start with.</summary>
public class SceneMergeSetupTests
{
    static string? Git(string folder, params string[] args)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(start)!;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0 ? text.Trim() : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }   // no git on this machine
    }

    [Fact]
    public void SetupGit_WritesTheAttributes_AndTheDriver_AndCanBeRunAgain()
    {
        using var dir = new TempDir();
        if (Git(dir.Path, "init", "-q") is null) return;   // git isn't installed: nothing to check here
        File.WriteAllText(Path.Combine(dir.Path, ".gitattributes"), "*.geewiz -text");

        Assert.Equal(0, Cli.Run(["setup-git", dir.Path], new StringWriter(), new StringWriter()));
        Assert.Equal(0, Cli.Run(["setup-git", dir.Path], new StringWriter(), new StringWriter()));

        var attributes = File.ReadAllLines(Path.Combine(dir.Path, ".gitattributes"));
        Assert.Equal(["*.geewiz -text", "*.scene merge=geewiz", "*.prefab merge=geewiz"], attributes);
        var driver = Git(dir.Path, "config", "--local", "merge.geewiz.driver");
        Assert.NotNull(driver);
        Assert.EndsWith("merge-scene %O %A %B %P", driver);
    }

    [Fact]
    public void SetupGit_RefusesAFolderThatIsNotARepository()
    {
        using var dir = new TempDir();
        var error = new StringWriter();
        Assert.Equal(1, Cli.Run(["setup-git", dir.Path], new StringWriter(), error));
        Assert.Contains("isn't a git repository", error.ToString());
    }

    [Fact]
    public void NewProjects_AskGitToMergeScenesByObjectId()
    {
        using var dir = new TempDir();
        var project = ProjectSession.Create("Merge", dir.Path, asArchive: false);
        var attributes = File.ReadAllText(Path.Combine(project, ".gitattributes"));
        Assert.Contains("*.scene merge=geewiz", attributes);
        Assert.Contains("*.prefab merge=geewiz", attributes);
    }
}
