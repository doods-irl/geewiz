using System.Numerics;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>Finds controller files in the open project, re-reading them when they change (checked at most twice a second).</summary>
public static class AnimatorControllers
{
    public const string Extension = ".animator";

    /// <summary>The open project's folder, for resolving controller paths. Set by the editor.</summary>
    public static string? ProjectRoot { get; set; }

    sealed record Cached(AnimatorController Controller, DateTime WrittenUtc, long CheckedAt);

    static readonly Dictionary<string, Cached> Files = new(StringComparer.Ordinal);

    public static bool IsController(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    public static void Clear()
    {
        lock (Files) Files.Clear();
    }

    public static AnimatorController? Find(string? reference)
    {
        if (string.IsNullOrEmpty(reference) || ProjectRoot is not { } root || !IsController(reference)) return null;
        var path = Path.Combine(root, reference.Replace('/', Path.DirectorySeparatorChar));
        var now = Environment.TickCount64;
        lock (Files)
        {
            if (Files.TryGetValue(reference, out var cached) && now - cached.CheckedAt < 500) return cached.Controller;
            if (!File.Exists(path))
            {
                Files.Remove(reference);
                return null;
            }
            var written = File.GetLastWriteTimeUtc(path);
            if (cached is not null && cached.WrittenUtc == written)
            {
                Files[reference] = cached with { CheckedAt = now };
                return cached.Controller;
            }
            AnimatorController controller;
            try { controller = AnimatorController.Parse(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path), reference); }
            catch (IOException e)
            {
                controller = AnimatorController.Parse("", Path.GetFileNameWithoutExtension(path), reference);
                controller.Diagnostics.Add(new AnimatorDiagnostic(1, e.Message));
            }
            Files[reference] = new Cached(controller, written, now);
            return controller;
        }
    }

    /// <summary>Every controller file under Assets/.</summary>
    public static IReadOnlyList<string> Available() =>
        ProjectRoot is { } root && Directory.Exists(Path.Combine(root, "Assets"))
            ? [.. Directory.EnumerateFiles(Path.Combine(root, "Assets"), "*" + Extension, SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase)]
            : [];
}

/// <summary>
/// Plays a model's animations on the object (put it beside a MeshRenderer showing a rigged model). Either name a <see cref="Clip"/> to loop, or give it
/// a <see cref="Controller"/>: a <c>.animator</c> file of states (a clip, or a blend of clips chosen by a number) and the transitions between them,
/// which scripts drive with parameters (<c>SetFloat("speed", 2)</c>, <c>SetTrigger("jump")</c>). Poses are blended where states change, and bones are
/// moved on the CPU, so shadows, outlines and clicking all follow the animation.
/// </summary>
public sealed class Animator : Component
{
    /// <summary>The state machine file, e.g. "Assets/Animation/Player.animator". Empty: just play <see cref="Clip"/>.</summary>
    public string? Controller { get; set; }

    /// <summary>Without a controller, the clip to play: its name in the model, or "File.glb#Name" for one from another file.</summary>
    public string? Clip { get; set; }

    /// <summary>Without a controller, whether the clip repeats.</summary>
    public bool Loop { get; set; } = true;

    /// <summary>A multiplier on every animation's speed (1: as recorded).</summary>
    public float Speed { get; set; } = 1;

    /// <summary>Start playing when the game starts. Off: stays in the bind pose until a script calls Play.</summary>
    public bool PlayOnAwake { get; set; } = true;

    /// <summary>Move the object by the motion of the skeleton's root bone (a walk cycle that travels), instead of the animation staying in place.</summary>
    public bool ApplyRootMotion { get; set; }

    /// <summary>Distance in metres beyond which pose sampling slows. Zero keeps full rate.</summary>
    public float PoseLodDistance { get; set; }
    PoseClock _clock;

    // ---------------------------------------------------------------- what scripts and the Inspector can see

    /// <summary>The model being animated (the one the object's MeshRenderer shows), or null.</summary>
    [JsonIgnore, Hide] public Model? Model { get; private set; }

    [JsonIgnore, Hide] public AnimatorController? Loaded { get; private set; }

