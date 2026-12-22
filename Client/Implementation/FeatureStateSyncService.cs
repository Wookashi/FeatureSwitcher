using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wookashi.FeatureSwitcher.Client.Abstraction.Exceptions;

namespace Wookashi.FeatureSwitcher.Client.Implementation;

/// <summary>
/// Synchronizes the feature states from the Node into the state file once after startup and then every
/// interval (ADR 0009). It runs separately from feature checks: they never write the file, and a failure here
/// never reaches the application.
/// </summary>
internal sealed class FeatureStateSyncService : IHostedService
{
    private readonly FeatureManager _featureManager;
    private readonly string _applicationName;
    private readonly string _environmentName;
    private readonly string _stateFilePath;
    private readonly TimeSpan _interval;
    private readonly ILogger<FeatureStateSyncService> _logger;
    private readonly CancellationTokenSource _stopping = new();
    private Task? _loop;

    // Whether the last attempt wrote the file. The first successful write, and the first one after a failure,
    // are logged at Information so the log shows the file works; the routine ones after that at Debug.
    private bool _lastWriteSucceeded;

    // An older Node is reported once; synchronization keeps trying every interval, so the file starts being
    // written as soon as the Node is updated, without restarting the application.
    private bool _olderNodeReported;

    // A file that cannot be written usually stays so (permissions, a read-only folder), so the warning with
    // the fix is logged once; repeated failures go to Debug until a write succeeds again.
    private bool _writeFailureReported;

    // Another process can hold the file for a moment (an antivirus scanner, a backup or indexing tool; on Windows
    // also the helper file File.Replace creates). Such a write is retried a few times right away instead of
    // waiting a whole interval. Found on IIS: about 1 in 12 writes failed during frequent pool recycles.
    internal static readonly IReadOnlyList<TimeSpan> DefaultWriteRetryDelays =
        [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1)];

    private readonly IReadOnlyList<TimeSpan> _writeRetryDelays;
    private readonly Action<string, FeatureStateFile.Content> _write;

    public FeatureStateSyncService(
        FeatureManager featureManager,
        string applicationName,
        string environmentName,
        string stateFilePath,
        TimeSpan interval,
        ILogger<FeatureStateSyncService>? logger = null,
        IReadOnlyList<TimeSpan>? writeRetryDelays = null,
        Action<string, FeatureStateFile.Content>? write = null)
    {
        _writeRetryDelays = writeRetryDelays ?? DefaultWriteRetryDelays;
        _write = write ?? FeatureStateFile.Write;
        _featureManager = featureManager;
        _applicationName = applicationName;
        _environmentName = environmentName;
        _stateFilePath = stateFilePath;
        _interval = interval;
        _logger = logger ?? NullLogger<FeatureStateSyncService>.Instance;
    }

    /// <summary>Completes when the background loop has ended; for tests.</summary>
    internal Task Completion => _loop ?? Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Runs in the background so startup does not wait for the Node or the disk.
        _loop = Task.Run(() => RunAsync(_stopping.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        try
        {
            await Completion;
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }

        _stopping.Dispose();
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await SynchronizeOnceAsync(stoppingToken);
            await Task.Delay(_interval, stoppingToken);
        }
    }

    /// <summary>One synchronization attempt; never throws for Node or disk problems, only logs them.</summary>
    internal async Task SynchronizeOnceAsync(CancellationToken stoppingToken)
    {
        IReadOnlyDictionary<string, bool>? states;
        try
        {
            states = await _featureManager.SynchronizeStatesAsync(stoppingToken);
        }
        catch (NodeUnreachableException ex)
        {
            _logger.LogWarning(
                "Feature states were not synchronized into the state file {StateFilePath}: {Reason}. The file keeps the previous states; next attempt in {Interval}.",
                _stateFilePath, LogText.Reason(ex), _interval);
            _lastWriteSucceeded = false;
            return;
        }

        if (states is null)
        {
            if (!_olderNodeReported)
            {
                _logger.LogWarning(
                    "The Node does not support state synchronization (an older version), so the state file {StateFilePath} is not written. " +
                    "Update the Node to use the state file; this is checked again every {Interval} and the file is written once the Node supports it, " +
                    "without restarting the application. Feature checks are not affected.",
                    _stateFilePath, _interval);
                _olderNodeReported = true;
            }
            else
            {
                _logger.LogDebug(
                    "The Node still does not support state synchronization, so the state file {StateFilePath} is not written; next check in {Interval}.",
                    _stateFilePath, _interval);
            }

            _lastWriteSucceeded = false;
            return;
        }

        _olderNodeReported = false;

        var content = new FeatureStateFile.Content
        {
            FormatVersion = FeatureStateFile.CurrentFormatVersion,
            ApplicationName = _applicationName,
            EnvironmentName = _environmentName,
            SynchronizedAt = DateTimeOffset.UtcNow,
            States = new Dictionary<string, bool>(states.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal),
        };

        try
        {
            await WriteWithRetriesAsync(content, stoppingToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            if (_writeFailureReported)
            {
                _logger.LogDebug(
                    "Feature states could still not be written to the state file {StateFilePath}: {Reason}",
                    _stateFilePath, ex.Message);
            }
            else
            {
                _logger.LogWarning(
                    "Feature states could not be written to the state file {StateFilePath}: {Reason}. Without the file the application " +
                    "cannot start while the Node is unavailable; feature checks are not affected. {Fix} Writing is retried every {Interval}.",
                    _stateFilePath, LogText.Reason(ex), ex is UnauthorizedAccessException ? FeatureStateFile.WriteFixHint() : FeatureStateFile.LockedFileHint(),
                    _interval);
                _writeFailureReported = true;
            }

            _lastWriteSucceeded = false;
            return;
        }

        _writeFailureReported = false;
        if (_lastWriteSucceeded)
        {
            _logger.LogDebug("Synchronized {Count} feature state(s) into the state file {StateFilePath}", states.Count, _stateFilePath);
        }
        else
        {
            _logger.LogInformation(
                "Saved the states of {Count} feature(s) from the Node to the state file {StateFilePath}. It is refreshed every {Interval} and used at startup when the Node is unavailable.",
                states.Count, _stateFilePath, _interval);
            _lastWriteSucceeded = true;
        }
    }

    /// <summary>
    /// Writes the file, retrying an IOException (usually the file held by another process for a moment) after
    /// each of the retry delays. A missing permission (UnauthorizedAccessException) is not retried: it stays.
    /// </summary>
    private async Task WriteWithRetriesAsync(FeatureStateFile.Content content, CancellationToken stoppingToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                _write(_stateFilePath, content);
                return;
            }
            catch (IOException ex) when (attempt < _writeRetryDelays.Count && !stoppingToken.IsCancellationRequested)
            {
                _logger.LogDebug(
                    "Writing the state file {StateFilePath} failed ({Reason}); retrying in {Delay}",
                    _stateFilePath, ex.Message, _writeRetryDelays[attempt]);
                await Task.Delay(_writeRetryDelays[attempt], stoppingToken);
            }
        }
    }
}
