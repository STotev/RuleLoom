using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RuleLoom.Schemas;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// Configures <c>AddRuleLoomPublishing</c>: which scope and events this application publishes, and how.
/// </summary>
public sealed class SchemaPublishingBuilder
{
    private readonly SchemaPublishingConfiguration _configuration;

    internal SchemaPublishingBuilder(IServiceCollection services, SchemaPublishingConfiguration configuration) =>
        (Services, _configuration) = (services, configuration);

    /// <summary>
    /// The service collection being configured, for what a publisher needs.
    /// </summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// The scope to publish (required): the service or module that raises the events, e.g. <c>orders</c>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="scope"/> is empty, or can't be a segment of a path (<c>.</c>,
    /// <c>..</c>, or with a <c>/</c>).</exception>
    /// <exception cref="InvalidOperationException">Another scope is already set.</exception>
    public SchemaPublishingBuilder ForScope(string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        if (scope is "." or ".." || scope.Contains('/'))
            throw new ArgumentException($"The scope '{scope}' can't be published: publishers use it in paths and addresses.", nameof(scope));

        if (_configuration.Scope is { } current && !string.Equals(current, scope, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"This application already publishes the scope '{current}', so it can't publish '{scope}' too.");

        _configuration.Scope ??= scope;
        return this;
    }

    /// <summary>
    /// Adds an event schema class (an <see cref="EventSchema{T}"/>). Add <b>every</b> event the scope raises: a published
    /// event that is missing here is marked removed.
    /// </summary>
    public SchemaPublishingBuilder AddEvent<TSchema>() where TSchema : IEventSchema, new()
    {
        _configuration.Events.Add(new TSchema());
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
        _configuration.JsonOptions = options;
        return this;
    }

    /// <summary>
    /// How to publish (required): over HTTP with <c>UseHttp</c>, which is built on this method, or with a
    /// <typeparamref name="TPublisher"/> of your own. It's a singleton.
    /// </summary>
    /// <exception cref="InvalidOperationException">A publisher is already set.</exception>
    public SchemaPublishingBuilder UsePublisher<TPublisher>() where TPublisher : class, ISchemaPublisher =>
        UsePublisher(ServiceDescriptor.Singleton<ISchemaPublisher, TPublisher>());

    /// <summary>
    /// How to publish, like <see cref="UsePublisher{TPublisher}"/>, with a publisher that needs more than services.
    /// </summary>
    /// <param name="create">Creates the publisher, once.</param>
    /// <exception cref="InvalidOperationException">A publisher is already set.</exception>
    public SchemaPublishingBuilder UsePublisher(Func<IServiceProvider, ISchemaPublisher> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        return UsePublisher(ServiceDescriptor.Singleton(create));
    }

    private SchemaPublishingBuilder UsePublisher(ServiceDescriptor publisher)
    {
        if (Services.Any(d => d.ServiceType == typeof(ISchemaPublisher)))
            throw new InvalidOperationException("How to publish the schemas is already set. An application has one publisher.");

        Services.Add(publisher);
        return this;
    }

    /// <summary>
    /// Doesn't publish when the application starts, only when <c>PublishRuleLoomSchemasAsync()</c> is called, e.g. from a
    /// deployment pipeline. Startup still fails on invalid schemas.
    /// </summary>
    public SchemaPublishingBuilder PublishOnlyOnDemand()
    {
        _configuration.IsOnDemand = true;
        return this;
    }
}
