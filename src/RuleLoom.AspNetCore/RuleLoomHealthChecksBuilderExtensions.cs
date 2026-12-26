using Microsoft.Extensions.Diagnostics.HealthChecks;
using RuleLoom.AspNetCore;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Adds RuleLoom's health check.
/// </summary>
public static class RuleLoomHealthChecksBuilderExtensions
{
    /// <summary>
    /// Adds a readiness check named <c>ruleloom</c> with the tag <c>ready</c>: unhealthy until the catalog is built, then
    /// healthy. Requires <c>AddRuleLoom</c> on the service collection.
    /// </summary>
    /// <remarks>
    /// Catalog problems and a failed refresh don't make it unhealthy, since rules keep running on the current catalog. They
    /// are in the check's data: <c>problems</c> (the <see cref="RuleLoom.Schemas.CatalogProblem"/>s), and
    /// <c>refreshFailure</c> (the message) with <c>refreshFailedAt</c> until a check of the store succeeds. The check
    /// itself doesn't query the store. <c>refreshFailure</c> is the exception's message as it is, which can name hosts,
    /// databases or users, so don't write the data to a public endpoint.
    /// </remarks>
    public static IHealthChecksBuilder AddRuleLoom(this IHealthChecksBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddCheck<CatalogHealthCheck>("ruleloom", tags: ["ready"]);
    }
}
