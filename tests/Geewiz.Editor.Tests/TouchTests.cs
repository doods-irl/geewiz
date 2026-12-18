using System.Numerics;

namespace Geewiz.Editor.Tests;

/// <summary>Touches (fingers from frame to frame) and the gestures made with them.</summary>
[Collection("Input")]
public sealed class TouchTests : IDisposable
{
    public TouchTests()
    {
        Time.Reset();
        Input.Reset();
    }

    public void Dispose() => Input.Reset();

    /// <summary>One frame <paramref name="seconds"/> after the last, with these fingers down.</summary>
    static void Frame(float seconds, params (int Id, float X, float Y)[] fingers)
    {
        Time.Advance(seconds);
        var frame = new InputFrame();
        foreach (var (id, x, y) in fingers) frame.Touches.Add(new TouchContact(id, new Vector2(x, y)));
        Input.Update(frame);
    }

    [Fact]
    public void AFinger_Begins_Moves_HoldsStill_AndEnds_ThenIsGone()
    {
        Frame(0.016f, (7, 100, 100));
        var t = Assert.Single(Input.Touches);
        Assert.Equal((7, TouchPhase.Began), (t.Id, t.Phase));
        Assert.Equal(1, Input.TouchCount);

        Frame(0.1f, (7, 130, 90));
        t = Input.GetTouch(0);
        Assert.Equal(TouchPhase.Moved, t.Phase);
        Assert.Equal(new Vector2(30, -10), t.Delta);
        Assert.Equal(new Vector2(100, 100), t.StartPosition);
        Assert.Equal(0.1f, t.Duration, 3);

        Frame(0.1f, (7, 130, 90));
        Assert.Equal(TouchPhase.Stationary, Input.Touches[0].Phase);

        Frame(0.1f);
        t = Assert.Single(Input.Touches);
        Assert.Equal(TouchPhase.Ended, t.Phase);
        Assert.Equal(new Vector2(130, 90), t.Position);
        Assert.Equal(0, Input.TouchCount);

        Frame(0.1f);
        Assert.Empty(Input.Touches);
    }

    static void Tap(float x, float y, float gapBefore = 0.1f)
    {
        Frame(gapBefore, (1, x, y));
        Frame(0.05f, (1, x + 2, y));
        Frame(0.05f);
    }

    [Fact]
    public void QuickTaps_Count_AndADoubleTapIsTwoClose_Together()
    {
        Tap(200, 200);
        Assert.True(Gestures.Tapped(out var at));
        Assert.Equal(new Vector2(202, 200), at);
        Assert.Equal(1, Gestures.TapCount);
        Assert.False(Gestures.DoubleTapped(out _));
        Frame(0.016f);
        Assert.False(Gestures.Tapped(out _));   // only on the frame it happens

        Tap(205, 198);
        Assert.True(Gestures.DoubleTapped(out _));
        Tap(205, 198);
        Assert.Equal(3, Gestures.TapCount);

        Tap(205, 198, gapBefore: 1);             // too late: a new first tap
        Assert.Equal(1, Gestures.TapCount);
        Tap(600, 198);                           // too far: also a first tap
        Assert.Equal(1, Gestures.TapCount);
    }

    [Fact]
    public void HoldingStill_IsALongPress_Once_AndNotATap()
    {
        Frame(0.016f, (1, 50, 50));
        for (int i = 0; i < 20; i++)
        {
            Frame(0.05f, (1, 52, 50));
            if (i == 9) Assert.True(Gestures.LongPressed(out var at) && at == new Vector2(52, 50));
            else Assert.False(Gestures.LongPressed(out _));
        }
        Frame(0.05f);
        Assert.False(Gestures.Tapped(out _));
    }

    [Theory]
    [InlineData(300, 0, SwipeDirection.Right)]
    [InlineData(-300, 40, SwipeDirection.Left)]
    [InlineData(20, -250, SwipeDirection.Up)]
    [InlineData(0, 250, SwipeDirection.Down)]
    public void Flicks_AreSwipes_TheWayTheyWent(float dx, float dy, SwipeDirection expected)
    {
        Frame(0.016f, (1, 500, 500));
        Frame(0.1f, (1, 500 + dx / 2, 500 + dy / 2));
        Frame(0.1f, (1, 500 + dx, 500 + dy));
        Frame(0.016f);
        Assert.True(Gestures.Swiped(out var swipe));
        Assert.Equal(expected, swipe.Direction);
        Assert.Equal(new Vector2(dx, dy), swipe.Vector);
        Assert.InRange(swipe.Speed, 1000, 1800);
    }

    [Fact]
    public void ASlowDrag_Drags_ButIsntASwipe()
    {
        Frame(0.016f, (1, 100, 100));
        var dragged = Vector2.Zero;
        for (int i = 1; i <= 30; i++)
        {
            Frame(0.05f, (1, 100 + i * 10, 100));
            dragged += Gestures.Drag;
        }
        Assert.True(Gestures.IsDragging);
        Assert.InRange(dragged.X, 270, 300);   // (from when it moved past the slop)
        Frame(0.016f);
        Assert.False(Gestures.Swiped(out _));
        Assert.False(Gestures.Tapped(out _));
        Assert.False(Gestures.IsDragging);
    }

    [Fact]
    public void TwoFingers_Pinch_Twist_AndDragTogether_AndArentATapWhenTheyLift()
    {
        Frame(0.016f, (1, 400, 500), (2, 600, 500));
        Frame(0.016f, (1, 350, 500), (2, 650, 500));   // spread from 200 to 300 apart
        Assert.Equal(1.5f, Gestures.Pinch, 3);
        Assert.Equal(0, Gestures.Twist, 3);

        Frame(0.016f, (1, 500, 650), (2, 500, 350));   // turned a quarter: b is now above a
        Assert.Equal(90, MathF.Abs(Gestures.Twist), 1);
        Assert.True(Gestures.Twist > 0);               // anticlockwise as seen

        Frame(0.016f, (1, 520, 660), (2, 520, 360));
        Assert.Equal(new Vector2(20, 10), Gestures.TwoFingerDrag);
        Assert.Equal(1, Gestures.Pinch, 3);

        Frame(0.016f, (1, 520, 660));
        Frame(0.016f);
        Assert.False(Gestures.Tapped(out _));
        Assert.False(Gestures.Swiped(out _));
        Assert.Equal(1, Gestures.Pinch);
    }

    [Fact]
    public void TheWindowBackend_IsChosenOnTheCommandLine()
    {
        Assert.Equal("sdl", Geewiz.Editor.Host.EditorOptions.Parse(["--player", "--window", "sdl", "Game"]).WindowBackend);
        Assert.Null(Geewiz.Editor.Host.EditorOptions.Parse(["Game"]).WindowBackend);
        Assert.False(Geewiz.Editor.Host.Game.WindowBackend.IsSdl);   // (tests make no window)
        var fingers = new List<(int, Vector2)> { (1, Vector2.One) };
        Geewiz.Editor.Host.Game.WindowBackend.ReadFingers(fingers);   // not SDL: none, and no SDL loaded
        Assert.Empty(fingers);
    }

    [Fact]
    public void TheMouseActsAsAFinger_UnlessTurnedOff_AndTheSettingIsSaved()
    {
        Assert.True(new InputSettings().MouseAsTouch);
        var json = new InputSettings { MouseAsTouch = false }.ToJson();
        Assert.Contains("\"mouseAsTouch\": false", json);
        Assert.False(InputSettings.FromJson(json).MouseAsTouch);
    }
}
