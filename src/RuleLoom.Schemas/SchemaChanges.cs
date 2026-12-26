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
        var changes = new List<IncompatibleChange>();
        var changedNow = new HashSet<string>();
        var reversed = new List<IncompatibleChange>();

        // Fields of the old version that already have a change: it's updated here, from the type it started with.
        var recorded = new HashSet<FieldDefinition>(ReferenceEqualityComparer.Instance);
        var restored = new HashSet<FieldDefinition>(ReferenceEqualityComparer.Instance);

        foreach (var change in before.RecordedChanges)
        {
            var now = Find(after.Fields, change.Path);
            var isReversed = now is not null && IsCompatible(change.From, now.Type);
            var field = Find(before.Fields, change.Path);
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
        changes.RemoveAll(change => reversed.Any(r => IsInside(change, r) && !FitsIn(r.From, change, r)));

        foreach (var field in before.Fields.Where(IsAddressable))
            CompareField(field.Name, field, FieldDefinition.Find(after.Fields, field.Name));

        return (changes, changedNow);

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
                CompareField($"{path}.{nested.Name}", nested, now is null ? null : FieldDefinition.Find(now.Fields, nested.Name));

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
    public static IReadOnlyList<IncompatibleChange> Reported(IReadOnlyList<IncompatibleChange> changes) =>
        [.. changes.Where(change => !changes.Any(above => IsInside(change, above) && !FitsIn(above.To, change, above) &&
            (change.ReplacedBy is not { } replacement || IsAtOrInside(replacement, above.Path))))];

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

    private static FieldDefinition? Find(IReadOnlyList<FieldDefinition> fields, string path)
    {
        FieldDefinition? field = null;

        foreach (var segment in path.Split('.'))
        {
            var name = segment.Split('[')[0];
            field = FieldDefinition.Find(field?.Fields ?? fields, name);

            for (var depth = (segment.Length - name.Length) / 2; depth > 0 && field is not null; depth--)
                field = ItemsOf(field);

            if (field is null)
                return null;
        }

        return field;
    }

    // A list without described items (a repeated type) can hold anything.
    private static FieldDefinition? ItemsOf(FieldDefinition field) => field.Type != FieldType.Array ? null
        : field.Items ?? new FieldDefinition { Name = string.Empty, Type = FieldType.Any, IsNullable = true };

    private static bool IsInside(IncompatibleChange change, IncompatibleChange above) =>
        change.Path.Length > above.Path.Length && IsAtOrInside(change.Path, above.Path);

    private static bool IsAtOrInside(string path, string above) =>
        path.StartsWith(above, StringComparison.OrdinalIgnoreCase) &&
        (path.Length == above.Length || path[above.Length] is '.' or '[');

    // Whether a change inside the field above it can be in a field of this type: ".tier" in an object, "[]" in a list.
    private static bool FitsIn(FieldType? type, IncompatibleChange change, IncompatibleChange above) =>
        type == (change.Path[above.Path.Length] == '.' ? FieldType.Object : FieldType.Array);
}
