using System.Diagnostics;
using System.Numerics;

namespace Geewiz.Editor.Builtins;

/// <summary>
/// The pictures the game's UI shows that are drawn rather than read from a file: what a camera sees (<see cref="UIImage.View"/>), and a map's picture from above (<see cref="UIMap"/>). Those the UI
/// asked for in one frame are drawn at the start of the next.
/// </summary>
sealed class UIPictures(Func<RenderTexture> create) : IDisposable
{
    /// <summary>More cameras than this at once and the rest keep their last picture.</summary>
    const int MostCameras = 4;
    const int MapPixels = 1024;

    sealed class Held(RenderTexture texture) { public RenderTexture Texture = texture; public long Asked; public Vector2 Size; public bool Drawn; public float PerSecond; public double At; }

    readonly Dictionary<Component, Held> _held = [];
    long _frame;

    /// <summary>The picture for something, once there is one; asking for it is what keeps it being drawn.</summary>
    public RenderTexture? For(in UISource source)
    {
        if (((Component?)source.Camera ?? source.Map) is not { } key) return null;
        if (!_held.TryGetValue(key, out var held)) _held[key] = held = new Held(create());
        // Shown in several places: as large as the largest, and as often as the most often.
        if (held.Asked != _frame) (held.Size, held.PerSecond) = (Vector2.Zero, float.Epsilon);
        (held.Asked, held.Size) = (_frame, Vector2.Max(held.Size, source.Size));
        held.PerSecond = held.PerSecond == 0 || source.PerSecond <= 0 ? 0 : MathF.Max(held.PerSecond, source.PerSecond);
        return held.Drawn ? held.Texture : null;
    }

    /// <summary>Draws those asked for last frame, before the frame's own picture.</summary>
    public void Render(Scene scene, float scale)
    {
        var asked = _frame++;
        if (_held.Count == 0) return;
        foreach (var (key, held) in _held.Where(h => h.Value.Asked < asked - 120 || h.Key.Entity?.Scene != scene).ToList())
        {
            held.Texture.Dispose();
            _held.Remove(key);
        }
        var cameras = 0;
        var now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        foreach (var (key, held) in _held)
        {
            if (held.Asked != asked) continue;
            if (key is Camera camera)
            {
                if (held.Drawn && held.PerSecond > 0 && now - held.At < 1 / held.PerSecond || cameras++ >= MostCameras) continue;
                // On its beat rather than counted from this frame, or 30 a second would be 20 in a game at 40.
                held.At = held.PerSecond > 0 && now - held.At < 2 / held.PerSecond ? held.At + 1 / held.PerSecond : now;
                var size = Vector2.Clamp(held.Size * scale, new(16), new(2048));
                held.Texture.Render((int)size.X, (int)size.Y, context =>
                {
                    var (view, eye) = camera.EyeView();
                    SceneRenderer.Render(context, scene, SceneView.From(eye, view, camera.Projection(size.X / size.Y), camera.Background, sky: camera.Clear == CameraClear.Sky, fog: !camera.Orthographic,
                        antialiasing: camera.Antialiasing) with { CameraId = camera.Entity!.Id });
                });
                held.Drawn = true;
            }
            else if (key is UIMap map)
            {
                if (map.PictureDue(now) is not { } area) continue;
                using (DebugViews.Use(map.Look == MapLook.Colours ? DebugView.Albedo : DebugView.Lit))
                    held.Texture.Render(MapPixels, MapPixels, context => SceneRenderer.Render(context, scene, FromAbove(area, map)));
                map.PictureTaken(area, now);
                held.Drawn = true;
            }
        }
    }

    /// <summary>A square of the world seen straight down, north at the top.</summary>
    internal static SceneView FromAbove(UIMap.Area area, UIMap map)
    {
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitY, -Vector3.UnitZ);
        var projection = Matrix4x4.CreateOrthographic(area.Half * 2, area.Half * 2, .1f, map.FromHeight * 2 + 500);
        return SceneView.From(new(area.Middle.X, area.Top, area.Middle.Y), view, projection, map.EmptyColor with { W = 1 }, sky: false, fog: false, postProcessing: map.Look == MapLook.Lit);
    }

    public void Dispose()
    {
        foreach (var held in _held.Values) held.Texture.Dispose();
        _held.Clear();
    }
}
