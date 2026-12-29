using System.Numerics;
using Geewiz.Core;
using Silk.NET.SDL;
using SilkWindow = Silk.NET.Windowing.Window;

namespace Geewiz.Editor.Host.Game;

/// <summary>
/// Which library makes the window and reads the devices: GLFW (the default) or SDL, chosen with <c>--window sdl</c> or the environment variable
/// <c>GEEWIZ_WINDOW=sdl</c>. SDL reports touchscreen fingers (GLFW turns a touchscreen into a mouse), so a game with multi-touch controls wants it.
/// </summary>
public static class WindowBackend
{
    /// <summary>Whether this run's window is SDL's.</summary>
    public static bool IsSdl { get; private set; }

    /// <summary>Picks the backend before the window is made: <paramref name="requested"/> ("sdl" or "glfw"), else GEEWIZ_WINDOW, else GLFW.</summary>
    public static void Choose(string? requested)
    {
        var name = (requested ?? Environment.GetEnvironmentVariable("GEEWIZ_WINDOW") ?? "glfw").Trim().ToLowerInvariant();
        if (name == "sdl")
        {
            try
            {
                SilkWindow.PrioritizeSdl();
                IsSdl = true;
                Log.Info("Window: SDL (touchscreen fingers are read).");
                return;
            }
            catch (Exception e) when (e is DllNotFoundException or PlatformNotSupportedException or InvalidOperationException)
            {
                Log.Warning($"Window: SDL isn't available here ({e.Message}); using GLFW.");
            }
        }
        else if (name != "glfw") Log.Warning($"Window: \"{name}\" isn't a window backend (sdl or glfw); using GLFW.");
        SilkWindow.PrioritizeGlfw();
        IsSdl = false;
    }

    static Sdl? _sdl;

    /// <summary>What the letter and punctuation keys print in the keyboard's language: "Z" where an American keyboard has W, on a French one.</summary>
    internal static void ReadKeyLabels(IReadOnlyDictionary<Geewiz.Key, Silk.NET.Input.Key[]> keys, Dictionary<Geewiz.Key, string> into)
    {
        into.Clear();
        foreach (var (key, devices) in keys)
        {
            if (devices.Length == 0 || key is not (>= Geewiz.Key.A and <= Geewiz.Key.Z or >= Geewiz.Key.Comma and <= Geewiz.Key.Backquote)) continue;
            string? label = null;
            try
            {
                if (IsSdl)
                {
                    // (SDL calls the places by what an American keyboard prints there, like Geewiz.)
                    var sdl = _sdl ??= SdlLibrary.Open();
                    var place = sdl.GetScancodeFromName(key <= Geewiz.Key.Z ? key.ToString() : Input.PlainKeyName(key));
                    if (place != Scancode.ScancodeUnknown) label = sdl.GetKeyNameS(sdl.GetKeyFromScancode(place));
                }
                else label = Silk.NET.GLFW.GlfwProvider.GLFW.Value.GetKeyName((int)devices[0], 0);
            }
            catch (Exception e) when (e is Silk.NET.GLFW.GlfwException or DllNotFoundException) { return; }
            if (!string.IsNullOrWhiteSpace(label)) into[key] = label.ToUpperInvariant();
        }
    }

    /// <summary>
    /// The fingers on touchscreens now (SDL only; trackpads don't count), each with an id that stays while it's down and where it is in the window, 0..1
    /// across and down.
    /// </summary>
    public static unsafe void ReadFingers(List<(int Id, Vector2 Where)> into)
    {
        into.Clear();
        if (!IsSdl) return;
        var sdl = _sdl ??= SdlLibrary.Open();
        var devices = sdl.GetNumTouchDevices();
        for (int d = 0; d < devices; d++)
        {
            var device = sdl.GetTouchDevice(d);
            if (sdl.GetTouchDeviceType(device) != TouchDeviceType.TouchDeviceDirect) continue;
            var fingers = sdl.GetNumTouchFingers(device);
            for (int f = 0; f < fingers; f++)
            {
                var finger = sdl.GetTouchFinger(device, f);
                if (finger is null) continue;
                into.Add((HashCode.Combine(device, finger->Id) & int.MaxValue, new Vector2(finger->X, finger->Y)));
            }
        }
    }
}
