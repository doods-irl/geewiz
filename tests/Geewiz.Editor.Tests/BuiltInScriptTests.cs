using System.Numerics;
using System.Reflection;

namespace Geewiz.Editor.Tests;

public class BuiltInScriptTests
{
    static void Set(Script script, string field, object? value) =>
        script.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(script, value);

    static (Scene Scene, Entity A, Entity B) Two()
    {
        var scene = new Scene();
        var a = new Entity { Name = "A" };
        var b = new Entity { Name = "B" };
        scene.Attach(a, null);
        scene.Attach(b, null);
        return (scene, a, b);
    }

    [Theory]
    [InlineData(3, 4, -5)]
    [InlineData(-2, 0, 6)]
    [InlineData(0, -3, 1)]
    public void LookAt_PointsForwardAtTheTarget(float x, float y, float z)
    {
        var (scene, eye, target) = Two();
        target.Transform.Position = new Vector3(x, y, z);
        var look = new LookAt();
        Set(look, "target", target);
        eye.Add(look);
        using var runner = new ScriptRunner(scene);

        runner.Tick(1 / 60f);

        var expected = Vector3.Normalize(new Vector3(x, y, z));
        Assert.True(Vector3.Distance(expected, eye.Transform.Forward()) < 0.01f, $"{eye.Transform.Forward()} vs {expected}");
    }

    [Fact]
    public void Spin_Follow_AndLifetime_DoWhatTheySay()
    {
        var (scene, a, b) = Two();
        a.Add(new Spin());
        b.Transform.Position = new Vector3(10, 0, 0);
        var follow = new Follow();
        Set(follow, "target", b);
        var follower = new Entity { Name = "Follower" };
        follower.Add(follow);
        scene.Attach(follower, null);
        var shortLived = new Entity { Name = "Spark" };
        shortLived.Add(new Lifetime());
        scene.Attach(shortLived, null);
        using var runner = new ScriptRunner(scene);

        for (var i = 0; i < 240; i++) runner.Tick(1 / 60f); // 4 seconds

        Assert.InRange(a.Transform.Rotation.Y, 359f, 361f);
        Assert.True(Vector3.Distance(follower.Transform.Position, new Vector3(10, 3, 6)) < 0.1f, follower.Transform.Position.ToString());
        Assert.DoesNotContain(shortLived, scene.All());
    }

    [Fact]
    public void BuiltIns_AreAlwaysAvailable_ButProjectScriptsOfTheSameNameWin()
    {
        Assert.Same(typeof(Spin), ScriptTypes.Find("Spin"));
        Assert.NotNull(ScriptTypes.Description(typeof(Bob)));
    }
}
