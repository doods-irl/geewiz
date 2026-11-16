namespace Geewiz.Editor;

/// <summary>
/// Optional entry point for an extension assembly. Every non-abstract class implementing this
/// (with a public parameterless constructor) is created when the assembly loads, after its
/// [Panel] and [MenuItem] contributions are registered.
/// </summary>
/// <remarks>
/// Anything registered through <paramref name="editor"/> in <see cref="OnLoad"/> (commands, panels,
/// event handlers) is removed automatically when the extension unloads.
/// </remarks>
public interface IEditorExtension
{
    void OnLoad(IEditorContext editor);

    void OnUnload() { }
}
