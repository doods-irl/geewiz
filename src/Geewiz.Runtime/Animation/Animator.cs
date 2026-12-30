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

    public static bool IsController(string path) => path == HumanoidMoves.Controller || path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    public static void Clear()
    {
        lock (Files) Files.Clear();
    }

    static AnimatorController? _moves;

    /// <summary>A controller by its file, or the built-in one (<see cref="HumanoidMoves.Controller"/>).</summary>
    public static AnimatorController? Find(string? reference)
    {
        if (reference == HumanoidMoves.Controller) return _moves ??= AnimatorController.Parse(HumanoidMoves.ControllerText, "Moves", reference);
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
/// which scripts drive with parameters (<c>SetFloat("speed", 2)</c>, <c>SetTrigger("jump")</c>). A controller can have layers, each a state machine over the ones before it on
/// some of the bones (reloading while running). A clip made for another character's skeleton is fitted to this one when both are humanoid.
/// </summary>
public sealed class Animator : Component
{
    /// <summary>The state machine file, e.g. "Assets/Animation/Player.animator". Empty: just play <see cref="Clip"/>.</summary>
    public string? Controller { get; set; }

    /// <summary>
    /// Without a controller, the clip to play: its name in the model, "File.glb#Name" for one from another file, just the file for its only one, or a clip made in Geewiz
    /// ("Assets/Animation/Wave.anim"). The built-in person's go on any humanoid: "builtin:Humanoid#Walk".
    /// </summary>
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
    [JsonIgnore, Hide] public string? CurrentState => _base.Playing?.State.Name;

    /// <summary>How far through the current state, as a share of its length (loops count up from 0 again).</summary>
    [JsonIgnore, Hide] public float NormalizedTime => _base.Playing?.Phase ?? 0;

    /// <summary>True while a fade between two states is under way.</summary>
    [JsonIgnore, Hide] public bool IsTransitioning => _base.Next is not null;

    /// <summary>Something is playing (not a finished one-shot, not stopped).</summary>
    [JsonIgnore, Hide] public bool IsPlaying => _base.Current is { } c && (c.State.Loop || c.Phase < 1 || _base.Next is not null);

    /// <summary>The controller's layers over the base one, by name, in the order they are laid on.</summary>
    [JsonIgnore, Hide] public IReadOnlyList<string> LayerNames => [.. _over.Select(m => m.Layer!.Name)];

    /// <summary>The state a layer is in, or null when there's no such layer.</summary>
    public string? StateOf(string layer) => MachineOf(layer)?.Playing?.State.Name;

    /// <summary>How far through its state a layer is, 0 to 1.</summary>
    public float TimeOf(string layer) => MachineOf(layer)?.Playing?.Phase ?? 0;

    /// <summary>How strongly a layer plays (0 to 1).</summary>
    public float GetLayerWeight(string layer) => MachineOf(layer) is { } m ? StrengthOf(m) : 0;

    /// <summary>
    /// Sets how strongly a layer plays, over <paramref name="seconds"/>: 0 leaves the pose beneath as it is, 1 is the whole layer. It takes over from the weight in the controller file.
    /// </summary>
    public void SetLayerWeight(string layer, float weight, float seconds = 0)
    {
        if (!Prepare() || Known(layer) is not { } m) return;
        weight = Math.Clamp(weight, 0, 1);
        m.Weight = seconds > 0 ? StrengthOf(m) : weight;
        (m.WeightTarget, m.WeightSpeed) = (weight, seconds > 0 ? MathF.Abs(weight - m.Weight.Value) / seconds : 0);
    }

    /// <summary>What the Inspector says is wrong, or null.</summary>
    [JsonIgnore, Hide] public string? Problem { get; private set; }

    /// <summary>The model's clips (what <see cref="Clip"/> can be).</summary>
    [JsonIgnore, Hide] public IReadOnlyList<AnimationClip> Clips => Model?.Clips ?? [];

    // ---------------------------------------------------------------- state

    sealed class Playing(AnimatorState state)
    {
        public readonly AnimatorState State = state;
        /// <summary>How far through the state, 0 to 1 (a share of its length, so it stays put when a blend changes how long that is).</summary>
        public float Phase;
        public float PreviousPhase;
        /// <summary>It came round to its start in the last step.</summary>
        public bool Looped;
    }

    /// <summary>One layer running: the state it is in and the one it is fading to.</summary>
    sealed class Machine
    {
        public AnimatorLayer? Layer;
        public Playing? Current, Next;
        public float Fade, FadeLength;
        public Playing? Playing => Next ?? Current;

        /// <summary>The weight a script set, and where it is going (null: what the file says).</summary>
        public float? Weight;
        public float WeightTarget, WeightSpeed;
        public AnimationMask.Bound? Mask;

        public void Start(AnimatorState state, float phase = 0)
        {
            Current = new Playing(state) { Phase = phase, PreviousPhase = phase };
            Next = null;
        }
    }

    readonly Machine _base = new();
    readonly List<Machine> _over = [];
    readonly List<string> _usedTriggers = [];
    LayerMixer? _layerMixer;
    ModelRig? _maskRig;
    object? _maskNames;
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

    /// <summary>
    /// Starts a state (or, without a controller state of that name, a clip of the model) from the beginning, at once. A state is looked for in the base layer, then in the ones over it;
    /// name a <paramref name="layer"/> to say which, or to play a clip in it.
    /// </summary>
    public void Play(string name, float normalizedTime = 0, string? layer = null)
    {
        if (!Prepare() || Find(name, layer) is not var (machine, state)) return;
        _clock = default;
        machine.Start(state, Math.Clamp(normalizedTime, 0, 1));
        BeginOthers(machine);
    }

    /// <summary>Fades to a state (or clip) over <paramref name="seconds"/>, from wherever the current one is. The layer is found as <see cref="Play"/> finds it.</summary>
    public void CrossFade(string name, float seconds = 0.2f, string? layer = null)
    {
        if (!Prepare() || Find(name, layer) is not var (machine, state)) return;
        if (machine.Current is null || seconds <= 0) { Play(name, 0, layer); return; }
        machine.Next = new Playing(state);
        (machine.Fade, machine.FadeLength) = (0, seconds);
        BeginOthers(machine);
    }

    // Played by a script before the first step: the layers it didn't start begin as they would have.
    void BeginOthers(Machine started)
    {
        if (_started) return;
        _started = true;
        if (PlayOnAwake) StartDefault(except: started);
    }

    (Machine Machine, AnimatorState State)? Find(string name, string? layer)
    {
        if (layer is not null)
            return Known(layer) is not { } m ? null : (m.Layer?.State(name) ?? StateOrClip(name)) is { } at ? (m, at) : null;
        if (Loaded is { IsValid: true } && _base.Layer?.State(name) is null)
            foreach (var over in _over)
                if (over.Layer!.State(name) is { } found) return (over, found);
        return StateOrClip(name) is { } state ? (_base, state) : null;
    }

    Machine? MachineOf(string layer) => layer == AnimatorLayer.BaseName ? _base : _over.FirstOrDefault(m => m.Layer!.Name == layer);

    Machine? Known(string layer)
    {
        if (MachineOf(layer) is { } machine) return machine;
        if (_warned.Add("layer:" + layer)) Log.Warning($"The animator on \"{Entity?.Name}\" has no layer called {layer}.");
        return null;
    }

    float StrengthOf(Machine m) => ReferenceEquals(m, _base) ? 1
        : m.Weight ?? (m.Layer!.WeightParameter is { } parameter ? Math.Clamp(GetFloat(parameter), 0, 1) : m.Layer.Weight);

    /// <summary>Stops and goes back to the bind pose.</summary>
    public void Stop()
    {
        foreach (var m in Machines()) (m.Current, m.Next) = (null, null);
        _started = true; // (or it would start by itself again at the next step)
        if (_pose is not null && _skin is not null && _mesh is not null)
        {
            _pose.Reset();
            _skin.Skin(_pose, _mesh);
        }
    }

    // (An array made afresh when the layers change, so a script that changes the controller from an event doesn't upset a step under way.)
    Machine[] Machines() => _all ??= [_base, .. _over];
    Machine[]? _all;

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

    /// <summary>How many of the model's bones a layer moves (0 when there's no such layer or model).</summary>
    public int BonesIn(string layer) => MachineOf(layer)?.Mask?.Count ?? 0;

    /// <summary>The clips that can be tried here: the model's own, then any from other files that the controller (or <see cref="Clip"/>) names.</summary>
    public IReadOnlyList<string> ClipNames()
    {
        var names = Clips.Select(c => c.Name).ToList();
        var named = Loaded is { IsValid: true } controller ? controller.ClipReferences() : string.IsNullOrEmpty(Clip) ? [] : [Clip];
        foreach (var name in named)
            if (Model is not null && Model.Clip(name) is null && FindClip(name) is not null) names.Add(name);
        return names;
    }

    /// <summary>A clip as a state would name it: one of the model's, "File.glb#Name", or a file by itself for its only one.</summary>
    public AnimationClip? ClipNamed(string? reference) => Prepare() ? FindClip(reference) : null;

    /// <summary>Whether a clip moves any of this model's bones.</summary>
    public bool Shares(AnimationClip clip) => _rig is not null && clip.BoundTo(_rig).Any(t => t is not null);

    /// <summary>Whether a clip was made for a different skeleton and is fitted to this model's.</summary>
    public bool IsFitted(AnimationClip clip) => _rig is not null && clip.IsFittedTo(_rig);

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
        return FindClip(clipName) is { } clip && Preview(clip, seconds);
    }

    /// <summary>Poses the model as any clip is at a time, such as one being made.</summary>
    public bool Preview(AnimationClip clip, float seconds)
    {
        if (!Prepare()) return false;
        _previewing = true;
        _mesh ??= _skin!.CreateMesh();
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
                _layerMixer = new LayerMixer(_rig);
                _skin = SkinnedModel.For(Model);
                _clock = default;
            }
        }
        if (Model is null)
        {
            Problem = path is null ? "Animation needs a MeshRenderer showing a model (an FBX or glTF with a skeleton)." : $"The model {path} couldn't be read.";
            return false;
        }
        if (Model.Clips.Count == 0 && string.IsNullOrEmpty(Controller) && Problem is null && !_skin!.HasMorphs) Problem = "The model has no animations.";
        if (_mesh is null && !_previewing)
        {
            // Posed at once: a new mesh is as the file has it, which can be in other units (centimetres) than the skeleton puts it in.
            _pose!.Reset();
            _mesh = _skin!.CreateMesh();
            _skin.Skin(_pose, _mesh);
        }

        // (Looked up each time: a controller file saved while the game runs is taken up as it is.)
        var file = AnimatorControllers.Find(Controller);
        if (Controller != _controllerPath || !ReferenceEquals(file, Loaded) && !(file is { IsValid: false } or null && Loaded is { IsValid: true }))
        {
            var changed = Controller == _controllerPath && _started && Loaded is { IsValid: true };
            _controllerPath = Controller;
            Loaded = file;
            if (Loaded is not null)
            {
                foreach (var p in Loaded.Params)
                    if (!_values.ContainsKey(p.Name)) _values[p.Name] = p.Default;
                foreach (var problem in Loaded.Diagnostics.Where(d => d.IsError)) Log.Error($"{Loaded.Reference}({problem.Line}): {problem.Message}");
            }
            TakeLayers(changed);
        }
        // (Found again for another model, or when someone corrects which of its bones is which.)
        if (_rig is not null && (_maskRig != _rig || !ReferenceEquals(_maskNames, Model.BoneNames)))
        {
            (_maskRig, _maskNames) = (_rig, Model.BoneNames);
            foreach (var over in _over) over.Mask = null;
        }
        if (_rig is not null)
            foreach (var over in _over)
            {
                if (over.Mask is not null) continue;
                over.Mask = over.Layer!.Mask.For(_rig);
                if (over.Mask.Missing.Count > 0 && _warned.Add($"mask:{over.Layer.Name}:{_modelPath}"))
                    Log.Warning($"The animator on \"{Entity?.Name}\": the {over.Layer.Name} layer's mask names {string.Join(" and ", over.Mask.Missing)}, which {Path.GetFileName(_modelPath)} doesn't have.");
            }
        Problem = Controller is { Length: > 0 } && file is null ? $"There's no controller file at {Controller}."
            : file is { IsValid: false } ? $"{file.Name} has mistakes: {file.Diagnostics.First(d => d.IsError)}"
            : _over.FirstOrDefault(m => m.Mask is { Missing.Count: > 0 }) is { } lost ? $"The {lost.Layer!.Name} layer's mask: this model has no {string.Join(" or ", lost.Mask!.Missing)}."
            : Problem is "The model has no animations." ? Problem : null;
        return true;
    }

    /// <summary>Sets up the controller's layers. With <paramref name="keep"/> (the file changed while playing), each layer carries on in the state it was in.</summary>
    void TakeLayers(bool keep)
    {
        var before = keep ? Machines().Where(m => m.Layer is not null).ToDictionary(m => m.Layer!.Name, m => (State: m.Playing?.State.Name, Phase: m.Playing?.Phase ?? 0, m.Weight, m.WeightTarget, m.WeightSpeed)) : [];
        _over.Clear();
        (_base.Current, _base.Next, _base.Layer) = (null, null, Loaded is { IsValid: true } ? Loaded.Layers[0] : null);
        if (Loaded is { IsValid: true }) _over.AddRange(Loaded.Layers.Skip(1).Select(l => new Machine { Layer = l }));
        _all = null;
        _started = keep;
        if (!keep) return;
        foreach (var m in Machines())
        {
            if (m.Layer is null) continue;
            var was = before.GetValueOrDefault(m.Layer.Name);
            (m.Weight, m.WeightTarget, m.WeightSpeed) = (was.Weight, was.WeightTarget, was.WeightSpeed);
            if (was.State is { } name && m.Layer.State(name) is { } same) m.Start(same, was.Phase);
            else if (m.Layer.State(m.Layer.Default!) is { } start) m.Start(start);
        }
    }

    AnimationClip? FindClip(string? reference)
    {
        if (string.IsNullOrEmpty(reference) || Model is null) return null;
        if (ClipFiles.IsClip(reference)) return ClipFiles.Find(reference)?.Clip;
        var hash = reference.IndexOf('#');
        if (hash > 0)
        {
            var other = Models.Load(reference[..hash]);
            return other?.Clip(reference[(hash + 1)..]);
        }
        // A model file by itself: its animation (files that hold just one often don't name it usefully).
        if (Models.IsModel(reference)) return Models.Load(reference)?.Clips.FirstOrDefault();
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
        var springs = Entity?.Get<SpringBones>() is { Enabled: true } swinging ? swinging : null;
        if (_base.Current is null && ik is null && ragdoll is null && springs is null && _over.All(m => m.Current is null)) return;
        float elapsed = Math.Abs(seconds);
        seconds *= Speed;

        // Every layer runs. A trigger is used up once they have all looked at it, so one can start something in two layers at once.
        var busy = false;
        _usedTriggers.Clear();
        foreach (var m in Machines())
        {
            var before = m.Current;
            if (m.Current is not null && m.Next is null && Loaded is { IsValid: true } controller && m.Layer is not null) TryTransition(controller, m);
            if (m.Current is not null) Advance(m.Current, seconds);
            if (m.Current is not null && m.Next is not null)
            {
                Advance(m.Next, seconds);
                m.Fade += seconds;
                if (m.FadeLength <= 0 || m.Fade >= m.FadeLength) (m.Current, m.Next) = (m.Next, null);
            }
            if (m.Weight is { } weight && weight != m.WeightTarget)
            {
                m.Weight = weight < m.WeightTarget ? MathF.Min(weight + m.WeightSpeed * elapsed, m.WeightTarget) : MathF.Max(weight - m.WeightSpeed * elapsed, m.WeightTarget);
                busy = true;
            }
            busy |= m.Current is { State.Loop: false, Phase: >= 1, PreviousPhase: < 1 } || before != m.Current || m.Next != null;
        }
        foreach (var trigger in _usedTriggers) _values[trigger] = false;

        // State, transitions and events always advance. Never decimate gameplay motion or solvers.
        float distance = eye.HasValue && Entity != null ? Vector3.DistanceSquared(eye.Value,Entity.Transform.WorldPosition()) : 0;
        bool force = busy || ApplyRootMotion || ik != null || ragdoll != null || springs != null;
        if (!_clock.Due(elapsed, distance, PoseLodDistance, force, Entity?.Id.GetHashCode() ?? 0)) return;

        // Pose: every playing state's clips, weighted by how far the fade is, then the layers over it.
        var rootDelta = Vector3.Zero;
        _mixer!.Clear();
        var nextWeight = NextWeight(_base);
        if (_base.Current is not null) Mix(_base.Current, 1 - nextWeight, ref rootDelta);
        if (_base.Next is not null) Mix(_base.Next, nextWeight, ref rootDelta);
        _mixer.Resolve(_pose!);
        foreach (var m in _over)
        {
            var strength = StrengthOf(m);
            if (strength <= 0 || m.Current is null || m.Mask is null) continue;
            _layerMixer!.Clear();
            var toNext = NextWeight(m);
            foreach (var (playing, share) in new[] { (m.Current, 1 - toNext), (m.Next, toNext) })
                if (playing is not null)
                    foreach (var (clip, clipWeight) in ClipsOf(playing.State)) _layerMixer.Add(clip, playing.Phase * clip.Duration, share * clipWeight, m.Layer!.Kind);
            _layerMixer.Apply(_pose!, m.Mask, strength, m.Layer!.Kind);
        }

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
        springs?.Apply(_pose!, _rig!, Entity!.Transform.WorldMatrix(), elapsed, springs.SwingDistance > 0 ? eye ?? Camera.MainIn(Entity.Scene!)?.Entity?.Transform.WorldPosition() : null);
        ApplyMorphs();
        _skin!.Skin(_pose!, _mesh!);
    }

    static float NextWeight(Machine m) => m.Next is null ? 0 : Math.Clamp(m.Fade / Math.Max(m.FadeLength, 1e-4f), 0, 1);

    void StartDefault(Machine? except = null)
    {
        if (Loaded is { IsValid: true })
        {
            foreach (var m in Machines())
                if (!ReferenceEquals(m, except) && m.Layer is { Default: { } start } layer && layer.State(start) is { } state) m.Start(state);
            return;
        }
        if (!ReferenceEquals(_base, except) && !string.IsNullOrEmpty(Clip) && StateOrClip(Clip) is { } clipState) _base.Start(clipState);
    }

    void TryTransition(AnimatorController controller, Machine machine)
    {
        var current = machine.Current!;
        var values = ValuesFor(controller);
        foreach (var transition in machine.Layer!.Transitions)
        {
            if (transition.From != "any" && transition.From != current.State.Name) continue;
            if (transition.From == "any" && transition.To == current.State.Name) continue;
            if (transition.ExitTime is { } exit && NormalizedOf(current) < exit && !current.Looped) continue; // (a long frame can step right over the end of a loop)
            try
            {
                if (transition.When is { } when && !when.Test(new HtnScope(values, []))) continue;
            }
            catch (HtnEvalException e)
            {
                if (_warned.Add("when:" + e.Message)) Log.Warning($"The animator on \"{Entity?.Name}\": {e.Message}");
                continue;
            }
            foreach (var trigger in transition.Triggers) _usedTriggers.Add(controller.Params[trigger].Name);
            var target = machine.Layer.State(transition.To)!;
            if (transition.Fade <= 0)
            {
                machine.Start(target);
            }
            else
            {
                machine.Next = new Playing(target);
                (machine.Fade, machine.FadeLength) = (0, transition.Fade);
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

    /// <summary>Per-clip weights of a state: one clip at full weight, or the blend's entries around its parameters' values.</summary>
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
        var entries = state.Blend;
        var weights = state.Mix(GetFloat(state.BlendParameter!), state.SecondParameter is { } second ? GetFloat(second) : 0);
        for (var i = 0; i < weights.Length; i++) if (weights[i] > 0) Add(i, weights[i]);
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
        playing.Looped = wrapped;

        foreach (var e in playing.State.Events) Mark(e.Time, e.Name);
        // Of clips blended together, the one heard is the one seen most.
        if (ClipsOf(playing.State) is { Count: > 0 } clips && clips.MaxBy(c => c.Weight).Clip is { Events.Count: > 0, Duration: > 0 } most)
            foreach (var e in most.Events) Mark(e.Time / most.Duration, e.Name);

        void Mark(float at, string name)
        {
            var fired = wrapped ? at > playing.PreviousPhase || at <= playing.Phase : at > playing.PreviousPhase && at <= playing.Phase;
            if (!fired || Entity is not { } entity) return;
            ScriptRunner.Send(entity, "OnAnimationEvent", name);
            Footsteps.Heard(entity, name);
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
