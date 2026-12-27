using System.Text.Json;
using RuleLoom.Schemas;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// What the service collection publishes: every <c>AddRuleLoomPublishing</c> call configures this one instance.
/// </summary>
internal sealed class SchemaPublishingConfiguration
{
    private readonly Lazy<SchemaPublication> _publication;

    public SchemaPublishingConfiguration() => _publication = new Lazy<SchemaPublication>(Build);

    public string? Scope { get; set; }

    public List<IEventSchema> Events { get; } = [];

    public JsonSerializerOptions? JsonOptions { get; set; }

    public bool IsOnDemand { get; set; }

    /// <summary>
    /// What every attempt sends, built once.
    /// </summary>
    /// <exception cref="InvalidOperationException">Something required is missing, or a schema is invalid.</exception>
    public SchemaPublication GetPublication() => _publication.Value;

    private SchemaPublication Build()
    {
        if (Scope is null)
            throw new InvalidOperationException("No scope to publish: call ForScope(\"...\") in AddRuleLoomPublishing.");
        if (Events.Count == 0)
        {
            throw new InvalidOperationException(
                $"No events to publish in the scope '{Scope}': add each one with AddEvent<TSchema>() in AddRuleLoomPublishing.");
        }

        var schemas = new SchemaCollection(JsonOptions).UseScope(Scope);
        foreach (var schema in Events)
            schemas.Add(schema);

        return new SchemaPublication(Scope, schemas.ToJson());
    }
}
