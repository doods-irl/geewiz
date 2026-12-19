using System.Runtime.InteropServices;

namespace Geewiz.Editor.Host;

/// <summary>Private framework-dependent deployment using the editor's exact host and runtime.</summary>
internal static class StandalonePlayer
{
    static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;
    internal static string Host(string folder) => Path.Combine(folder,"Runtime",Exe("dotnet"));

    internal static void Pack(string folder,string name,string dll)
    {
        var shared = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory());
        var root = shared.Parent?.Parent?.Parent ?? throw new InvalidOperationException("Cannot locate the installed runtime.");
        var fxr = new DirectoryInfo(Path.Combine(root.FullName,"host","fxr")).GetDirectories()
            .Where(d => Version.TryParse(d.Name,out _)).MaxBy(d => Version.Parse(d.Name))
            ?? throw new InvalidOperationException("No compatible .NET host found.");
        var runtime = Path.Combine(folder,"Runtime");
        void Include(string source)
        {
            var target = Path.Combine(runtime, Path.GetRelativePath(root.FullName,source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source,target);
        }
        Include(Path.Combine(root.FullName,Exe("dotnet")));
        foreach (var dir in new[]{shared,fxr})
            foreach (var file in dir.EnumerateFiles("*",SearchOption.AllDirectories)) Include(file.FullName);
        foreach (var notice in new[]{"LICENSE.txt","ThirdPartyNotices.txt"})
            if (File.Exists(Path.Combine(root.FullName,notice))) Include(Path.Combine(root.FullName,notice));

        var engine = Path.Combine(folder,"Engine");
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).ToArray();
        var libraries = new HashSet<string>();
        foreach (var tool in new[] { Exe("glslangValidator"), Exe("glslc") })
        {
            // CopyEngine already staged the packaged tools, loader, dependencies and notices.
            if (File.Exists(Path.Combine(engine, tool))) continue;
            var source = paths.Select(p=>Path.Combine(p,tool)).FirstOrDefault(File.Exists)
                ?? throw new InvalidOperationException($"Install {tool} before building a standalone game.");
            File.Copy(source,Path.Combine(engine,tool),true);
            var bin = Path.GetDirectoryName(source)!;
            if (OperatingSystem.IsLinux())
            {
                var lib = Path.GetFullPath(Path.Combine(bin,"..","lib"));
                libraries.Add(lib);
                libraries.Add(Path.Combine(lib,RuntimeInformation.ProcessArchitecture switch
                {
                    Architecture.X64 => "x86_64-linux-gnu",
                    Architecture.Arm64 => "aarch64-linux-gnu",
                    _ => ""
                }));
            }
        }
        // Some Linux distributions split the shader compiler into shared libraries.
        foreach (var lib in libraries.Where(Directory.Exists))
            foreach (var pattern in new[]{"libglslang*.so*","libSPIRV*.so*","libshaderc*.so*"})
                foreach (var file in Directory.EnumerateFiles(lib,pattern))
                    File.Copy(file,Path.Combine(engine,Path.GetFileName(file)),true);
        if (OperatingSystem.IsWindows())
            File.WriteAllText(Path.Combine(folder,$"Play {name}.bat"),$"@echo off\r\ncd /d \"%~dp0\"\r\n\"Runtime\\dotnet.exe\" \"Engine\\{dll}\" --player \"Game\" %*\r\n");
        else
        {
            var path = Path.Combine(folder,$"Play {name}.command");
            File.WriteAllText(path,$$"""
                #!/bin/bash
                set -e
                cd -- "$(dirname -- "$0")"
                if [[ -f Engine/libMoltenVK.dylib ]]; then export DYLD_LIBRARY_PATH="$PWD/Engine"; fi
                exec ./Runtime/dotnet "Engine/{{dll}}" --player "Game" "$@"
                """.Replace("\r\n","\n")+"\n");
            File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute|
                UnixFileMode.GroupRead|UnixFileMode.GroupExecute|UnixFileMode.OtherRead|UnixFileMode.OtherExecute);
        }
        File.WriteAllText(Path.Combine(folder,"README.txt"),
            $"Launch Play {name} on {RuntimeInformation.RuntimeIdentifier}. Keep Game, Engine and Runtime together. A Vulkan driver is required.\n");
    }
}