    /// <summary>The skeleton as last posed (after inverse kinematics), in the model's space: null before the first step.</summary>
    [JsonIgnore, Hide] public ModelPose? Pose => _pose;

    /// <summary>The state playing now (the one being faded to, when changing), or null.</summary>
    [JsonIgnore, Hide] public string? CurrentState => (_next ?? _current)?.State.Name;

    /// <summary>How far through the current state, as a share of its length (loops count up from 0 again).</summary>
    [JsonIgnore, Hide] public float NormalizedTime => (_next ?? _current)?.Phase ?? 0;

    /// <summary>True while a fade between two states is under way.</summary>
    [JsonIgnore, Hide] public bool IsTransitioning => _next is not null;

    /// <summary>Something is playing (not a finished one-shot, not stopped).</summary>
    [JsonIgnore, Hide] public bool IsPlaying => _current is { } c && (c.State.Loop || c.Phase < 1 || _next is not null);

    /// <summary>What the Inspector says is wrong, or null.</summary>
    [JsonIgnore, Hide] public string? Problem { get; private set; }

    /// <summary>The model's clips (what <see cref="Clip"/> can be).</summary>
    public IReadOnlyList<AnimationClip> Clips => Model?.Clips ?? [];

    // ---------------------------------------------------------------- state

    sealed class Playing(AnimatorState state)
    {
        public readonly AnimatorState State = state;
        /// <summary>How far through the state, 0 to 1 (a share of its length, so it stays put when a blend changes how long that is).</summary>
        public float Phase;
        public float PreviousPhase;
    }

