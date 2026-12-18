namespace Geewiz.Editor.Tests;

/// <summary>
/// A test that needs files of the sample project that aren't in the repository (licensed models kept locally, baked lighting): it runs
/// where they are, and is skipped, saying which file is missing, on a fresh clone or a CI machine. Paths are relative to the sample
/// project (samples/SampleProject).
/// </summary>
public sealed class FactWithSampleFilesAttribute : FactAttribute
{
    public FactWithSampleFilesAttribute(params string[] files)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject"));
        if (files.FirstOrDefault(f => !File.Exists(Path.Combine(root, f))) is { } missing)
            Skip = $"Needs {missing} in the sample project, which isn't in the repository (it's licensed or baked locally).";
    }
}
