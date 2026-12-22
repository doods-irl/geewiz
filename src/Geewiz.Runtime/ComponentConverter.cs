using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// Reads and writes components in .scene files:
/// <code>
/// { "type": "MeshRenderer", "shape": "Cube", ... }                       built-in component
/// { "type": "Script", "script": "Spinner", "fields": { "speed": 90 } }   game script
/// </code>
/// Scripts are found by name in <see cref="ScriptTypes"/>; when one isn't available (not compiled yet, or
/// has errors) it loads as a <see cref="MissingScript"/> that keeps its fields, so nothing is lost.
/// Entity references in script fields are saved as the entity's id and resolved after loading.
/// </summary>
public sealed class ComponentConverter : JsonConverter<Component>
{
    static readonly Dictionary<string, Type> BuiltIn = new(StringComparer.Ordinal)
    {
        ["MeshRenderer"] = typeof(MeshRenderer),
        ["Camera"] = typeof(Camera),
        ["Light"] = typeof(Light),
        ["SimpleLight"] = typeof(SimpleLight),
        ["Rigidbody"] = typeof(Rigidbody),
        ["Collider"] = typeof(Collider),
        ["Joint"] = typeof(Joint),
        ["Outline"] = typeof(Outline),
        ["SceneLink"] = typeof(SceneLink),
        ["Volume"] = typeof(Volume),
        ["ReflectionProbe"] = typeof(ReflectionProbe),
        ["LightProbeGrid"] = typeof(LightProbeGrid),
        ["FogVolume"] = typeof(FogVolume),
        ["IKRig"] = typeof(IKRig),
        ["Ragdoll"] = typeof(Ragdoll),
        ["ParticleSystem"] = typeof(ParticleSystem),
        ["Terrain"] = typeof(Terrain),
        ["CharacterController"] = typeof(CharacterController),
        ["Planner"] = typeof(Planner),
        ["NavMeshSurface"] = typeof(NavMeshSurface),
        ["NavAgent"] = typeof(NavAgent),
        ["Animator"] = typeof(Animator),
        ["Spline"] = typeof(Spline),
        ["SplineMesh"] = typeof(SplineMesh),
        ["Grid"] = typeof(Grid),
        ["Tyre"] = typeof(Tyre),
        ["Car"] = typeof(Car),
        ["Bullet"] = typeof(Bullet),
        ["GridTile"] = typeof(GridTile),
        ["Timeline"] = typeof(Timeline),
        ["Decal"] = typeof(Decal),
        ["MeshInstances"] = typeof(MeshInstances),
        ["AnimatedCrowd"] = typeof(AnimatedCrowd),
        ["PaintedInstances"] = typeof(PaintedInstances),
        ["Tree"] = typeof(Tree),
        ["Grass"] = typeof(Grass),
        ["GrassBender"] = typeof(GrassBender),
        ["GroundCover"] = typeof(GroundCover),
        ["Water"] = typeof(Water),
        ["WaterBody"] = typeof(WaterBody),
        ["WaterZone"] = typeof(WaterZone),
        ["Skyline"] = typeof(Skyline),
        ["River"] = typeof(River),
        ["Watershed"] = typeof(Watershed),
        ["Road"] = typeof(Road),
        ["RoadJunction"] = typeof(RoadJunction),
        ["RoadProps"] = typeof(RoadProps),
        ["Buoyant"] = typeof(Buoyant),
        ["CameraRig"] = typeof(CameraRig),
        ["Weather"] = typeof(Weather), ["ShallowWater"] = typeof(ShallowWater),
        ["LocalizedText"] = typeof(LocalizedText),
        ["NetworkManager"] = typeof(NetworkManager),
        ["NetworkObject"] = typeof(NetworkObject),
        ["NetworkTransform"] = typeof(NetworkTransform),
        ["AudioSource"] = typeof(AudioSource),
        ["AudioListener"] = typeof(AudioListener),
        ["ReverbZone"] = typeof(ReverbZone),
        ["EnvironmentDirector"] = typeof(EnvironmentDirector),
        ["PrefabInstance"] = typeof(PrefabInstance),
        ["Canvas"] = typeof(Canvas),
        ["UIMenu"] = typeof(UIMenu),
        ["UILayoutGroup"] = typeof(UILayoutGroup),
        ["UIPanel"] = typeof(UIPanel),
        ["UIText"] = typeof(UIText),
        ["UIButton"] = typeof(UIButton),
        ["UISlider"] = typeof(UISlider),
        ["UIToggle"] = typeof(UIToggle),
        ["UISettingBinding"] = typeof(UISettingBinding),
    };

