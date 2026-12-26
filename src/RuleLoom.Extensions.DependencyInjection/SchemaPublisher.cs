using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RuleLoom.Schemas;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// Sends the publication to the receiver: once, or until it's stored or refused.
/// </summary>
/// <remarks>Headers, tokens and bodies are never logged, and neither are exception messages that may quote them.</remarks>
internal sealed partial class SchemaPublisher(SchemaPublication publication, IHttpClientFactory clients, TimeProvider time, ILoggerFactory? loggers = null)
{
    public const string HttpClientName = "RuleLoom.Publishing";

    // More than the receiver's default size limit can cause, so a stored publish isn't reported as a failure. The exception is
    // tens of thousands of fields that differ only in case (see the spec's "The answer's size").
    private const int MaxAnswerLength = 60 * 1024 * 1024;

    private const int MaxLoggedChanges = 50;

    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    private readonly ILogger _logger = (loggers ?? NullLoggerFactory.Instance).CreateLogger("RuleLoom.Publishing");

    /// <summary>Makes one attempt.</summary>
    /// <exception cref="HttpRequestException">It failed.</exception>
    public async Task<SchemaPublishResult> PublishOnceAsync(CancellationToken cancellationToken)
    {
        var request = publication.GetRequest();
        var attempt = await AttemptAsync(request, cancellationToken).ConfigureAwait(false);

        if (attempt.Result is not { } result)
        {
            throw new HttpRequestException($"The schemas of scope '{request.Scope}' couldn't be published to {request.Address}: {attempt.Problem}.",
                attempt.Exception, attempt.Status);
        }

        LogResult(request, result);
        return result;
    }

    /// <summary>Makes attempts until one succeeds or can't be repeated, or <paramref name="stoppingToken"/> is cancelled.</summary>
    public async Task PublishWithRetriesAsync(CancellationToken stoppingToken)
    {
        var request = publication.GetRequest();

        for (var failures = 1; ; failures++)
        {
            var attempt = await AttemptAsync(request, stoppingToken).ConfigureAwait(false);

            if (attempt.Result is { } result)
            {
                LogResult(request, result);
                return;
            }

            if (!attempt.IsTemporary)
            {
                LogRefused(_logger, request.Scope, request.Address, attempt.Problem);
                return;
            }

            var delay = DelayAfter(failures, attempt.RetryAfter);
            LogFailed(_logger, request.Scope, request.Address, attempt.Problem, delay);
            await Task.Delay(delay, time, stoppingToken).ConfigureAwait(false);
        }
    }

    // The random part spreads out instances that started together. The receiver can only ask for more time.
    private static TimeSpan DelayAfter(int failures, TimeSpan? retryAfter)
    {
        var delay = FirstDelay * Math.Pow(2, Math.Min(failures - 1, 10));
        delay = (delay < MaxDelay ? delay : MaxDelay) * (1 - Random.Shared.NextDouble() * 0.2);

        var asked = retryAfter ?? TimeSpan.Zero;
        asked = asked < MaxRetryAfter ? asked : MaxRetryAfter;
        return delay > asked ? delay : asked;
    }

