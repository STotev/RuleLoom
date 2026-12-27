using Microsoft.Extensions.DependencyInjection;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// Configures <see cref="SchemaPublishingBuilderHttpExtensions.UseHttp"/>: where to publish, and the HTTP client.
/// </summary>
public sealed class SchemaHttpOptions
{
    internal SchemaHttpOptions(IHttpClientBuilder client) => Client = client;

    /// <summary>
    /// The address of the application that runs <c>MapRuleLoomReceiver</c> (required), e.g. <c>https://rules.example.com</c>.
    /// The path of the receiver's endpoint is added to it. If a reverse proxy serves that application under a path, include it.
    /// </summary>
    public Uri? Endpoint { get; set; }

    /// <summary>
    /// The HTTP client, e.g. <c>Client.ConfigureHttpClient(...)</c> for a header or <c>Client.AddHttpMessageHandler(...)</c>
    /// for a token. It doesn't follow redirects, keeps no cookies and has no loggers unless configured here.
    /// </summary>
    public IHttpClientBuilder Client { get; }
}
