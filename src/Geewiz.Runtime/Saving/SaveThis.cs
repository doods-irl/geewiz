using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Geewiz.Core;

namespace Geewiz;

/// <summary>
/// Ticks for what a saved game keeps of this object: where it is, whether it is on, that it was destroyed, and any field of its components. <see cref="SavedGame.Save"/> writes it and <see cref="SavedGame.Load"/> puts it back.
/// An object made while playing (spawned from a prefab, say) that has this is made again when the game is loaded.
/// </summary>
public sealed class SaveThis : Component
{
    /// <summary>Position, rotation and scale, and what it is under.</summary>
    public bool Place { get; set; } = true;

    /// <summary>Whether the object is active.</summary>
    public bool OnOff { get; set; } = true;

    /// <summary>If it was destroyed, it is gone after loading too.</summary>
    public bool Destroyed { get; set; } = true;

    /// <summary>How fast it moves and spins (a Rigidbody), or falls (a Character Controller).</summary>
    public bool Movement { get; set; }

    /// <summary>Its tags, when scripts change them.</summary>
    public bool Tags { get; set; }

    /// <summary>The ticks above count for everything under this object as well (except objects with a Save This of their own).</summary>
    public bool Children { get; set; }

    /// <summary>
    /// Also remembered while the game is on: the player leaves the scene, comes back, and the chest is still open. Starting the same scene again forgets it, and so does a new game.
    /// </summary>
    public bool AcrossScenes { get; set; }

    /// <summary>The fields that are ticked, as "Component.Field": <c>Health.current</c>, <c>Light.Intensity</c>.</summary>
    [Hide] public List<string> Values { get; set; } = [];

    /// <summary>What a component is called in <see cref="Values"/>: its class, with a number when the object has several ("Collider#2").</summary>
    public static string NameOf(Component component)
    {
        static string Class(Component c) => c is MissingScript missing ? missing.ScriptName : c.GetType().Name;
        var name = Class(component);
        var before = component.Entity?.Components.TakeWhile(c => c != component).Count(c => Class(c) == name) ?? 0;
        return before == 0 ? name : $"{name}#{before + 1}";
    }

    public bool Has(Component component, string field) => Values.Contains($"{NameOf(component)}.{field}");

    /// <summary>Ticks a field of a component on the same object, or takes the tick away.</summary>
    public void Set(Component component, string field, bool saved)
    {
        var key = $"{NameOf(component)}.{field}";
        if (!saved) Values.Remove(key);
        else if (!Values.Contains(key)) Values.Add(key);
    }

    /// <summary>What a ticked field is on this object, or null when there's no such component or field any more.</summary>
    public static (Component Component, SavedField Field)? Find(Entity entity, string value)
    {
        var dot = value.LastIndexOf('.');
        if (dot <= 0) return null;
        var (name, field) = (value[..dot], value[(dot + 1)..]);
        foreach (var component in entity.Components)
            if (component is not MissingScript && NameOf(component) == name)
                return SavedField.Of(component.GetType()).FirstOrDefault(f => f.Name == field) is { } found ? (component, found) : null;
        return null;
    }
}

/// <summary>A field of a component that a saved game can keep: how to read it and put it back.</summary>
public sealed class SavedField
{
    static readonly ConditionalWeakTable<Type, IReadOnlyList<SavedField>> Cache = new();

    public string Name { get; }
    public Type Type { get; }

    /// <summary>The script says so itself, with <c>[Saved]</c>: kept without a tick.</summary>
    public bool Always { get; }

    readonly MemberInfo _member;

    SavedField(MemberInfo member, Type type) => (_member, Name, Type, Always) = (member, member.Name, type, member.IsDefined(typeof(SavedAttribute)));

    /// <summary>The fields of a component that can be kept: a script's saved fields, or an engine component's settings; "Enabled" comes first.</summary>
    public static IReadOnlyList<SavedField> Of(Type component) => Cache.GetValue(component, static type =>
    {
        var enabled = new SavedField(typeof(Component).GetProperty(nameof(Component.Enabled))!, typeof(bool));
        if (typeof(Script).IsAssignableFrom(type))
            return [enabled, .. ScriptTypes.Fields(type).Where(f => f.FieldType != typeof(Routine) && !typeof(Delegate).IsAssignableFrom(f.FieldType)).Select(f => new SavedField(f, f.FieldType))];
        return [enabled, .. type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.DeclaringType != typeof(Component) && p.GetMethod is { IsPublic: true } && p.SetMethod is { IsPublic: true } set && p.GetIndexParameters().Length == 0
                && !set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit))
                && (!p.IsDefined(typeof(HideAttribute)) || p.IsDefined(typeof(SavedAttribute))) && p.PropertyType != typeof(Entity) && !ComponentReferences.IsReference(p.PropertyType)
                && (p.GetCustomAttribute<JsonIgnoreAttribute>() is not { Condition: JsonIgnoreCondition.Always } || p.PropertyType.IsValueType || p.PropertyType == typeof(string)))
            .OrderBy(p => p.MetadataToken).Select(p => new SavedField(p, p.PropertyType))];
    });

    /// <summary>The value now, or null when it can't be saved.</summary>
    public JsonElement? Read(Component component)
    {
        if (_member is FieldInfo field) return ComponentConverter.FieldToJson(component, field, SceneFile.Options);
        try { return JsonSerializer.SerializeToElement(((PropertyInfo)_member).GetValue(component), Type, SceneFile.Options); }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            Log.Warning($"{component.GetType().Name}.{Name} can't be saved ({e.Message}).");
            return null;
        }
    }

    /// <summary>Puts a value back. What it points at in the scene is matched up by the next <see cref="ComponentConverter.ResolveEntityReferences"/>.</summary>
    internal void Write(Component component, JsonElement value)
    {
        if (_member is FieldInfo field) { ComponentConverter.FieldFromJson(component, field, value, SceneFile.Options); return; }
        try { ((PropertyInfo)_member).SetValue(component, value.Deserialize(Type, SceneFile.Options)); }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException or TargetInvocationException)
        {
            Log.Warning($"{component.GetType().Name}.{Name}: couldn't read the saved game's value ({e.Message}); left as it is.");
        }
    }
}

