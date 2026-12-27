namespace RuleLoom.AspNetCore;

/// <summary>
/// Configures <c>AddRuleLoomReceiver</c>: who may publish event schemas to this application.
/// </summary>
public sealed class SchemaReceiverBuilder
{
    private readonly SchemaReceiver _receiver;

    internal SchemaReceiverBuilder(SchemaReceiver receiver) => _receiver = receiver;

    /// <summary>
    /// Requires an authorization policy of the application (<c>AddAuthorization</c>), and always an authenticated caller. Without one, the application's default
    /// policy applies: any authenticated caller, unless the application changed it. With several, a caller must meet all of them.
    /// </summary>
    public SchemaReceiverBuilder RequireAuthorization(string policy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policy);
        _receiver.Policies.Add(policy);
        return this;
    }
}

/// <summary>What <c>AddRuleLoomReceiver</c> configured, for <c>MapRuleLoomReceiver</c>.</summary>
internal sealed class SchemaReceiver
{
    public List<string> Policies { get; } = [];
}
