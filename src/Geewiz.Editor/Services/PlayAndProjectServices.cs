using System.Reflection;
using Geewiz.Core;
using Geewiz.Editor.Host.Scripting;

namespace Geewiz.Editor.Host.Services;

public sealed class PlayModeService : IPlayMode
{
    /// <summary>The frame length used by Step.</summary>
    public const double StepSeconds = 1.0 / 60.0;

    public PlayState State { get; private set; } = PlayState.Editing;
    public long Frame { get; private set; }
    public double Time { get; private set; }

    public event Action<PlayState>? StateChanged;
    public event Action<double>? Tick;

    /// <summary>Asked before a game starts: takes over (and starts it later, or not at all) by returning true.</summary>
    internal Func<Action, bool>? Before { get; set; }

    public void Play()
    {
        if (State == PlayState.Editing)
        {
            if (Before?.Invoke(Play) == true) return;
            Reset();
            ScriptDebugger.ResetHitCounts();
        }
        SetState(PlayState.Playing);
    }

    public void Stop()
    {
        if (State == PlayState.Editing) return;
        Reset();
        SetState(PlayState.Editing);
    }

    public void TogglePause()
    {
        if (State == PlayState.Playing) SetState(PlayState.Paused);
        else if (State == PlayState.Paused) SetState(PlayState.Playing);
    }

    public void Step()
    {
        if (State == PlayState.Editing)
        {
            if (Before?.Invoke(Step) == true) return;
            Reset();
        }
        SetState(PlayState.Paused);
        Advance(StepSeconds);
    }

    /// <summary>Called once per editor frame: advances the simulation while Playing.</summary>
    internal void Update(double deltaSeconds)
    {
        if (State == PlayState.Playing) Advance(deltaSeconds);
    }

    void Advance(double seconds)
    {
        Frame++;
        Time += seconds;
        if (Tick is null) return;
        foreach (var handler in Tick.GetInvocationList().Cast<Action<double>>())
        {
            try { handler(seconds); }
            catch (Exception e) { Log.Error($"Play mode Tick handler {handler.Method.DeclaringType?.Name}.{handler.Method.Name} failed: {e}"); }
        }
    }

    void Reset()
    {
        Frame = 0;
        Time = 0;
    }

    void SetState(PlayState state)
    {
        if (state == State) return;
        State = state;
        Log.Info(state switch
        {
            PlayState.Playing => "Play mode: playing.",
            PlayState.Paused => "Play mode: paused.",
            _ => "Play mode: stopped.",
        });
        if (StateChanged is null) return;
        foreach (var handler in StateChanged.GetInvocationList().Cast<Action<PlayState>>())
        {
            try { handler(state); }
            catch (Exception e) { Log.Error($"Play mode StateChanged handler failed: {e}"); }
        }
    }

    internal void ReleaseAssembly(Assembly assembly)
    {
        StateChanged = Delegates.Without(StateChanged, assembly);
        Tick = Delegates.Without(Tick, assembly);
    }
}

/// <summary><see cref="IProject"/> for the editor's current <see cref="ProjectSession"/>.</summary>
public sealed class ProjectService : IProject
{
    /// <summary>The open project; set by the project controller.</summary>
    public ProjectSession? Session { get; set; }

    /// <summary>Preference: true sends "open file at line" to an external editor instead of the Code window.</summary>
    public const string OpenExternallyPreference = "geewiz.code.openExternally";

    /// <summary>Reads the external code-editor command preference; set by the editor context.</summary>
    internal Func<string?> EditorCommand { get; set; } = () => null;

    /// <summary>Reads <see cref="OpenExternallyPreference"/>; set by the editor context.</summary>
    internal Func<bool> PreferExternal { get; set; } = () => false;

    /// <summary>Opens a file in the built-in Code window; set by the shell once panels exist.</summary>
    public Action<string, int, int>? OpenBuiltIn { get; set; }

    public string? ImportFolder { get; set; }

    public string? Root => Session?.Root;
    public string? Name => Session?.Name;
    public string? Location => Session?.Location;
    public bool IsArchive => Session?.IsArchive ?? false;
    public bool HasUnsavedChanges => Session?.HasUnsavedChanges ?? false;

    public event Action? Changed;

    internal void RaiseChanged()
    {
        try { Changed?.Invoke(); }
        catch (Exception e) { Log.Error($"Project Changed handler failed: {e}"); }
    }

    public void OpenInCodeEditor(string file, int line = 1, int column = 1)
    {
        if (OpenBuiltIn is { } open && !PreferExternal()) open(file, line, column);
        else OpenInExternalEditor(file, line, column);
    }

    public void OpenInExternalEditor(string file, int line = 1, int column = 1) =>
        CodeEditorLauncher.Open(file, line, column, EditorCommand());

    public void Reveal(string path) => CodeEditorLauncher.Reveal(path);

    internal void ReleaseAssembly(Assembly assembly) => Changed = Delegates.Without(Changed, assembly);
}
