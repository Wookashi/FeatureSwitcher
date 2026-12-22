namespace Wookashi.FeatureSwitcher.Node.Api.Security;

/// <summary>
/// Learns the Manager's signing keys right after startup, so the first Manager request does not wait
/// for a fetch, and then fetches them again every <see cref="ManagerKeyProvider.KeyRefreshInterval"/>, so
/// keys the Manager retired stop being trusted. Runs in the background: startup never waits for the
/// Manager, and a failure only means the keys are fetched on the first Manager request instead.
/// </summary>
internal sealed class ManagerKeyBootstrapHostedService(
    ManagerKeyProvider keys, TimeProvider timeProvider, ILogger<ManagerKeyBootstrapHostedService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (keys.AllowUnsignedRequestsUntilManagerSigns)
        {
            logger.LogWarning("ManagerSettings:AllowUnsignedRequestsUntilManagerSigns is on: requests without the Manager's signature are accepted while the Manager does not sign. Turn it off once the Manager is upgraded");
        }

        if (!keys.CanFetchKeys)
        {
            logger.LogError("ManagerSettings:Url is not set, so the Manager's signing keys cannot be fetched and requests to the Manager endpoints are refused");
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

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(ManagerKeyProvider.KeyRefreshInterval, timeProvider, stoppingToken);
                await keys.RefreshKeysAsync();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not refresh the Manager signing keys; the known keys are kept");
            }
        }
    }
}