    Playing? _current, _next;
    float _fade, _fadeLength;
    ModelRig? _rig;
    ModelPose? _pose;
    PoseMixer? _mixer;
    SkinnedModel? _skin;
    Mesh? _mesh;
    string? _modelPath, _controllerPath;
    readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);
    readonly HashSet<string> _warned = [];
    bool _started, _previewing;

    /// <summary>The mesh to draw while animated (the renderer asks for it); null when it isn't posed.</summary>
    internal Mesh? MeshFor(Model model) => ReferenceEquals(model, Model) ? _mesh : null;

    // ---------------------------------------------------------------- script API

    /// <summary>Starts a state (or, without a controller state of that name, a clip of the model) from the beginning, at once.</summary>
    public void Play(string name, float normalizedTime = 0)
    {
        if (!Prepare()) return;
        var state = StateOrClip(name);
        if (state is null) return;
        _clock = default;
        _current = new Playing(state) { Phase = Math.Clamp(normalizedTime, 0, 1) };
        _current.PreviousPhase = _current.Phase;
        _next = null;
        _started = true;
    }

    /// <summary>Fades to a state (or clip) over <paramref name="seconds"/>, from wherever the current one is.</summary>
    public void CrossFade(string name, float seconds = 0.2f)
    {
        if (!Prepare()) return;
        if (_current is null || seconds <= 0) { Play(name); return; }
        var state = StateOrClip(name);
        if (state is null) return;
        _next = new Playing(state);
        (_fade, _fadeLength) = (0, seconds);
    }

    /// <summary>Stops and goes back to the bind pose.</summary>
    public void Stop()
    {
        (_current, _next) = (null, null);
        _started = false;
        if (_pose is not null && _skin is not null && _mesh is not null)
        {
            _pose.Reset();
            _skin.Skin(_pose, _mesh);
        }
    }

    readonly Dictionary<string, float> _morphs = new(StringComparer.Ordinal);

    /// <summary>
    /// Sets a morph target (blend shape) by name, 0..1, over whatever the animation does with it: a blink, a smile, a mouth shape for speech. <c>ClearMorph</c> gives it back to the
    /// animation.
    /// </summary>
    public void SetMorph(string name, float weight)
    {
        _morphs[name] = weight;
        Reshape();
    }

    public void ClearMorph(string name)
    {
        _morphs.Remove(name);
        if (_rig?.MorphOf(name) is (>= 0 and var part, var index) && _pose is not null) _pose.Morph[part][index] = _rig.BindMorph[part][index]; // until the animation sets it again
        Reshape();
    }

    /// <summary>A morph target's weight in the current pose (0 when the model has none of that name).</summary>
    public float GetMorph(string name) => _rig is { } rig && _pose is { } pose && rig.MorphOf(name) is (>= 0 and var part, var index) ? pose.Morph[part][index] : _morphs.GetValueOrDefault(name);

    /// <summary>The model's morph targets, by name.</summary>
    [JsonIgnore, Hide] public IEnumerable<string> MorphNames => _rig?.MorphNames ?? [];

    /// <summary>The weights scripts set, laid over the pose.</summary>
    void ApplyMorphs()
    {
        if (_rig is null || _pose is null) return;
        foreach (var (name, weight) in _morphs)
            if (_rig.MorphOf(name) is (>= 0 and var part, var index)) _pose.Morph[part][index] = weight;
    }

    /// <summary>Shows a morph set while the animation isn't running (a still model, or the editor).</summary>
    void Reshape()
    {
        if (_pose is not null && _skin is not null && _mesh is not null) { ApplyMorphs(); _skin.Skin(_pose, _mesh); }
    }

    public void SetFloat(string name, float value) => Set(name, (double)value);
    public void SetInteger(string name, int value) => Set(name, (double)value);
    public void SetBool(string name, bool value) => Set(name, value);
    public void SetTrigger(string name) => Set(name, true);
    public void ResetTrigger(string name) => Set(name, false);
    public float GetFloat(string name) => _values.GetValueOrDefault(name) is double d ? (float)d : 0;
    public int GetInteger(string name) => (int)MathF.Round(GetFloat(name));
    public bool GetBool(string name) => _values.GetValueOrDefault(name) is true;

    void Set(string name, object value)
    {
        _values[name] = value;
        if (Loaded is { } controller && controller.ParamIndex(name) < 0 && _warned.Add("param:" + name))
            Log.Warning($"The animator on \"{Entity?.Name}\" has no parameter called {name} (in {controller.Name}).");
    }

    /// <summary>Looks at the model and controller now and says what's wrong with them (null when it can play): for the Inspector, which can't wait for the game to start.</summary>
    public string? Check()
    {
        Prepare();
        return Problem;
    }

    // ---------------------------------------------------------------- previewing in the editor

    /// <summary>Poses the model as a clip is at a time, without playing (the Inspector's scrubber). <see cref="StopPreview"/> puts it back.</summary>
    public bool Preview(string clipName, float seconds)
    {
        if (!Prepare()) return false;
        var clip = FindClip(clipName);
        if (clip is null) return false;
        _previewing = true;
        _mixer!.Clear();
        _mixer.Add(clip, Math.Clamp(seconds, 0, clip.Duration), 1);
        _mixer.Resolve(_pose!);
        _skin!.Skin(_pose!, _mesh!);
        return true;
    }

    public void StopPreview()
    {
        if (!_previewing) return;
        _previewing = false;
        _mesh = null;
    }

    /// <summary>The bones as lines in the world, for drawing the skeleton: each joint to its parent.</summary>
    public IEnumerable<(Vector3 From, Vector3 To)> BoneLines()
    {
        if (Entity is null || !Prepare()) yield break;
        var world = _pose!.World();
        var toWorld = Entity.Transform.WorldMatrix();
        var joints = Model!.Skins.SelectMany(s => s.Joints).ToHashSet();
        foreach (var joint in joints)
        {
            var parent = _rig!.Parent[joint];
            if (parent < 0 || !joints.Contains(parent)) continue;
            yield return (Vector3.Transform(world[parent].Translation, toWorld), Vector3.Transform(world[joint].Translation, toWorld));
        }
    }

    // ---------------------------------------------------------------- loading what it needs

    /// <summary>Finds the model and controller it plays (again when they change). False when there's no rigged or animated model to play on.</summary>
    bool Prepare()
    {
        var path = Entity?.Get<MeshRenderer>() is { } renderer && !string.IsNullOrEmpty(renderer.Model) ? renderer.Model : null;
        if (path != _modelPath || Model is null && path is not null)
        {
            _modelPath = path;
            Model = path is null ? null : Models.Load(path);
            _rig = null;
            _mesh = null;
            if (Model is not null)
            {
                _rig = ModelRig.Of(Model);
                _pose = new ModelPose(_rig);
                _mixer = new PoseMixer(_rig);
                _skin = SkinnedModel.For(Model);
                _clock = default;
                _mesh = _skin.CreateMesh();
            }
        }
        if (Model is null)
        {
            Problem = path is null ? "Animation needs a MeshRenderer showing a model (an FBX or glTF with a skeleton)." : $"The model {path} couldn't be read.";
            return false;
        }
        if (Model.Clips.Count == 0 && string.IsNullOrEmpty(Controller) && Problem is null && !_skin!.HasMorphs) Problem = "The model has no animations.";
        if (_mesh is null && !_previewing) _mesh = _skin!.CreateMesh();

        if (Controller != _controllerPath || Loaded is null && Controller is not null)
        {
            _controllerPath = Controller;
            Loaded = AnimatorControllers.Find(Controller);
            _current = _next = null;
            _started = false;
            if (Loaded is not null)
            {
                foreach (var p in Loaded.Params)
                    if (!_values.ContainsKey(p.Name)) _values[p.Name] = p.Default;
                foreach (var problem in Loaded.Diagnostics.Where(d => d.IsError)) Log.Error($"{Loaded.Reference}({problem.Line}): {problem.Message}");
            }
        }
        Problem = Controller is { Length: > 0 } && Loaded is null ? $"There's no controller file at {Controller}."
            : Loaded is { IsValid: false } ? $"{Loaded.Name} has mistakes: {Loaded.Diagnostics.First(d => d.IsError)}" : Problem is "The model has no animations." ? Problem : null;
        return true;
    }

    AnimationClip? FindClip(string? reference)
    {
        if (string.IsNullOrEmpty(reference) || Model is null) return null;
        var hash = reference.IndexOf('#');
        if (hash > 0)
        {
            var other = Models.Load(reference[..hash]);
            return other?.Clip(reference[(hash + 1)..]);
        }
        return Model.Clip(reference);
    }

    AnimatorState? StateOrClip(string name)
    {
        if (Loaded is { IsValid: true } controller && controller.State(name) is { } state) return state;
        if (FindClip(name) is null)
        {
            if (_warned.Add("play:" + name)) Log.Warning($"The animator on \"{Entity?.Name}\" has no state or clip called {name}.");
            return null;
        }
        return new AnimatorState { Name = name, Clip = name, Loop = Loop };
    }

    // ---------------------------------------------------------------- running

    /// <summary>Every animator in the scene takes a step (after scripts have set their parameters).</summary>
    internal static void UpdateAll(Scene scene, float seconds)
    {
        Vector3? eye = null;
        bool looked = false;
        Vector3? Eye()
        {
            if (!looked) eye = Camera.MainIn(scene)?.Entity?.Transform.WorldPosition();
            looked = true;
            return eye;
        }
        foreach (var entity in scene.All().ToList())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var component in entity.Components)
                if (component is AnimatedCrowd { Enabled:true } crowd)
                    crowd.Advance(seconds, crowd.PoseLodDistance > 0 ? Eye() : null);
            foreach (var animator in entity.Components.OfType<Animator>().Where(a => a.Enabled).ToList())
            {
                try { animator.Tick(seconds, animator.PoseLodDistance > 0 ? Eye() : null); }
                catch (Exception e) when (animator._warned.Add("tick:" + e.Message))
                {
                    Log.Error($"The animator on \"{entity.Name}\" threw (shown once): {e}");
                }
            }
        }
    }

    void Tick(float seconds, Vector3? eye)
    {
        if (!Prepare()) return;
        _previewing = false;
        if (!_started)
        {
            _started = true;
            if (PlayOnAwake) StartDefault();
        }
        var ik = Entity?.Get<IKRig>() is { Enabled: true } rig ? rig : null;
        var ragdollAny = Entity?.Get<Ragdoll>();
        var ragdoll = ragdollAny is { Enabled: true } ? ragdollAny : null;
        if (ragdollAny is not null && ragdoll is null) ragdollAny.Release();
        if (_current is null && ik is null && ragdoll is null) return;
        float elapsed = Math.Abs(seconds);
        var before = _current;
        seconds *= Speed;

        // Transitions: from the state playing, or from any; the first whose condition holds (and that has played long enough).
        if (_current is not null && _next is null && Loaded is { IsValid: true } controller) TryTransition(controller);

        var rootDelta = Vector3.Zero;
        if (_current is not null) Advance(_current, seconds);
        if (_current is not null && _next is not null)
        {
            Advance(_next, seconds);
            _fade += seconds;
            if (_fadeLength <= 0 || _fade >= _fadeLength)
            {
                _current = _next;
                _next = null;
            }
        }

        // State, transitions and events always advance. Never decimate gameplay motion or solvers.
        float distance = eye.HasValue && Entity != null ? Vector3.DistanceSquared(eye.Value,Entity.Transform.WorldPosition()) : 0;
        bool finished = _current is { State.Loop: false, Phase: >= 1, PreviousPhase: < 1 };
        bool force = finished || before != _current || _next != null || ApplyRootMotion || ik != null || ragdoll != null;
        if (!_clock.Due(elapsed, distance, PoseLodDistance, force, Entity?.Id.GetHashCode() ?? 0)) return;

        // Pose: every playing state's clips, weighted by how far the fade is.
        _mixer!.Clear();
        var nextWeight = _next is null ? 0 : Math.Clamp(_fade / Math.Max(_fadeLength, 1e-4f), 0, 1);
        if (_current is not null) Mix(_current, 1 - nextWeight, ref rootDelta);
        if (_next is not null) Mix(_next, nextWeight, ref rootDelta);
        _mixer.Resolve(_pose!);

        if (ApplyRootMotion && _rig!.Root >= 0 && Entity is { } entity)
        {
            var root = _rig.Root;
            // The root stays where it was bound (sideways and forwards); the object moves by what the clips did instead.
            _pose!.Position[root] = new Vector3(_rig.BindPosition[root].X, _pose.Position[root].Y, _rig.BindPosition[root].Z);
            if (rootDelta.LengthSquared() > 0)
            {
                var transform = entity.Transform;
                var scale = transform.Scale;
                var move = Vector3.Transform(new Vector3(rootDelta.X * scale.X, 0, rootDelta.Z * scale.Z), transform.WorldRotation());
                transform.SetWorldPosition(transform.WorldPosition() + move);
            }
        }
        ik?.Apply(_pose!, _rig!, Entity!.Transform.WorldMatrix(), seconds / Math.Max(Speed, 1e-4f));      // (real time: the rig's easing is not sped up or slowed down with the animation)
        ragdoll?.Apply(_pose!, _rig!, Entity!.Transform.WorldMatrix(), seconds / Math.Max(Speed, 1e-4f));
        ApplyMorphs();
        _skin!.Skin(_pose!, _mesh!);
    }

    void StartDefault()
    {
        if (Loaded is { IsValid: true } controller)
        {
            if (controller.Default is { } start && controller.State(start) is { } state) _current = new Playing(state);
            return;
        }
        if (!string.IsNullOrEmpty(Clip) && StateOrClip(Clip) is { } clipState) _current = new Playing(clipState);
    }

    void TryTransition(AnimatorController controller)
    {
        var current = _current!;
        var values = ValuesFor(controller);
        foreach (var transition in controller.Transitions)
        {
            if (transition.From != "any" && transition.From != current.State.Name) continue;
            if (transition.From == "any" && transition.To == current.State.Name) continue;
            if (transition.ExitTime is { } exit && NormalizedOf(current) < exit) continue;
            try
            {
                if (transition.When is { } when && !when.Test(new HtnScope(values, []))) continue;
            }
            catch (HtnEvalException e)
            {
                if (_warned.Add("when:" + e.Message)) Log.Warning($"The animator on \"{Entity?.Name}\": {e.Message}");
                continue;
            }
            foreach (var trigger in transition.Triggers) _values[controller.Params[trigger].Name] = false; // used up
            var target = controller.State(transition.To)!;
            if (transition.Fade <= 0)
            {
                _current = new Playing(target);
            }
            else
            {
                _next = new Playing(target);
                (_fade, _fadeLength) = (0, transition.Fade);
            }
            return;
        }
    }

    object[] ValuesFor(AnimatorController controller)
    {
        var values = new object[controller.Params.Count];
        for (var i = 0; i < values.Length; i++) values[i] = _values.GetValueOrDefault(controller.Params[i].Name) ?? controller.Params[i].Default;
        return values;
    }

    /// <summary>Per-clip weights of a state: one clip at full weight, or the neighbours of the blend parameter's value.</summary>
    List<(AnimationClip Clip, float Weight)> ClipsOf(AnimatorState state)
    {
        var list = new List<(AnimationClip, float)>();
        if (state.Clip is { } name)
        {
            if (FindClip(name) is { } clip) list.Add((clip, 1));
            else if (_warned.Add("clip:" + name)) Log.Warning($"The animator on \"{Entity?.Name}\" can't find the clip {name} for state {state.Name}.");
            return list;
        }
        if (state.Blend.Count == 0) return list;
        var value = GetFloat(state.BlendParameter!);
        var entries = state.Blend;
        if (value <= entries[0].Threshold) Add(0, 1);
        else if (value >= entries[^1].Threshold) Add(entries.Count - 1, 1);
        else
            for (var i = 0; i + 1 < entries.Count; i++)
                if (value <= entries[i + 1].Threshold)
                {
                    var t = (value - entries[i].Threshold) / MathF.Max(entries[i + 1].Threshold - entries[i].Threshold, 1e-6f);
                    Add(i, 1 - t);
                    Add(i + 1, t);
                    break;
                }
        return list;

        void Add(int index, float weight)
        {
            if (FindClip(entries[index].Clip) is { } clip) list.Add((clip, weight));
            else if (_warned.Add("clip:" + entries[index].Clip)) Log.Warning($"The animator on \"{Entity?.Name}\" can't find the clip {entries[index].Clip} for state {state.Name}.");
        }
    }

    float Duration(Playing playing)
    {
        var clips = ClipsOf(playing.State);
        var weighted = clips.Sum(c => c.Weight);
        return weighted > 0 ? clips.Sum(c => c.Clip.Duration * c.Weight) / weighted : 1;
    }

    static float NormalizedOf(Playing playing) => playing.Phase;

    void Advance(Playing playing, float seconds)
    {
        var duration = Math.Max(Duration(playing), 1e-4f);
        playing.PreviousPhase = playing.Phase;
        playing.Phase += seconds * playing.State.Speed / duration;
        var wrapped = false;
        if (playing.State.Loop)
        {
            if (playing.Phase >= 1) { playing.Phase %= 1; wrapped = true; }
        }
        else playing.Phase = Math.Min(playing.Phase, 1);

        foreach (var e in playing.State.Events)
        {
            var at = e.Time;
            var fired = wrapped ? at > playing.PreviousPhase || at <= playing.Phase : at > playing.PreviousPhase && at <= playing.Phase;
            if (fired && Entity is { } entity) ScriptRunner.Send(entity, "OnAnimationEvent", e.Name);
        }
    }

    void Mix(Playing playing, float weight, ref Vector3 rootDelta)
    {
        if (weight <= 0) return;
        var now = playing.Phase;
        var before = playing.PreviousPhase;
        foreach (var (clip, clipWeight) in ClipsOf(playing.State))
        {
            var w = weight * clipWeight;
            var time = now * clip.Duration;
            _mixer!.Add(clip, time, w);
            if (ApplyRootMotion && _rig!.Root >= 0 && clip.BoundTo(_rig)[_rig.Root] is { HasPosition: true } track)
            {
                var from = before * clip.Duration;
                var d = now >= before
                    ? track.PositionAt(time) - track.PositionAt(from)
                    : track.PositionAt(clip.Duration) - track.PositionAt(from) + track.PositionAt(time) - track.PositionAt(0); // looped round
                rootDelta += d * w;
            }
        }
    }
}
