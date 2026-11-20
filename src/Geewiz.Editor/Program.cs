using Geewiz.Editor.Host;

// Command-line project tools (pack, unpack, list, packages) run without opening a window.
if (Cli.IsCommand(args)) return Cli.Run(args, Console.Out, Console.Error);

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

using (var app = new EditorApp(options)) app.Run();
if (DevReload.Requested) return DevReload.Relaunch(args); // the reload button built the latest changes: start again (after the window and GPU resources are gone)
return 0;
