using System.Text.Json.Nodes;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;
using Geewiz.Editor.Host.Panels;
using Geewiz.Editor.Host.Scripting;

namespace Geewiz.Editor.Tests;

public sealed class DebuggerIntegrationTests
{
    [Fact]
    public void Debugger_panel_is_discoverable()
    {
        var scan = ExtensionScanner.Scan([typeof(DebuggerPanel)], new EditorContext());

        Assert.Empty(scan.Errors);
        var panel = Assert.Single(scan.Panels);
        Assert.Equal("geewiz.debugger", panel.Id);
        Assert.IsType<DebuggerPanel>(panel.Create());
    }

    [Fact]
    public void Creates_a_CoreClr_attach_configuration()
    {
        using var dir = new TempDir();

        Assert.True(DebuggerIntegration.ConfigureVsCode(dir.Path, out var path, out var error), error);

        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var configuration = root["configurations"]!.AsArray().Single()!.AsObject();
        Assert.Equal(DebuggerIntegration.ConfigurationName, configuration["name"]!.GetValue<string>());
        Assert.Equal("coreclr", configuration["type"]!.GetValue<string>());
        Assert.Equal("attach", configuration["request"]!.GetValue<string>());
        Assert.Equal("${command:pickProcess}", configuration["processId"]!.GetValue<string>());
        Assert.False(configuration["justMyCode"]!.GetValue<bool>());
        Assert.False(configuration["requireExactSource"]!.GetValue<bool>());
    }

    [Fact]
    public void Preserves_other_configurations_and_is_idempotent()
    {
        using var dir = new TempDir();
        var vscode = Directory.CreateDirectory(Path.Combine(dir.Path, ".vscode"));
        var path = Path.Combine(vscode.FullName, "launch.json");
        File.WriteAllText(path, """
            {
              "version": "0.2.0",
              "configurations": [{ "name": "My game", "type": "coreclr", "request": "launch" }]
            }
            """);

        Assert.True(DebuggerIntegration.ConfigureVsCode(dir.Path, out _, out var firstError), firstError);
        Assert.True(DebuggerIntegration.ConfigureVsCode(dir.Path, out _, out var secondError), secondError);

        var configurations = JsonNode.Parse(File.ReadAllText(path))!["configurations"]!.AsArray();
        Assert.Equal(2, configurations.Count);
        Assert.Single(configurations, c => c!["name"]!.GetValue<string>() == DebuggerIntegration.ConfigurationName);
        Assert.Contains(configurations, c => c!["name"]!.GetValue<string>() == "My game");
    }

    [Fact]
    public void Leaves_a_malformed_configuration_untouched()
    {
        using var dir = new TempDir();
        var vscode = Directory.CreateDirectory(Path.Combine(dir.Path, ".vscode"));
        var path = Path.Combine(vscode.FullName, "launch.json");
        File.WriteAllText(path, "not json");

        Assert.False(DebuggerIntegration.ConfigureVsCode(dir.Path, out _, out var error));
        Assert.NotNull(error);
        Assert.Equal("not json", File.ReadAllText(path));
    }
}
