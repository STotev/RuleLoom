using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RuleLoom.Schemas;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// Configures <c>AddRuleLoomPublishing</c>: which scope and events this application publishes, and where to.
/// </summary>
public sealed class SchemaPublishingBuilder
{
    private readonly IServiceCollection _services;
    private readonly SchemaPublication _publication;

    internal SchemaPublishingBuilder(IServiceCollection services, SchemaPublication publication) =>
        (_services, _publication) = (services, publication);

    /// <summary>
    /// The scope to publish (required): the service or module that raises the events, e.g. <c>orders</c>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="scope"/> is empty, or can't be part of a URL path (<c>.</c>,
    /// <c>..</c>, or with a <c>/</c>).</exception>
    /// <exception cref="InvalidOperationException">Another scope is already set.</exception>
    public SchemaPublishingBuilder UseScope(string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        if (scope is "." or ".." || scope.Contains('/'))
            throw new ArgumentException($"The scope '{scope}' can't be published over HTTP: it can't be part of a URL path.", nameof(scope));

        if (_publication.Scope is { } current && !string.Equals(current, scope, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"This application already publishes the scope '{current}', so it can't publish '{scope}' too.");

        _publication.Scope ??= scope;
        return this;
    }

    /// <summary>
    /// Adds an event schema class (an <see cref="EventSchema{T}"/>). Add <b>every</b> event the scope raises: a published
    /// event that is missing here is marked removed.
    /// </summary>
    public SchemaPublishingBuilder AddEvent<TSchema>() where TSchema : IEventSchema, new()
    {
        _publication.Events.Add(new TSchema());
        return this;
    }

    /// <summary>
    /// The serializer options this application sends its events with, which name the schemas' fields and decide their types;
    /// <see cref="JsonSerializerDefaults.Web"/> when not set. If they differ from those, rules don't find the fields.
    /// Applies to every event, whenever it's called; the last call wins.
    /// </summary>
    public SchemaPublishingBuilder UseJsonOptions(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _publication.JsonOptions = options;
        return this;
    }

    /// <summary>
    /// Where to publish (required).
    /// </summary>
    /// <param name="address">The prefix that the receiving application gave to <c>MapRuleLoomPublishing</c>, e.g.
    /// <c>https://rules.example.com/rules</c>.</param>
    /// <param name="configure">Configures the HTTP client, e.g. <c>http.ConfigureHttpClient(...)</c> for a header or
    /// <c>http.AddHttpMessageHandler(...)</c> for a token. The client doesn't follow redirects, keeps no cookies and has no
    /// loggers unless configured here.</param>
    /// <exception cref="ArgumentException"><paramref name="address"/> isn't an absolute HTTP address, or has a user, a query
    /// or a fragment.</exception>
    /// <exception cref="InvalidOperationException">The address is already set.</exception>
    public SchemaPublishingBuilder ToHttp(Uri address, Action<IHttpClientBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(address);

        // The address is logged, so it can't hold credentials. Neither can this message.
        if (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https") ||
            address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0)
        {
            throw new ArgumentException(
                "The address must be an absolute http or https address without a user, query or fragment. Send credentials in a header.",
                nameof(address));
        }

        if (_publication.Address is not null)
            throw new InvalidOperationException("The address to publish to is already set.");

        _publication.Address = address;

        // Following a redirect would send custom headers, such as an API key, to another address. The attempt has its own
        // timeout, and the default loggers can write headers.
        var client = _services.AddHttpClient(SchemaPublisher.HttpClientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();
        configure?.Invoke(client);

        return this;
    }

    /// <summary>
    /// Doesn't publish when the application starts, only when <c>PublishRuleLoomSchemasAsync()</c> is called, e.g. from a
    /// deployment pipeline. Startup still fails on invalid schemas.
    /// </summary>
    public SchemaPublishingBuilder PublishOnlyOnDemand()
    {
        _publication.IsOnDemand = true;
        return this;
    }
}
