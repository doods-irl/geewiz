using System.Numerics;

namespace Geewiz;

/// <summary>
/// When the camera being shown changes while the game runs (another one enabled, or given a higher <see cref="Camera.Priority"/>), the view glides from where it was
/// to the new camera over that camera's <see cref="Camera.BlendIn"/> seconds: its place, the way it looks and how wide it sees, eased in and out. The new camera keeps
/// moving meanwhile, so the blend lands on it wherever it has got to. With no blend time it cuts.
/// </summary>
public static class CameraBlend
{
    [ThreadStatic] static Camera? _shown, _blending;
    [ThreadStatic] static Matrix4x4 _lastWorld, _from;
    [ThreadStatic] static float _lastFieldOfView, _fromFieldOfView, _elapsed, _length;
    [ThreadStatic] static long _frame;

    /// <summary>Part way through a blend to a camera (0 to 1), or 1.</summary>
    public static float Progress => _blending is null || _length <= 0 ? 1 : Math.Clamp(_elapsed / _length, 0, 1);

    static float Eased => Progress * Progress * (3 - 2 * Progress);

    /// <summary>Forgets the camera that was showing: the next one cuts in (a new scene).</summary>
    public static void Reset() => (_shown, _blending, _frame) = (null, null, 0);

    /// <summary>Notes which camera is showing this frame and moves a blend on (once a frame, however often the view is asked for).</summary>
    static bool Track(Camera camera)
    {
        var scene = camera.Entity?.Scene;
        if (scene is null || !ReferenceEquals(ScriptRunner.ActiveScene, scene) || !ReferenceEquals(Camera.MainIn(scene), camera)) return false;
        if (_frame == Time.Frame + 1) return true;
        _frame = Time.Frame + 1;
        if (_shown is not null && _shown != camera)
        {
            var length = MathF.Max(camera.BlendIn, _shown.AreaId is null ? 0 : _shown.BlendIn);     // (out of an area as gently as into it)
            if (length > 0 && _shown.Entity?.Scene == scene) (_blending, _from, _fromFieldOfView, _elapsed, _length) = (camera, _lastWorld, _lastFieldOfView, 0, length);
            else _blending = null;
        }
        else if (_blending == camera) _elapsed += Time.UnscaledDelta;
        if (_blending == camera && _elapsed >= _length) _blending = null;
        _shown = camera;
        return true;
    }

    /// <summary>The camera's world matrix as it is shown: part way from the last camera's while blending.</summary>
    internal static Matrix4x4 WorldFor(Camera camera, Matrix4x4 world)
    {
        if (!Track(camera)) return world;
        var shown = world;
        if (_blending == camera && Matrix4x4.Decompose(_from, out _, out var fromRotation, out var fromPosition) && Matrix4x4.Decompose(world, out _, out var toRotation, out var toPosition))
        {
            var t = Eased;
            shown = Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(fromRotation, toRotation, t)) * Matrix4x4.CreateTranslation(Vector3.Lerp(fromPosition, toPosition, t));
        }
        _lastWorld = shown;
        _lastFieldOfView = camera.BaseFieldOfView + FieldOfViewFor(camera);
        return shown;
    }

    /// <summary>Degrees to add to a camera's own view while it blends in from a wider or narrower one.</summary>
    internal static float FieldOfViewFor(Camera camera) => _blending == camera ? (_fromFieldOfView - camera.BaseFieldOfView) * (1 - Eased) : 0;
}
