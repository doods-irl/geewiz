using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Geewiz.Editor.Host.Extensions;

/// <summary>What an assembly contributes, found through [Panel], [MenuItem] and IEditorExtension.</summary>
public sealed class ScanResult
{
    public List<PanelDescriptor> Panels { get; } = [];
    public List<EditorCommand> Commands { get; } = [];
    public List<Type> EntryPoints { get; } = [];
    public List<ScannedInspector> Inspectors { get; } = [];

    /// <summary>Problems with individual members. They're skipped; the rest of the assembly still loads.</summary>
    public List<string> Errors { get; } = [];
}

/// <summary>An [ComponentInspector] method, ready to call.</summary>
public sealed record ScannedInspector(Type Component, Action<Gui, IEditorContext, Component, object> Draw, MethodInfo Method);

public static class ExtensionScanner
{
    const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <param name="editor">Passed to [MenuItem] methods that take an IEditorContext.</param>
    public static ScanResult Scan(Assembly assembly, IEditorContext editor) => Scan(LoadableTypes(assembly, out var errors), editor, errors);

    /// <summary>Scans specific types; used by tests and by <see cref="Scan(Assembly, IEditorContext)"/>.</summary>
    public static ScanResult Scan(IEnumerable<Type> types, IEditorContext editor, IEnumerable<string>? loadErrors = null)
    {
        var result = new ScanResult();
        if (loadErrors is not null) result.Errors.AddRange(loadErrors);

        foreach (var type in types)
        {
            if (type.IsDefined(typeof(CompilerGeneratedAttribute), false)) continue;

            if (type.GetCustomAttribute<PanelAttribute>() is { } panel) AddPanel(type, panel, result);
            if (IsEntryPoint(type, result)) result.EntryPoints.Add(type);

            foreach (var method in type.GetMethods(StaticMembers | BindingFlags.Instance))
            {
                if (method.GetCustomAttribute<MenuItemAttribute>() is { } menuItem)
                    AddMenuItem(type, method, menuItem, editor, result);
                if (method.GetCustomAttribute<ComponentInspectorAttribute>() is { } inspector)
                    AddInspector(type, method, inspector, result);
            }
        }

        return result;
    }

    static void AddInspector(Type type, MethodInfo method, ComponentInspectorAttribute attr, ScanResult result)
    {
        var where = $"[ComponentInspector] on {type.FullName}.{method.Name}";
        if (!method.IsStatic) { result.Errors.Add($"{where}: the method must be static."); return; }
        if (!typeof(Component).IsAssignableFrom(attr.Component)) { result.Errors.Add($"{where}: {attr.Component.Name} isn't a component type."); return; }
        var parameters = method.GetParameters();
        if (method.ReturnType != typeof(void) || parameters.Length != 4 || parameters[0].ParameterType != typeof(Gui) || parameters[1].ParameterType != typeof(IEditorContext) ||
            !parameters[2].ParameterType.IsAssignableFrom(attr.Component) || !typeof(Component).IsAssignableFrom(parameters[2].ParameterType) || parameters[3].ParameterType != typeof(Builtins.MemberEditor))
        {
            result.Errors.Add($"{where}: the method must be 'static void Name(Gui gui, IEditorContext editor, {attr.Component.Name} component, MemberEditor members)'.");
            return;
        }
        var draw = (Action<Gui, IEditorContext, Component, object>)typeof(ExtensionScanner).GetMethod(nameof(Bind), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(parameters[2].ParameterType).Invoke(null, [method])!;
        result.Inspectors.Add(new ScannedInspector(attr.Component, draw, method));
    }

    static Action<Gui, IEditorContext, Component, object> Bind<T>(MethodInfo method) where T : Component
    {
        var call = method.CreateDelegate<Action<Gui, IEditorContext, T, Builtins.MemberEditor>>();
        return (gui, editor, component, members) => call(gui, editor, (T)component, (Builtins.MemberEditor)members);
    }

    static IEnumerable<Type> LoadableTypes(Assembly assembly, out List<string> errors)
    {
        errors = [];
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            errors.AddRange(e.LoaderExceptions.OfType<Exception>().Select(x => $"Type failed to load: {x.Message}").Distinct());
            return e.Types.OfType<Type>();
        }
    }

