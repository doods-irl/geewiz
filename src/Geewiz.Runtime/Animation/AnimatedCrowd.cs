using System.Numerics;
using System.Text.Json.Serialization;

namespace Geewiz;

/// <summary>Script-populated background actors. One deformed vertex buffer per phase, shared
/// by all its instances in both lit and shadow passes. Use Animator for gameplay actors.</summary>
public sealed class AnimatedCrowd : Component, IInstanceLayers
{
    public float PoseLodDistance { get; set; } = 25;
    /// <summary>Distance in metres to half detail. Quarter detail starts twice as far away.</summary>
    public float GeometryLodDistance { get; set; }
    /// <summary>Full width of the Character shader crossfade as a fraction of switch distance.</summary>
    public float GeometryFade { get; set; } = .16f;
    /// <summary>Assigned before Configure. Reapply transforms after editing the terrain.</summary>
    [JsonIgnore, Hide] public Terrain? Ground { get; set; }
    /// <summary>Apply leg IK only to phases with one member. Shared poses
    /// cannot represent independent knee and ankle adjustments.</summary>
    public bool FootIK { get; set; }
    /// <summary>Number of ankle probes that hit terrain at the last sampled pose.</summary>
    [JsonIgnore, Hide] public int PlantedFeet => _batches.Sum(b=>b.Ik?.Feet.Count(f=>f.Found)??0);
    public bool ReducedShadows { get; set; }
    /// <summary>Blend cached distant poses every frame. Costs an extra skin dispatch on held frames.</summary>
    public bool InterpolatePoses { get; set; }
    public float SpeedVariation { get; set; }
    /// <summary>Fractional height variation applied on Configure or SetTransforms.</summary>
    public float HeightVariation { get; set; }
    public int VariationSeed { get; set; }
    public List<ShaderLayer> Variants { get; set; } = [];
    public float Speed { get; set; } = 1;
    public float DrawDistance { get; set; } = 250;
    public bool CastShadows { get; set; } = true;
    public ShaderLayer Material { get; set; } = new();
    [JsonIgnore, Hide] public int SamplesLast { get; private set; }

    sealed class Batch(Mesh mesh, float phase)
    {
        public readonly Mesh Mesh = mesh;
        public readonly float Phase = phase;
        public readonly InstanceField Field = new();
        public readonly List<Matrix4x4> Worlds = [];
        public Mesh? Middle, Far;
        public float Distance;
        public PoseClock Clock;
        public IKRig? Ik;
        public ModelPose? From, To;
        public long Tick;
        public int Rate;
        public BoundingBox? Envelope;
    }

    // Stable member identities survive spatial sorting, camera culling and LOD changes.
    readonly Dictionary<Matrix4x4,object> _identity = [];
    readonly List<object> _keys = [];
    public object? MotionKey(Matrix4x4 world) => _identity.GetValueOrDefault(world);

    float Variation(int index)
    {
        uint x = unchecked((uint)index + (uint)VariationSeed * 0x9e3779b9u + 1);
        x ^= x >> 16;
        x = unchecked(x * 0x7feb352du);
        x ^= x >> 15;
        x = unchecked(x * 0x846ca68bu);
        return (x >> 8) / 8388608f - 1;
    }

    // During a fade two meshes share the same world transform. Each needs its
    // own previous vertex stream and independent motion history.
    readonly Dictionary<(object,Mesh),object> _streams = [];
    public object? MotionKey(Matrix4x4 world, Mesh mesh)
    {
        if (!_identity.TryGetValue(world,out var actor)) return null;
        if (!_streams.TryGetValue((actor,mesh),out var key)) _streams[(actor,mesh)]=key=new object();
        return key;
    }

    Vector3 _left, _right;
    float _sole;
    bool Probe(Vector3 from,float range,Entity? ignore,out Vector3 hit,out Vector3 normal)
    {
        hit=from;
        normal=Vector3.UnitY;
        if (Ground==null || !Ground.TryGround(from,out float y,out normal) || y>from.Y || from.Y-y>range) return false;
        hit.Y=y;
        return true;
    }

    Batch[] _batches = [];
    InstanceLayer[] _layers = [];
    ModelPose? _pose;
    PoseMixer? _mixer;
    SkinnedModel? _skin;
    AnimationClip? _clip;
    double _time;

