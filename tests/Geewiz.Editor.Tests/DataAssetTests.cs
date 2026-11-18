using Geewiz.Core;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Projects;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

public class Gear : DataAsset
{
    public string title = "Plain";
    [Range(0, 100)] public float power = 10;
    public int level = 1;
    public Color tint = Color.White;
    public int loadedTimes;
    protected override void OnLoaded() => loadedTimes++;
}

public class Blade : Gear
{
    public float sharpness = 5;
}

public class Carrier : Script
{
    public Gear? primary;
    public Blade? sidearm;
}

[Collection("Prefabs")] // DataAssets.ProjectRoot and ScriptTypes are shared
public sealed class DataAssetTests : IDisposable
{
    readonly TempDir _dir = new();

    public DataAssetTests()
    {
        DataAssets.ProjectRoot = _dir.Path;
        DataAssets.Clear();
        ScriptTypes.Set([typeof(Gear), typeof(Blade), typeof(Carrier)]);
    }

    public void Dispose()
    {
        ScriptTypes.Set([]);
        DataAssets.ProjectRoot = null;
        _dir.Dispose();
    }

    string Write(string relative, string type, string fields = "") =>
        _dir.Write(relative, $"{{ \"type\": \"{type}\", \"fields\": {{ {fields} }} }}");

    [Fact]
    public void Create_gives_defaults_and_serialize_names_the_type_and_the_fields()
    {
        var gear = (Gear)DataAssets.Create(typeof(Gear));
        Assert.Equal("Plain", gear.title);
        Assert.Equal("Gear", gear.Name); // made in code: named after its class
        Assert.Null(gear.Path);

        var text = DataAssets.Serialize(gear);
        Assert.Contains("\"type\": \"Gear\"", text);
        Assert.Contains("\"title\": \"Plain\"", text);
        Assert.DoesNotContain("loadedTimes\": 5", text);
        Assert.Throws<ArgumentException>(() => DataAssets.Create(typeof(string)));
    }

    [Fact]
    public void Saved_assets_load_back_with_their_values_and_home()
    {
        var blade = new Blade { title = "Katana", power = 77, sharpness = 9, level = 3 };
        Assert.True(DataAssets.Save(blade, "Assets/Items/Katana.asset", out var error), error);
        Assert.Equal("Assets/Items/Katana.asset", blade.Path);
        Assert.Equal("Katana", blade.Name);

        DataAssets.Clear();
        var loaded = DataAssets.Load<Blade>("Assets/Items/Katana.asset")!;
        Assert.NotSame(blade, loaded);
        Assert.Equal(("Katana", 77f, 9f, 3), (loaded.title, loaded.power, loaded.sharpness, loaded.level));
        Assert.Equal("Katana", loaded.Name);
    }

    [Fact]
    public void One_file_is_one_object_however_it_is_asked_for()
    {
        Write("Assets/Items/A.asset", "Gear", "\"title\": \"Alpha\"");
        var first = DataAssets.Load("Assets/Items/A.asset");
        Assert.Same(first, DataAssets.Load("Assets/Items/A.asset"));
        Assert.Same(first, DataAssets.Load(Path.Combine(_dir.Path, "Assets", "Items", "A.asset"))); // absolute
        Assert.Same(first, DataAssets.Load("Assets\\Items\\A.asset"));
        Assert.Equal(1, ((Gear)first!).loadedTimes);
    }

    [Fact]
    public void Missing_fields_keep_defaults_and_unknown_ones_are_ignored()
    {
        Write("Assets/Items/B.asset", "Gear", "\"level\": 4, \"gone\": 1");
        var gear = DataAssets.Load<Gear>("Assets/Items/B.asset")!;
        Assert.Equal(4, gear.level);
        Assert.Equal("Plain", gear.title);
    }

    [Fact]
    public void A_missing_class_or_a_broken_file_gives_null_not_a_crash()
    {
        Write("Assets/Items/Ghost.asset", "Nope");
        _dir.Write("Assets/Items/Broken.asset", "{ not json");
        _dir.Write("Assets/Items/Untyped.asset", "{ \"fields\": {} }");

        Assert.Null(DataAssets.Load("Assets/Items/Ghost.asset"));
        Assert.Equal("Nope", DataAssets.TypeNameOf("Assets/Items/Ghost.asset"));
        Assert.Null(DataAssets.Load("Assets/Items/Broken.asset"));
        Assert.Null(DataAssets.Load("Assets/Items/Untyped.asset"));
        Assert.Null(DataAssets.Load("Assets/Items/NoSuchFile.asset"));

        var log = new List<LogEntry>();
        Log.CopyTo(log);
        Assert.Contains(log, e => e.Message.Contains("no data asset class called Nope"));
    }

