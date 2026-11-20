namespace Geewiz;

public interface IGameCommand { void Execute(); void Undo(); }

public sealed class GameCommand(Action execute, Action undo) : IGameCommand
{
    public void Execute() => execute();
    public void Undo() => undo();
}

/// <summary>Runtime execute/undo/redo history for building games, tactics, card games and replays.</summary>
public sealed class CommandHistory(int capacity = 100)
{
    readonly List<IGameCommand> _undo = [], _redo = [];
    public int UndoCount => _undo.Count; public int RedoCount => _redo.Count;
    public void Execute(IGameCommand command) { command.Execute(); _undo.Add(command); _redo.Clear(); if (_undo.Count > capacity) _undo.RemoveAt(0); }
    public bool Undo() { if (_undo.Count == 0) return false; var command = _undo[^1]; _undo.RemoveAt(_undo.Count - 1); command.Undo(); _redo.Add(command); return true; }
    public bool Redo() { if (_redo.Count == 0) return false; var command = _redo[^1]; _redo.RemoveAt(_redo.Count - 1); command.Execute(); _undo.Add(command); return true; }
    public void Clear() { _undo.Clear(); _redo.Clear(); }
}
