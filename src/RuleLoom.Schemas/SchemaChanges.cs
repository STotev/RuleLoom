using System.Text.Json;
using System.Text.Json.Nodes;

namespace RuleLoom.Schemas;

/// <summary>
/// Finds the incompatible changes between two versions of an event schema, and reads and writes the recorded ones. There is
/// one per path. The fields inside a removed or retyped object or array are recorded too, since it may come back with
/// another shape, but <see cref="Reported"/> leaves them out while the change above them explains them.
/// </summary>
internal static class SchemaChanges
{
    /// <summary>
    /// The changes recorded on <paramref name="after"/>, a published version that replaces <paramref name="before"/>:
    /// those of <paramref name="before"/> that aren't reversed, and the new ones.
    /// </summary>
    /// <returns>All of the changes, and the paths of those made now.</returns>
    public static (IReadOnlyList<IncompatibleChange> Changes, IReadOnlySet<string> ChangedNow) Compare(
        EventSchemaDefinition before, EventSchemaDefinition after)
    {
        // An event can have many thousands of fields and changes, so nothing here compares each with every other one.
        var indexes = new Dictionary<IReadOnlyList<FieldDefinition>, FieldIndex>(ReferenceEqualityComparer.Instance);
        var changes = new List<IncompatibleChange>();
        var changedNow = new HashSet<string>();
        var reversed = new List<IncompatibleChange>();

        // Fields of the old version that already have a change: it's updated here, from the type it started with.
        var recorded = new HashSet<FieldDefinition>(ReferenceEqualityComparer.Instance);
        var restored = new HashSet<FieldDefinition>(ReferenceEqualityComparer.Instance);

        foreach (var change in before.RecordedChanges)
        {
            var now = FindPath(after.Fields, change.Path);
            var isReversed = now is not null && IsCompatible(change.From, now.Type);
            var field = FindPath(before.Fields, change.Path);
            var replacedBy = now?.ReplacedBy ?? field?.ReplacedBy ?? change.ReplacedBy;   // the last one declared

            if (field is not null)
                (isReversed ? restored : recorded).Add(field);

            if (isReversed)
                reversed.Add(change);
            else if (now?.Type == change.To)
                changes.Add(change with { ReplacedBy = replacedBy });
            else
                Record(change.Path, change.From, now, replacedBy);
        }

        // What a field held while it had another type is over; what its original object or list lost isn't.
        var reversedTypes = new TypesByPath(reversed, change => change.From);
        changes.RemoveAll(change => reversedTypes.PathsThatDontHold(change.Path).Any());

        foreach (var field in before.Fields.Where(IsAddressable))
            CompareField(field.Name, field, Find(after.Fields, field.Name));

        return (changes, changedNow);

        // Like FieldDefinition.Find.
        FieldDefinition? Find(IReadOnlyList<FieldDefinition> fields, string name)
        {
            if (!indexes.TryGetValue(fields, out var index))
                indexes.Add(fields, index = new FieldIndex(fields));

            return index.Find(name);
        }

        FieldDefinition? FindPath(IReadOnlyList<FieldDefinition> fields, string path)
        {
            FieldDefinition? field = null;

            foreach (var segment in path.Split('.'))
            {
                var name = segment.Split('[')[0];
                field = Find(field?.Fields ?? fields, name);

                for (var depth = (segment.Length - name.Length) / 2; depth > 0 && field is not null; depth--)
                    field = ItemsOf(field);

                if (field is null)
                    return null;
            }

            return field;
        }

        void CompareField(string path, FieldDefinition old, FieldDefinition? now)
        {
            if (restored.Contains(old))
                return;

            if (now is null || !IsCompatible(old.Type, now.Type))
            {
                if (!recorded.Contains(old))
                    Record(path, old.Type, now, now?.ReplacedBy ?? old.ReplacedBy);

                now = null;   // nothing inside it is left
            }

            foreach (var nested in old.Fields.Where(IsAddressable))
                CompareField($"{path}.{nested.Name}", nested, now is null ? null : Find(now.Fields, nested.Name));

            if (old.Items is { } items)
                CompareField($"{path}[]", items, now is null ? null : ItemsOf(now));
        }

        void Record(string path, FieldType from, FieldDefinition? now, string? replacedBy)
        {
            changedNow.Add(path);
            changes.Add(new IncompatibleChange
            {
                EventType = after.EventType,
                Path = path,
                From = from,
                To = now?.Type,
                ReplacedBy = replacedBy,
                Source = after.Source!,
                ChangedAt = after.PublishedAt!.Value
            });
        }
    }

    /// <summary>The changes to show: without those inside a field that is gone or no longer the object or list they were
    /// in, whose own change explains them. It doesn't explain a replacement elsewhere, so a field with one stays, unless the
    /// replacement was inside too and is gone with it.</summary>
    public static IReadOnlyList<IncompatibleChange> Reported(IReadOnlyList<IncompatibleChange> changes)
    {
        var currentTypes = new TypesByPath(changes, change => change.To);

        return [.. changes.Where(change => !currentTypes.PathsThatDontHold(change.Path).Any(above =>
            change.ReplacedBy is not { } replacement || IsAtOrInside(replacement, above)))];
    }

