using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using RuleLoom.Abstractions;
using RuleLoom.AspNetCore;
using RuleLoom.Schemas;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Maps RuleLoom's endpoints: for authoring UIs, and for services that publish their event schemas.
/// </summary>
public static class RuleLoomEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the endpoints a rule-authoring UI uses, under <paramref name="prefix"/>:
    /// <list type="bullet">
    /// <item><c>GET {prefix}/catalog</c>: the catalog document; with <c>?scope=orders</c>, only that scope's events.</item>
    /// <item><c>POST {prefix}/validate</c>: validates one rule (a JSON object) or an array of rules, rule by rule, and
    /// returns a <see cref="RuleValidationResponse"/> per rule (one, or an array in order).</item>
    /// </list>
    /// Rules aren't stored. Requires <c>AddRuleLoom</c>.
    /// </summary>
    /// <returns>The route group, to add authorization or other conventions to (<c>RequireAuthorization()</c>).</returns>
    public static RouteGroupBuilder MapRuleLoom(this IEndpointRouteBuilder endpoints, string prefix)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(prefix);

        var group = endpoints.MapGroup(prefix);

        group.MapGet("/catalog", (Catalog catalog, string? scope) => Results.Text(
            (string.IsNullOrWhiteSpace(scope) ? catalog.ToDocument() : catalog.ToDocument(scope)).ToJson(), "application/json"));
        group.MapPost("/validate", ValidateEndpoint.HandleAsync);

        return group;
    }

    /// <summary>
    /// Maps the endpoint that other services publish their event schemas to (<c>AddRuleLoomPublishing</c>). Requires
    /// <c>AddRuleLoomReceiver</c>. <b>Anyone who can reach the endpoint can publish</b> unless the application secures it, there or
    /// with <c>RequireAuthorization()</c> here. The path is part of the protocol, so producers only need this
    /// application's address: <c>PUT /ruleloom/v1/scopes/{scope}</c>, with a catalog document that holds all of the scope's
    /// events. It replaces them in the <see cref="ICatalogStore"/>, as <see cref="ICatalogStore.ReplaceScopeAsync"/> does, and
    /// answers with a <see cref="SchemaPublishResult"/>.
    /// </summary>
    /// <remarks>
    /// The scope's own name is the source of what is published. When a host's code defines events in the scope, or another
    /// source stored them, the answer is a <c>409</c>. Removing all of a scope's events is possible only in code. A document can
    /// have up to 1 MB; set another limit with <c>.WithMetadata(new RequestSizeLimitAttribute(...))</c>.
    /// </remarks>
    /// <returns>The endpoint, to add authorization or other conventions to, such as rate limiting.</returns>
    /// <exception cref="InvalidOperationException"><c>AddRuleLoomReceiver</c> wasn't called, or no <see cref="ICatalogStore"/>
    /// is registered.</exception>
    public static IEndpointConventionBuilder MapRuleLoomReceiver(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var receiver = endpoints.ServiceProvider.GetService<SchemaReceiver>()
            ?? throw new InvalidOperationException("MapRuleLoomReceiver needs services.AddRuleLoomReceiver(...).");

        if (endpoints.ServiceProvider.GetService<IServiceProviderIsService>()?.IsService(typeof(ICatalogStore)) == false)
        {
            throw new InvalidOperationException(
                "MapRuleLoomReceiver needs a catalog store: register an ICatalogStore, or use UseCatalogStore(...) in AddRuleLoom.");
        }

        // The path is part of the protocol: AddRuleLoomPublishing has it too.
        var endpoint = endpoints.MapPut("/ruleloom/v1/scopes/{scope}", PublishEndpoint.HandleAsync)
            .WithMetadata(new PublishEndpoint.DefaultSizeLimit());

        // Without policies, whether to secure it is the application's decision. An empty list would require its default policy.
        return receiver.Policies.Count == 0 ? endpoint : endpoint.RequireAuthorization([.. receiver.Policies]);
    }
}
