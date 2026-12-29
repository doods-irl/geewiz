using System.Runtime.InteropServices;
using Silk.NET.Core.Contexts;
using Silk.NET.SDL;

namespace Geewiz.Editor.Host.Game;

/// <summary>
/// Finds SDL. Silk.NET asks for it by names that only the developer packages of some Linux systems have, and doesn't always find the copy that comes with Geewiz,
/// so that copy, and the name every system with SDL has, are tried after it.
/// </summary>
public static class SdlLibrary
{
    static nint _library;

    /// <summary>SDL, or a <see cref="FileNotFoundException"/> where there is none.</summary>
    public static Sdl Open()
    {
        try { return Sdl.GetApi(); }
        catch (FileNotFoundException) when (Load() != 0)
        {
            return new Sdl(new LamdaNativeContext(name => NativeLibrary.TryGetExport(_library, name, out var at) ? at : 0));
        }
    }

    static nint Load()
    {
        if (_library != 0) return _library;
        foreach (var place in Places())
            if (NativeLibrary.TryLoad(place, out _library)) return _library;
        return 0;
    }

    /// <summary>Where it may be: beside the program, where a build puts it, or the system's.</summary>
    static IEnumerable<string> Places()
    {
        var (system, file) = OperatingSystem.IsWindows() ? ("win", "SDL2.dll") : OperatingSystem.IsMacOS() ? ("osx", "libSDL2-2.0.dylib") : ("linux", "libSDL2-2.0.so");
        var processor = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        yield return Path.Combine(AppContext.BaseDirectory, file);
        yield return Path.Combine(AppContext.BaseDirectory, "runtimes", $"{system}-{processor}", "native", file);
        yield return Path.Combine(AppContext.BaseDirectory, "runtimes", system, "native", file);
        if (OperatingSystem.IsLinux()) yield return "libSDL2-2.0.so.0";
    }
}
