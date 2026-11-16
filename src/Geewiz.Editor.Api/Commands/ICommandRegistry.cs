namespace Geewiz.Editor;

public interface ICommandRegistry
{
    IReadOnlyCollection<EditorCommand> All { get; }

    /// <summary>Raised when commands are added or removed.</summary>
    event Action? Changed;

    /// <summary>Registers a command. Throws if the id is already taken.</summary>
    void Register(EditorCommand command);

    bool Unregister(string id);

    EditorCommand? Find(string id);

    /// <summary>
    /// Runs the command if it exists and is enabled. Exceptions are logged, not thrown.
    /// Returns whether the command ran successfully.
    /// </summary>
    bool TryExecute(string id);
}
