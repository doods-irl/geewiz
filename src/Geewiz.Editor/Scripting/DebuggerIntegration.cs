using System.Text.Json;
using System.Text.Json.Nodes;

namespace Geewiz.Editor.Host.Scripting;

/// <summary>Creates the small VS Code configuration needed to attach a real CoreCLR debugger to the editor.</summary>
public static class DebuggerIntegration
{
    public const string ConfigurationName = "Attach to Geewiz Editor";

    /// <summary>
    /// Adds Geewiz's attach configuration to .vscode/launch.json without replacing the user's other configurations.
    /// Existing Geewiz configurations are updated in place. A malformed file is left untouched.
    /// </summary>
    public static bool ConfigureVsCode(string projectRoot, out string path, out string? error)
    {
        path = Path.Combine(projectRoot, ".vscode", "launch.json");
        error = null;
        try
        {
            JsonObject root;
            if (File.Exists(path))
            {
                var parsed = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                });
                root = parsed as JsonObject ?? throw new JsonException("The root must be a JSON object.");
            }
            else root = new JsonObject();

            root["version"] ??= "0.2.0";
            var configurations = root["configurations"] as JsonArray;
            if (root["configurations"] is not null && configurations is null)
                throw new JsonException("'configurations' must be an array.");
            if (configurations is null) root["configurations"] = configurations = [];

            var configuration = configurations.OfType<JsonObject>()
                .FirstOrDefault(c => string.Equals(c["name"]?.GetValue<string>(), ConfigurationName, StringComparison.Ordinal));
            if (configuration is null)
            {
                configuration = new JsonObject();
                configurations.Add(configuration);
            }

            configuration["name"] = ConfigurationName;
            configuration["type"] = "coreclr";
            configuration["request"] = "attach";
            configuration["processId"] = "${command:pickProcess}";
            configuration["justMyCode"] = false;
            configuration["requireExactSource"] = false; // scripts can recompile while the debugger remains attached

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            error = e.Message;
            return false;
        }
    }
}
