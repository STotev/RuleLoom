using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RuleLoom.Schemas;

namespace RuleLoom.AspNetCore;

/// <summary><c>PUT {prefix}/scopes/{scope}</c>: replaces the scope's event schemas with the ones in the body.</summary>
internal static partial class PublishEndpoint
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Both are repeated for every field that a publish removes or retypes: in the store, the answer and the hosts' catalogs.
    // Otherwise a small document could grow to gigabytes there. The EF Core store keeps names of the same length.
    private const int MaxPathLength = 500;
    private const int MaxNameLength = 256;

    // Of the path and the event's name, over all fields. The producer's limit for the answer depends on it.
    private const int MaxTotalLength = 1_000_000;

    private const int MaxReasonLength = 500;
    private const string TooLarge = "The document is too large.";

    public static async Task<IResult> HandleAsync(HttpContext http, string scope, Func<HttpContext, string, ValueTask<string?>> getSource)
    {
        // Before anything of the body is read. The source comes from here only.
        var source = await getSource(http, scope);
        if (string.IsNullOrWhiteSpace(source))
        {
            return http.User.Identity?.IsAuthenticated == true
                ? Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The caller may not publish this scope.")
                : Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "The caller isn't authenticated.");
        }

        var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("RuleLoom.Publishing");
        CatalogScopeSnapshot snapshot;

        try
        {
            if (await ReadBodyAsync(http) is not { } body)
            {
                LogRejected(logger, scope, source, TooLarge);
                return Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: TooLarge);
            }

            // Refuses an event of another scope, and drops what the document says about source, times and removal.
            snapshot = new CatalogScopeSnapshot(scope, source, Now(http), ReadEvents(body));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            var reason = Shorten(ex.Message);
            LogRejected(logger, scope, source, reason);
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The body can't be published as the scope's event schemas.",
                detail: reason);
        }
        catch (BadHttpRequestException ex)
        {
            // From the server. Without a Content-Length, Kestrel notices before ReadBodyAsync that the body is too large.
            var title = ex.StatusCode == StatusCodes.Status413PayloadTooLarge ? TooLarge : "The body couldn't be read.";
            LogRejected(logger, scope, source, title);
            return Results.Problem(statusCode: ex.StatusCode, title: title);
        }

        ScopeReplacement replacement;

        try
        {
            replacement = await http.RequestServices.GetRequiredService<ICatalogStore>().ReplaceScopeAsync(snapshot, cancellationToken: http.RequestAborted);
        }
        catch (ScopeOwnershipException ex)
        {
            // The owner's name is for the log only.
            LogRejected(logger, scope, source, ex.Message);
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "The scope belongs to another source.",
                detail: ex.Owner is null
                    ? "It has events that are defined in a host's code."
                    : "It can only be handed over in a host's code, with ReassignScopeAsync.");
        }
        catch (ArgumentException ex)
        {
            LogRefusedByStore(logger, scope, source, Shorten(ex.Message));
            LogStoreException(logger, ex, scope);
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The catalog store can't keep these event schemas.",
                detail: "A name may be too long or contain a NUL character. The reason is in the receiver's log.");
        }

        var deprecated = replacement.Events.Where(e => e.IsDeprecated).Select(e => e.Key).ToHashSet();
        string[] removedWithoutDeprecation = [.. replacement.Removed.Where(type => !deprecated.Contains(new EventKey(scope, type)))];

        LogPublished(logger, scope, source, replacement.Added.Count, replacement.Changed.Count, replacement.Removed.Count);

        // By name here too: the answer can be lost, and the producer's next attempt changes nothing.
        if (replacement.Removed.Count > 0)
        {
            LogRemoved(logger, scope, source, string.Join(", ", replacement.Removed),
                removedWithoutDeprecation.Length == 0 ? "none" : string.Join(", ", removedWithoutDeprecation));
        }

        // Not Results.Ok: the application's JSON options would change the names.
        return Results.Text(new SchemaPublishResult
        {
            Added = replacement.Added,
            Changed = replacement.Changed,
            Removed = replacement.Removed,
            RemovedWithoutDeprecation = removedWithoutDeprecation,
            IncompatibleChanges = replacement.IncompatibleChanges
        }.ToJson(), "application/json");
    }

    // A message can quote a name as long as the document.
    private static string Shorten(string text, int length = MaxReasonLength) => text.Length <= length ? text : $"{text[..length]}...";

    private static DateTimeOffset Now(HttpContext http) =>
        (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();

    private static IReadOnlyList<EventSchemaDefinition> ReadEvents(string json)
    {
        var document = CatalogDocument.Parse(json);

        if (document.TimeZone is not null || document.Contexts.Count + document.Variables.Count + document.Operators.Count +
            document.Actions.Count + document.Problems.Count > 0)
        {
            throw new JsonException("Only events can be published: the document's other sections must be empty.");
        }

        if (document.Events.Count == 0)
            throw new JsonException("The document has no events. A scope can't be emptied by publishing.");

        CheckNames(document.Events);
        return document.Events;
    }

    private static void CheckNames(IReadOnlyList<EventSchemaDefinition> events)
    {
        var total = 0;

        foreach (var schema in events)
        {
            if (schema.EventType.Length > MaxNameLength)
                throw new JsonException($"The name of event '{Shorten(schema.EventType, 100)}' is longer than {MaxNameLength} characters.");

            foreach (var field in schema.Fields)
                Check(schema.EventType, field, field.Name);
        }

        // The path is written as in rules.
        void Check(string eventType, FieldDefinition field, string path)
        {
            if (path.Length > MaxPathLength)
                throw new JsonException($"Event '{eventType}' has a field path longer than {MaxPathLength} characters: '{Shorten(path, 100)}'.");

            total += eventType.Length + path.Length;
            if (total > MaxTotalLength)
            {
                throw new JsonException(string.Create(CultureInfo.InvariantCulture,
                    $"The document has too many fields: their paths, each with its event's name, add up to more than {MaxTotalLength:N0} characters."));
            }

            // One field can match many old ones that differ only in case, and it's repeated for each.
            if (field.ReplacedBy is { } replacement && (replacement.Length > MaxPathLength || replacement.Any(char.IsControl)))
            {
                throw new JsonException(
                    $"The replacement of field '{Shorten(path, 100)}' of event '{eventType}' is longer than {MaxPathLength} characters or contains control characters.");
            }

            if (field.Items is { } items)
                Check(eventType, items, $"{path}[]");

            foreach (var nested in field.Fields)
                Check(eventType, nested, $"{path}.{nested.Name}");
        }
    }

    /// <summary>The body as text; <c>null</c> when it's larger than the endpoint's limit.</summary>
    private static async Task<string?> ReadBodyAsync(HttpContext http)
    {
        // Counted here too: not every server enforces the limit.
        var limit = http.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize ?? long.MaxValue;
        if (http.Request.ContentLength > limit)
            return null;

        using var body = new MemoryStream();
        var chunk = new byte[16 * 1024];

        while (await http.Request.Body.ReadAsync(chunk, http.RequestAborted) is > 0 and var count)
        {
            if (body.Length + count > limit)
                return null;

            body.Write(chunk, 0, count);
        }

        body.Position = 0;
        using var reader = new StreamReader(body, StrictUtf8);

        try
        {
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            throw new JsonException("The body isn't UTF-8 text.");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "'{Source}' published scope '{Scope}': {Added} events added, {Changed} changed, {Removed} removed")]
    private static partial void LogPublished(ILogger logger, string scope, string source, int added, int changed, int removed);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "'{Source}' removed events of scope '{Scope}', so rules on them no longer run: {Removed}. Removed without having been deprecated: {RemovedWithoutDeprecation}")]
    private static partial void LogRemoved(ILogger logger, string scope, string source, string removed, string removedWithoutDeprecation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "'{Source}' couldn't publish scope '{Scope}': {Reason}")]
    private static partial void LogRejected(ILogger logger, string scope, string source, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The catalog store refused what '{Source}' published in scope '{Scope}': {Reason}")]
    private static partial void LogRefusedByStore(ILogger logger, string scope, string source, string reason);

    // Its stack trace, in case it's a mistake in the store.
    [LoggerMessage(Level = LogLevel.Debug, Message = "The catalog store's exception for scope '{Scope}'")]
    private static partial void LogStoreException(ILogger logger, Exception exception, string scope);

    /// <summary>The endpoint's size limit unless the application sets another one.</summary>
    internal sealed class DefaultSizeLimit : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize => 1024 * 1024;
    }
}
