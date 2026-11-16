using Geewiz.Projects;

namespace Geewiz.Editor.Host;

/// <summary>
/// Command-line tools that work without opening the editor window, for scripts, CI and git:
/// converting between the folder and .geewiz forms, listing archives (git diff textconv), and packages.
/// </summary>
public static class Cli
{
    public const string Usage = """
        Geewiz project tools:
          pack <project-folder> <out.geewiz>          Pack a project folder into a single .geewiz file
          unpack <project.geewiz> <out-folder>        Unpack a .geewiz into a project folder
          list <file.geewiz|file.gwpkg>               List contents (use as a git diff textconv)
          export-package <project-folder> <out.gwpkg> <path>...
                                                      Bundle files/folders (relative to the project)
          import-package <in.gwpkg> <project-folder> [--overwrite]
                                                      Add a package's files (changed files only with --overwrite)
          setup-git <project-folder>                  Make git merge .scene and .prefab files by object id in this repository
          merge-scene <base> <ours> <theirs> [<path>] Merge two edits of a .scene or .prefab by object id (a git merge driver):
                                                      writes the result into <ours>; exit 1 lists conflicts (ours kept)
        """;

    static readonly HashSet<string> Commands = ["pack", "unpack", "list", "export-package", "import-package", "merge-scene", "setup-git"];

    public static bool IsCommand(IReadOnlyList<string> args) => args.Count > 0 && Commands.Contains(args[0]);

    /// <returns>A process exit code.</returns>
    public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        try
        {
            switch (args.ToArray()) // an array, so list patterns can slice the trailing arguments
            {
                case ["pack", var folder, var archive]:
                    var hash = ProjectArchive.Pack(folder, archive);
                    output.WriteLine($"Packed {folder} into {archive} (sha256 {hash[..12]})");
                    return 0;

                case ["unpack", var archive, var folder]:
                    ProjectArchive.Unpack(archive, folder);
                    output.WriteLine($"Unpacked {archive} into {folder}");
                    return 0;

                case ["list", var file]:
                    foreach (var line in ProjectArchive.List(file)) output.WriteLine(line);
                    return 0;

                case ["export-package", var project, var package, .. var paths] when paths.Length > 0:
                    var files = Package.ResolveSelection(project, paths);
                    Package.Export(project, files, package, Path.GetFileNameWithoutExtension(package));
                    output.WriteLine($"Exported {files.Count} file(s) to {package}");
                    return 0;

                case ["import-package", var package, var project, .. var flags] when flags is [] or ["--overwrite"]:
                    var plan = Package.PlanImport(package, project);
                    var overwrite = flags.Length == 1;
                    var chosen = plan.Where(i => i.Status == ImportStatus.New || (overwrite && i.Status == ImportStatus.Changed))
                        .Select(i => i.File.Path).ToHashSet();
                    foreach (var skipped in plan.Where(i => i.Status == ImportStatus.Changed && !overwrite))
                        error.WriteLine($"skipped (differs; use --overwrite): {skipped.File.Path}");
                    foreach (var script in plan.Where(i => i.IsEditorScript && chosen.Contains(i.File.Path)))
                        error.WriteLine($"note: script, runs code (editor scripts when the project opens, game scripts in Play mode): {script.File.Path}");
                    var written = Package.Import(package, project, chosen);
                    output.WriteLine($"Imported {written} file(s) into {project}");
                    return 0;

                case ["merge-scene", var baseFile, var oursFile, var theirsFile, ..]: // an optional path follows, as git gives one
                    var merged = SceneMerge.Merge(File.ReadAllText(baseFile), File.ReadAllText(oursFile), File.ReadAllText(theirsFile));
                    File.WriteAllText(oursFile, merged.Json);
                    foreach (var conflict in merged.Conflicts) error.WriteLine($"conflict: {conflict}");
                    return merged.IsClean ? 0 : 1;

                case ["setup-git", var gitFolder]:
                    return SetUpGit(gitFolder, output, error);

                default:
                    error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            error.WriteLine($"error: {e.Message}");
            return 1;
        }
    }

    /// <summary>The lines a project's <c>.gitattributes</c> needs for scene merging.</summary>
    public static readonly string[] SceneMergeAttributes = ["*.scene merge=geewiz", "*.prefab merge=geewiz"];

    /// <summary>The command git runs to merge a scene: this program, with the three files git hands it.</summary>
    public static string MergeDriverCommand()
    {
        var program = Environment.ProcessPath ?? "geewiz";
        var entry = System.Reflection.Assembly.GetEntryAssembly()?.Location;
        var host = Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase) && entry is { Length: > 0 } ? $"\"{program}\" \"{entry}\"" : $"\"{program}\"";
        return $"{host} merge-scene %O %A %B %P";
    }

    static int SetUpGit(string folder, TextWriter output, TextWriter error)
    {
        if (!Directory.Exists(Path.Combine(folder, ".git")) && !File.Exists(Path.Combine(folder, ".git")))
        {
            error.WriteLine($"error: {folder} isn't a git repository (run git init in it first).");
            return 1;
        }
        var attributes = Path.Combine(folder, ".gitattributes");
        var lines = File.Exists(attributes) ? File.ReadAllLines(attributes).ToList() : [];
        var missing = SceneMergeAttributes.Where(l => !lines.Contains(l)).ToList();
        if (missing.Count > 0) File.AppendAllText(attributes, (lines.Count > 0 && !File.ReadAllText(attributes).EndsWith('\n') ? "\n" : "") + string.Join('\n', missing) + "\n");

        foreach (var (key, value) in new[] { ("merge.geewiz.name", "Geewiz scene merge (by object id)"), ("merge.geewiz.driver", MergeDriverCommand()) })
        {
            var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var arg in new[] { "config", "--local", key, value }) start.ArgumentList.Add(arg);
            using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("Couldn't run git.");
            process.WaitForExit();
            if (process.ExitCode != 0) { error.WriteLine($"error: git config failed: {process.StandardError.ReadToEnd().Trim()}"); return 1; }
        }
        output.WriteLine($"Set up {folder}: git now merges .scene and .prefab files by object id (this repository only; run it again in each clone).");
        return 0;
    }
}
