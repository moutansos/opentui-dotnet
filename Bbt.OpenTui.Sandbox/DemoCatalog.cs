using System.Reflection;

namespace Bbt.OpenTui.Sandbox;

/// <summary>Discovers every <see cref="Demo"/> in this assembly, so adding a file is enough.</summary>
public static class DemoCatalog
{
    public static IReadOnlyList<IDemo> Discover()
    {
        IDemo[] demos = typeof(DemoCatalog).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: false, IsPublic: true } && typeof(IDemo).IsAssignableFrom(type))
            .Select(Create)
            .OrderBy(demo => demo.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        IGrouping<string, IDemo>? duplicate = demos
            .GroupBy(demo => demo.Id, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicate is not null) 
            throw new InvalidOperationException($"Two demos share the id '{duplicate.Key}'. Give one a distinct Title or override Id.");

        return demos;
    }

    public static IDemo? Find(IReadOnlyList<IDemo> demos, string id) =>
        demos.FirstOrDefault(demo => string.Equals(demo.Id, id, StringComparison.OrdinalIgnoreCase));

    private static IDemo Create(Type type)
    {
        if (type.GetConstructor(BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes) is null)
            throw new InvalidOperationException($"Demo {type.Name} needs a public parameterless constructor.");

        return (IDemo)Activator.CreateInstance(type)!;
    }
}
