using System.Diagnostics;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>A look round a scene's stars with nothing in the way, drawn by the scene's own shader at its own brightness: dragging turns, the wheel goes nearer.</summary>
public sealed class StarfieldView : IDisposable
{
    RenderTexture? _target;
    bool _none;
    float _turn, _height, _wide = 60, _time;
    double _last;

    /// <summary>Which way it looks (degrees round, degrees up), and how much of the sky it sees from top to bottom.</summary>
    public (float Turn, float Height, float Wide) Looking => (_turn, _height, _wide);

    public void Draw(Gui gui, IGraphics graphics, Starfield stars, float height)
    {
        var now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        _time += _last == 0 ? 0 : (float)Math.Clamp(now - _last, 0, .1);
        _last = now;
        var size = gui.Canvas("starfieldView", height);
        var input = gui.CanvasInteraction;
        if (input.LeftDown || input.RightDown || input.MiddleDown)
        {
            // What is under the pointer stays there.
            var degrees = _wide / MathF.Max(size.Y, 1);
            _turn = MathF.IEEERemainder(_turn + input.MouseDelta.X * degrees, 360);
            _height = Math.Clamp(_height + input.MouseDelta.Y * degrees, -89, 89);
        }
        if (input.Hovered && input.Scroll != 0) _wide = Math.Clamp(_wide * MathF.Pow(.88f, input.Scroll), 8, 90);

        if (!_none)
            try { _target ??= graphics.CreateRenderTexture(); }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException) { _none = true; }
        if (_target is { } target)
        {
            var turn = Quaternion.CreateFromYawPitchRoll(float.DegreesToRadians(stars.Turn + stars.TurnSpeed * _time), float.DegreesToRadians(stars.Tilt), 0);
            var field = stars.Brightness > 0 ? new StarField(stars.Brightness, Vector3.Transform(Vector3.UnitX, turn), Vector3.Transform(Vector3.UnitY, turn), Vector3.Transform(Vector3.UnitZ, turn), stars) : (StarField?)null;
            var sky = new SkyView(true, Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero, 1, []) { Stars = field, Space = true, Time = _time };
            var view = Matrix4x4.CreateRotationY(float.DegreesToRadians(_turn)) * Matrix4x4.CreateRotationX(float.DegreesToRadians(_height)) * Matrix4x4.CreatePerspectiveFieldOfView(float.DegreesToRadians(_wide), size.X / MathF.Max(size.Y, 1), .05f, 100);
            var sharp = MathF.Min(1.5f, 2000 / MathF.Max(size.X, size.Y));
            target.Render(Math.Max(8, (int)(size.X * sharp)), Math.Max(8, (int)(size.Y * sharp)), context => { context.Clear(new Vector4(0, 0, 0, 1)); context.DrawSky(sky, view); });
            gui.OverlayImage(target, Vector2.Zero, size);
        }
        gui.OverlayText(new Vector2(12, size.Y - 24), "Drag to look round · scroll to zoom", new Vector4(.62f, .68f, .78f, .8f), 12);
    }

    public void Dispose() => _target?.Dispose();
}