    static void AddPanel(Type type, PanelAttribute attr, ScanResult result)
    {
        if (type.IsAbstract || !type.IsSubclassOf(typeof(EditorPanel)))
        {
            result.Errors.Add($"[Panel] on {type.FullName}: the class must be a non-abstract EditorPanel subclass.");
            return;
        }
        if (type.GetConstructor(Type.EmptyTypes) is null)
        {
            result.Errors.Add($"[Panel] on {type.FullName}: needs a public parameterless constructor.");
            return;
        }

        result.Panels.Add(new PanelDescriptor
        {
            Id = attr.Id ?? type.FullName!,
            Title = attr.Title,
            Create = () => (EditorPanel)Activator.CreateInstance(type)!,
            DefaultZone = attr.Zone,
            OpenByDefault = attr.OpenByDefault,
            AllowMultiple = attr.AllowMultiple,
            MenuPath = attr.Menu,
            MenuOrder = attr.MenuOrder,
            Shortcut = ParseShortcut(attr.Shortcut, $"[Panel] on {type.FullName}", result),
            DefaultSize = new Vector2(attr.Width, attr.Height),
        });
    }

    static void AddMenuItem(Type type, MethodInfo method, MenuItemAttribute attr, IEditorContext editor, ScanResult result)
    {
        var where = $"[MenuItem] on {type.FullName}.{method.Name}";

        if (!method.IsStatic) { result.Errors.Add($"{where}: the method must be static."); return; }
        if (method.ReturnType != typeof(void)) { result.Errors.Add($"{where}: the method must return void."); return; }

        var segments = attr.Path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length < 2) { result.Errors.Add($"{where}: path '{attr.Path}' needs a menu and an item, e.g. \"Tools/Do It\"."); return; }

        var execute = BindEditorAction(method, editor);
        if (execute is null) { result.Errors.Add($"{where}: the method must take no parameters or one IEditorContext."); return; }

        Func<bool>? canExecute = null;
        if (attr.Validate is { } validateName)
        {
            var validate = type.GetMethod(validateName, StaticMembers);
            canExecute = validate is { ReturnType: var rt } && rt == typeof(bool) ? BindEditorPredicate(validate, editor) : null;
            if (canExecute is null)
                result.Errors.Add($"{where}: Validate method '{validateName}' must be a static bool method in the same class taking no parameters or one IEditorContext.");
        }

        result.Commands.Add(new EditorCommand
        {
            Id = attr.Id ?? $"{type.FullName}.{method.Name}",
            Label = attr.Label ?? $"{segments[0]}: {segments[^1]}",
            MenuPath = string.Join('/', segments),
            MenuOrder = attr.Order,
            Shortcut = ParseShortcut(attr.Shortcut, where, result),
            ShowInPalette = attr.ShowInPalette,
            CanExecute = canExecute,
            Execute = execute,
        });
    }

    static Action? BindEditorAction(MethodInfo method, IEditorContext editor) => method.GetParameters() switch
    {
        [] => method.CreateDelegate<Action>(),
        [{ ParameterType: var p }] when p == typeof(IEditorContext) => BindWithEditor(method.CreateDelegate<Action<IEditorContext>>(), editor),
        _ => null,
    };

    static Func<bool>? BindEditorPredicate(MethodInfo method, IEditorContext editor) => method.GetParameters() switch
    {
        [] => method.CreateDelegate<Func<bool>>(),
        [{ ParameterType: var p }] when p == typeof(IEditorContext) => BindWithEditor(method.CreateDelegate<Func<IEditorContext, bool>>(), editor),
        _ => null,
    };

    static Action BindWithEditor(Action<IEditorContext> action, IEditorContext editor) => () => action(editor);
    static Func<bool> BindWithEditor(Func<IEditorContext, bool> predicate, IEditorContext editor) => () => predicate(editor);

    static bool IsEntryPoint(Type type, ScanResult result)
    {
        if (!typeof(IEditorExtension).IsAssignableFrom(type) || type.IsInterface || type.IsAbstract) return false;
        if (type.GetConstructor(Type.EmptyTypes) is not null) return true;
        result.Errors.Add($"{type.FullName} implements IEditorExtension but has no public parameterless constructor.");
        return false;
    }

    static Shortcut? ParseShortcut(string? text, string where, ScanResult result)
    {
        if (text is null) return null;
        if (Shortcut.TryParse(text, out var shortcut, out var error)) return shortcut;
        result.Errors.Add($"{where}: {error}");
        return null;
    }
}