    static readonly HashSet<string> Unsaveable = [];

    public static void RegisterBuiltIn(string name, Type type) => BuiltIn[name] = type;

    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(Component);

    public override Component Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var json = document.RootElement;
        var type = json.TryGetProperty("type", out var t) ? t.GetString() : null;

        if (type == "Script")
        {
            var name = json.TryGetProperty("script", out var n) ? n.GetString() ?? "" : "";
            var fields = json.TryGetProperty("fields", out var f) ? f.Clone() : default;
            Component script = ScriptTypes.Find(name) is { } scriptType ? ReadScript(scriptType, fields, options) : new MissingScript(name, fields);
            if (json.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.False) script.Enabled = false;
            return script;
        }

        // Before Collider had a Shape, each shape was its own component.
        if (type is "BoxCollider" or "SphereCollider" or "CapsuleCollider")
        {
            var collider = json.Deserialize<Collider>(options)!;
            collider.Shape = type switch { "SphereCollider" => ColliderShape.Sphere, "CapsuleCollider" => ColliderShape.Capsule, _ => ColliderShape.Box };
            return collider;
        }

        // Before CameraRig did all the following, there was a camera that only chased.
        if (type == "ChaseCamera") return RigOf(json);

        // Lightmaps were never drawn, so the component went. A scene that has one still opens, and keeps what it said.
        if (type == "BakedLighting")
        {
            Log.Warning("A Baked Lighting component was left out: lightmaps are gone. Light Probe Grid bakes light. Remove the missing script to stop this warning.");
            return new MissingScript(type, json.Clone());
        }

        if (type is not null && BuiltIn.TryGetValue(type, out var builtIn))
            return (Component)json.Deserialize(builtIn, options)!;

