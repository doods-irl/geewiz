namespace Geewiz.Editor.Tests;

/// <summary>The editor's debug views: every shader can show each of them, and the material views skip post-processing.</summary>
public class DebugViewTests
{
    [Fact]
    public void EveryViewHasAName_AndOnlyTheLightingViewsKeepPostProcessing()
    {
        Assert.Equal((int)DebugView.ProbeLight + 1, DebugViews.Names.Length);               // (the captures after it are for tools, and aren't in the menu)
        Assert.False(DebugViews.ShowsData(DebugView.Lit));
        Assert.False(DebugViews.ShowsData(DebugView.LightingOnly));
        Assert.True(DebugViews.ShowsData(DebugView.Normals));
        Assert.True(DebugViews.ShowsData(DebugView.Overdraw));
    }

    [Theory]
    [InlineData("Lit")]
    [InlineData("PBR")]
    [InlineData("Unlit")]
    public void EveryShader_ReadsTheView_AndLitAndPbrReportTheirMaterial(string name)
    {
        var glsl = Shaders.FragmentSource(Shaders.Find(name)!);
        Assert.Contains("uniform float uDebugView;", glsl);
        Assert.Contains("if (uDebugView > 0.5)", glsl);
        Assert.Contains("dbgAlbedo = albedo;", glsl);       // (the helpers are in every shader; Unlit just never calls them, and shows its own colour)
    }

    [Fact]
    public void AScopeSetsTheViewAndPutsItBack()
    {
        Assert.Equal(DebugView.Lit, DebugViews.Current);
        using (DebugViews.Use(DebugView.Normals))
        {
            Assert.Equal(DebugView.Normals, DebugViews.Current);
            using (DebugViews.Use(DebugView.Overdraw)) Assert.Equal(DebugView.Overdraw, DebugViews.Current);
            Assert.Equal(DebugView.Normals, DebugViews.Current);
        }
        Assert.Equal(DebugView.Lit, DebugViews.Current);
    }
}
