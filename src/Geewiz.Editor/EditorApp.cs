using Geewiz.Core;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.OpenGL;
using Silk.NET.OpenGL.Extensions.ImGui;
using Silk.NET.Windowing;

namespace Geewiz.Editor.Host;

/// <summary>
/// Owns the OS window, the OpenGL context, input and the ImGui backend, and drives the frame loop.
/// Everything the user sees is drawn by <see cref="EditorShell"/>.
/// </summary>
public sealed class EditorApp : IDisposable
{
    // Dev hooks (--exec / --capture): when scripted steps and the screenshot happen.
    const int FirstStepFrame = 5;
    const int FramesBetweenSteps = 10;
    const int FramesBeforeCapture = 20;
    const int MaxSettlingFrames = 60 * 60; // don't wait on compiling scripts for more than ~a minute

    readonly EditorOptions _options;
    readonly IWindow _window;
    GL? _gl;
    IInputContext? _input;
    ImGuiController? _imgui;
    EditorShell? _shell;
    int _frame;          // dev-hook schedule; paused while scripts compile so --exec can use script commands
    int _settlingFrames;

    public EditorApp(EditorOptions options)
    {
        _options = options;

        var windowOptions = WindowOptions.Default with
        {
            Title = "Geewiz",
            Size = new Vector2D<int>(1600, 900),
            VSync = true,
            // 3.3 core + forward-compatible is the most macOS will give a modern GL app.
            API = new GraphicsAPI(ContextAPI.OpenGL, ContextProfile.Core,
                ContextFlags.ForwardCompatible, new APIVersion(3, 3)),
        };

        _window = Window.Create(windowOptions);
        _window.Load += OnLoad;
        _window.Render += OnRender;
        _window.FramebufferResize += size => _gl?.Viewport(0, 0, (uint)size.X, (uint)size.Y);
        _window.Closing += OnClosing;
    }

    public void Run() => _window.Run();

    void OnLoad()
    {
        _gl = _window.CreateOpenGL();
        _input = _window.CreateInput();
        StartAudio();
        _shell = new EditorShell(_window, _input, _options, new Graphics.GlGraphics(_gl));
        _imgui = new ImGuiController(_gl, _window, _input, ConfigureImGui);

        Log.Info($"OpenGL {_gl.GetStringS(StringName.Version)} on {_gl.GetStringS(StringName.Renderer)}");
        _gl.GetInteger(GetPName.MaxTextureImageUnits, out var fragmentUnits);
        _gl.GetInteger(GetPName.MaxCombinedTextureImageUnits, out var combinedUnits);
                if (combinedUnits < 20) Log.Warning("This GPU has fewer than 20 texture units: reflections and some shader textures may not draw.");
        Log.Info($"Settings directory: {_options.SettingsDirectory}");
    }

