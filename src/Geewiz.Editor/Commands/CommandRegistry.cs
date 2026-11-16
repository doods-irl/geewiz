using Geewiz.Core;

namespace Geewiz.Editor.Host.Commands;

public sealed class CommandRegistry : ICommandRegistry
{
    readonly Dictionary<string, EditorCommand> _commands = new(StringComparer.Ordinal);

    public IReadOnlyCollection<EditorCommand> All => _commands.Values;

    public event Action? Changed;

    public void Register(EditorCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Id)) throw new ArgumentException("Command id is empty.", nameof(command));
        if (!_commands.TryAdd(command.Id, command))
            throw new InvalidOperationException($"A command with id '{command.Id}' is already registered.");
        Changed?.Invoke();
    }

    public bool Unregister(string id)
    {
        if (!_commands.Remove(id)) return false;
        Changed?.Invoke();
        return true;
    }

    public EditorCommand? Find(string id) => _commands.GetValueOrDefault(id);

    /// <summary>Drops Changed handlers that belong to an unloading extension.</summary>
    internal void ReleaseAssembly(System.Reflection.Assembly assembly) => Changed = Delegates.Without(Changed, assembly);

    public bool TryExecute(string id)
    {
        if (!_commands.TryGetValue(id, out var command))
        {
            Log.Warning($"Unknown command '{id}'.");
            return false;
        }

        try
        {
            if (!command.IsEnabled) return false;
            command.Execute();
            return true;
        }
        catch (Exception e)
        {
            Log.Error($"Command '{id}' failed: {e}");
            return false;
        }
    }
}
