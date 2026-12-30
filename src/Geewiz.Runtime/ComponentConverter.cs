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
/// Entity references in script fields are saved as the entity's id and resolved after loading; component references likewise (see <see cref="ComponentReferences"/>).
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
        ["ScenePart"] = typeof(ScenePart),
        ["StreamedWorld"] = typeof(StreamedWorld),
        ["PhotoMode"] = typeof(PhotoMode),
        ["Volume"] = typeof(Volume),
        ["ReflectionProbe"] = typeof(ReflectionProbe),
        ["LightProbeGrid"] = typeof(LightProbeGrid),
        ["FogVolume"] = typeof(FogVolume),
        ["IKRig"] = typeof(IKRig),
        ["SpringBones"] = typeof(SpringBones),
        ["Cloth"] = typeof(Cloth),
        ["Rope"] = typeof(Rope),
        ["OnRope"] = typeof(OnRope),
        ["Feedback"] = typeof(Feedback),
        ["SaveThis"] = typeof(SaveThis),
        ["SaveAction"] = typeof(SaveAction),
        ["LevelBlock"] = typeof(LevelBlock),
        ["LevelBlockSurface"] = typeof(LevelBlockSurface),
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
        ["GridMover"] = typeof(GridMover),
        ["CharacterMovement"] = typeof(CharacterMovement),
        ["Ladder"] = typeof(Ladder),
        ["NavLink"] = typeof(NavLink),
        ["Sprite"] = typeof(Sprite),
        ["Tilemap"] = typeof(Tilemap),
        ["OneWayPlatform"] = typeof(OneWayPlatform),
        ["PlatformerMovement"] = typeof(PlatformerMovement),
        ["TopDownMovement"] = typeof(TopDownMovement),
        ["CameraFollow2D"] = typeof(CameraFollow2D),
        ["Parallax"] = typeof(Parallax),
        ["PlayingCard"] = typeof(PlayingCard),
        ["CardFlip"] = typeof(CardFlip),
        ["CardPile"] = typeof(CardPile),
        ["CardHand"] = typeof(CardHand),
        ["CardTarget"] = typeof(CardTarget),
        ["CardPlayer"] = typeof(CardPlayer),
        ["Fighter"] = typeof(Fighter),
        ["CardBattle"] = typeof(CardBattle),
        ["UIFighters"] = typeof(UIFighters),
        ["UIDeckBuilder"] = typeof(UIDeckBuilder),
        ["UICardChoice"] = typeof(UICardChoice),
        ["UIRunMap"] = typeof(UIRunMap),
        ["GridMarks"] = typeof(GridMarks),
        ["GridVeil"] = typeof(GridVeil),
        ["Timeline"] = typeof(Timeline),
        ["Decal"] = typeof(Decal),
        ["LineRenderer"] = typeof(LineRenderer),
        ["TrailRenderer"] = typeof(TrailRenderer),
        ["MeshInstances"] = typeof(MeshInstances),
        ["AnimatedCrowd"] = typeof(AnimatedCrowd),
        ["PaintedInstances"] = typeof(PaintedInstances),
        ["Tree"] = typeof(Tree),
        ["FellableTrees"] = typeof(FellableTrees),
        ["CutTree"] = typeof(CutTree),
        ["Breakable"] = typeof(Breakable),
        ["Explosive"] = typeof(Explosive),
        ["BrokenPiece"] = typeof(BrokenPiece),
        ["BrokenRemains"] = typeof(BrokenRemains),
        ["Grass"] = typeof(Grass),
        ["GrassBender"] = typeof(GrassBender),
        ["GroundCover"] = typeof(GroundCover),
        ["Water"] = typeof(Water),
        ["WaterBody"] = typeof(WaterBody),
        ["WaterZone"] = typeof(WaterZone),
        ["Skyline"] = typeof(Skyline),
        ["River"] = typeof(River),
        ["FlowingWater"] = typeof(FlowingWater),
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
        ["Zone"] = typeof(Zone),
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
        ["UITextBox"] = typeof(UITextBox),
        ["UIDropdown"] = typeof(UIDropdown),
        ["UIImage"] = typeof(UIImage),
        ["UIMap"] = typeof(UIMap),
        ["UICompass"] = typeof(UICompass),
        ["UIMarkers"] = typeof(UIMarkers),
        ["UIQuests"] = typeof(UIQuests),
        ["UIInventory"] = typeof(UIInventory),
        ["UISubtitles"] = typeof(UISubtitles),
        ["UITrade"] = typeof(UITrade),
        ["Shop"] = typeof(Shop),
        ["CraftStation"] = typeof(CraftStation),
        ["Inventory"] = typeof(Inventory),
        ["Usable"] = typeof(Usable),
        ["Health"] = typeof(Health),
        ["WeakSpot"] = typeof(WeakSpot),
        ["Hurts"] = typeof(Hurts),
        ["Spawner"] = typeof(Spawner),
        ["Distortion"] = typeof(Distortion),
        ["DayAndNight"] = typeof(DayAndNight),
        ["NightLights"] = typeof(NightLights),
        ["DailyRoutine"] = typeof(DailyRoutine),
        ["Footsteps"] = typeof(Footsteps),
        ["GroundIs"] = typeof(GroundIs),
        ["Checkpoint"] = typeof(Checkpoint),
        ["UIHealth"] = typeof(UIHealth),
        ["Door"] = typeof(Door),
        ["UIPrompt"] = typeof(UIPrompt),
        ["ItemPickup"] = typeof(ItemPickup),
        ["QuestAction"] = typeof(QuestAction),
        ["AchievementAction"] = typeof(AchievementAction),
        ["UIAchievements"] = typeof(UIAchievements),
        ["Marker"] = typeof(Marker),
        ["UISettingBinding"] = typeof(UISettingBinding),
        ["UIKeyBinding"] = typeof(UIKeyBinding), ["ControlsMenu"] = typeof(ControlsMenu), ["ResetControls"] = typeof(ResetControls),
    };

    static readonly HashSet<string> Unsaveable = [];

    public static void RegisterBuiltIn(string name, Type type) => BuiltIn[name] = type;

    /// <summary>The engine's own components.</summary>
    internal static IEnumerable<Type> BuiltInTypes => BuiltIn.Values;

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
            FieldFromJson(target, field, value, options);
        }
    }

    /// <summary>Sets one field to a saved value. Objects and components it points at are matched up later.</summary>
    internal static void FieldFromJson(object target, FieldInfo field, JsonElement value, JsonSerializerOptions options)
    {
        try
        {
            if (field.FieldType == typeof(Entity))
            {
                if (value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id))
                    ValueJson.Defer(scene => field.SetValue(target, scene.Find(id)));
            }
            else if (ComponentReferences.IsReference(field.FieldType))
            {
                if (ComponentReferences.Read(value, field.FieldType) is { } find)
                    ValueJson.Defer(scene => field.SetValue(target, find(scene)));
            }
            else if (ValueJson.NeedsCustom(field.FieldType))
            {
                field.SetValue(target, ValueJson.Read(value, field.FieldType, options, $"{target.GetType().Name}.{field.Name}"));
            }
            else
            {
                field.SetValue(target, value.Deserialize(field.FieldType, options));
            }
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
        {
            // The field's type changed since it was saved: keep the default.
            Log.Warning($"{target.GetType().Name}.{field.Name}: couldn't read the saved value ({e.Message}); using the default.");
        }
    }

    /// <summary>Writes <paramref name="source"/>'s fields as properties of the object being written (the other half of <see cref="ReadFields"/>).</summary>
    internal static void WriteFields(Utf8JsonWriter writer, object source, JsonSerializerOptions options)
    {
        foreach (var field in ScriptTypes.Fields(source.GetType()))
        {
            if (FieldToJson(source, field, options) is not { } element) continue;
            writer.WritePropertyName(field.Name);
            element.WriteTo(writer);
        }
    }

    static readonly JsonElement Null = JsonDocument.Parse("null").RootElement;

    /// <summary>One field's value as it is saved, or null when it isn't (or can't be).</summary>
    internal static JsonElement? FieldToJson(object source, FieldInfo field, JsonSerializerOptions options)
    {
        var type = source.GetType();
        if (field.FieldType == typeof(Routine)) return null; // what's running isn't saved
        var fieldValue = field.GetValue(source);
        if (field.FieldType == typeof(Entity))
        {
            if (source is DataAsset) return null; // only objects in a scene can point at one
            return fieldValue is Entity target ? JsonSerializer.SerializeToElement(target.Id.ToString()) : Null;
        }

        if (source is DataAsset && ComponentReferences.IsReference(ValueJson.ElementTypeOf(field.FieldType) ?? field.FieldType)) return null; // the same for components

        // Values that can't be saved (delegates, cycles...) are skipped rather than failing the whole scene.
        try
        {
            return ValueJson.NeedsCustom(field.FieldType) ? CustomElement(fieldValue, field.FieldType, options) : JsonSerializer.SerializeToElement(fieldValue, field.FieldType, options);
        }
        catch (Exception e) when ((e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException) && !(e is ValueJson.CycleException && source is not (Script or DataAsset))) // a loop leaves out the whole field of the script, not a field of something inside it
        {
            if (Unsaveable.Add($"{type.FullName}.{field.Name}"))
                Log.Warning($"{type.Name}.{field.Name} can't be saved ({e.Message}); mark it [NonSerialized] to keep it out of the file.");
            return null;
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
