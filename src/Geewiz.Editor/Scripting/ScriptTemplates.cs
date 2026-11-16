namespace Geewiz.Editor.Host.Scripting;

public enum ScriptTemplate { GameScript, Panel, MenuCommand }

/// <summary>Starter files for File > New Script.</summary>
public static class ScriptTemplates
{
    /// <summary>A valid C# class name, or null with a reason why not.</summary>
    public static string? ValidateClassName(string name, out string? error)
    {
        name = name.Trim();
        error = name switch
        {
            "" => "Enter a name.",
            _ when !char.IsLetter(name[0]) && name[0] != '_' => "Start with a letter.",
            _ when !name.All(c => char.IsLetterOrDigit(c) || c == '_') => "Use only letters, digits and _.",
            _ => null,
        };
        return error is null ? name : null;
    }

    /// <summary>Game scripts go in Assets/Scripts; editor scripts in Assets/Editor.</summary>
    public static bool IsGame(ScriptTemplate template) => template == ScriptTemplate.GameScript;

    public static string Render(ScriptTemplate template, string className) => template switch
    {
        ScriptTemplate.GameScript => $$"""
            // {{className}}: add it to an object with Add Component in the Inspector, then press Play.
            // No class needed. Fields show in the Inspector and are saved with the scene.

            float speed = 90;      // degrees per second
            bool spin = true;

            void Start()
            {
                Log($"{Name} is ready.");
            }

            void Update()
            {
                if (Input.Pressed(Key.Space)) spin = !spin;
                if (spin) Turn(0, speed * Time.Delta, 0);
            }

            """,
        ScriptTemplate.Panel => $$"""
            // A dockable panel. Save this file and it appears under Window > {{className}}.
            [Panel("{{className}}", Zone = DockZone.Right)]
            public sealed class {{className}} : EditorPanel
            {
                [Persist] int _clicks; // kept when you edit and save this script

                protected override void OnGui(Gui gui)
                {
                    gui.Heading("{{className}}");
                    if (gui.Button($"Clicked {_clicks} times"))
                        Editor.Undo.Execute("Click", () => _clicks++, () => _clicks--);
                }
            }

            """,
        ScriptTemplate.MenuCommand => $$"""
            // A menu command. Save this file and it appears under Tools > {{className}}.
            public static class {{className}}
            {
                [MenuItem("Tools/{{className}}")]
                static void Run(IEditorContext editor)
                {
                    Log.Info("{{className}} ran.");
                }
            }

            """,
        _ => throw new ArgumentOutOfRangeException(nameof(template)),
    };
}
