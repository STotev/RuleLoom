using RuleLoom.Extensions.DependencyInjection;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Publishes event schemas over HTTP.
/// </summary>
public static class SchemaPublishingBuilderHttpExtensions
{
    /// <summary>
    /// Publishes over HTTP, to an application that maps <c>MapRuleLoomReceiver</c>:
    /// <code>
    /// .UseHttp(http => http.Endpoint = new Uri("https://rules.example.com"))
    /// </code>
    /// </summary>
    /// <exception cref="ArgumentException">The endpoint is missing, isn't an absolute HTTP address, or has a user, a query or a
    /// fragment.</exception>
    /// <exception cref="InvalidOperationException">A publisher is already set.</exception>
    public static SchemaPublishingBuilder UseHttp(this SchemaPublishingBuilder builder, Action<SchemaHttpOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        // Following a redirect would send custom headers, such as an API key, to another address. The attempt has its own
        // timeout, and the default loggers can write headers.
        var options = new SchemaHttpOptions(builder.Services
            .AddHttpClient(HttpSchemaPublisher.HttpClientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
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

        return builder.UsePublisher(services => new HttpSchemaPublisher(endpoint,
            services.GetRequiredService<IHttpClientFactory>(), services.GetRequiredService<TimeProvider>()));
    }
}
