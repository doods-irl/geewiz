using Geewiz.Editor.Host;

// Command-line project tools (pack, unpack, list, packages) run without opening a window.
if (Cli.IsCommand(args)) return Cli.Run(args, Console.Out, Console.Error);

if (args is ["--check-graphics-runtime"])
{
    Geewiz.Vulkan.VkRuntime.CheckBundle();
    Console.WriteLine("Bundled Vulkan loader and both shader compilers passed.");
    return 0;
}

EditorOptions options;
try
{
    options = EditorOptions.Parse(args);
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine("Usage: Geewiz.Editor [PROJECT | --project PROJECT] [--extension FILE.dll]... [--settings-dir DIR] [--exec id[,id...]]... [--capture FILE.bmp]");
    Console.Error.WriteLine("PROJECT is a project folder or a .geewiz file.");
    Console.Error.WriteLine();
    Console.Error.WriteLine(Cli.Usage);
    return 2;
}

// Steam, for games whose Project Settings > Platform say so (it needs Valve's steam_api in the project's Steam/ folder, and Steam running).
Geewiz.Platform.Register(Geewiz.PlatformBackend.Steam, Geewiz.Editor.Host.Platforms.SteamPlatform.TryStart);

Geewiz.Vulkan.VkRuntime.Initialize();
using (var app = new EditorApp(options)) app.Run();
if (DevReload.Requested) return DevReload.Relaunch(args); // the reload button built the latest changes: start again (after the window and GPU resources are gone)
return 0;
