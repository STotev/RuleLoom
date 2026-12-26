namespace RuleLoom.Schemas;

/// <summary>
/// An object's fields by name, for many lookups. It holds the rule of <see cref="FieldDefinition.Find"/>, which looks up one.
/// </summary>
internal sealed class FieldIndex
{
    private readonly Dictionary<string, FieldDefinition> _exact = [];

    // null when several names differ only in case.
    private readonly Dictionary<string, FieldDefinition?> _ignoringCase = new(StringComparer.OrdinalIgnoreCase);

    public FieldIndex(IEnumerable<FieldDefinition> fields)
    {
        foreach (var field in fields)
        {
            _exact.TryAdd(field.Name, field);
            if (!_ignoringCase.TryAdd(field.Name, field))
                _ignoringCase[field.Name] = null;
        }
    }

    public FieldDefinition? Find(string name) => _exact.GetValueOrDefault(name) ?? _ignoringCase.GetValueOrDefault(name);
}
