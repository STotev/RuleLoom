using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RuleLoom.Schemas;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// Publishes the configured schemas with the application's <see cref="ISchemaPublisher"/>: once, or until it succeeds or can't.
/// </summary>
internal sealed partial class SchemaPublishingRunner(SchemaPublishingConfiguration configuration, IServiceProvider services, TimeProvider time,
    ILoggerFactory? loggers = null)
{
    private const int MaxLoggedChanges = 50;

    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    private readonly ILogger _logger = (loggers ?? NullLoggerFactory.Instance).CreateLogger("RuleLoom.Publishing");

    /// <summary>What to publish and with what.</summary>
    /// <exception cref="InvalidOperationException">Something required is missing, or a schema is invalid.</exception>
    public (SchemaPublication Publication, ISchemaPublisher Publisher) Prepare()
    {
        var publication = configuration.GetPublication();
        var publisher = services.GetService<ISchemaPublisher>() ?? throw new InvalidOperationException(
            $"Nowhere to publish the scope '{publication.Scope}' to: call UseHttp(...) or UsePublisher(...) in AddRuleLoomPublishing.");
        return (publication, publisher);
    }

    /// <summary>Makes one attempt.</summary>
    /// <exception cref="SchemaPublishException">It failed.</exception>
    public async Task<SchemaPublishResult?> PublishOnceAsync(CancellationToken cancellationToken)
    {
        var (publication, publisher) = Prepare();

        try
        {
            var result = await AttemptAsync(publisher, publication, cancellationToken).ConfigureAwait(false);
            LogResult(publication, result);
            return result;
        }
        catch (SchemaPublishException ex)
        {
            throw new SchemaPublishException($"The schemas of scope '{publication.Scope}' couldn't be published: {ex.Message}.", ex.IsTemporary, ex.InnerException)
            {
                RetryAfter = ex.RetryAfter
            };
        }
    }

    /// <summary>Makes attempts until one succeeds or can't be repeated, or <paramref name="stoppingToken"/> is cancelled.</summary>
    public async Task PublishWithRetriesAsync(CancellationToken stoppingToken)
    {
        var (publication, publisher) = Prepare();

        for (var failures = 1; ; failures++)
        {
            TimeSpan delay;

            try
            {
                LogResult(publication, await AttemptAsync(publisher, publication, stoppingToken).ConfigureAwait(false));
                return;
            }
            catch (SchemaPublishException ex) when (!ex.IsTemporary)
            {
                LogRefused(_logger, publication.Scope, ex.Message);
                return;
            }
            catch (SchemaPublishException ex)
            {
                delay = DelayAfter(failures, ex.RetryAfter);
                LogFailed(_logger, publication.Scope, ex.Message, delay);
            }

            await Task.Delay(delay, time, stoppingToken).ConfigureAwait(false);
        }
    }

    private static async Task<SchemaPublishResult?> AttemptAsync(ISchemaPublisher publisher, SchemaPublication publication, CancellationToken cancellationToken)
    {
        try
        {
            return await publisher.PublishAsync(publication, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Not a failure, whatever the publisher made of it.
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception ex) when (ex is not SchemaPublishException)
        {
            // Without the exception itself: its message can contain credentials.
            throw new SchemaPublishException($"{ex.GetType().FullName} was thrown by {publisher.GetType().Name}", isTemporary: true);
        }
    }

    // The random part spreads out instances that started together. The destination can only ask for more time.
    private static TimeSpan DelayAfter(int failures, TimeSpan? retryAfter)
    {
        var delay = FirstDelay * Math.Pow(2, Math.Min(failures - 1, 10));
        delay = (delay < MaxDelay ? delay : MaxDelay) * (1 - Random.Shared.NextDouble() * 0.2);

        var asked = retryAfter ?? TimeSpan.Zero;
        asked = asked < MaxRetryAfter ? asked : MaxRetryAfter;
        return delay > asked ? delay : asked;
    }

    /// <summary>Logs an exception that isn't a failed attempt.</summary>
    public void LogUnexpected(Exception exception) => LogUnexpected(_logger, exception.GetType().FullName);

    private void LogResult(SchemaPublication publication, SchemaPublishResult? result)
    {
        if (result is null)
        {
            LogPublishedOnly(_logger, publication.Scope);
            return;
        }

        LogPublished(_logger, publication.Scope, Names(result.Added), Names(result.Changed));

        if (result.Removed.Count > 0)
            LogRemoved(_logger, publication.Scope, Names(result.Removed), Names(result.RemovedWithoutDeprecation));

        if (result.IncompatibleChanges.Count > 0)
        {
            var changes = string.Join(", ", result.IncompatibleChanges.Take(MaxLoggedChanges).Select(change =>
                $"{change.EventType} {change.Path} ({change.From} to {change.To?.ToString() ?? "removed"})"));
            var others = result.IncompatibleChanges.Count - MaxLoggedChanges;
            LogIncompatible(_logger, publication.Scope, others > 0 ? $"{changes} and {others} more, which the receiver lists as catalog problems" : changes);
        }
    }

    private static string Names(IReadOnlyList<string> eventTypes) => eventTypes.Count == 0 ? "none" : string.Join(", ", eventTypes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Published the schemas of scope '{Scope}'. Added: {Added}. Changed: {Changed}")]
    private static partial void LogPublished(ILogger logger, string scope, string added, string changed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Published the schemas of scope '{Scope}'. What that changed isn't known")]
    private static partial void LogPublishedOnly(ILogger logger, string scope);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Publishing scope '{Scope}' removed events, so rules on them no longer run: {Removed}. Removed without having been deprecated: {RemovedWithoutDeprecation}")]
    private static partial void LogRemoved(ILogger logger, string scope, string removed, string removedWithoutDeprecation);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Publishing scope '{Scope}' changed fields in ways that existing rules may not work with: {Changes}")]
    private static partial void LogIncompatible(ILogger logger, string scope, string changes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The schemas of scope '{Scope}' couldn't be published: {Problem}. Trying again in {Delay}")]
    private static partial void LogFailed(ILogger logger, string scope, string problem, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "The schemas of scope '{Scope}' couldn't be published: {Problem}. There is no other attempt until the application starts again")]
    private static partial void LogRefused(ILogger logger, string scope, string problem);

    [LoggerMessage(Level = LogLevel.Error, Message = "Publishing the schemas stopped because of a {Exception}")]
    private static partial void LogUnexpected(ILogger logger, string? exception);
}
