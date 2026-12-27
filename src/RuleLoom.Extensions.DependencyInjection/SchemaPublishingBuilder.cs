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
    public SchemaPublishingBuilder ForScope(string scope)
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
    /// Publishes over HTTP (required), to the application at <see cref="SchemaHttpOptions.Endpoint"/>:
    /// <code>
    /// .UseHttp(http => http.Endpoint = new Uri("https://rules.example.com"))
    /// </code>
    /// </summary>
    /// <exception cref="ArgumentException">The endpoint is missing, isn't an absolute HTTP address, or has a user, a query or a
    /// fragment.</exception>
    /// <exception cref="InvalidOperationException">The endpoint is already set.</exception>
    public SchemaPublishingBuilder UseHttp(Action<SchemaHttpOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        if (_publication.Endpoint is not null)
            throw new InvalidOperationException("The endpoint to publish to is already set.");

        // Following a redirect would send custom headers, such as an API key, to another address. The attempt has its own
        // timeout, and the default loggers can write headers.
        var options = new SchemaHttpOptions(_services
            .AddHttpClient(SchemaPublisher.HttpClientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers());
        configure(options);

        // The address is logged, so it can't hold credentials. Neither can this message.
        if (options.Endpoint is not { } endpoint || !endpoint.IsAbsoluteUri || endpoint.Scheme is not ("http" or "https") ||
            endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0)
        {
            throw new ArgumentException(
                "The endpoint must be an absolute http or https address without a user, query or fragment. Send credentials in a header.",
                nameof(configure));
        }

        _publication.Endpoint = endpoint;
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
