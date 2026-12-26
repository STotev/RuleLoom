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
    /// Maps the endpoint that other services publish their event schemas to (<c>AddRuleLoomPublishing</c>), under
    /// <paramref name="prefix"/>: <c>PUT {prefix}/scopes/{scope}</c>, with a catalog document that holds all of the scope's
    /// events. It replaces them in the <see cref="ICatalogStore"/>, the only service it requires, as
    /// <see cref="ICatalogStore.ReplaceScopeAsync"/> does, and answers with a <see cref="SchemaPublishResult"/>.
    /// <code>
    /// app.MapRuleLoomPublishing("/rules", async (http, scope) =>
    ///         await CanPublish(http.User, scope) ? http.User.FindFirst("client_id")?.Value : null)
    ///    .RequireAuthorization("schema-publishers");
    /// </code>
    /// </summary>
    /// <remarks>
    /// The first source that publishes a scope owns it. Others get a <c>409</c>, and so does everyone when a host's code
    /// defines events in the scope. Handing a scope over and removing all of its events are possible only in code. A document
    /// can have up to 1 MB; set another limit with <c>.WithMetadata(new RequestSizeLimitAttribute(...))</c>.
    /// </remarks>
    /// <param name="endpoints">The route builder, usually the application.</param>
    /// <param name="prefix">The path before <c>/scopes</c>. <see cref="MapRuleLoom"/> can use the same one.</param>
    /// <param name="getSource">Decides whether the caller may publish the scope (the second argument, as in the URL: compare
    /// it ignoring case). Returns the source, a stable name for the <b>authenticated</b> caller, such as its client id, or
    /// <c>null</c> to refuse. Never take it from something the caller can choose freely: it decides who owns the scope.
    /// Sources are compared ignoring case.</param>
    /// <returns>The route group, to add authorization or other conventions to.</returns>
    /// <exception cref="InvalidOperationException">No <see cref="ICatalogStore"/> is registered.</exception>
    public static RouteGroupBuilder MapRuleLoomPublishing(this IEndpointRouteBuilder endpoints, string prefix,
        Func<HttpContext, string, ValueTask<string?>> getSource)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(getSource);

        if (endpoints.ServiceProvider.GetService<IServiceProviderIsService>()?.IsService(typeof(ICatalogStore)) == false)
        {
            throw new InvalidOperationException(
                "MapRuleLoomPublishing needs a catalog store: register an ICatalogStore, or use UseCatalogStore(...) in AddRuleLoom.");
        }

        var group = endpoints.MapGroup(prefix);

        group.WithMetadata(new PublishEndpoint.DefaultSizeLimit());
        group.MapPut("/scopes/{scope}", (HttpContext http, string scope) => PublishEndpoint.HandleAsync(http, scope, getSource));

        return group;
    }
}
