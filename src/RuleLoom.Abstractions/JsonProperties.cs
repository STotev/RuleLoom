using System.Text.Json;

namespace RuleLoom.Abstractions;

/// <summary>
/// Reads JSON objects whose property names must be unique ignoring case, the way RuleLoom reads names: a repeated
/// name would otherwise be resolved silently (first or last wins) or crash a dictionary.
/// </summary>
internal static class JsonProperties
{
    /// <summary>The first property name that repeats an earlier one, ignoring case; <c>null</c> when all are unique.</summary>
    public static string? FindDuplicate(JsonElement obj)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var property in obj.EnumerateObject())
        {
            if (!names.Add(property.Name))
                return property.Name;
        }

        return null;
    }

    public static string DuplicateMessage(string name) => $"'{name}' appears more than once (names ignore case).";

    /// <summary>The object's properties as a dictionary keyed with <paramref name="comparer"/>.</summary>
    /// <exception cref="JsonException">A property name repeats, ignoring case.</exception>
    public static Dictionary<string, TValue> ToDictionary<TValue>(
        JsonElement obj, Func<JsonElement, TValue> value, IEqualityComparer<string>? comparer = null)
    {
        if (FindDuplicate(obj) is { } duplicate)
            throw new JsonException(DuplicateMessage(duplicate));

        return obj.EnumerateObject().ToDictionary(p => p.Name, p => value(p.Value), comparer);
    }
}
