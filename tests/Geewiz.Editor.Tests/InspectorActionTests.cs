using Geewiz.Core;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Scripting;

namespace Geewiz.Editor.Tests;

/// <summary>The Odin-style attributes: [Button], [ShowIf] / [HideIf] / [EnableIf] / [DisableIf], [OnChanged], [Required], [InfoBox] and [Foldout].</summary>
public sealed class InspectorActionTests
{
    public enum Mode { Simple, Advanced }

    public sealed class Sample
    {
        public bool HasShield;
        [ShowIf(nameof(HasShield))] public float ShieldStrength = 10;
        public Mode Mode;
        [ShowIf(nameof(Mode), Mode.Advanced)] public float Tuning = 1;
        [HideIf(nameof(Mode), Mode.Advanced)] public float Simple = 1;
        public int Ammo;
        [EnableIf(nameof(HasAmmo))] public float FireRate = 2;
        [DisableIf(nameof(HasShield))] public float Armour = 3;
        [OnChanged(nameof(Rebuilt))] public float Segments = 4;
        [OnChanged(nameof(Resized))] public float Width = 1;
        [Required] public string Title = "";
        [Required("Pick something to follow.")] public Entity? Target;
        [InfoBox("Seconds between waves.")] public float Interval = 5;
        [InfoBox("Too fast!", InfoBoxKind.Warning, nameof(TooFast))] public float Speed = 1;
        [Foldout("Advanced")] public float Drag = 0.1f;
        public float Between = 1;
        [Foldout("Advanced")] public float Spin;
        [ShowIf("missing")] public float Typo = 1;

        bool HasAmmo => Ammo > 0;
        bool TooFast() => Speed > 10;
        public int Rebuilds, Respawns;
        public float LastWidth;
        void Rebuilt() => Rebuilds++;
        void Resized(float width) => LastWidth = width;

        [Button] void Respawn() => Respawns++;
        [Button("Fill With Test Data"), ShowIf(nameof(HasShield))] public void Fill() => Title = "Filled";
        [Button] void Broken() => throw new InvalidOperationException("nope");
    }

    static FakeGui Draw(Sample target, Action<FakeGui>? setup = null)
    {
        var gui = new FakeGui();
        setup?.Invoke(gui);
        new MemberEditor().DrawAll(gui, new EditorContext(), target);
        return gui;
    }

    [Fact]
    public void ShowIf_AndHideIf_FollowABoolOrAValue()
    {
        var target = new Sample();
        var gui = Draw(target);
        Assert.DoesNotContain("Shield Strength", gui.Drawn);
        Assert.DoesNotContain("Tuning", gui.Drawn);
        Assert.Contains("Simple", gui.Drawn);

        target.HasShield = true;
        target.Mode = Mode.Advanced;
        gui = Draw(target);
        Assert.Contains("Shield Strength", gui.Drawn);
        Assert.Contains("Tuning", gui.Drawn);
        Assert.DoesNotContain("Simple", gui.Drawn);
    }

    [Fact]
    public void EnableIf_AndDisableIf_GreyFieldsOut_ReadingPropertiesToo()
    {
        var target = new Sample();
        var gui = Draw(target);
        Assert.Contains("Fire Rate", gui.DisabledItems);   // no ammo (a private property)
        Assert.DoesNotContain("Armour", gui.DisabledItems);

        target.Ammo = 5;
        target.HasShield = true;
        gui = Draw(target);
        Assert.DoesNotContain("Fire Rate", gui.DisabledItems);
        Assert.Contains("Armour", gui.DisabledItems);
    }

    [Fact]
    public void OnChanged_CallsTheMethod_WithTheNewValueIfItTakesOne()
    {
        var target = new Sample();
        Draw(target, g => { g.NumberEdits["Segments"] = 8; g.NumberEdits["Width"] = 3; });
        Assert.Equal(8, target.Segments);
        Assert.Equal(1, target.Rebuilds);
        Assert.Equal(3, target.LastWidth);
        Draw(target);   // nothing edited: not called again
        Assert.Equal(1, target.Rebuilds);
    }

