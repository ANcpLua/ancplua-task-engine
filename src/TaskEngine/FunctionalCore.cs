using Fprog;

[assembly: Fprog.FunctionalCore]

namespace Ancplua.TaskEngine.Core;

/// <summary>Constants and small pure union helpers shared across the domain core.</summary>
public static class EngineConstants
{
    public const string Name = "ancplua-task-engine";

    public static T Or<T>(this Option<T> option, T fallback) where T : notnull => option switch
    {
        Some<T> s => s.Value,
        None => fallback,
    };

    public static bool IsSome<T>(this Option<T> option) where T : notnull => option switch
    {
        Some<T> => true,
        None => false,
    };
}
