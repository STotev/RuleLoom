using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace RuleLoom.Extensions.DependencyInjection;

/// <summary>
/// Checks the schemas when the host starts, and publishes them in the background once it has started.
/// </summary>
internal sealed class SchemaPublishingHostedService(IServiceProvider services, SchemaPublishingConfiguration configuration, SchemaPublishingRunner runner) : BackgroundService
{
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        runner.Prepare();
        return configuration.IsOnDemand ? Task.CompletedTask : base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // An application that doesn't get to run must not replace the schemas of the one that does.
        if (services.GetService<IHostApplicationLifetime>() is { } lifetime)
        {
            using var started = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStarted, stoppingToken);
            await Task.Delay(Timeout.Infinite, started.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        try
        {
            stoppingToken.ThrowIfCancellationRequested();
            await runner.PublishWithRetriesAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // The next start publishes again.
        }
        catch (Exception ex)
        {
            // Thrown from here, it would stop the host.
            runner.LogUnexpected(ex);
        }
    }
}
