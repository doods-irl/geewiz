using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;

namespace Geewiz.Scripting;

/// <summary>
/// Successful builds of a group of scripts, kept in a folder (the project's Library/ScriptCache) under a key made from everything that
/// goes into them: each file's path and contents, the group's name and kind, the debug option, the implicit usings, the compiler's
/// version, and the engine assemblies the scripts see (by size and time). Opening a project whose scripts haven't changed since
/// last time loads each group in milliseconds instead of compiling it. Failed builds aren't kept, so their errors are always fresh.
/// </summary>
static class CompileCache
{
    const string Version = "geewiz-script-cache-1";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    sealed record Stored(List<ScriptDiagnostic> Diagnostics, List<LayoutSource>? Layouts, List<DebugPoint>? DebugPoints);

    /// <summary>The key for a build, or null when a file can't be read (then nothing is cached).</summary>
    public static string? Key(string assemblyName, ScriptKind kind, bool debuggable, string usings, IReadOnlyList<string> files, IEnumerable<string> references)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text + "\0"));
        Add(Version);
        Add(assemblyName);
        Add(kind.ToString());
        Add(debuggable.ToString());
        Add(usings);
        Add(typeof(CSharpCompilation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "");
        Add(Environment.Version.ToString());
        foreach (var reference in references.Append(typeof(CompileCache).Assembly.Location).Order(StringComparer.Ordinal))
        {
            var info = new FileInfo(reference);
            Add($"{reference}|{(info.Exists ? info.Length : -1)}|{(info.Exists ? info.LastWriteTimeUtc.Ticks : 0)}");
        }
        foreach (var file in files)
        {
            Add(file);
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                hash.AppendData(SHA256.HashData(stream));
            }
            catch (IOException) { return null; }
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public static CompileResult? Load(string folder, string assemblyName, string key)
    {
        try
        {
            var stem = Path.Combine(folder, assemblyName);
            if (!File.Exists(stem + ".key") || File.ReadAllText(stem + ".key") != key) return null;
            var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(stem + ".json"), Json);
            if (stored is null) return null;
            return new CompileResult(true, File.ReadAllBytes(stem + ".dll"), File.ReadAllBytes(stem + ".pdb"), stored.Diagnostics, TimeSpan.Zero,
                stored.Layouts, stored.DebugPoints) { FromCache = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Keeps a successful build. The key goes last, so a build half written (the power went) never matches.</summary>
    public static void Save(string folder, string assemblyName, string key, CompileResult result)
    {
        if (!result.Success || result.Image is null || result.Pdb is null) return;
        try
        {
            Directory.CreateDirectory(folder);
            var stem = Path.Combine(folder, assemblyName);
            if (File.Exists(stem + ".key")) File.Delete(stem + ".key");
            Write(stem + ".dll", result.Image);
            Write(stem + ".pdb", result.Pdb);
            Write(stem + ".json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                new Stored([.. result.Diagnostics], result.Layouts?.ToList(), result.DebugPoints?.ToList()), Json)));
            Write(stem + ".key", Encoding.UTF8.GetBytes(key));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it's only a cache
    }

    static void Write(string path, byte[] bytes)
    {
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }
}
