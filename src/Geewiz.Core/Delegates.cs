using System.Reflection;

namespace Geewiz.Core;

/// <summary>Helpers for dropping delegates that belong to an assembly being unloaded.</summary>
public static class Delegates
{
    /// <summary>True when <paramref name="d"/>'s code or target object comes from <paramref name="assembly"/>.</summary>
    public static bool IsOwnedBy(Delegate d, Assembly assembly) =>
        d.Method.Module.Assembly == assembly || d.Target?.GetType().Assembly == assembly;

    /// <summary><paramref name="multicast"/> minus every handler owned by <paramref name="assembly"/>.</summary>
    public static T? Without<T>(T? multicast, Assembly assembly) where T : Delegate
    {
        if (multicast is null) return null;
        Delegate? result = null;
        foreach (var handler in multicast.GetInvocationList())
            if (!IsOwnedBy(handler, assembly))
                result = Delegate.Combine(result, handler);
        return (T?)result;
    }
}