    [Fact]
    public void Refresh_rereads_a_changed_file_into_the_same_object()
    {
        var file = Write("Assets/Items/C.asset", "Gear", "\"power\": 1");
        var gear = DataAssets.Load<Gear>("Assets/Items/C.asset")!;
        Assert.False(DataAssets.Refresh("Assets/Items/C.asset")); // nothing changed

        File.WriteAllText(file, "{ \"type\": \"Gear\", \"fields\": { \"power\": 42 } }");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
        Assert.True(DataAssets.Refresh("Assets/Items/C.asset"));

        Assert.Same(gear, DataAssets.Load("Assets/Items/C.asset"));
        Assert.Equal(42f, gear.power);
        Assert.Equal(2, gear.loadedTimes);
        Assert.False(DataAssets.Refresh("Assets/Items/C.asset"));
    }

    [Fact]
    public void Find_lists_files_by_class_including_subclasses()
    {
        Write("Assets/Items/G.asset", "Gear");
        Write("Assets/More/B.asset", "Blade");
        Write("Assets/More/Junk.asset", "Nope");

        Assert.Equal(["Assets/Items/G.asset", "Assets/More/B.asset"], DataAssets.Find(typeof(Gear)));
        Assert.Equal(["Assets/More/B.asset"], DataAssets.Find(typeof(Blade)));
        Assert.Equal(2, DataAssets.All<Gear>().Count);
        Assert.Single(DataAssets.All<Blade>());
    }

    [Fact]
    public void Moved_files_keep_their_loaded_assets_working_from_the_new_path()
    {
        Write("Assets/Items/D.asset", "Gear");
        var gear = DataAssets.Load<Gear>("Assets/Items/D.asset")!;
        Directory.CreateDirectory(Path.Combine(_dir.Path, "Assets/Elsewhere"));
        File.Move(Path.Combine(_dir.Path, "Assets/Items/D.asset"), Path.Combine(_dir.Path, "Assets/Elsewhere/D.asset"));

        DataAssets.Moved("Assets/Items", "Assets/Elsewhere");
        Assert.Equal("Assets/Elsewhere/D.asset", gear.Path);
        Assert.Same(gear, DataAssets.Load("Assets/Elsewhere/D.asset"));
    }

    // ---------------------------------------------------------------- in scenes

    [Fact]
    public void A_script_field_holding_an_asset_is_saved_as_its_path_and_found_again()
    {
        Write("Assets/Items/Sword.asset", "Blade", "\"title\": \"Sword\", \"sharpness\": 8");
        var scene = new Scene();
        var a = scene.Create("A");
        var b = scene.Create("B");
        var sword = DataAssets.Load<Blade>("Assets/Items/Sword.asset")!;
        a.Add(new Carrier { primary = sword, sidearm = sword });
        b.Add(new Carrier { primary = sword });

        var text = SceneFile.Serialize(scene);
        Assert.Contains("\"primary\": \"Assets/Items/Sword.asset\"", text);
        Assert.Contains("\"sidearm\": \"Assets/Items/Sword.asset\"", text);

        DataAssets.Clear(); // as after reopening the project
        var back = SceneFile.Deserialize(text);
        var first = back.All().First(e => e.Name == "A").Get<Carrier>()!;
        var second = back.All().First(e => e.Name == "B").Get<Carrier>()!;
        Assert.Equal("Sword", first.primary!.title);
        Assert.Equal(8f, first.sidearm!.sharpness);
        Assert.Same(first.primary, second.primary); // one shared object
        Assert.Null(second.sidearm);
    }

    [Fact]
    public void A_reference_to_the_wrong_class_or_a_missing_file_reads_as_null()
    {
        Write("Assets/Items/Plain.asset", "Gear");
        var scene = new Scene();
        scene.Create("A").Add(new Carrier { primary = DataAssets.Load<Gear>("Assets/Items/Plain.asset") });
        var text = SceneFile.Serialize(scene)
            .Replace("\"primary\": \"Assets/Items/Plain.asset\"", "\"primary\": \"Assets/Items/Gone.asset\", \"sidearm\": \"Assets/Items/Plain.asset\"");

        DataAssets.Clear();
        var carrier = SceneFile.Deserialize(text).All().First().Get<Carrier>()!;
        Assert.Null(carrier.primary); // no such file
        Assert.Null(carrier.sidearm); // a Gear isn't a Blade
    }

    [Fact]
    public void An_asset_made_in_code_has_no_path_to_save()
    {
        var scene = new Scene();
        scene.Create("A").Add(new Carrier { primary = new Gear() });
        Assert.Contains("\"primary\": null", SceneFile.Serialize(scene));
    }

    // ---------------------------------------------------------------- compiled scripts

    [Fact]
    public void A_game_script_can_declare_a_data_asset_class()
    {
        var file = _dir.Write("Assets/Scripts/Loot.cs", """
            public class Loot : DataAsset
            {
                [Tooltip("Gold coins")] public int gold = 5;
                public string label = "Chest";
            }
            """);
        var result = new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game).Compile("Game", [file]);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var types = System.Reflection.Assembly.Load(result.Image!).GetTypes();
        ScriptTypes.Set(types);
        Assert.Contains(ScriptTypes.DataTypes, t => t.Name == "Loot");
        Assert.NotNull(ScriptTypes.FindData("Loot"));
        Assert.Null(ScriptTypes.Find("Loot")); // not a component

