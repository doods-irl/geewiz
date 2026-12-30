using Geewiz.Core;
using ImGuiNET;
using Silk.NET.Input;
using Geewiz.Vulkan;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace Geewiz.Editor.Host;

/// <summary>
/// Owns the OS window, the Vulkan device and what it presents to the window, input and the ImGui backend, and drives the frame loop.
/// Everything the user sees is drawn by <see cref="EditorShell"/>.
/// </summary>
public sealed class EditorApp : IDisposable
{
    // Dev hooks (--exec / --capture): when scripted steps and the screenshot happen.
    const int FirstStepFrame = 5;
    const int FramesBetweenSteps = 10;
    const int FramesBeforeCapture = 20;
    const long MaxSettlingMs = 60_000;

    readonly EditorOptions _options;
    readonly DevPointer _shellPointer = new();
    readonly IWindow _window;
    IInputContext? _input;
    VkGpu? _gpu;
    VkSceneRenderer? _renderer;
    VkPresenter? _presenter;
    VkInterface? _ui;
    VulkanImGui? _imgui;
    EditorShell? _shell;
    int _frame;          // dev-hook schedule; paused while scripts compile so --exec can use script commands
    long? _settlingSince;

    public EditorApp(EditorOptions options)
    {
        _options = options;

        var windowOptions = WindowOptions.Default with
        {
            Title = "Geewiz",
            Size = new Vector2D<int>(1600, 900),
            VSync = !Benchmarking.Active, // a benchmark is timed without waiting for the screen
            API = GraphicsAPI.DefaultVulkan,
            // Dev/test: GEEWIZ_HIDDEN_WINDOW=1 never shows the window (captures and benchmarks run without taking over the screen).
            IsVisible = !Hidden,
        };

        Game.WindowBackend.Choose(options.WindowBackend);
        _window = Window.Create(windowOptions);
        _window.Load += OnLoad;
        _window.Render += OnRender;
        _window.Closing += OnClosing;
    }

    public void Run() => _window.Run();

    static bool Hidden => Environment.GetEnvironmentVariable("GEEWIZ_HIDDEN_WINDOW") == "1";

    void OnLoad()
    {
        _input = _window.CreateInput();
        StartAudio();
        // A hidden window (captures, benchmarks, tests) is drawn offscreen: it has no surface, so nothing waits on a compositor that never shows it.
        _gpu = VkGpu.TryCreate(out var why, Hidden ? null : SurfaceOf(_window)) ?? throw new InvalidOperationException($"Geewiz needs Vulkan: {why}");
        _renderer = new VkSceneRenderer(_gpu);
        // Each frame's GPU time, for the profiler (and a benchmark's numbers).
        _renderer.GpuTimed = (pass, ms) =>
        {
            Profiler.Counter($"GPU {pass} (ms)", Math.Round(ms, 2));
            if (Benchmarking.Active) Benchmarking.GpuPass(pass, ms);
        };
        var framebuffer = _window.FramebufferSize;
        _presenter = new VkPresenter(_gpu, framebuffer.X, framebuffer.Y, vsync: !Benchmarking.Active, offscreen: Hidden);
        _ui = new VkInterface(_gpu, _presenter.Pass);
        // Shaders compile in the background in the interactive editor (objects appear when theirs are ready, instead of the editor freezing
        // for seconds); a capture, benchmark, scripted run or game draws complete frames. GEEWIZ_BACKGROUND_SHADERS=1 forces it on, to check it.
        VkSceneRenderer.CompileInBackground = Environment.GetEnvironmentVariable("GEEWIZ_BACKGROUND_SHADERS") == "1"
            || !Hidden && !_options.Player && !Benchmarking.Active && _options.ExecSteps.Count == 0 && _options.CapturePath is null;
        _shell = new EditorShell(_window, _input, _options, new Graphics.VulkanGraphics(_gpu, _renderer, _ui)) { Pointer = _shellPointer };
        // A scripted run (--exec) can take over the pointer; otherwise ImGui gets the real input as it is.
        _imgui = new VulkanImGui(_window, _options.ExecSteps.Count > 0 ? new DevInputContext(_input, _shellPointer) : _input, _ui, ConfigureImGui);
        WatchForActivity();

        Log.Info($"Vulkan on {_gpu.DeviceName}{(Hidden ? " (offscreen)" : "")}");
        Log.Info($"Settings directory: {_options.SettingsDirectory}");

        // Scripts stopped at a breakpoint keep the editor alive through this loop.
        ScriptDebugger.MainThreadId = Environment.CurrentManagedThreadId;
        if (!_options.Player) ScriptDebugger.PauseLoop = RunWhilePaused;
        // The same for a terrain's far shadows: worked out in the background, showing a moment after a scene opens instead of holding up its first frame.
        TerrainShadows.Background = VkSceneRenderer.CompileInBackground;
        if (VkSceneRenderer.CompileInBackground) _shell.CompilingShaders = () => _renderer.Compiling;
    }