    /// <summary>Opens the sound device for the games and previews of this thread (silent if there's none, or GEEWIZ_NO_AUDIO is set).</summary>
    void StartAudio()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_NO_AUDIO") is { Length: > 0 }) { Log.Info("Audio is off (GEEWIZ_NO_AUDIO)."); return; }
        if (Audio.OpenAlAudioBackend.TryCreate(out var error) is { } backend)
        {
            Geewiz.Audio.Backend = backend;
            Log.Info($"Audio: {backend.DeviceName}");
        }
        else Log.Warning($"No sound: {error}");
        AudioSystem.Preview = new AudioSystem(Geewiz.Audio.Backend);
    }

    // Runs inside ImGuiController's constructor: after the ImGui context exists, before the first frame.
    void ConfigureImGui()
    {
        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.DockingEnable | ImGuiConfigFlags.NavEnableKeyboard;
        io.ConfigWindowsMoveFromTitleBarOnly = true;

        // The workspace store owns layout persistence; stop ImGui writing imgui.ini into the working directory.
        unsafe { io.NativePtr->IniFilename = null; }

        // The controller builds the font texture right after this callback, so fonts must be added here.
        var window = _window.Size;
        var framebuffer = _window.FramebufferSize;
        EditorFonts.Load(window.X > 0 ? (float)framebuffer.X / window.X : 1f);

        EditorTheme.Apply();
        _shell!.InitializeWorkspace();
    }

    // Dev: GEEWIZ_LOG_FPS=1 logs, every two seconds, how long frames take and how much of that is the CPU's own work (the rest is waiting for the screen and the GPU).
    static readonly bool LogFrameTimes = Environment.GetEnvironmentVariable("GEEWIZ_LOG_FPS") is { Length: > 0 };
    double _cpuSeconds, _wallSeconds, _worstSeconds;
    int _timedFrames;

    void OnRender(double deltaSeconds)
    {
        var cpuStart = System.Diagnostics.Stopwatch.GetTimestamp();
        Profiler.BeginFrame(deltaSeconds);
        try { OnRenderFrame(deltaSeconds); }
        finally { Profiler.EndFrame(); }
        if (!LogFrameTimes) return;
        _cpuSeconds += System.Diagnostics.Stopwatch.GetElapsedTime(cpuStart).TotalSeconds;
        _wallSeconds += deltaSeconds;
        _worstSeconds = Math.Max(_worstSeconds, deltaSeconds);
        _timedFrames++;
        if (_wallSeconds < 2) return;
        var size = _window.FramebufferSize;
        Log.Info($"frames: {_timedFrames / _wallSeconds:F0} fps ({_wallSeconds / _timedFrames * 1000:F1} ms each, worst {_worstSeconds * 1000:F0} ms), CPU {_cpuSeconds / _timedFrames * 1000:F1} ms each, {size.X}x{size.Y}");
        (_cpuSeconds, _wallSeconds, _worstSeconds, _timedFrames) = (0, 0, 0, 0);
    }

    void OnRenderFrame(double deltaSeconds)
    {
        using (Profiler.Scope("ImGui: Update")) _imgui!.Update((float)deltaSeconds);

        _gl!.ClearColor(0.08f, 0.08f, 0.09f, 1f);
        _gl.Clear(ClearBufferMask.ColorBufferBit);

        RunScriptedSteps();
        AudioSystem.Preview?.Update(null, (float)deltaSeconds);
        using (Profiler.Scope("Editor: Draw")) _shell!.Draw();

        using (Profiler.Scope("ImGui: Render")) _imgui!.Render();

        CaptureIfDue();
        if (!_shell.IsSettling || ++_settlingFrames > MaxSettlingFrames) _frame++;
    }

    void RunScriptedSteps()
    {
        var step = (_frame - FirstStepFrame) / FramesBetweenSteps;
        if (_frame < FirstStepFrame || (_frame - FirstStepFrame) % FramesBetweenSteps != 0 || step >= _options.ExecSteps.Count)
            return;

        foreach (var id in _options.ExecSteps[step])
        {
            Log.Info($"--exec {id}");
            _shell!.Enqueue(id);
        }
    }

    void CaptureIfDue()
    {
        if (_options.CapturePath is not { } path) return;
        var captureFrame = FirstStepFrame + _options.ExecSteps.Count * FramesBetweenSteps + FramesBeforeCapture;
        if (_frame != captureFrame) return;

        var size = _window.FramebufferSize;
        FrameCapture.SaveBmp(_gl!, size.X, size.Y, path);
        Log.Info($"Captured {size.X}x{size.Y} frame to {path}");
        _window.Close();
    }

    void OnClosing()
    {
        _shell?.RaiseQuitting();
        AudioSystem.Preview?.Dispose();
        (Geewiz.Audio.Backend as IDisposable)?.Dispose();

        if (_options.SaveWorkspaceOnExit)
        {
            try { _shell?.SaveWorkspace(); }
            catch (Exception e) { Log.Error($"Could not save the workspace: {e.Message}"); }
        }

        // GPU resources must be released here: the GL context is gone once Run() returns.
        _imgui?.Dispose();
        _imgui = null;
        _input?.Dispose();
        _input = null;
    }

    public void Dispose()
    {
        _gl?.Dispose();
        _window.Dispose();
    }
}
