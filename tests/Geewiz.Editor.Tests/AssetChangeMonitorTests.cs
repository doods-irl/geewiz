using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

public class AssetChangeMonitorTests
{
    [Fact]
    public void NoisyChanges_AreCoalescedIntoOneEditorThreadSynchronization()
    {
        using var dir = new TempDir();
        dir.Write("Assets/.keep", "");
        var synchronizations = 0;
        using var monitor = new AssetChangeMonitor(dir.Path, () => synchronizations++, TimeSpan.Zero, watch: false);

        Assert.False(monitor.Tick());
        monitor.NotifyChanged();
        monitor.NotifyChanged();
        Assert.True(monitor.Tick());
        Assert.False(monitor.Tick());
        Assert.Equal(1, synchronizations);
    }

    [Fact]
    public void TheFilesThatChanged_AreHandedOn_RenamesWithBothNames()
    {
        using var dir = new TempDir();
        var temp = dir.Write("Assets/Player.cs.tmp", "");
        var seen = new List<string>();
        using var monitor = new AssetChangeMonitor(dir.Path, (IReadOnlyCollection<string> paths) => seen.AddRange(paths), TimeSpan.Zero);

        File.WriteAllText(temp, "class Player { }"); // saved the way most editors do: a temporary file, then moved over the real one
        var target = Path.Combine(dir.Path, "Assets", "Player.cs");
        File.Move(temp, target);
        for (var tries = 0; tries < 100 && !seen.Contains(target); tries++)
        {
            Thread.Sleep(20);
            monitor.Tick();
        }
        Assert.Contains(target, seen);
        Assert.Contains(temp, seen);
    }
}
