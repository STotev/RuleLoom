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
                LogRejected(logger, scope, source, "The document is too large.");
                return Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "The document is too large.");
            }

            // Refuses an event of another scope, and drops what the document says about source, times and removal.
            snapshot = new CatalogScopeSnapshot(scope, source, Now(http), ReadEvents(body));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            LogRejected(logger, scope, source, ex.Message);
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The body can't be published as the scope's event schemas.",
                detail: ex.Message);
        }
        catch (BadHttpRequestException ex)
        {
            // From the server, e.g. for its own size limit.
            return Results.Problem(statusCode: ex.StatusCode, title: "The body couldn't be read.");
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
            LogRefusedByStore(logger, ex, scope, source);
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The catalog store can't keep these event schemas.",
                detail: "A name may be too long. The reason is in the receiver's log.");
        }

        LogPublished(logger, scope, source, replacement.Added.Count, replacement.Changed.Count, replacement.Removed.Count);

        // Not Results.Ok: the application's JSON options would change the names.
        return Results.Text(new SchemaPublishResult
        {
            Added = replacement.Added,
            Changed = replacement.Changed,
            Removed = replacement.Removed,
            RemovedWithoutDeprecation = [.. replacement.Removed.Where(type => !replacement.Events.Any(e => e.IsDeprecated && e.Key == new EventKey(scope, type)))],
            IncompatibleChanges = replacement.IncompatibleChanges
        }.ToJson(), "application/json");
    }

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

        return document.Events.Count > 0
            ? document.Events
            : throw new JsonException("The document has no events. A scope can't be emptied by publishing.");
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "'{Source}' couldn't publish scope '{Scope}': {Reason}")]
    private static partial void LogRejected(ILogger logger, string scope, string source, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The catalog store refused what '{Source}' published in scope '{Scope}'")]
    private static partial void LogRefusedByStore(ILogger logger, Exception exception, string scope, string source);

    /// <summary>The endpoint's size limit unless the application sets another one.</summary>
    internal sealed class DefaultSizeLimit : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize => 4 * 1024 * 1024;
    }
}