        throw new JsonException($"Unknown component type \"{type}\".");
    }

    /// <summary>The camera rig that does what a saved ChaseCamera did.</summary>
    static CameraRig RigOf(JsonElement json)
    {
        float Number(string name, float otherwise) => json.TryGetProperty(name, out var v) && v.TryGetSingle(out var n) ? n : otherwise;
        bool Flag(string name, bool otherwise) => json.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : otherwise;
        return new CameraRig
        {
            Enabled = Flag("enabled", true),
            Mode = Flag("followHeading", false) ? CameraRigMode.VehicleChase : CameraRigMode.ThirdPerson,
            TargetId = json.TryGetProperty("targetId", out var id) && id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var target) ? target : null,
            Height = Number("height", 1.4f), Distance = Number("distance", 6), Yaw = Number("yaw", 0), Pitch = Number("pitch", 15),
            MouseLook = Number("mouseTurn", 0.25f), Radius = Number("radius", 0.3f), Recovery = Number("recovery", 4),
            Stiffness = Number("smoothing", 12) / MathF.PI,                                       // a spring this stiff trails a steady target by as much
            CollisionLayers = json.TryGetProperty("collisionLayers", out var layers) && layers.TryGetInt32(out var mask) ? mask : Layers.All,
            // It only followed: no stick, no leading, no swinging back of its own accord, no widening.
            StickLook = 0, TurnStiffness = 0, LookAhead = 0, Recentre = 0, SpeedWidening = 0,
        };
    }

    static Script ReadScript(Type type, JsonElement fields, JsonSerializerOptions options)
    {
        var script = (Script)Activator.CreateInstance(type)!;
        ReadFields(script, fields, options);
        return script;
    }

    /// <summary>
    /// Fills in <paramref name="target"/>'s saved fields (a script's, or a data asset's) from <paramref name="fields"/>, an object of name → value.
    /// Fields that aren't there keep their defaults; entity fields are matched up later (<see cref="ResolveEntityReferences"/>).
    /// </summary>
    internal static void ReadFields(object target, JsonElement fields, JsonSerializerOptions options)
    {
        if (fields.ValueKind != JsonValueKind.Object) return;
        var type = target.GetType();

        foreach (var field in ScriptTypes.Fields(type))
        {
            if (!fields.TryGetProperty(field.Name, out var value)) continue; // new field: keeps its default
            try
            {
                if (field.FieldType == typeof(Entity))
                {
                    if (value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id))
                        ValueJson.Defer(scene => field.SetValue(target, scene.Find(id)));
                }
                else if (ValueJson.NeedsCustom(field.FieldType))
                {
                    field.SetValue(target, ValueJson.Read(value, field.FieldType, options, $"{type.Name}.{field.Name}"));
                }
                else
                {
                    field.SetValue(target, value.Deserialize(field.FieldType, options));
                }
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
            {
                // The field's type changed since it was saved: keep the default.
                Log.Warning($"{type.Name}.{field.Name}: couldn't read the saved value ({e.Message}); using the default.");
            }
        }
    }

    /// <summary>Writes <paramref name="source"/>'s fields as properties of the object being written (the other half of <see cref="ReadFields"/>).</summary>
    internal static void WriteFields(Utf8JsonWriter writer, object source, JsonSerializerOptions options)
    {
        var type = source.GetType();
        foreach (var field in ScriptTypes.Fields(type))
        {
            if (field.FieldType == typeof(Routine)) continue; // what's running isn't saved
            var fieldValue = field.GetValue(source);
            if (field.FieldType == typeof(Entity))
            {
                if (source is DataAsset) continue; // only objects in a scene can point at one
                writer.WritePropertyName(field.Name);
                if (fieldValue is Entity target) writer.WriteStringValue(target.Id.ToString());
                else writer.WriteNullValue();
                continue;
            }

            // Values that can't be saved (delegates, cycles...) are skipped rather than failing the whole scene.
            JsonElement element;
            try
            {
                element = ValueJson.NeedsCustom(field.FieldType) ? CustomElement(fieldValue, field.FieldType, options) : JsonSerializer.SerializeToElement(fieldValue, field.FieldType, options);
            }
            catch (Exception e) when ((e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException) && !(e is ValueJson.CycleException && source is not (Script or DataAsset))) // a loop leaves out the whole field of the script, not a field of something inside it
            {
                if (Unsaveable.Add($"{type.FullName}.{field.Name}"))
                    Log.Warning($"{type.Name}.{field.Name} can't be saved ({e.Message}); mark it [NonSerialized] to keep it out of the file.");
                continue;
            }
            writer.WritePropertyName(field.Name);
            element.WriteTo(writer);
        }
    }

    static JsonElement CustomElement(object? value, Type type, JsonSerializerOptions options)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) ValueJson.Write(writer, value, type, options);
        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }

    public override void Write(Utf8JsonWriter writer, Component value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case MissingScript missing:
                writer.WriteStartObject();
                writer.WriteString("type", "Script");
                writer.WriteString("script", missing.ScriptName);
                if (!missing.Enabled) writer.WriteBoolean("enabled", false);
                if (missing.Fields.ValueKind == JsonValueKind.Object)
                {
                    writer.WritePropertyName("fields");
                    missing.Fields.WriteTo(writer);
                }
                writer.WriteEndObject();
                return;

            case Script script:
                writer.WriteStartObject();
                writer.WriteString("type", "Script");
                writer.WriteString("script", script.GetType().Name);
                if (!script.Enabled) writer.WriteBoolean("enabled", false);
                writer.WritePropertyName("fields");
                writer.WriteStartObject();
                WriteFields(writer, script, options);
                writer.WriteEndObject();
                writer.WriteEndObject();
                return;

            default:
                var name = BuiltIn.FirstOrDefault(p => p.Value == value.GetType()).Key
                    ?? throw new JsonException($"{value.GetType().Name} isn't a known component type.");
                writer.WriteStartObject();
                writer.WriteString("type", name);
                using (var body = JsonSerializer.SerializeToDocument(value, value.GetType(), options))
                    foreach (var property in body.RootElement.EnumerateObject()) property.WriteTo(writer);
                writer.WriteEndObject();
                return;
        }
    }

    /// <summary>Points entity fields read since the last call at their targets in <paramref name="scene"/> (missing ones stay null).</summary>
    public static void ResolveEntityReferences(Scene scene) => ValueJson.ResolveAll(scene);
}