    /// <summary>
    /// Whether rules written for <paramref name="from"/> keep their meaning when the field becomes <paramref name="to"/>.
    /// Not symmetric: a number that becomes whole may have changed its unit (amounts to cents). It must stay transitive,
    /// or a change made in compatible steps would go unnoticed.
    /// </summary>
    public static bool IsCompatible(FieldType from, FieldType to) =>
        from == to ||
        from == FieldType.Any ||
        from == FieldType.Integer && to == FieldType.Number ||
        from is FieldType.String or FieldType.Enum && to is FieldType.String or FieldType.Enum;

    /// <summary>
    /// Reads the changes recorded in an event's document. Entries that can't be read are ignored: they're informational,
    /// so they never stop a catalog from loading.
    /// </summary>
    public static IReadOnlyList<IncompatibleChange> Read(JsonObject document, string eventType) =>
        document[SchemaGenerator.IncompatibleChangesKeyword] is JsonArray entries
            ? [.. entries.OfType<JsonObject>().Select(entry => ReadChange(entry, eventType)).OfType<IncompatibleChange>().DistinctBy(c => c.Path)]
            : [];

    public static JsonArray Write(IReadOnlyList<IncompatibleChange> changes) => new([.. changes.Select(change =>
    {
        var entry = new JsonObject { ["path"] = change.Path, ["from"] = TypeName(change.From) };
        if (change.To is { } to)
            entry["to"] = TypeName(to);
        if (change.ReplacedBy is { } replacement)
            entry["replacedBy"] = replacement;
        entry["source"] = change.Source;
        entry["changedAt"] = EventSchemaDefinition.WriteInstant(change.ChangedAt);
        return (JsonNode)entry;
    })]);

    private static IncompatibleChange? ReadChange(JsonObject entry, string eventType)
    {
        try
        {
            _ = entry.Count;   // JsonObject finds duplicate keys on first use
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (SchemaReader.String(entry, "path") is not { Length: > 0 } path ||
            ReadType(SchemaReader.String(entry, "from")) is not { } from ||
            SchemaReader.String(entry, "source") is not { Length: > 0 } source ||
            !EventSchemaDefinition.TryReadInstant(SchemaReader.String(entry, "changedAt"), out var changedAt))
            return null;

        var to = ReadType(SchemaReader.String(entry, "to"));
        return to is null && entry.ContainsKey("to")
            ? null
            : new IncompatibleChange
            {
                EventType = eventType,
                Path = path,
                From = from,
                To = to,
                ReplacedBy = SchemaReader.Text(entry, "replacedBy"),
                Source = source,
                ChangedAt = changedAt
            };
    }

    private static string TypeName(FieldType type) => JsonNamingPolicy.CamelCase.ConvertName(type.ToString());

    private static FieldType? ReadType(string? name) =>
        Enum.GetValues<FieldType>().Cast<FieldType?>().FirstOrDefault(type => TypeName(type!.Value) == name);

    private static bool IsAddressable(FieldDefinition field) => FieldDefinition.IsAddressable(field.Name);

    // A list without described items (a repeated type) can hold anything.
    private static FieldDefinition? ItemsOf(FieldDefinition field) => field.Type != FieldType.Array ? null
        : field.Items ?? new FieldDefinition { Name = string.Empty, Type = FieldType.Any, IsNullable = true };

    private static bool IsAtOrInside(string path, string above) =>
        path.StartsWith(above, StringComparison.OrdinalIgnoreCase) &&
        (path.Length == above.Length || path[above.Length] is '.' or '[');

    /// <summary>The types that some changes give the fields at their paths, ignoring case.</summary>
    private sealed class TypesByPath
    {
        private readonly Dictionary<string, HashSet<FieldType?>> _types = new(StringComparer.OrdinalIgnoreCase);

        // So that a long path is only cut where one of the others can match.
        private readonly HashSet<int> _lengths = [];

        public TypesByPath(IEnumerable<IncompatibleChange> changes, Func<IncompatibleChange, FieldType?> type)
        {
            foreach (var change in changes)
            {
                if (!_types.TryGetValue(change.Path, out var types))
                    _types.Add(change.Path, types = []);

                types.Add(type(change));
                _lengths.Add(change.Path.Length);
            }
        }

        /// <summary>The paths above <paramref name="path"/> with a type that can't hold what follows: ".tier" is in an
        /// object, "[]" in a list.</summary>
        public IEnumerable<string> PathsThatDontHold(string path)
        {
            for (var end = 0; end < path.Length; end++)
            {
                if (path[end] is not ('.' or '[') || !_lengths.Contains(end))
                    continue;

                var needed = path[end] == '.' ? FieldType.Object : FieldType.Array;
                if (_types.TryGetValue(path[..end], out var types) && types.Any(type => type != needed))
                    yield return path[..end];
            }
        }
    }
}