    bool _justResumed;

    /// <summary>The window's Vulkan surface: the instance extensions it needs, and the surface made on the instance.</summary>
    static unsafe VkWindowSurface SurfaceOf(IWindow window)
    {
        var surface = window.VkSurface ?? throw new InvalidOperationException("Geewiz needs Vulkan: the window has no Vulkan surface.");
        var names = surface.GetRequiredExtensions(out var count);
        var extensions = new List<string>();
        for (var i = 0; i < count; i++) extensions.Add(Silk.NET.Core.Native.SilkMarshal.PtrToString((nint)names[i]) ?? "");
        return new VkWindowSurface(extensions, instance => surface.Create<Silk.NET.Vulkan.AllocationCallbacks>(new Silk.NET.Core.Native.VkHandle(instance), null).Handle);
    }

    /// <summary>
    /// One frame of the window: opens the window's picture, starts the interface's frame, runs <paramref name="body"/> (the editor draws its views and
    /// interface), draws the interface and presents. False when there was nothing to draw on (the window is minimised).
    /// </summary>
    bool Frame(float delta, Action body)
    {
        var framebuffer = _window.FramebufferSize;
        bool opened;
        using (Profiler.Scope("Vulkan: Wait for the window")) opened = _presenter!.Begin(framebuffer.X, framebuffer.Y, new System.Numerics.Vector4(0.08f, 0.08f, 0.09f, 1f));
        if (!opened) return false;
        _ui!.UsePass(_presenter.Pass);   // (made again if the window's format changed)
        _ui!.BeginFrame(_presenter.Slot);
        using (Profiler.Scope("ImGui: Update")) _imgui!.Update(delta);
        body();
        using (Profiler.Scope("ImGui: Render")) _imgui!.Render(_presenter.Commands, _presenter.Width, _presenter.Height);
        _ui.FlushUploads();
        var memory = _gpu!.MemoryStats;
        Profiler.Counter("Vulkan: memory allocations", memory.Allocations);
        Profiler.Counter("Vulkan: memory in use (MB)", Math.Round(memory.UsedBytes / 1048576.0, 1));
        Profiler.Counter("Vulkan: memory in blocks (MB)", Math.Round(memory.BlockBytes / 1048576.0, 1));
        var capture = CaptureDue();
        var pixels = _presenter.End(capture is not null || Pictures.Wanted);
        if (Pictures.Wanted && pixels is not null)
        {
            // The game's part of the window: all of it in a built game, the Game view in the editor.
            var (origin, shown) = Screen.View;
            var dense = new System.Numerics.Vector2(_presenter.Width / (float)Math.Max(1, _window.Size.X), _presenter.Height / (float)Math.Max(1, _window.Size.Y));
            Pictures.Deliver(pixels, _presenter.Width, _presenter.Height, origin * dense, shown * dense);
        }
        if (capture is { } file && pixels is not null) SaveCapture(pixels, file);
        return true;
    }
    /// <summary>
    /// The game stopped at a breakpoint, in the middle of a frame: draws the editor frame after frame (nothing in the game runs)
    /// until the debugger is told to carry on, then opens a fresh frame for the rest of the one that was interrupted.
    /// </summary>
    void RunWhilePaused()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var last = clock.Elapsed;
        while (ScriptDebugger.IsPaused && !_window.IsClosing)
        {
            _window.DoEvents();
            var now = clock.Elapsed;
            var delta = (float)Math.Clamp((now - last).TotalSeconds, 0.001, 0.1);
            last = now;

            _shellPointer.Tick();
            _shell!.ApplyDevInput();
            // The interface's update starts the next frame (and finishes the empty one the game was running in).
            Frame(delta, () =>
            {
                _frame++; // the frame that was interrupted already ran its scripted step
                RunScriptedSteps();
                _shell.DrawPaused();
            });
            Thread.Sleep(6);
        }
        if (_window.IsClosing)
        {
            ScriptDebugger.Continue(); // the window is going away: let the script finish
            return;
        }
        _justResumed = true;
        _imgui!.Update(1f / 60);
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

    // Runs inside VulkanImGui's constructor: after the ImGui context exists, before the first frame.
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

    // ---------------------------------------------------------------- resting when idle

    long _lastActivity = System.Diagnostics.Stopwatch.GetTimestamp();
    long _lastFrameStart;
    bool _focused = true;
    double _frameCost;                  // seconds the last frame took to make, resting left out

