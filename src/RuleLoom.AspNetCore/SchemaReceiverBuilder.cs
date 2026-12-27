namespace RuleLoom.AspNetCore;

/// <summary>
/// Configures <c>AddRuleLoomReceiver</c>: who may publish event schemas to this application.
/// </summary>
public sealed class SchemaReceiverBuilder
{
    private readonly SchemaReceiver _receiver;

    internal SchemaReceiverBuilder(SchemaReceiver receiver) => _receiver = receiver;

    /// <summary>
    /// Requires an authorization policy that the application defines with <c>AddAuthorization</c>. With several, a caller must meet
    /// all of them. Without any, RuleLoom requires nothing.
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
