using System.Runtime.CompilerServices;
using Geewiz.Editor.Host.Scripting;

namespace Geewiz.Editor.Tests;

/// <summary>
/// Opening a file or folder from a test must not start anything on the desktop: the files are in temporary folders that are deleted straight after, which leaves the
/// user's editor showing errors for files that are gone.
/// </summary>
static class NoDesktopLaunches
{
#pragma warning disable CA2255 // a module initializer is how this covers every test
    [ModuleInitializer]
    internal static void Install() => CodeEditorLauncher.InsteadOfLaunching = _ => { };
#pragma warning restore CA2255
}
