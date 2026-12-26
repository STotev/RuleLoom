using System.Text.Json;
using RuleLoom.Schemas;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// What the service collection publishes: every <c>AddRuleLoomPublishing</c> call configures this one instance.
/// </summary>
internal sealed class SchemaPublication
{
    private readonly Lazy<Request> _request;

    public SchemaPublication() => _request = new Lazy<Request>(Build);

    public string? Scope { get; set; }

    public List<IEventSchema> Events { get; } = [];

    public JsonSerializerOptions? JsonOptions { get; set; }

    public Uri? Address { get; set; }

    public bool IsOnDemand { get; set; }

    /// <summary>
    /// What every attempt sends, built once.
    /// </summary>
    /// <exception cref="InvalidOperationException">Something required is missing, or a schema is invalid.</exception>
    public Request GetRequest() => _request.Value;

    private Request Build()
    {
        if (Scope is null)
            throw new InvalidOperationException("No scope to publish: call UseScope(\"...\") in AddRuleLoomPublishing.");
        if (Address is null)
            throw new InvalidOperationException($"Nowhere to publish the scope '{Scope}' to: call ToHttp(...) in AddRuleLoomPublishing.");
        if (Events.Count == 0)
        {
            throw new InvalidOperationException(
                $"No events to publish in the scope '{Scope}': add each one with AddEvent<TSchema>() in AddRuleLoomPublishing.");
        }

        var schemas = new SchemaCollection(JsonOptions).UseScope(Scope);
        foreach (var schema in Events)
            schemas.Add(schema);

        return new Request(Scope, new Uri($"{Address.AbsoluteUri.TrimEnd('/')}/scopes/{Uri.EscapeDataString(Scope)}"), schemas.ToJson());
    }

    public sealed record Request(string Scope, Uri Address, string Document);
}