    /// <summary>Call at spawn with world transforms, in stable order. Adjacent entries
    /// cycle through phases. Reconfigure after a scene reload. No root motion or events.</summary>
    public void Configure(Model model, AnimationClip clip, IReadOnlyList<Matrix4x4> worlds, int phases = 8)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(phases,1);
        var rig = ModelRig.Of(model);
        _pose = new(rig);
        _mixer = new(rig);
        _skin = SkinnedModel.For(model);
        _clip = clip;
        _time = 0;
        _keys.Clear();
        _streams.Clear();
        _left=_right=Vector3.Zero;
        _sole=0;
        if (Ground!=null)
        {
            var bones=HumanoidBones.Find(rig);
            var bind=_pose.World();
            var rest=_skin.CreateMesh();
            _skin.Skin(_pose,rest);
            _sole=BoundingBox.FromPoints(rest.Positions).Min.Y;
            if (bones.HasLegs)
            {
                _left=bind[bones.LeftFoot].Translation;
                _right=bind[bones.RightFoot].Translation;
            }
            _left.Y=_right.Y=_sole;
        }
        int count = Math.Min(phases,worlds.Count);
        _batches = new Batch[count];
        _layers = new InstanceLayer[count];
        for (int i=0;i<count;i++)
        {
            var batch = _batches[i] = new(_skin.CreateMesh(),i/(float)phases);
            batch.Field.SetMesh(batch.Mesh,[]);
            _layers[i] = new(Material,CastShadows,true,batch.Field,DrawDistance);
        }
        SetTransforms(worlds);
        Advance(0,null);
    }

    /// <summary>Move the existing actors, preserving phase and animation time.</summary>
    public void SetTransforms(IReadOnlyList<Matrix4x4> worlds)
    {
        if (worlds.Count < _batches.Length || (_batches.Length == 0 && worlds.Count > 0))
            throw new ArgumentException("Configure the crowd again when changing the number of phase groups.");
        _identity.Clear();
        while (_keys.Count<worlds.Count) _keys.Add(new object());
        for (int i=0;i<_batches.Length;i++)
        {
            var b = _batches[i];
            b.Worlds.Clear();
            for (int j=i;j<worlds.Count;j+=_batches.Length)
            {
                var world = worlds[j];
                if (HeightVariation>0)
                {
                    float delta = Variation(j)*Math.Min(HeightVariation,.4f);
                    world = Matrix4x4.CreateScale(1+delta*.45f,1+delta,1+delta*.45f)*world;
                }
                if (Ground!=null)
                {
                    var left=Vector3.Transform(_left,world);
                    var right=Vector3.Transform(_right,world);
                    bool l=Ground.TryGround(left,out float a,out _,false);
                    bool r=Ground.TryGround(right,out float c,out _,false);
                    if (l || r) world.M42+=l && r ? ((a-left.Y)+(c-right.Y))*.5f : l ? a-left.Y : c-right.Y;
                }
                _identity.TryAdd(world,_keys[j]);
                b.Worlds.Add(world);
            }
            if (b.Envelope is { } box) b.Field.Build(b.Worlds,box);
        }
    }

    internal void Advance(float seconds, Vector3? eye)
    {
        SamplesLast = 0;
        if (_clip == null) return;
        _time += seconds*Speed;
        for (int i=0;i<_batches.Length;i++)
        {
            var b = _batches[i];
            bool individual=FootIK && Ground!=null && b.Worlds.Count==1;
            bool solverChanged=individual!=(b.Ik!=null);
            if (individual) b.Ik ??= new IKRig { LocalProbe=Probe, SoleHeight=_sole };
            else b.Ik=null;
            if (solverChanged) b.Clock=default;
            float nearest = float.MaxValue;
            if (eye.HasValue && PoseLodDistance>0)
                foreach (var world in b.Worlds)
                    nearest = Math.Min(nearest,Vector3.DistanceSquared(eye.Value,world.Translation));
            double time = _time*(1+Variation(~i)*Math.Clamp(SpeedVariation,0,.9f)) + b.Phase*_clip.Duration;
            float start2 = PoseLodDistance*PoseLodDistance;
            if (InterpolatePoses && eye.HasValue && PoseLodDistance>0 && nearest>=start2)
            {
                b.Clock = default;
                Interpolate(b,time,nearest<4*start2 ? 30 : 15);
            }
            else
            {
                b.Rate=0;
                if (!b.Clock.Due(Math.Abs(seconds),nearest,PoseLodDistance,!eye.HasValue,i*97)) continue;
                Sample(time,_pose!);
            }
            b.Ik?.Apply(_pose!,_pose!.Rig,b.Worlds[0],Math.Abs(seconds));
            _skin!.Skin(_pose!,b.Mesh);
            UpdateLevels(b);
            // Keep the spatial index across frames. Expand it before a pose escapes.
            var bounds = b.Mesh.Bounds;
            var padded = new BoundingBox(bounds.Min-new Vector3(.1f),bounds.Max+new Vector3(.1f));
            if (b.Envelope is { } old)
            {
                var min = Vector3.Min(bounds.Min,old.Min);
                var max = Vector3.Max(bounds.Max,old.Max);
                if (min==old.Min && max==old.Max) continue;
                padded = new(Vector3.Min(old.Min,padded.Min),Vector3.Max(old.Max,padded.Max));
            }
            b.Envelope = padded;
            b.Field.Build(b.Worlds,b.Envelope.Value);
        }
    }

    void Sample(double seconds, ModelPose dest)
    {
        double phase = seconds / Math.Max(1e-6f,_clip!.Duration);
        _mixer!.Clear();
        _mixer.Add(_clip,(float)(phase-Math.Floor(phase))*_clip.Duration,1);
        _mixer.Resolve(dest);
        SamplesLast++;
    }

    void Interpolate(Batch b, double seconds, int rate)
    {
        var pose = _pose!;
        b.From ??= new(pose.Rig);
        b.To ??= new(pose.Rig);
        double cursor = seconds*rate;
        long tick = (long)Math.Floor(cursor);
        if (b.Rate!=rate || tick!=b.Tick)
        {
            bool forward = b.Rate==rate && tick==b.Tick+1;
            bool reverse = b.Rate==rate && tick==b.Tick-1;
            if (forward || reverse) (b.From,b.To) = (b.To,b.From);
            if (!forward) Sample((double)tick/rate,b.From);
            if (!reverse) Sample((tick+1.0)/rate,b.To);
            b.Tick=tick;
            b.Rate=rate;
        }
        float t = (float)(cursor-tick);
        for (int i=0;i<pose.Position.Length;i++)
        {
            pose.Position[i]=Vector3.Lerp(b.From.Position[i],b.To.Position[i],t);
            pose.Rotation[i]=Quaternion.Slerp(b.From.Rotation[i],b.To.Rotation[i],t);
            pose.Scale[i]=Vector3.Lerp(b.From.Scale[i],b.To.Scale[i],t);
        }
        for (int i=0;i<pose.Morph.Length;i++)
            for (int j=0;j<pose.Morph[i].Length;j++)
                pose.Morph[i][j]=float.Lerp(b.From.Morph[i][j],b.To.Morph[i][j],t);
    }

    void UpdateLevels(Batch b)
    {
        float distance=GeometryLodDistance;
        var mid=distance>0 || ReducedShadows ? b.Mesh.PosedLevel(.5f) : b.Mesh;
        var far=distance>0 ? b.Mesh.PosedLevel(.24f) : mid;
        if (far==b.Mesh) far=mid;
        b.Mesh.ShadowProxy=ReducedShadows && mid!=b.Mesh ? mid : null;
        if (b.Distance==distance && b.Middle==mid && b.Far==far) return;
        b.Middle=mid;
        b.Far=far;
        b.Distance=distance;
        List<(Mesh,float)> levels=[(b.Mesh,0)];
        if (distance>0 && mid!=b.Mesh) levels.Add((mid,distance));
        if (distance>0 && far!=mid) levels.Add((far,2*distance));
        b.Field.SetMeshes(levels);
    }

    public IReadOnlyList<InstanceLayer> InstanceLayers()
    {
        for (int i=0;i<_layers.Length;i++)
        {
            var layer = _layers[i];
            var material = Variants.Count==0 ? Material : Variants[i%Variants.Count];
            if (layer.Settings!=material || layer.CastShadows!=CastShadows || layer.DrawDistance!=DrawDistance)
                _layers[i] = new(material,CastShadows,true,layer.Field,DrawDistance);
        }
        return _layers;
    }
}
