using System.Net;
using System.Text;
using System.Text.Json;
using RuleLoom.Schemas;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// Publishes with <c>PUT {endpoint}/ruleloom/v1/scopes/{scope}</c>, which <c>MapRuleLoomReceiver</c> answers.
/// </summary>
/// <remarks>Its exceptions are logged, so they never contain headers, tokens, bodies or messages that may quote them.</remarks>
internal sealed class HttpSchemaPublisher(Uri endpoint, IHttpClientFactory clients, TimeProvider time) : ISchemaPublisher
{
    public const string HttpClientName = "RuleLoom.Publishing";

    // Part of the protocol, as in MapRuleLoomReceiver.
    private const string ReceiverPath = "/ruleloom/v1/scopes";

    // More than the receiver's default size limit can cause, so a stored publish isn't reported as a failure. The exception is
    // tens of thousands of fields that differ only in case (see the spec's "The answer's size").
    private const int MaxAnswerLength = 60 * 1024 * 1024;

    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(30);

    public async Task<SchemaPublishResult?> PublishAsync(SchemaPublication publication, CancellationToken cancellationToken)
    {
        var address = new Uri($"{endpoint.AbsoluteUri.TrimEnd('/')}{ReceiverPath}/{Uri.EscapeDataString(publication.Scope)}");
        using var timeout = new CancellationTokenSource(AttemptTimeout, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        try
        {
            using var client = clients.CreateClient(HttpClientName);
            using var message = new HttpRequestMessage(HttpMethod.Put, address)
            {
                Content = new StringContent(publication.Document, Encoding.UTF8, "application/json")
            };
            // The receiver can refuse before the document is sent. Otherwise its answer could be lost, if it stops reading.
            message.Headers.ExpectContinue = true;
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, either.Token).ConfigureAwait(false);
            return await ReadAsync(address, response, either.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not SchemaPublishException && !cancellationToken.IsCancellationRequested)
        {
            // Also what the application's own handlers throw, e.g. because the service that issues tokens is down. Only a network
            // error of .NET itself is kept: the message of any other exception can quote a token, e.g. the FormatException for a
            // header with a line break. So does a proxy's: it has the proxy's address, with its password.
            var isProxyError = ex is HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError };
            var isNetworkError = !isProxyError && ex is HttpRequestException { HttpRequestError: not HttpRequestError.Unknown };
            var problem = isNetworkError ? Describe(ex)
                : isProxyError ? "the proxy refused to connect to the receiver"
                : ex is OperationCanceledException ? "there was no answer in time"
                : $"{ex.GetType().FullName} was thrown while sending the request";
            throw new SchemaPublishException($"{problem} ({address})", isTemporary: true, isNetworkError ? ex : null);
        }
    }

    private async Task<SchemaPublishResult> ReadAsync(Uri address, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = response.StatusCode;
        var problem = $"the receiver answered {(int)status}, {Explain(status)}";

        if (status == HttpStatusCode.OK)
        {
            try
            {
                await response.Content.LoadIntoBufferAsync(MaxAnswerLength, cancellationToken).ConfigureAwait(false);
                return SchemaPublishResult.Parse(Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false)));
            }
            catch (JsonException)
            {
                // Something else answered. Its text isn't kept.
            }
            catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
            {
                // It would be as large the next time.
                problem = "the receiver answered 200, but with more than 60 MB. If that was the publishing endpoint, the schemas are stored and its log has what changed";
            }
        }

        throw new SchemaPublishException($"{problem} ({address})",
            isTemporary: status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500,
            new HttpRequestException($"The receiver answered {(int)status}.", null, status))
        {
            RetryAfter = response.Headers.RetryAfter switch
            {
                { Delta: { } delta } => delta,
                { Date: { } date } => date - time.GetUtcNow(),
                _ => null
            }
        };
    }

    private static string Explain(HttpStatusCode status) => (int)status switch
    {
        < 300 => "but not with the result of a publish; check the address",
        < 400 => "a redirect, which isn't followed because it would send the credentials elsewhere; configure the final address",
        400 => "so it can't use the schemas; its log has the reason",
        401 => "so it doesn't accept the credentials",
        403 => "so this application isn't allowed to publish the scope",
        404 or 405 => "so there is no publishing endpoint at this address",
        408 => "a timeout",
        409 => "because the scope belongs to another source or has events defined in a host's code; the receiver's log says which",
        413 => "because the schemas are larger than it accepts",
        429 => "too many requests",
        >= 500 => "an error on its side",
        _ => "which can't be retried"
    };

    // The inner message says what is wrong with a certificate, for example.
    private static string Describe(Exception networkError) =>
        (networkError.InnerException is { } inner && !networkError.Message.Contains(inner.Message)
            ? $"{networkError.Message} {inner.Message}"
            : networkError.Message).TrimEnd('.');
}
