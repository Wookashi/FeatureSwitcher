namespace Wookashi.FeatureSwitcher.Node.Api.Security;

/// <summary>
/// Learns the Manager's signing keys right after startup, so the first Manager request does not wait
/// for a fetch. Runs in the background: startup never waits for the Manager, and a failure only means
/// the keys are fetched on the first Manager request instead.
/// </summary>
internal sealed class ManagerKeyBootstrapHostedService(ManagerKeyProvider keys, ILogger<ManagerKeyBootstrapHostedService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!keys.IsVerificationEnabled)
        {
            logger.LogWarning("ManagerSettings:Url is not set; requests to the Manager endpoints are not verified");
            return;
        }

        try
        {
            await keys.InitializeAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not initialize the Manager signing keys; they will be fetched on the first Manager request");
        }
    }
}
