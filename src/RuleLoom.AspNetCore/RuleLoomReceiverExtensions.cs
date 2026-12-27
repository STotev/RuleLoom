using RuleLoom.AspNetCore;
using RuleLoom.Schemas;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Receives the event schemas that other services publish.
/// </summary>
public static class RuleLoomReceiverExtensions
{
    /// <summary>
    /// Lets this application receive the event schemas that other services publish with <c>AddRuleLoomPublishing</c>. They're
    /// kept in the <see cref="ICatalogStore"/>. Map the endpoint with <c>app.MapRuleLoomReceiver()</c>:
    /// <code>
    /// services.AddRuleLoomReceiver(receiver => receiver.RequireAuthorization("schema-publishers"));
    /// </code>
    /// Only authenticated callers can publish, whatever the policies say, unless <c>AllowAnonymous()</c> is called on the endpoint. The application sets up how they
    /// authenticate (<c>AddAuthentication</c>). It doesn't need <c>AddRuleLoom</c>, only a store.
    /// </summary>
    public static IServiceCollection AddRuleLoomReceiver(this IServiceCollection services, Action<SchemaReceiverBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.FirstOrDefault(d => d.ServiceType == typeof(SchemaReceiver))?.ImplementationInstance is not SchemaReceiver receiver)
        {
            receiver = new SchemaReceiver();
            services.AddSingleton(receiver);
        }

        services.AddAuthorization();
        configure?.Invoke(new SchemaReceiverBuilder(receiver));

        return services;
    }
}
