using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RuleLoom.Extensions.DependencyInjection;
using RuleLoom.Schemas;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Publishes an application's event schemas to the service that runs the rules.
/// </summary>
public static class RuleLoomPublishingExtensions
{
    /// <summary>
    /// Publishes this application's scope over HTTP to one that maps <c>MapRuleLoomPublishing</c>:
    /// <code>
    /// services.AddRuleLoomPublishing(p => p
    ///     .UseScope("orders")
    ///     .AddEvent&lt;OrderPlacedSchema&gt;()
    ///     .ToHttp(new Uri("https://rules.example.com/rules"), http => http.AddHttpMessageHandler&lt;TokenHandler&gt;()));
    /// </code>
    /// It doesn't need <c>AddRuleLoom</c>. Every call configures the same publication, so modules can each add their events.
    /// </summary>
    /// <remarks>
    /// The host doesn't start with invalid schemas, or without a scope, an event or an address. Once the application has
    /// started, the schemas are published in the background, and temporary failures are retried. Failing to publish never
    /// affects the application; it's logged in the category <c>RuleLoom.Publishing</c>.
    /// </remarks>
    public static IServiceCollection AddRuleLoomPublishing(this IServiceCollection services, Action<SchemaPublishingBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        if (services.FirstOrDefault(d => d.ServiceType == typeof(SchemaPublication))?.ImplementationInstance is not SchemaPublication publication)
        {
            publication = new SchemaPublication();
            services.AddSingleton(publication);
        }

        services.AddHttpClient();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new SchemaPublisher(publication, sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<TimeProvider>(), sp.GetService<ILoggerFactory>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, SchemaPublishingHostedService>());

        configure(new SchemaPublishingBuilder(services, publication));

        return services;
    }

    /// <summary>
    /// Publishes the schemas configured in <c>AddRuleLoomPublishing</c> now, with one attempt, e.g. as a step of a deployment
    /// pipeline. The host doesn't have to run. Publishing the same schemas again changes nothing.
    /// </summary>
    /// <returns>What it changed.</returns>
    /// <exception cref="HttpRequestException">The schemas weren't stored, or there was no answer that says so. Its
    /// <see cref="HttpRequestException.StatusCode"/> is set when there was an answer. An exception thrown by the
    /// application's own HTTP handlers is only named, because its message can contain credentials.</exception>
    /// <exception cref="InvalidOperationException"><c>AddRuleLoomPublishing</c> wasn't called or is incomplete, or a schema is
    /// invalid.</exception>
    public static Task<SchemaPublishResult> PublishRuleLoomSchemasAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var publisher = services.GetService<SchemaPublisher>()
            ?? throw new InvalidOperationException("Nothing to publish: call services.AddRuleLoomPublishing(...) first.");
        return publisher.PublishOnceAsync(cancellationToken);
    }
}