    [Fact]
    public void Required_WarnsWhileEmpty()
    {
        var target = new Sample();
        var gui = Draw(target);
        Assert.Contains("Title is required.", gui.Drawn);
        Assert.Contains("Pick something to follow.", gui.Drawn);

        target.Title = "Hero";
        target.Target = new Entity { Name = "Player" };
        gui = Draw(target);
        Assert.DoesNotContain("Title is required.", gui.Drawn);
        Assert.DoesNotContain("Pick something to follow.", gui.Drawn);
    }

    [Fact]
    public void InfoBoxes_SitAboveTheirField_SomeOnlyWhenTheyApply()
    {
        var target = new Sample();
        var gui = Draw(target);
        Assert.True(gui.Drawn.IndexOf("Seconds between waves.") < gui.Drawn.IndexOf("Interval"));
        Assert.DoesNotContain("Too fast!", gui.Drawn);
        target.Speed = 20;
        Assert.Contains("Too fast!", Draw(target).Drawn);
    }

    [Fact]
    public void Foldouts_GatherTheirFields_WhereTheFirstOneIs()
    {
        var gui = Draw(new Sample());
        var group = gui.Drawn.IndexOf("Advanced");
        Assert.True(group >= 0);
        Assert.Equal(group + 1, gui.Drawn.IndexOf("Drag"));
        Assert.Equal(group + 2, gui.Drawn.IndexOf("Spin"));      // pulled up next to Drag
        Assert.True(gui.Drawn.IndexOf("Between") > gui.Drawn.IndexOf("Spin"));
    }

    [Fact]
    public void Buttons_RunTheirMethods_AndShowIfAppliesToThem()
    {
        var target = new Sample();
        var gui = Draw(target, g => g.Click.Add("Respawn"));
        Assert.Equal(1, target.Respawns);
        Assert.DoesNotContain("Fill With Test Data", gui.Drawn);
        Assert.True(gui.Drawn.IndexOf("Respawn") > gui.Drawn.IndexOf("Spin"));   // under the fields

        target.HasShield = true;
        Draw(target, g => g.Click.Add("Fill With Test Data"));
        Assert.Equal("Filled", target.Title);
    }

    [Fact]
    public void AFailingButton_OrAMisspeltCondition_IsLoggedNotThrown()
    {
        var target = new Sample();
        var gui = Draw(target, g => g.Click.Add("Broken"));
        Assert.Contains("Typo", gui.Drawn);   // a member that isn't there doesn't hide the field
        var entries = new List<LogEntry>();
        Log.CopyTo(entries);
        Assert.Contains(entries, e => e.Level == LogLevel.Error && e.Message.Contains("nope"));
        Assert.Contains(entries, e => e.Level == LogLevel.Warning && e.Message.Contains("\"missing\""));
    }

    [Fact]
    public void Game_scripts_can_use_them_without_any_using()
    {
        using var dir = new TempDir();
        var file = dir.Write("Spawner.cs", """
            bool waves;
            [ShowIf(nameof(waves))] int perWave = 5;
            [Required] Entity prefab;
            [OnChanged(nameof(Changed))] float radius = 3;
            [Foldout("Timing"), InfoBox("In seconds")] float delay = 1;

            void Changed() { }
            [Button("Spawn Now")] void SpawnNow() { }
            """);
        var result = new ScriptCompiler([typeof(Log).Assembly.Location, typeof(Scene).Assembly.Location], ScriptKind.Game).Compile("Game", [file]);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        var type = System.Reflection.Assembly.Load(result.Image!).GetType("Spawner")!;
        var members = ReflectionInspector.Members(type).ToDictionary(m => m.Name);
        Assert.Single(members["perWave"].Conditions);
        Assert.NotNull(members["prefab"].Required);
        Assert.Equal("Changed", members["radius"].OnChanged);
        Assert.Equal("Timing", members["delay"].Foldout?.Group);
        Assert.Equal("Spawn Now", Assert.Single(InspectorConditions.Buttons(type)).Label);
    }
}
