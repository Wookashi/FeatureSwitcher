namespace Wookashi.FeatureSwitcher.Manager.Api.Services.NodeAuth;

/// <summary>
/// Makes sure a node signing key exists at startup and rotates it on schedule. Failures are only
/// logged: signing creates a missing key on demand, so nothing here can stop the Manager from
/// talking to its nodes.
/// </summary>
internal sealed class NodeSigningKeyHostedService : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private readonly NodeSigningKeyService _keyService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NodeSigningKeyHostedService> _logger;

    public NodeSigningKeyHostedService(NodeSigningKeyService keyService, TimeProvider timeProvider, ILogger<NodeSigningKeyHostedService> logger)
    {
        _keyService = keyService;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _keyService.RotateIfDue();
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Node signing key check failed; retrying in {Interval}", CheckInterval);
            }

            try
            {
                await Task.Delay(CheckInterval, _timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