        Write("Assets/Loot/Chest.asset", "Loot", "\"gold\": 50");
        var loot = DataAssets.Load("Assets/Loot/Chest.asset")!;
        Assert.Equal(50, loot.GetType().GetField("gold")!.GetValue(loot));
    }

    [Fact]
    public void Recompiling_scripts_drops_loaded_assets_so_they_are_made_from_the_new_classes()
    {
        Write("Assets/Items/E.asset", "Gear");
        var before = DataAssets.Load("Assets/Items/E.asset");
        ScriptTypes.Set([typeof(Gear), typeof(Blade), typeof(Carrier)]);
        Assert.NotSame(before, DataAssets.Load("Assets/Items/E.asset"));
    }

    // ---------------------------------------------------------------- the editor

    [Fact]
    public void A_field_of_an_asset_class_draws_a_slot_that_offers_that_class_and_takes_a_choice()
    {
        Write("Assets/Items/Plain.asset", "Gear");
        Write("Assets/Items/Katana.asset", "Blade");
        var editor = new EditorContext();
        var carrier = new Carrier();
        var members = ReflectionInspector.Members(typeof(Carrier)).ToDictionary(m => m.Name);

        var gui = new FakeGui();
        new MemberEditor().Draw(gui, editor, carrier, members["sidearm"]);
        Assert.Contains("Sidearm", gui.Slots.Keys);

        var choose = new FakeGui();
        choose.SlotResults["Primary"] = new SlotResult(Chosen: "Assets/Items/Katana.asset");
        new MemberEditor().Draw(choose, editor, carrier, members["primary"]);
        Assert.Equal("Katana", carrier.primary!.Name);

        var clear = new FakeGui();
        clear.SlotResults["Primary"] = new SlotResult(Cleared: true);
        new MemberEditor().Draw(clear, editor, carrier, members["primary"]);
        Assert.Null(carrier.primary);

        // A Gear can't go in a Blade slot.
        var wrong = new FakeGui();
        wrong.SlotResults["Sidearm"] = new SlotResult(Chosen: "Assets/Items/Plain.asset");
        new MemberEditor().Draw(wrong, editor, carrier, members["sidearm"]);
        Assert.Null(carrier.sidearm);
    }

    [Fact]
    public void New_data_asset_writes_a_default_file_with_a_unique_name()
    {
        var folder = Path.Combine(_dir.Path, "Assets", "Items");
        var first = Builtins.ProjectFiles.NewDataAsset(folder, typeof(Blade));
        var second = Builtins.ProjectFiles.NewDataAsset(folder, typeof(Blade));

        Assert.Equal("New Blade.asset", Path.GetFileName(first));
        Assert.NotEqual(first, second);
        var loaded = DataAssets.Load<Blade>(Path.GetRelativePath(_dir.Path, first))!;
        Assert.Equal(5f, loaded.sharpness);
    }

    /// <summary>An editor with a real project open (the Inspector finds files relative to it).</summary>
    (EditorContext Editor, string Root) OpenProject()
    {
        var editor = new EditorContext();
        var root = ProjectSession.Create("Data", _dir.Path, asArchive: false);
        editor.Project.Session = ProjectSession.Open(root, Path.Combine(_dir.Path, "cache"));
        DataAssets.ProjectRoot = root;
        return (editor, root);
    }

    [Fact]
    public void The_inspector_shows_an_asset_files_fields_and_saves_edits_to_the_file()
    {
        var (editor, root) = OpenProject();
        var path = Path.Combine(root, "Assets/Items/Edit.asset");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ \"type\": \"Gear\", \"fields\": { \"level\": 2 } }");
        var item = new ProjectItem(path);

        var gui = new FakeGui();
        gui.NumberEdits["Level"] = 9;
        gui.NumberEdits["Power"] = 500; // above its [Range]
        item.OnInspectorGui(gui, editor);

        Assert.Contains("Kind: Data asset · Gear", gui.Drawn);
        Assert.Contains("Power", gui.Drawn);
        Assert.Equal((0f, 100f), gui.Sliders["Power"]);

        var text = File.ReadAllText(path);
        Assert.Contains("\"level\": 9", text);
        Assert.Contains("\"power\": 100", text);
    }

    [Fact]
    public void The_inspector_explains_a_missing_class()
    {
        var (editor, root) = OpenProject();
        var path = Path.Combine(root, "Assets/Items/Lost.asset");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ \"type\": \"Vanished\", \"fields\": {} }");
        var gui = new FakeGui();
        new ProjectItem(path).OnInspectorGui(gui, editor);
        Assert.Contains(gui.Drawn, d => d.Contains("no class called Vanished"));
    }
}