/// <summary>What a <see cref="SaveAction"/> does.</summary>
public enum SaveActionKind
{
    /// <summary>Saves the game.</summary>
    Save,
    /// <summary>Loads a saved game: the one in its slot, or the newest when the slot is empty ("Continue").</summary>
    Load,
    /// <summary>Forgets everything and starts a scene.</summary>
    NewGame,
    /// <summary>Deletes the saved game in its slot.</summary>
    Delete,
}

/// <summary>When a <see cref="SaveAction"/> does it.</summary>
public enum SaveActionTrigger
{
    /// <summary>When something enters a trigger collider on the same object: a save point, or a pit that goes back to the last save.</summary>
    OnEnter,
    /// <summary>When the UI Button on the same object is clicked.</summary>
    OnClick,
    /// <summary>Again and again, every so many seconds.</summary>
    Every,
    /// <summary>When a script calls <see cref="SaveAction.Go"/>.</summary>
    Manual,
}

/// <summary>Saves, loads or starts a new game without a script: a save point to walk into, a Continue button, an autosave.</summary>
public sealed class SaveAction : Component
{
    public SaveActionKind Does { get; set; } = SaveActionKind.Save;
    public SaveActionTrigger When { get; set; } = SaveActionTrigger.OnEnter;

    /// <summary>The saved game's name. Loading with none takes the newest.</summary>
    public string Slot { get; set; } = "Save 1";

    /// <summary>On Enter: only for objects with this tag (empty: anything).</summary>
    public string OnlyTagged { get; set; } = "";

    /// <summary>Every: seconds between.</summary>
    [Min(1)] public float Seconds { get; set; } = 60;

    /// <summary>New Game: the scene it starts in.</summary>
    public string Scene { get; set; } = "";

    /// <summary>Load and New Game: a loading scene to show meanwhile (empty: straight there).</summary>
    public string? Via { get; set; }

    /// <summary>A Load or Delete button can't be clicked while there is nothing to load.</summary>
    public bool GreyOutWhenEmpty { get; set; } = true;

    float _since, _look;

    /// <summary>Does it now. A Feedback on the same object plays when it worked.</summary>
    public bool Go()
    {
        var done = Does switch
        {
            SaveActionKind.Save => SavedGame.Save(Slot),
            SaveActionKind.Load => SavedGame.Load(string.IsNullOrWhiteSpace(Slot) ? null : Slot, Via),
            SaveActionKind.Delete => SavedGame.Delete(Slot),
            _ => SavedGame.New(Scene, Via),
        };
        if (done) Entity?.Get<Feedback>()?.Play();
        return done;
    }

    /// <param name="seconds">Game time, for autosaves: none while the game is paused.</param>
    /// <param name="real">Real time, for buttons in a pause menu.</param>
    internal static void UpdateAll(Scene scene, float seconds, float real)
    {
        foreach (var action in scene.Active<SaveAction>().Where(a => a.Enabled).ToList()) action.Update(seconds, real);
    }

    void Update(float seconds, float real)
    {
        if (When == SaveActionTrigger.Every && (_since += seconds) >= MathF.Max(Seconds, 1)) { _since = 0; Go(); }
        if (When != SaveActionTrigger.OnClick || Entity?.Get<UIButton>() is not { } button) return;
        if (GreyOutWhenEmpty && Does is SaveActionKind.Load or SaveActionKind.Delete && (_look -= real) <= 0)
        {
            _look = 0.5f;
            button.Interactable = string.IsNullOrWhiteSpace(Slot) ? SavedGame.Newest is not null : SavedGame.Exists(Slot);
        }
    }

    internal static void ButtonClicked(Entity button)
    {
        foreach (var action in button.Components.OfType<SaveAction>().ToList())
            if (action.Enabled && action.When == SaveActionTrigger.OnClick)
            {
                action._look = 0;
                action.Go();
            }
    }

    internal static void Entered(Entity trigger, Entity? other)
    {
        if (GameSession.Current?.Saved.JustLoaded == true) return;
        foreach (var action in trigger.Components.OfType<SaveAction>().ToList())
            if (action.Enabled && action.When == SaveActionTrigger.OnEnter && (string.IsNullOrWhiteSpace(action.OnlyTagged) || other?.HasTag(action.OnlyTagged) == true)) action.Go();
    }
}
