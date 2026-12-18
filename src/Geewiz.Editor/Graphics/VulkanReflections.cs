using System.Numerics;
using Geewiz.Vulkan;

namespace Geewiz.Editor;

internal sealed partial class VulkanContext
{
    public object ReflectionCacheKey => (object?)renderer ?? this;
    public bool ResetHistory()
    {
        if (history != null) history.Valid = history.Drawn = false;
        if (temporal != null) temporal.Valid = temporal.Drawn = false;
        if (screenLight != null) screenLight.Valid = false;
        if (reflections != null) reflections.Valid = false;
        if (motion != null) motion.Has = false;
        renderer?.InvalidateReflections();
        return true;
    }

    readonly List<VkReflection> _reflections = [];
    Dictionary<int,int> _pendingSizes = [];
    ProbeUse _probe;
    bool _cubeFace;

    static readonly (Vector3 Look, Vector3 Up)[] CubeDirections =
    [
        (Vector3.UnitX, -Vector3.UnitY), (-Vector3.UnitX, -Vector3.UnitY), (Vector3.UnitY, Vector3.UnitZ),
        (-Vector3.UnitY, -Vector3.UnitZ), (Vector3.UnitZ, -Vector3.UnitY), (-Vector3.UnitZ, -Vector3.UnitY)
    ];

    public void CaptureProbe(int slot, Vector3 position, int resolution, float farClip, Action<Matrix4x4> drawFace)
    {
        if (renderer == null || _capture != null || slot < 0 || slot > ReflectionProbe.Maximum || _pendingSizes.ContainsKey(slot)) return;
        int size = Math.Clamp(resolution,16,512);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI/2,1,.05f,Math.Max(farClip,1));
        var faces = new VkFrame[6];
        for (int i = 0; i < faces.Length; i++)
        {
            var (look,up) = CubeDirections[i];
            var face = new VulkanContext(size,size,renderer) { _cubeFace = true, _hdr = true, _pendingSizes = _pendingSizes, Scratch = Scratch };
            face._maps.AddRange(_maps);
            _capture = face;
            try { drawFace(Matrix4x4.CreateLookAt(position,position+look,up) * projection); }
            finally { _capture = null; }
            faces[i] = face.Frame();
        }
        _reflections.Add(new VkReflection(slot,size,faces));
        _pendingSizes[slot] = size;
    }

    public void UseProbe(in ProbeUse probe) => (_capture ?? this)._probe = probe;

    int ReflectionUniforms(SpirvBlockWriter f, Vector3 origin)
    {
        int Size(int slot) => _pendingSizes.TryGetValue(slot, out int n) ? n : renderer?.ReflectionSize(slot) ?? 0;
        int sky = _probe.Sky ? Size(0) : 0;
        if (sky > 0)
        {
            f.Set("uSkyCube", [1]);
            f.Set("uSkyLods", [MathF.Log2(sky)]);
        }
        if (_cubeFace || _probe.Slot <= 0 || _probe.Weight <= 0) return 0;
        int size = Size(_probe.Slot);
        if (size == 0) return 0;
        void V(string name, Vector3 v) => f.Set(name,[v.X,v.Y,v.Z]);
        f.Set("uProbeWeight", [Math.Clamp(_probe.Weight,0,1)]);
        f.Set("uProbeLods", [MathF.Log2(size)]);
        f.Set("uProbeIntensity", [Math.Max(0,_probe.Intensity)]);
        f.Set("uProbeBox", [_probe.BoxProjection ? 1 : 0]);
        V("uProbePosition", _probe.Position - origin);
        V("uProbeBoxMin", _probe.BoxMin - origin);
        V("uProbeBoxMax", _probe.BoxMax - origin);
        return _probe.Slot;
    }
}
