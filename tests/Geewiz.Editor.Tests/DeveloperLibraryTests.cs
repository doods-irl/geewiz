using System.Numerics;
using Geewiz.Core;

namespace Geewiz.Editor.Tests;

public class DeveloperLibraryTests
{
    [Fact]
    public void QuaternionHelpers_UseDegreesAndGeewizForward()
    {
        var turn = Quaternions.Euler(0, 90, 0);

        Assert.True(Vector3.Distance(Quaternions.Forward(turn), -Vector3.UnitX) < 1e-5f);
        Assert.Equal(90, Quaternions.Angle(Quaternions.Identity, turn), 3);
        Assert.True(Vector3.Distance(Quaternions.Forward(Quaternions.Look(Vector3.UnitX)), Vector3.UnitX) < 1e-5f);
        Assert.True(Vector3.Distance(Quaternions.Rotate(Quaternions.FromTo(Vector3.UnitY, Vector3.UnitZ), Vector3.UnitY), Vector3.UnitZ) < 1e-5f);
    }

    [Fact]
    public void QuaternionThen_AppliesRotationsInNamedOrder()
    {
        var pitch = Quaternions.AngleAxis(90, Vector3.UnitX);
        var yaw = Quaternions.AngleAxis(90, Vector3.UnitY);
        var combined = Quaternions.Then(pitch, yaw);
        var expected = Quaternions.Rotate(yaw, Quaternions.Rotate(pitch, -Vector3.UnitZ));

        Assert.True(Vector3.Distance(expected, Quaternions.Forward(combined)) < 1e-5f);
    }

    [Fact]
    public void Transform_ConvertsPointsDirectionsAndScaledVectors()
    {
        var scene = new Scene();
        var parent = scene.Create("Parent");
        parent.Transform.Position = new Vector3(10, 0, 0);
        parent.Transform.Rotation = new Vector3(0, 90, 0);
        parent.Transform.Scale = new Vector3(2, 3, 4);
        var child = scene.Create("Child", parent);
        child.Transform.Position = new Vector3(0, 1, 0);

        var localPoint = new Vector3(1, 2, 3);
        var worldPoint = child.Transform.TransformPoint(localPoint);
        Assert.True(Vector3.Distance(localPoint, child.Transform.InverseTransformPoint(worldPoint)) < 1e-4f);

        var localDirection = Vector3.Normalize(new Vector3(1, 2, 3));
        var worldDirection = child.Transform.TransformDirection(localDirection);
        Assert.Equal(localDirection.Length(), worldDirection.Length(), 5);
        Assert.True(Vector3.Distance(localDirection, child.Transform.InverseTransformDirection(worldDirection)) < 1e-5f);
        Assert.True(Vector3.Distance(new Vector3(2, 3, 4), child.Transform.WorldScale()) < 1e-5f);
    }

    [Fact]
    public void Time_SeparatesScaledAndRealClocks_AndSmoothsDelta()
    {
        Time.Reset();
        Time.Scale = .25f;
        Time.Advance(.2f);

        Assert.Equal(.05f, Time.Delta, 5);
        Assert.Equal(.2f, Time.UnscaledDelta, 5);
        Assert.Equal(.05f, Time.Elapsed, 5);
        Assert.Equal(.2f, Time.UnscaledElapsed, 5);
        Assert.Equal(5, Time.FrameRate, 4);
        Assert.True(Time.SmoothDelta > 0);
    }

    [Fact]
    public void Debug_MessageAndAssertHelpers_WriteToTheConsoleLog()
    {
        var marker = Guid.NewGuid().ToString();
        Debug.Log(marker + " info");
        Debug.Warning(marker + " warning");
        Debug.Assert(false, marker + " assertion");

        var entries = new List<LogEntry>();
        Log.CopyTo(entries);
        Assert.Contains(entries, e => e.Level == LogLevel.Info && e.Message == marker + " info");
        Assert.Contains(entries, e => e.Level == LogLevel.Warning && e.Message == marker + " warning");
        Assert.Contains(entries, e => e.Level == LogLevel.Error && e.Message == marker + " assertion");
    }

    [Fact]
    public void Maths_OffersSafeNormalizationSignedAnglesAndUnclampedMapping()
    {
        Assert.Equal(Vector3.Zero, Maths.Normalize(Vector3.Zero));
        Assert.Equal(90, Maths.SignedAngle(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), 4);
        Assert.Equal(-90, Maths.SignedAngle(Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ), 4);
        Assert.Equal(20, Maths.RemapUnclamped(2, 0, 1, 0, 10));
    }
}
