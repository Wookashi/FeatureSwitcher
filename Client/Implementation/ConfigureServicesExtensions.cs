using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wookashi.FeatureSwitcher.Client.Abstraction;
using Wookashi.FeatureSwitcher.Client.Abstraction.Models;

namespace Wookashi.FeatureSwitcher.Client.Implementation;

/// <summary>
/// Extension methods to register Feature Switcher with dependency injection.
/// </summary>
public static class ConfigureServicesExtensions
{
    /// <summary>
    /// Registers FeatureManager with the dependency injection container.
    /// Features are registered with the node during service activation.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">
    /// Configuration with application name, environment, node address, and startup behavior.
    /// <see cref="IFeatureSwitcherBasicClientConfiguration.AllowStartWithoutNode"/> controls whether
    /// the host is allowed to start when the node is unreachable during registration.
    /// </param>
    /// <param name="features">List of features to register.</param>
    /// <returns>The service collection for chaining.</returns>
    /// <example>
    /// services.AddFeatureFlags(
    ///     new FeatureSwitcherBasicClientConfiguration(
    ///         applicationName: "MyApp",
    ///         environmentName: "Production",
    ///         nodeAddress: new Uri("http://localhost:8081/")),
    ///     features: new List&lt;IFeatureStateModel&gt;
    ///     {
    ///         new FeatureStateModel("DarkMode", initialState: false),
    ///         new FeatureStateModel("NewCheckout", initialState: true),
    ///     });
    /// </example>
    public static IServiceCollection AddFeatureFlags(
        this IServiceCollection services,
        IFeatureSwitcherBasicClientConfiguration configuration,
        List<IFeatureStateModel> features)
    {
        if (configuration is null)
        {
            throw new ArgumentNullException(nameof(configuration));
        }

        services.AddHttpClient();
        services.AddHttpClient(FeatureManager.NodeHttpClientName, client =>
        {
            client.Timeout = configuration.RequestTimeout;
        });

        services.AddSingleton<FeatureManager>(serviceProvider =>
        {
            var httpClientFactory = serviceProvider.GetRequiredService<IHttpClientFactory>();
            var logger = serviceProvider.GetService<ILogger<FeatureManager>>();

            // Only the built-in configuration can carry the legacy application-name exception.
            var featureManager = new FeatureManager(
                configuration.ApplicationName,
                configuration.EnvironmentName,
                configuration.NodeAddress,
                features,
                httpClientFactory,
                logger,
                configuration.RequestTimeout,
                configuration.CircuitBreakDuration,
                allowLegacyApplicationName: configuration is FeatureSwitcherBasicClientConfiguration { LegacyApplicationNameAllowed: true });

            if (configuration.StateFilePath is { } stateFilePath)
            {
                UseStateFile(featureManager, configuration, stateFilePath,
                    serviceProvider.GetService<ILoggerFactory>()?.CreateLogger<FeatureStateSyncService>());
            }

            return featureManager;
        });

        services.AddSingleton<IFeatureManager>(sp => sp.GetRequiredService<FeatureManager>());
        services.AddSingleton<IHostedService>(sp => new FeatureSwitcherStartupService(
            sp.GetRequiredService<FeatureManager>(),
            configuration.AllowStartWithoutNode,
            sp.GetService<ILogger<FeatureSwitcherStartupService>>()));

        // After the startup service, so the first synchronization runs once registration was attempted.
        if (configuration.StateFilePath is { } path)
        {
            services.AddSingleton<IHostedService>(sp => new FeatureStateSyncService(
                sp.GetRequiredService<FeatureManager>(),
                configuration.ApplicationName,
                configuration.EnvironmentName,
                path,
                configuration.StateSyncInterval,
                sp.GetService<ILogger<FeatureStateSyncService>>()));
        }

        return services;
    }

    /// <summary>Takes the states from the state file at startup, if it can be used (ADR 0009).</summary>
    private static void UseStateFile(
        FeatureManager featureManager,
        IFeatureSwitcherBasicClientConfiguration configuration,
        string stateFilePath,
        ILogger? logger)
    {
        logger ??= Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        var now = DateTimeOffset.UtcNow;
        var result = FeatureStateFile.Read(
            stateFilePath, configuration.ApplicationName, configuration.EnvironmentName, configuration.MaxStateFileAge, now);

        if (result.States is null)
        {
            if (result.Missing)
            {
                logger.LogInformation(
                    "State file {StateFilePath} does not exist yet; it is written at the first synchronization with the Node. Until the Node answers, features use their initial states.",
                    stateFilePath);
            }
            else
            {
                logger.LogWarning(
                    "State file {StateFilePath} is not used because {Problem}. Until the Node answers, features use their initial states.",
                    stateFilePath, result.Problem);
            }

            return;
        }

        var applied = featureManager.UseStatesFromFile(result.States, result.SynchronizedAt!.Value);
        logger.LogInformation(
            "Took the states of {Applied} feature(s) from the state file {StateFilePath}, synchronized at {SynchronizedAt:u} ({Age} ago). They are used until the Node answers.",
            applied, stateFilePath, result.SynchronizedAt.Value, now - result.SynchronizedAt.Value);
    }
}
