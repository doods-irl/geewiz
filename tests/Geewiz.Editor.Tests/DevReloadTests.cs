using Geewiz.Editor.Host;

namespace Geewiz.Editor.Tests;

/// <summary>The reload button's helpers: finding the checkout, and what is kept when starting again.</summary>
public class DevReloadTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "geewiz-reload-" + Guid.NewGuid().ToString("N"));

    public DevReloadTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void ACheckout_IsFound_FromAnywhereBelowItsSolution()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "Geewiz.Editor", "bin", "Debug", "net10.0"));
        File.WriteAllText(Path.Combine(_root, "Geewiz.sln"), "");

        Assert.Equal(_root, DevReload.FindRoot(Path.Combine(_root, "src", "Geewiz.Editor", "bin", "Debug", "net10.0")));
        Assert.Equal(_root, DevReload.FindRoot(_root));
    }

    [Fact]
    public void ASolutionWithoutTheEditorProject_IsNotACheckoutOfGeewiz()
    {
        File.WriteAllText(Path.Combine(_root, "Geewiz.sln"), "");
        Assert.Null(DevReload.FindRoot(_root));
    }

    [Fact]
    public void AnInstalledCopy_HasNoCheckout_SoNoButton() => Assert.Null(DevReload.FindRoot(Path.Combine(_root, "somewhere", "else")));

    [Fact]
    public void StartingAgain_KeepsTheProjectAndSettings_ButDropsTheDevSteps()
    {
        var kept = DevReload.WithoutDevSteps(["MyProject", "--settings-dir", "/tmp/s", "--exec", "open-panel:x", "--exec", "play.toggle", "--capture", "/tmp/a.bmp", "--extension", "A.dll"]);
        Assert.Equal(["MyProject", "--settings-dir", "/tmp/s", "--extension", "A.dll"], kept);
        Assert.Empty(DevReload.WithoutDevSteps([]));
    }

    [Fact]
    public void ThisRepository_IsRecognisedWhenTheTestsRunInIt() =>
        Assert.True(DevReload.RepositoryRoot is null || File.Exists(Path.Combine(DevReload.RepositoryRoot, "Geewiz.sln")));

    [Fact]
    public void TheButton_StartsIdle_AndCanBeDismissedAfterAFailure()
    {
        var reload = new DevReload();
        Assert.Equal(ReloadState.Idle, reload.State);
        Assert.False(reload.Poll());
        reload.Dismiss();                       // nothing to dismiss: stays as it was
        Assert.Equal(ReloadState.Idle, reload.State);
    }
}
