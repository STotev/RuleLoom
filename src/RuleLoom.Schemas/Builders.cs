using System.Linq.Expressions;

namespace RuleLoom.Schemas;

/// <summary>
/// Describes the event: returned by <see cref="EventSchema{T}"/>'s <c>Event(...)</c>.
/// </summary>
public sealed class EventBuilder
{
    internal string? ConfiguredLabel { get; private set; }
    internal string? ConfiguredDescription { get; private set; }
    internal bool IsDeprecated { get; private set; }
    internal string? DeprecationReason { get; private set; }

    internal EventBuilder(string eventType) => EventType = eventType;

    internal string EventType { get; }

    /// <summary>A readable name for authoring UIs (written as <c>title</c>).</summary>
    public EventBuilder Label(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ConfiguredLabel = label;
        return this;
    }

    /// <summary>A longer explanation of the event.</summary>
    public EventBuilder Description(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ConfiguredDescription = description;
        return this;
    }

    /// <summary>
    /// Announces that the event is going away (written as <c>deprecated</c>): rules on it stay valid, with a warning.
    /// </summary>
    /// <param name="reason">Why, or what to use instead; shown to rule authors.</param>
    public EventBuilder Deprecated(string? reason = null)
    {
        if (reason is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        IsDeprecated = true;
        DeprecationReason = reason ?? DeprecationReason;
        return this;
    }
}

/// <summary>
/// Configures a field: returned by <c>Field(...)</c>. Configuring the same field again changes the same settings.
/// </summary>
public sealed class FieldBuilder
{
    private readonly FieldConfiguration _configuration;

    internal FieldBuilder(FieldConfiguration configuration) => _configuration = configuration;

    /// <summary>A readable name for authoring UIs (written as <c>title</c>).</summary>
    public FieldBuilder Label(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        _configuration.Label = label;
        return this;
    }

    /// <summary>A longer explanation of the field.</summary>
    public FieldBuilder Description(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        _configuration.Description = description;
        return this;
    }

    /// <summary>
    /// Announces that the field is going away (written as <c>deprecated</c>): rules that use it stay valid, with a
    /// warning. To name the field that replaces it, use <c>Field(o =&gt; o.New, deprecates: o =&gt; o.Old)</c> in the event's
    /// schema, alone or together with this.
    /// </summary>
    /// <param name="reason">Why, or what to use instead; shown to rule authors.</param>
    public FieldBuilder Deprecated(string? reason = null)
    {
        if (reason is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        _configuration.IsDeprecated = true;
        _configuration.DeprecationReason = reason ?? _configuration.DeprecationReason;
        return this;
    }

    /// <summary>Leaves the field out of the schema, so rules can't use it.</summary>
    public FieldBuilder Ignore()
    {
        _configuration.Ignored = true;
        return this;
    }
}

/// <summary>
/// Describes a context the event relates to: returned by <see cref="EventSchema{T}"/>'s <c>Context(...)</c>.
/// </summary>
/// <typeparam name="T">The event's subject type.</typeparam>
public sealed class ContextBuilder<T>
{
    internal ContextBuilder(string name) => Name = name;

    internal string Name { get; }
    internal string? ConfiguredLabel { get; private set; }
    internal string? ConfiguredDescription { get; private set; }
    internal LambdaExpression? Reference { get; private set; }
    internal string? Provider { get; private set; }

    /// <summary>A readable name for authoring UIs (written as <c>title</c>).</summary>
    public ContextBuilder<T> Label(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ConfiguredLabel = label;
        return this;
    }

    /// <summary>A longer explanation of the context.</summary>
    public ContextBuilder<T> Description(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ConfiguredDescription = description;
        return this;
    }

    /// <summary>
    /// Which registered context provider loads this context, when it isn't the one registered under the context's own
    /// name. Lets one provider serve several contexts, e.g. <c>Context("fromAccount").LoadedBy("account")</c> and
    /// <c>Context("toAccount").LoadedBy("account")</c>.
    /// </summary>
    public ContextBuilder<T> LoadedBy(string providerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        Provider = providerName;
        return this;
    }

    /// <summary>
    /// How the event refers to the context: a subject property (<c>o =&gt; o.CustomerId</c>) or, for a composite
    /// reference, an anonymous object of properties (<c>o =&gt; new { o.Address.Country, o.Address.Postcode }</c>). The
    /// engine resolves it from the event and passes it to the context provider. Calling it again replaces it.
    /// </summary>
    public ContextBuilder<T> ReferencedBy<TReference>(Expression<Func<T, TReference>> reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        PropertyChains.FromReference(reference);
        Reference = reference;
        return this;
    }
}

/// <summary>
/// Describes the event's subject, the entity it's about: returned by <see cref="EventSchema{T}"/>'s <c>Subject(...)</c>.
/// </summary>
public sealed class SubjectBuilder
{
    internal SubjectBuilder(LambdaExpression identity) => Identity = identity;

    internal LambdaExpression Identity { get; }
    internal string? Provider { get; private set; }

    /// <summary>
    /// The registered context provider that loads the subject as it is now, given its identity as the request's
    /// reference, so a scheduled action is checked and run against current data when it's due.
    /// </summary>
    public SubjectBuilder LoadedBy(string providerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        Provider = providerName;
        return this;
    }
}