    /// <summary>Any key, click, wheel, pointer move, resize, focus change or dropped file counts as someone using the editor.</summary>
    void WatchForActivity()
    {
        void Active() => _lastActivity = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var keyboard in _input!.Keyboards)
        {
            keyboard.KeyDown += (_, _, _) => Active();
            keyboard.KeyUp += (_, _, _) => Active();
            keyboard.KeyChar += (_, _) => Active();
        }
        foreach (var mouse in _input.Mice)
        {
            mouse.MouseMove += (_, _) => Active();
            mouse.MouseDown += (_, _) => Active();
            mouse.MouseUp += (_, _) => Active();
            mouse.Scroll += (_, _) => Active();
        }
        _window.Resize += _ => Active();
        _window.FocusChanged += focused => { _focused = focused; Active(); };
        _window.FileDrop += _ => Active();
    }

    /// <summary>
    /// The time from one frame to the next, in seconds, for an editor nobody is touching. One that isn't the window in use keeps to a quarter of the time a frame of its scene takes, so that a
    /// heavy scene left open behind (another project's, say) doesn't slow the one being worked in; still at least twice a second, so that it can be seen to be alive.
    /// </summary>
    internal static double RestInterval(double fps, bool focused, double frameCost) =>
        focused ? 1 / fps : Math.Max(1 / fps, Math.Min(4 * frameCost, .5));

    /// <summary>
    /// When nobody has touched the editor for a second (and no game is running, no scripts are building), waits so frames come at the idle
    /// rate (Window > Save Power When Idle; 30 a second by default) instead of the screen's. Any input ends the wait at once. Redrawing the
    /// Scene view and every panel 144 times a second for an untouched window only heats the computer.
    /// </summary>
    void RestWhileIdle()
    {
        // (GEEWIZ_IDLE_TEST=1 lets a hidden window rest too, to check this.)
        if (Hidden && Environment.GetEnvironmentVariable("GEEWIZ_IDLE_TEST") != "1" || Benchmarking.Active || _options.Player || _options.ExecSteps.Count > 0 || _options.CapturePath is not null || _shell is not { MayIdle: true }) return;
        var fps = _shell.IdleFramesPerSecond;
        if (fps <= 0) return;
        static TimeSpan clock(long since) => System.Diagnostics.Stopwatch.GetElapsedTime(since);
        if (clock(_lastActivity).TotalSeconds < 1) return;
        var interval = TimeSpan.FromSeconds(RestInterval(fps, _focused, _frameCost));
        while (!_window.IsClosing && clock(_lastFrameStart) < interval)
        {
            var left = interval - clock(_lastFrameStart);
            Thread.Sleep(Math.Clamp((int)left.TotalMilliseconds, 1, 8));
            _window.DoEvents();                                 // so input can wake it
            if (clock(_lastActivity).TotalSeconds < 1) break;
        }
    }

    void OnRender(double deltaSeconds)
    {
        RestWhileIdle();
        if (_imgui is null) return;                             // closed while resting: everything a frame needs has gone
        _lastFrameStart = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_justResumed) { deltaSeconds = 1.0 / 60; _justResumed = false; } // the time spent stopped isn't game time
        var cpuStart = System.Diagnostics.Stopwatch.GetTimestamp();
        var wall = deltaSeconds;
        if (Benchmarking.Active) deltaSeconds = Benchmarking.Step; // the same game time every frame, however fast they come, so every run sees the same thing
        Profiler.BeginFrame(wall);
        try { OnRenderFrame(deltaSeconds); }
        finally { Profiler.EndFrame(); }
        if (Benchmarking.Active) FinishBenchmarkFrame(wall, System.Diagnostics.Stopwatch.GetElapsedTime(cpuStart).TotalMilliseconds);
        _frameCost = System.Diagnostics.Stopwatch.GetElapsedTime(cpuStart).TotalSeconds;
        if (!LogFrameTimes) return;
        _cpuSeconds += _frameCost;
        _wallSeconds += deltaSeconds;
        _worstSeconds = Math.Max(_worstSeconds, deltaSeconds);
        _timedFrames++;
        if (_wallSeconds < 2) return;
        var size = _window.FramebufferSize;
        Log.Info($"frames: {_timedFrames / _wallSeconds:F0} fps ({_wallSeconds / _timedFrames * 1000:F1} ms each, worst {_worstSeconds * 1000:F0} ms), CPU {_cpuSeconds / _timedFrames * 1000:F1} ms each, {size.X}x{size.Y}");
        (_cpuSeconds, _wallSeconds, _worstSeconds, _timedFrames) = (0, 0, 0, 0);
    }

    bool _benchmarkDone;

    void FinishBenchmarkFrame(double wallSeconds, double cpuMs)
    {
        if (Benchmarking.Frame == 0)
            Benchmarking.Describe(Environment.GetEnvironmentVariable("GEEWIZ_START_SCENE") is { Length: > 0 } scene ? Path.GetFileNameWithoutExtension(scene) : "scene",
                _gpu?.DeviceName ?? "");
        Benchmarking.EndFrame(wallSeconds * 1000, cpuMs);
        if (!Benchmarking.Finished || _benchmarkDone) return;
        _benchmarkDone = true;
        var line = Benchmarking.Write();
        Log.Info("Benchmark: " + line);
        Console.WriteLine("BENCHMARK " + line);
        _window.Close();
    }

    void OnRenderFrame(double deltaSeconds)
    {
        _shellPointer.Tick();
        MainThread.Pump(); // finishes background jobs started by editor tools
        _shell!.ApplyDevInput();
        Frame((float)deltaSeconds, () =>
        {
            RunScriptedSteps();
            AudioSystem.Preview?.Update(null, (float)deltaSeconds);
            using (Profiler.Scope("Editor: Draw")) _shell!.Draw();
        });
        if (_shell.CloseRequested) _window.Close(); // Exit, Cmd+Q or a reload: now that the frame is done
        // A hidden Vulkan window can draw thousands of empty frames per second
        // during script compilation. Only count game frames once the player starts.
        if (!_shell.IsSettling)
        {
            _settlingSince = null;
            _frame++;
        }
        else
        {
            var now = Environment.TickCount64;
            _settlingSince ??= now;
            if (now - _settlingSince.Value < MaxSettlingMs) return;
            if (_options.CapturePath != null && _shell.WaitingForPlayer)
                throw new TimeoutException("Player did not start within 60 seconds. No frame was captured.");
            _frame++;
        }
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

    int _captureFrame, _captureFrames;

    /// <summary>Where this frame is to be saved (--capture), or null.</summary>
    string? CaptureDue()
    {
        if (_options.CapturePath is not { } path) return null;
        // Let the moving-camera benchmark finish its 60 warmup and 180 measured frames, plus queued GPU queries.
        var benchmark = _options.Player && Enum.TryParse<Antialiasing>(Environment.GetEnvironmentVariable("GEEWIZ_CAMERA_BENCHMARK"), true, out var mode) && Enum.IsDefined(mode);
        var captureFrame = FirstStepFrame + _options.ExecSteps.Count * FramesBetweenSteps + (benchmark ? 265 : FramesBeforeCapture);
        // GEEWIZ_CAPTURE_FRAMES=n: that many frames one after another (path_0.bmp, path_1.bmp, ...), to compare one frame with the next (flicker, shimmer).
        var frames = int.TryParse(Environment.GetEnvironmentVariable("GEEWIZ_CAPTURE_FRAMES"), out var n) && n > 1 ? Math.Min(n, 32) : 1;
        if (_frame < captureFrame || _frame >= captureFrame + frames) return null;
        (_captureFrame, _captureFrames) = (captureFrame, frames);
        return frames == 1 ? path : Path.Combine(Path.GetDirectoryName(path) ?? "", $"{Path.GetFileNameWithoutExtension(path)}_{_frame - captureFrame}{Path.GetExtension(path)}");
    }

    void SaveCapture(byte[] pixels, string file)
    {
        var (captureFrame, frames) = (_captureFrame, _captureFrames);
        var size = new Vector2D<int>(_presenter!.Width, _presenter.Height);
        FrameCapture.SaveBmp(pixels, size.X, size.Y, file);
        // GEEWIZ_PROFILE_SAVE=path: the profiler's frames so far, saved with the capture (to see where the processor's time went on an unattended run).
        if (Environment.GetEnvironmentVariable("GEEWIZ_PROFILE_SAVE") is { Length: > 0 } profile && _frame == captureFrame + frames - 1) Profiler.Save(profile);
        Log.Info($"Captured {size.X}x{size.Y} frame to {file}");
        if (_frame == captureFrame + frames - 1) _window.Close();
    }

    void OnClosing()
    {
        _shell?.RaiseQuitting();
        Platform.Use(null);   // a store's backend shuts down (Steam stores what's pending)
        AudioSystem.Preview?.Dispose();
        (Geewiz.Audio.Backend as IDisposable)?.Dispose();

        if (_options.SaveWorkspaceOnExit)
        {
            try { _shell?.SaveWorkspace(); }
            catch (Exception e) { Log.Error($"Could not save the workspace: {e.Message}"); }
        }

        _gpu?.WaitIdle();
        _imgui?.Dispose();
        _imgui = null;
        _input?.Dispose();
        _input = null;
    }

    public void Dispose()
    {
        _gpu?.WaitIdle();
        _ui?.Dispose();
        _presenter?.Dispose();
        _renderer?.Dispose();
        _gpu?.Dispose();
        _window.Dispose();
    }
}
