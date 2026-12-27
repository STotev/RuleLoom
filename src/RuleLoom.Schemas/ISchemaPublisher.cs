namespace RuleLoom.Schemas;

/// <summary>
/// Sends a scope's event schemas somewhere else: to the application that runs the rules, a file, a message bus. RuleLoom comes
/// with HTTP; <c>UsePublisher</c> in <c>AddRuleLoomPublishing</c> sets another one. When to publish, trying again and logging what
/// changed aren't the publisher's concern.
/// </summary>
public interface ISchemaPublisher
{
    /// <summary>
    /// Makes one attempt. Publishing the same schemas again must be harmless: it happens after each start and after failures.
    /// Honour <paramref name="cancellationToken"/>, and limit how long an attempt can take: nothing else does.
    /// </summary>
    /// <returns>What it changed there, or <c>null</c> when the destination can't tell.</returns>
    /// <exception cref="SchemaPublishException">The schemas weren't published. Any other exception counts as a temporary failure,
    /// and only its type is logged, because its message can contain credentials.</exception>
    Task<SchemaPublishResult?> PublishAsync(SchemaPublication publication, CancellationToken cancellationToken);
}

/// <summary>
/// What an <see cref="ISchemaPublisher"/> sends.
/// </summary>
public sealed class SchemaPublication(string scope, string document)
{
    /// <summary>The scope. <c>AddRuleLoomPublishing</c> refuses one that is blank, <c>.</c> or <c>..</c>, or has a
    /// <c>/</c>.</summary>
    public string Scope { get; } = scope;

    /// <summary>All of the scope's events, as the JSON of a <see cref="CatalogDocument"/>.</summary>
    public string Document { get; } = document;
}

/// <summary>
/// Event schemas couldn't be published.
/// </summary>
/// <param name="message">Why. It's logged, so it must not contain credentials.</param>
/// <param name="isTemporary">Whether another attempt can succeed. If not, there is none until the application starts again.</param>
/// <param name="innerException">The cause. Leave it out if it can contain credentials.</param>
public sealed class SchemaPublishException(string message, bool isTemporary, Exception? innerException = null) : Exception(message, innerException)
{
    /// <summary>Whether another attempt can succeed.</summary>
    public bool IsTemporary { get; } = isTemporary;

    /// <summary>How long the destination asked to wait before the next attempt. It can only make the wait longer, up to an
    /// hour.</summary>
    public TimeSpan? RetryAfter { get; init; }
}
