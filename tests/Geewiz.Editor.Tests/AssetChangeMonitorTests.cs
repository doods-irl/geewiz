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
}
