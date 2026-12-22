using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wookashi.FeatureSwitcher.Client.Abstraction.Exceptions;

namespace Wookashi.FeatureSwitcher.Client.Implementation;

/// <summary>
/// Registers the features on the Node at startup. When the Node is unavailable and the states were read from
/// the state file, the host starts on them and registration is retried in the background until it succeeds
/// (ADR 0009). Without states from the file, the failure stops the host: the application never runs on the
/// initial states of all its features.
/// </summary>
internal sealed class FeatureSwitcherStartupService : IHostedService
{
    // The Node is expected to run close to the application, so retry quickly at first.
    internal static readonly IReadOnlyList<TimeSpan> DefaultRetryDelays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(60),
    ];

    // While retrying with the longest delay, a warning is logged only every this many attempts.
    private const int AttemptsPerWarning = 10;

    private readonly FeatureManager _featureManager;
    private readonly bool _stateFileEnabled;
    private readonly ILogger<FeatureSwitcherStartupService> _logger;
    private readonly IReadOnlyList<TimeSpan> _retryDelays;
    private readonly CancellationTokenSource _stopping = new();
    private Task? _retryTask;

    public FeatureSwitcherStartupService(
        FeatureManager featureManager,
        bool stateFileEnabled = false,
        ILogger<FeatureSwitcherStartupService>? logger = null,
        IReadOnlyList<TimeSpan>? retryDelays = null)
    {
        _featureManager = featureManager;
        _stateFileEnabled = stateFileEnabled;
        _logger = logger ?? NullLogger<FeatureSwitcherStartupService>.Instance;
        _retryDelays = retryDelays is { Count: > 0 } ? retryDelays : DefaultRetryDelays;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _featureManager.RegisterFeaturesOnNodeAsync(cancellationToken);
        }
        catch (Exception ex) when (IsTransient(ex))
        {
            // The state file, when used, was read when the FeatureManager was created, i.e. before this runs.
            if (_featureManager.StatesFromFileSynchronizedAt is not { } synchronizedAt)
            {
                _logger.LogError(
                    "Feature registration failed at startup and the application does not start: {Reason}. " +
                    "Without the Node it starts only on the states from the state file, and {StateFile}. {Restart}",
                    LogText.Reason(ex),
                    _stateFileEnabled
                        ? "there is no usable one (see the state file entry above)"
                        : "the state file is turned off (useStateFile: false)",
                    RestartHint(stateFileEnabled: _stateFileEnabled));
                throw;
            }

            _logger.LogWarning(
                ex,
                "Feature registration failed at startup. The application starts on the states from the state file " +
                "synchronized at {SynchronizedAt:u} and uses them until the Node is reachable (features missing from " +
                "the file use their initial states, and so do features new to the Node until registration succeeds). " +
                "Registration is retried in the background.",
                synchronizedAt);
            _retryTask = Task.Run(() => RetryRegistrationAsync(_stopping.Token));
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        if (_retryTask is not null)
        {
            try
            {
                await _retryTask;
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown.
            }
        }

        _stopping.Dispose();
    }

    private async Task RetryRegistrationAsync(CancellationToken stoppingToken)
    {
        var elapsed = Stopwatch.StartNew();
        for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
        {
            await Task.Delay(_retryDelays[Math.Min(attempt - 1, _retryDelays.Count - 1)], stoppingToken);

            try
            {
                await _featureManager.RegisterFeaturesOnNodeAsync(stoppingToken, LogLevel.Debug);
                _logger.LogInformation(
                    "Features registered on the Node after {Attempts} background attempt(s), {Elapsed:hh\\:mm\\:ss} after startup",
                    attempt, elapsed.Elapsed);
                return;
            }
            catch (Exception ex) when (IsTransient(ex) && !stoppingToken.IsCancellationRequested)
            {
                if (attempt < _retryDelays.Count || attempt % AttemptsPerWarning == 0)
                {
                    _logger.LogWarning(
                        "Feature registration still failing (attempt {Attempt}, {Elapsed:hh\\:mm\\:ss} since startup): {Reason}",
                        attempt, elapsed.Elapsed, ex.Message);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The Node answered with an error that retrying won't fix (e.g. environment mismatch).
                _logger.LogError(ex, "Feature registration failed and will not be retried: {Reason}", ex.Message);
                return;
            }
        }
    }

    // Unreachable Node or a server-side error; a 4xx answer (wrong environment, invalid request) is final.
    /// <summary>
    /// How the application gets started again after a failed start, for the log. IIS sets APP_POOL_ID in its
    /// worker processes; there, with in-process hosting, a worker process whose application failed to start
    /// keeps answering HTTP 500.30 until the pool is recycled, even after the Node is back.
    /// </summary>
    internal static string RestartHint(string? appPoolId = null, bool stateFileEnabled = true)
    {
        appPoolId ??= Environment.GetEnvironmentVariable("APP_POOL_ID");
        if (string.IsNullOrEmpty(appPoolId))
        {
            return "Start it again once the Node answers (a restart policy does it automatically).";
        }

        var hint = $"IIS does not start the application again by itself: once the Node answers, recycle application pool '{appPoolId}' " +
                   $"(PowerShell: Restart-WebAppPool '{appPoolId}').";
        // With the state file turned off no pool setting lets the application start without the Node.
        return stateFileEnabled
            ? hint + " To start without the Node next time, the application needs a state file, which it writes while it runs " +
                     $"with the Node; for that, if not done yet, {FeatureStateFile.IisProfileFix(appPoolId)}."
            : hint;
    }

    private static bool IsTransient(Exception ex) =>
        ex is NodeUnreachableException || ex is RegistrationException { Code: >= 500 };
}
