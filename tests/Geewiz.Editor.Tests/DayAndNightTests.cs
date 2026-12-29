using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>The clock, lamps that come on in the evening, and where people are at each hour.</summary>
public class DayAndNightTests
{
    static void Run(GameSession session, float seconds) { for (var t = 0f; t < seconds - 1e-3f; t += 1 / 60f) session.Tick(1 / 60f); }

    static (Scene, DayAndNight) World(float hour)
    {
        var scene = new Scene { Name = "Village" };
        (scene.Environment.TimeOfDay, scene.Environment.DayOfYear, scene.Environment.Latitude) = (hour, 80, 45);        // (about twelve hours of sun)
        return (scene, (DayAndNight)scene.Create("Clock").Add(new DayAndNight { MinutesADay = .4f, NightSpeed = 1 }));    // an hour a second
    }

    [Fact]
    public void TheClockRuns_TellsSunriseSunsetAndMidnight_AndSkips()
    {
        var (scene, day) = World(12);
        List<string> heard = [];
        day.Sunset += () => heard.Add($"sunset {day.Hour:0}");
        day.Sunrise += () => heard.Add($"sunrise {day.Hour:0}");
        day.NewDay += d => heard.Add($"day {d}");
        var hours = 0;
        day.NewHour += _ => hours++;
        using var session = new GameSession(scene);
        Run(session, 3);
        Assert.InRange(day.Hour, 14.9f, 15.1f);
        Assert.Same(day, DayAndNight.Now);
        Run(session, 21);
        Assert.Equal(["sunset 18", "day 2", "sunrise 6"], heard);
        Assert.InRange(hours, 23, 24);
        Assert.InRange(day.Hour, 11.8f, 12.2f);
        day.SkipTo(6.5f);
        Assert.Equal((3, 6.5f, "06:30"), (day.Day, day.Hour, day.Clock));
        day.NightSpeed = 4;
        day.SkipTo(20);
        Run(session, 1);
        Assert.InRange(day.Hour, 23.8f, 24);
        session.Tick(0);
        Assert.Equal(3, SavedGame.Get("Day And Night: Day", 0));
    }

    [Fact]
    public void Lamps_ComeOnInTheEvening_WithTheirGlow_AndGoOffInTheMorning()
    {
        var (scene, _) = World(16);
        var street = scene.Create("Street");
        street.Add(new NightLights { Spread = .5f, Fade = .1f, SunBelow = 0 });
        var lamp = scene.Create("Lamp", street);
        var light = (SimpleLight)lamp.Add(new SimpleLight { Intensity = 5 });
        var look = (MeshRenderer)lamp.Add(new MeshRenderer { Shader = "PBR" });
        (look.Properties["Emission"], look.Properties["EmissionIntensity"]) = ([1, .8f, .5f, 1], [3]);
        var window = scene.Create("Window");
        window.Add(new NightLights { When = NightTime.Hours, From = 22, Until = 1, Children = true, Spread = 0, Fade = 0 });
        var candle = scene.Create("Candle", window);
        using var session = new GameSession(scene);
        Run(session, .5f);
        Assert.Equal((false, 0f, false), (light.Enabled, look.Properties["EmissionIntensity"][0], candle.Active));
        Run(session, 3);
        Assert.Equal((true, 5f, 3f, false), (light.Enabled, light.Intensity, look.Properties["EmissionIntensity"][0], candle.Active));
        Run(session, 3);
        Assert.True(candle.Active);
        Run(session, 3);
        Assert.Equal((true, false), (light.Enabled, candle.Active));
        Run(session, 6);
        Assert.False(light.Enabled);
    }

    [Fact]
    public void ACharacter_IsWhereItsRoutineSays_AndTheListIsSaved()
    {
        var (scene, day) = World(3);
        Entity Place(string name, float x, float turn) { var e = scene.Create(name); (e.Transform.Position, e.Transform.Rotation) = (new(x, 0, 0), new(0, turn, 0)); return e; }
        var (home, field) = (Place("Home", -5, 90), Place("Field", 5, 0));
        var farmer = scene.Create("Farmer");
        var routine = (DailyRoutine)farmer.Add(new DailyRoutine { Steps = [new() { From = 7, Does = "Dig" }, new() { From = 21, Does = "Sleep" }] });
        (routine.Steps[0].At, routine.Steps[1].At) = (field, home);
        scene = SceneFile.Deserialize(SceneFile.Serialize(scene));
        (farmer, routine) = (scene.All().Single(e => e.Name == "Farmer"), scene.Active<DailyRoutine>().Single());
        Assert.Equal("Home", routine.StepAt(3)!.At!.Name);
        using var session = new GameSession(scene);
        Run(session, .1f);
        Assert.Equal(("Sleep", -5f), (routine.Current!.Does, farmer.Transform.Position.X));
        Assert.InRange(farmer.Transform.Rotation.Y, 89, 91);
        Run(session, 5);
        Assert.Equal(("Dig", 5f, true), (routine.Current!.Does, farmer.Transform.Position.X, routine.HasArrived));
    }
}