    private async Task<Attempt> AttemptAsync(SchemaPublication.Request request, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(AttemptTimeout, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        try
        {
            using var client = clients.CreateClient(HttpClientName);
            using var message = new HttpRequestMessage(HttpMethod.Put, request.Address)
            {
                Content = new StringContent(request.Document, Encoding.UTF8, "application/json")
            };
            // The receiver can refuse before the document is sent. Otherwise its answer could be lost, if it stops reading.
            message.Headers.ExpectContinue = true;
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, either.Token).ConfigureAwait(false);
            return await ReadAsync(response, either.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Also what the application's own handlers throw, e.g. because the service that issues tokens is down.
            var isNetworkError = ex is HttpRequestException { HttpRequestError: not HttpRequestError.Unknown };
            return new Attempt
            {
                Problem = isNetworkError ? Describe(ex)
                    : ex is OperationCanceledException ? "there was no answer in time"
                    : $"{ex.GetType().FullName} was thrown while sending the request",
                IsTemporary = true,
                Exception = isNetworkError ? ex : null
            };
        }
    }

    private async Task<Attempt> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = response.StatusCode;

        if (status == HttpStatusCode.OK)
        {
            try
            {
                await response.Content.LoadIntoBufferAsync(MaxAnswerLength, cancellationToken).ConfigureAwait(false);
                return new Attempt { Result = SchemaPublishResult.Parse(Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false))) };
            }
            catch (JsonException)
            {
                // Something else answered. Its text isn't kept.
            }
            catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
            {
                // It would be as large the next time.
                return new Attempt
                {
                    Problem = "the receiver answered 200, but with more than 60 MB. If that was the publishing endpoint, the schemas are stored and its log has what changed",
                    Status = status
                };
            }
        }

        return new Attempt
        {
            Problem = $"the receiver answered {(int)status}, {Explain(status)}",
            Status = status,
            IsTemporary = status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500,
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

    /// <summary>Logs an exception that isn't a failed attempt.</summary>
    public void LogUnexpected(Exception exception) => LogUnexpected(_logger, exception.GetType().FullName);

    private void LogResult(SchemaPublication.Request request, SchemaPublishResult result)
    {
        LogPublished(_logger, request.Scope, request.Address, Names(result.Added), Names(result.Changed));

        if (result.Removed.Count > 0)
            LogRemoved(_logger, request.Scope, Names(result.Removed), Names(result.RemovedWithoutDeprecation));

        if (result.IncompatibleChanges.Count > 0)
        {
            var changes = string.Join(", ", result.IncompatibleChanges.Take(MaxLoggedChanges).Select(change =>
                $"{change.EventType} {change.Path} ({change.From} to {change.To?.ToString() ?? "removed"})"));
            var others = result.IncompatibleChanges.Count - MaxLoggedChanges;
            LogIncompatible(_logger, request.Scope, others > 0 ? $"{changes} and {others} more, which the receiver lists as catalog problems" : changes);
        }
    }

    private static string Names(IReadOnlyList<string> eventTypes) => eventTypes.Count == 0 ? "none" : string.Join(", ", eventTypes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Published the schemas of scope '{Scope}' to {Address}. Added: {Added}. Changed: {Changed}")]
    private static partial void LogPublished(ILogger logger, string scope, Uri address, string added, string changed);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Publishing scope '{Scope}' removed events, so rules on them no longer run: {Removed}. Removed without having been deprecated: {RemovedWithoutDeprecation}")]
    private static partial void LogRemoved(ILogger logger, string scope, string removed, string removedWithoutDeprecation);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Publishing scope '{Scope}' changed fields in ways that existing rules may not work with: {Changes}")]
    private static partial void LogIncompatible(ILogger logger, string scope, string changes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The schemas of scope '{Scope}' couldn't be published to {Address}: {Problem}. Trying again in {Delay}")]
    private static partial void LogFailed(ILogger logger, string scope, Uri address, string problem, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "The schemas of scope '{Scope}' couldn't be published to {Address}: {Problem}. There is no other attempt until the application starts again")]
    private static partial void LogRefused(ILogger logger, string scope, Uri address, string problem);

    [LoggerMessage(Level = LogLevel.Error, Message = "Publishing the schemas stopped because of a {Exception}")]
    private static partial void LogUnexpected(ILogger logger, string? exception);

    private sealed record Attempt
    {
        public SchemaPublishResult? Result { get; init; }

        /// <summary>Why there's no result, without anything secret.</summary>
        public string Problem { get; init; } = "";

        public HttpStatusCode? Status { get; init; }

        public bool IsTemporary { get; init; }

        public TimeSpan? RetryAfter { get; init; }

        /// <summary>A network error of .NET itself. The message of any other exception can quote a token, e.g. the
        /// FormatException for a header with a line break, so those are left out.</summary>
        public Exception? Exception { get; init; }
    }
}
