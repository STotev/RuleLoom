using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RuleLoom.Extensions.DependencyInjection;
using RuleLoom.Schemas;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Publishes an application's event schemas to the service that runs the rules.
/// </summary>
public static class RuleLoomPublishingExtensions
{
    /// <summary>
    /// Publishes this application's scope, here over HTTP to an application that maps <c>MapRuleLoomReceiver</c>:
    /// <code>
    /// services.AddRuleLoomPublishing(p => p
    ///     .ForScope("orders")
    ///     .AddEvent&lt;OrderPlacedSchema&gt;()
    ///     .UseHttp(http => http.Endpoint = new Uri("https://rules.example.com")));
    /// </code>
    /// It doesn't need <c>AddRuleLoom</c>. Every call configures the same publication, so modules can each add their events.
    /// </summary>
    /// <remarks>
    /// The host doesn't start with invalid schemas, or without a scope, an event or a publisher. Once the application has
    /// started, the schemas are published in the background, and temporary failures are retried. Failing to publish never
    /// affects the application; it's logged in the category <c>RuleLoom.Publishing</c>.
    /// </remarks>
    public static IServiceCollection AddRuleLoomPublishing(this IServiceCollection services, Action<SchemaPublishingBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        if (services.FirstOrDefault(d => d.ServiceType == typeof(SchemaPublishingConfiguration))?.ImplementationInstance is not SchemaPublishingConfiguration configuration)
        {
            configuration = new SchemaPublishingConfiguration();
            services.AddSingleton(configuration);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SchemaPublishingRunner>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, SchemaPublishingHostedService>());

        configure(new SchemaPublishingBuilder(services, configuration));

        return services;
    }

    /// <summary>
    /// Publishes the schemas configured in <c>AddRuleLoomPublishing</c> now, with one attempt, e.g. as a step of a deployment
    /// pipeline. The host doesn't have to run. Publishing the same schemas again changes nothing.
    /// </summary>
    /// <returns>What it changed; <c>null</c> when the publisher can't tell. Over HTTP it's never <c>null</c>.</returns>
    /// <exception cref="SchemaPublishException">The schemas weren't published, or there was no answer that says so. Over HTTP, when
    /// there was an answer, the inner exception is an <see cref="HttpRequestException"/> with its status. An exception that a
    /// publisher or the application's own HTTP handlers threw is only named, because its message can contain credentials.</exception>
    /// <exception cref="InvalidOperationException"><c>AddRuleLoomPublishing</c> wasn't called or is incomplete, or a schema is
    /// invalid.</exception>
    public static Task<SchemaPublishResult?> PublishRuleLoomSchemasAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var runner = services.GetService<SchemaPublishingRunner>()
            ?? throw new InvalidOperationException("Nothing to publish: call services.AddRuleLoomPublishing(...) first.");
        return runner.PublishOnceAsync(cancellationToken);
    }
}
