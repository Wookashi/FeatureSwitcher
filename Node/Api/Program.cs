using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.OpenApi;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Node.Abstraction.Infrastructure.Exceptions;
using Wookashi.FeatureSwitcher.Node.Api.Configuration;
using Wookashi.FeatureSwitcher.Node.Api.HealthChecks;
using Wookashi.FeatureSwitcher.Node.Api.Models;
using Wookashi.FeatureSwitcher.Node.Api.Security;
using Wookashi.FeatureSwitcher.Node.Api.Services;
using Wookashi.FeatureSwitcher.Node.Database.Extensions;
using Wookashi.FeatureSwitcher.Shared.Abstraction.Json;
using Wookashi.FeatureSwitcher.Shared.Abstraction.Logger;
using Wookashi.FeatureSwitcher.Shared.Abstraction.Models;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
// Timestamps go out as UTC ("…Z") so consumers don't read them as local time.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new UtcDateTimeJsonConverter()));
builder.Services.Configure<ManagerSettings>(
    builder.Configuration.GetSection("ManagerSettings"));
builder.Services.Configure<NodeConfiguration>(
    builder.Configuration.GetSection("NodeConfiguration"));
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Wookashi Feature Switcher Node API",
        Version = "v1",
        Description =
            "Endpoints tagged **Client** are used by client applications and work from here. The others " +
            "accept only requests signed by this node's Manager and answer 401 here; use the Manager's API " +
            "(`/api/nodes/{nodeId}/…`) for them.",
    });
    options.OperationFilter<ManagerSignatureOperationFilter>();
});
var dbConnectionString = builder.Configuration["NodeConfiguration:ConnectionString"] ?? string.Empty;
builder.Services.AddDatabase(dbConnectionString);
builder.Services.AddHealthCheckElements();
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("Manager", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient("ManagerHealthCheck", client =>
{
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddHttpClient(ManagerKeyProvider.HttpClientName, client =>
{
    client.Timeout = ManagerKeyProvider.FetchTimeout;
});
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ManagerKeyProvider>();
builder.Services.AddHostedService<ManagerKeyBootstrapHostedService>();
builder.Services.AddHostedService<ManagerRegistrationHostedService>();
builder.Services.AddHostedService<SoftDeleteSweepHostedService>();
builder.Services.AddHostedService<RuntimeDiagnosticsHostedService>();
builder.Services.AddHostedService<FeatureUsageFlushHostedService>();

//Console logs configuration
builder.Logging.ClearProviders();
builder.Logging.AddConsoleFormatter<MinimalConsoleFormatter, ConsoleFormatterOptions>();
builder.Logging.AddConsole(options => {
    options.FormatterName = "minimal";
});

var app = builder.Build();

var nodeConfig = builder.Configuration.GetSection("NodeConfiguration").Get<NodeConfiguration>();
var nodeEnvironment = nodeConfig?.Environment ?? "FailConfigurationSetting";
var managerSettings = builder.Configuration.GetSection("ManagerSettings").Get<ManagerSettings>();

var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
// Category must fall under "Wookashi.FeatureSwitcher" — otherwise the "Default: Warning" filter drops
// every Information entry logged here, including the endpoint logs below.
var logger = loggerFactory.CreateLogger("Wookashi.FeatureSwitcher.Node.Api");
logger.LogInformation("=== Node API Starting ===");
logger.LogInformation("Version: {Version}", Wookashi.FeatureSwitcher.Node.Api.HealthChecks.ConfigurationExtensions.AppVersion);
logger.LogInformation("Environment: {Environment}", app.Environment.EnvironmentName);
logger.LogInformation("Node Environment: {NodeEnvironment}", nodeEnvironment);
logger.LogInformation("Node Name: {NodeName}", nodeConfig?.Name ?? "(not set)");
logger.LogInformation("Node Address: {NodeAddress}", nodeConfig?.Address ?? "(not set)");
logger.LogInformation("Manager URL: {ManagerUrl}", managerSettings?.Url ?? "(not set)");
logger.LogInformation("Manager Username: {Username}", string.IsNullOrEmpty(managerSettings?.Username) ? "(not set)" : managerSettings.Username);
logger.LogInformation("Hide features missing from registration: {HideFeaturesMissingFromRegistration}",
    nodeConfig?.HideFeaturesMissingFromRegistration ?? true);
logger.LogInformation("Database: {ConnectionString}", string.IsNullOrEmpty(dbConnectionString) ? "(in-memory)" : $"{dbConnectionString} (configured)");
logger.LogInformation("============================");

// Configure the HTTP request pipeline.

// Outermost: log unhandled exceptions together with the request that caused them (Kestrel's own
// entry only carries a connection id) and answer with a ProblemDetails 500 instead of an empty one.
// A database locked by another writer is transient, so it is answered with 503 + Retry-After instead.
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        logger.LogDebug("Request {Method} {Path} aborted by the client", context.Request.Method, context.Request.Path);
    }
    catch (Exception ex) when (ex.IsDatabaseBusy())
    {
        logger.LogWarning(ex, "Database busy while processing {Method} {Path}; responding with 503", context.Request.Method, context.Request.Path);

        if (context.Response.HasStarted)
        {
            throw;
        }

        context.Response.Clear();
        context.Response.Headers.RetryAfter = "5";
        await Results.Problem(
                title: "Database busy",
                detail: "The node database is temporarily locked by another write. Retry shortly.",
                statusCode: StatusCodes.Status503ServiceUnavailable)
            .ExecuteAsync(context);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Unhandled exception while processing {Method} {Path}", context.Request.Method, context.Request.Path);

        if (context.Response.HasStarted)
        {
            throw;
        }

        context.Response.Clear();
        await Results.Problem(
                title: "Internal server error",
                detail: "The node failed to process the request. See the node logs for details.",
                statusCode: StatusCodes.Status500InternalServerError)
            .ExecuteAsync(context);
    }
});

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

if (dbConnectionString != string.Empty)
{
    app.MigrateDatabase(logger);
}

// With hiding turned off, features hidden earlier as not in code are shown again (ADR 0011). This also
// prepares a downgrade to a Node that does not know that status.
if (nodeConfig is { HideFeaturesMissingFromRegistration: false })
{
    using var scope = app.Services.CreateScope();
    var restored = scope.ServiceProvider.GetRequiredService<IFeatureRepository>().RestoreAllNotInCode();
    if (restored > 0)
    {
        logger.LogInformation(
            "NodeConfiguration__HideFeaturesMissingFromRegistration is false: {Count} feature(s) hidden as not in their application's code are shown again",
            restored);
    }
}

app.UseHttpsRedirection();

// Every endpoint accepts only requests signed by this node's Manager (keys fetched from it), except those
// opened with .AllowWithoutManagerSignature() — client endpoints and health checks.
app.UseManagerSignature();

app.UseHealthCheck(
    nodeConfig?.Name ?? "(not set)",
    nodeEnvironment,
    nodeConfig?.Address ?? "(not set)");

app.MapPost("/applications",
        (ApplicationRegistrationRequestModel registerModel, IFeatureRepository featureRepository) =>
        {
            logger.LogDebug("Registering app {AppName} for environment {Environment} with {FeatureCount} feature(s)",
                registerModel.AppName, registerModel.Environment, registerModel.Features?.Count ?? 0);

            if (registerModel.Environment != nodeEnvironment)
            {
                logger.LogError("Environment mismatch: node is '{NodeEnv}', request is '{ReqEnv}' for app {AppName}",
                    nodeEnvironment, registerModel.Environment, registerModel.AppName);
                return Results.Problem(
                    title: "Environment mismatch",
                    detail: $"Node environment is '{nodeEnvironment}', but request environment is '{registerModel.Environment}'.",
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            // Names that break the node's URLs are refused, as the client does. An invalid application
            // name refuses the whole registration (none of its flags could be read); an invalid feature
            // name skips only that feature, so one bad flag does not stop an application from starting.
            var appNameProblem = NameRules.WhyInvalid(registerModel.AppName);
            if (appNameProblem is not null)
            {
                logger.LogError(
                    "Registration refused: the application name '{AppName}' {Problem}. Nothing was registered; rename the application ({Hint})",
                    NameRules.ForLog(registerModel.AppName), appNameProblem, NameRules.AllowedHint);
                // 400, not 422: clients read 422 from this endpoint as an environment mismatch.
                return Results.Problem(
                    title: "Invalid application name",
                    detail: $"The application name {appNameProblem}; {NameRules.AllowedHint}. Nothing was registered.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var validFeatures = new List<RegisterFeatureStateModel>();
            var rejectedFeatures = new List<object>();
            foreach (var feature in registerModel.Features ?? [])
            {
                var featureNameProblem = NameRules.WhyInvalid(feature.FeatureName);
                if (featureNameProblem is null)
                {
                    validFeatures.Add(feature);
                    continue;
                }

                logger.LogError(
                    "App {AppName}: feature '{FeatureName}' was not registered because its name {Problem}. The application's other features were registered; rename this feature in the application ({Hint})",
                    registerModel.AppName, NameRules.ForLog(feature.FeatureName), featureNameProblem, NameRules.AllowedHint);
                rejectedFeatures.Add(new { featureName = feature.FeatureName, reason = $"The name {featureNameProblem}." });
            }

            var featureService = new FeatureService(featureRepository);
            var adjustments = featureService.RegisterApplication(new ApplicationDto(registerModel.AppName), validFeatures);

            // A registration without a feature it named before means the feature is probably gone from the
            // code: it is hidden, not deleted (ADR 0011). Without a feature list nothing is concluded.
            if (registerModel.Features is not null && (nodeConfig?.HideFeaturesMissingFromRegistration ?? true))
            {
                var hidden = featureService.HideFeaturesMissingFromRegistration(
                    new ApplicationDto(registerModel.AppName), registerModel.Features.Select(f => f.FeatureName));
                if (hidden.Count > 0)
                {
                    logger.LogInformation(
                        "App {AppName} registered without {Count} feature(s) it registered before: {Features}. They are hidden in the Manager as no longer in the code; " +
                        "instances that still read them keep working and show them again. Nothing was deleted; to keep such features shown, set NodeConfiguration__HideFeaturesMissingFromRegistration=false",
                        registerModel.AppName, hidden.Count, string.Join(", ", hidden.Select(NameRules.ForLog)));
                }
            }
            foreach (var (featureName, problems) in adjustments)
            {
                logger.LogWarning(
                    "App {AppName} registered feature {FeatureName} with details outside the limits; they were adjusted: {Problems}",
                    registerModel.AppName, featureName, string.Join("; ", problems));
            }

            // Long names are accepted (existing flags must keep working, and nodes are upgraded
            // independently of clients); the warning reaches teams using clients without their own check.
            var longNames = FeatureService.NamesOverRecommendedLength(registerModel.AppName, validFeatures);
            if (longNames.Count > 0)
            {
                logger.LogWarning(
                    "App {AppName} registered name(s) longer than the recommended {RecommendedMaxLength} characters: {Names}. " +
                    "They work, but the next major version of the client will reject them.",
                    registerModel.AppName, FeatureService.RecommendedNameMaxLength, string.Join("; ", longNames));
            }

            if (rejectedFeatures.Count > 0)
            {
                logger.LogWarning("App {AppName} registered with {Registered} feature(s); {Rejected} feature(s) skipped because of invalid names",
                    registerModel.AppName, validFeatures.Count, rejectedFeatures.Count);
                // Additive body: clients that ignore it keep working; newer ones can report the skipped features.
                return Results.Created((string?)null, new { rejectedFeatures });
            }

            logger.LogInformation("App {AppName} registered successfully", registerModel.AppName);
            return Results.Created();
        })
    .WithDescription("Used to register application by app client. Adds or updates app data in node database.")
    .WithTags("Client")
    .AllowWithoutManagerSignature()
    .Produces(StatusCodes.Status201Created)
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

app.MapGet("/applications", (IFeatureRepository featureRepository) =>
    {
        logger.LogDebug("Listing applications");
        var featureService = new FeatureService(featureRepository);

        try
        {
            var apps = featureService.GetApplications();
            logger.LogDebug("Returning {Count} application(s)", apps.Count);
            return Results.Ok(apps);
        }
        catch (IncorrectEnvironmentException exception)
        {
            logger.LogError(exception, "Incorrect environment while listing applications");
            return Results.BadRequest(new BadHttpRequestException(exception.Message));
        }
    })
    .WithDescription("Used by manager to list applications.")
    .WithTags("Manager");

app.MapGet("/applications/{applicationName}/features/", (string applicationName, IFeatureRepository featureRepository) =>
    {
        logger.LogDebug("Listing features (with usage) for app {AppName}", applicationName);

        try
        {
            var features = featureRepository.GetFeaturesWithUsageForApplication(new ApplicationDto(applicationName));
            logger.LogDebug("Returning {Count} feature(s) for app {AppName}", features.Count, applicationName);
            return Results.Ok(features);
        }
        catch (ApplicationNotFoundException exception)
        {
            logger.LogWarning("App {AppName} not found while listing features: {Message}", applicationName, exception.Message);
            return Results.BadRequest(new BadHttpRequestException(exception.Message));
        }
    })
    .WithDescription("Used by manager to list application features with usage metadata (LastUsedAt, UsesLast7Days).")
    .WithTags("Manager");

app.MapGet("/applications/{applicationName}/features/{featureName}/state/", (string applicationName, string featureName, IFeatureRepository featureRepository) =>
    {
        logger.LogDebug("Getting state of feature {FeatureName} for app {AppName}", featureName, applicationName);
        var featureService = new FeatureService(featureRepository);
        try
        {
            var state = featureService.GetFeatureState(new ApplicationDto(applicationName), featureName);
            logger.LogDebug("Feature {FeatureName} in app {AppName} is {State}", featureName, applicationName, state);
            return Results.Ok(state);
        }
        catch (FeatureNotFoundException)
        {
            logger.LogWarning("Feature {FeatureName} not found in app {AppName}", featureName, applicationName);
            return Results.NotFound();
        }
    })
    .WithDescription("Used to check flag state on client.")
    .WithTags("Client")
    .AllowWithoutManagerSignature()
    .Produces(StatusCodes.Status200OK)
    .ProducesProblem(StatusCodes.Status400BadRequest);

app.MapPost("/applications/{applicationName}/states",
        (string applicationName, [Microsoft.AspNetCore.Mvc.FromBody] string[]? featureNames, IFeatureRepository featureRepository) =>
        {
            if (featureNames is null)
            {
                return Results.Problem(
                    title: "Missing feature names",
                    detail: "The body must be a JSON array of feature names.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            if (featureNames.Length > MaxFeatureStatesPerRequest)
            {
                logger.LogWarning(
                    "State synchronization for app {AppName} refused: {Count} feature names requested, at most {Max} are allowed per request",
                    NameRules.ForLog(applicationName), featureNames.Length, MaxFeatureStatesPerRequest);
                return Results.Problem(
                    title: "Too many feature names",
                    detail: $"At most {MaxFeatureStatesPerRequest} feature names are allowed per request.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            // Names that cannot be registered cannot match; they are left out like unknown ones.
            var validNames = featureNames
                .Where(name => NameRules.WhyInvalid(name) is null)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var featureService = new FeatureService(featureRepository);
            var result = featureService.GetFeatureStates(new ApplicationDto(applicationName), validNames);
            if (result.RestoredFromNotInCode.Count > 0)
            {
                logger.LogInformation(
                    "App {AppName} named {Count} feature(s) hidden as not in its code in its state synchronization, so they are shown again: {Features}",
                    NameRules.ForLog(applicationName), result.RestoredFromNotInCode.Count, string.Join(", ", result.RestoredFromNotInCode));
            }

            logger.LogDebug("State synchronization for app {AppName}: {Found} of {Requested} feature(s) found",
                NameRules.ForLog(applicationName), result.States.Count, featureNames.Length);
            return Results.Ok(result.States);
        })
    .WithDescription("Used by the client's background synchronization (ADR 0009). Returns the states of the named features of the application; unknown names are left out. Not counted as a use of the features. Features hidden as not in the application's code (ADR 0011) are included and shown again.")
    .WithTags("Client")
    .AllowWithoutManagerSignature()
    .Produces<Dictionary<string, bool>>(StatusCodes.Status200OK)
    .ProducesProblem(StatusCodes.Status400BadRequest);

app.MapPut("/applications/{applicationName}/features/{featureName}",
        (string applicationName, string featureName, FeatureStateModel featureState, IFeatureRepository featureRepository) =>
        {
            logger.LogDebug("Setting feature {FeatureName} in app {AppName} to {State}", featureName, applicationName, featureState.State);
            var featureService = new FeatureService(featureRepository);
            try
            {
                var feature = new FeatureDto(featureName, featureState.State);
                var result = featureService.UpdateFeature(new ApplicationDto(applicationName), feature);
                logger.LogInformation(
                    "Feature {FeatureName} updated to {State} from app {AppName}; affected active application(s): {AffectedApplications}",
                    featureName, featureState.State, applicationName, result.AffectedApplications);
                return Results.Ok(result);
            }
            catch (FeatureNotInCodeException ex)
            {
                logger.LogWarning(
                    "State of feature {FeatureName} in app {AppName} was not changed: the application registered without it, so it is hidden as not in the code and its state is fixed",
                    featureName, applicationName);
                return Results.Problem(
                    title: "Feature not in code",
                    detail: ex.Message,
                    statusCode: StatusCodes.Status409Conflict);
            }
            catch (FeatureNotFoundException)
            {
                logger.LogWarning("Feature {FeatureName} not found in app {AppName} while updating state", featureName, applicationName);
                return Results.NotFound();
            }
        })
    .WithDescription("Used by manager to set flag state. Returns 409 for a feature hidden as no longer in the application's code; its state is fixed.")
    .WithTags("Manager")
    .Produces(StatusCodes.Status200OK)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict);

app.MapGet("/pending-deletion/features", (IFeatureRepository featureRepository) =>
    {
        logger.LogDebug("Listing features pending deletion");
        var featureService = new FeatureService(featureRepository);
        var pending = featureService.GetPendingFeatures();
        return Results.Ok(pending);
    })
    .WithDescription("Lists features currently soft-deleted (pending permanent deletion). Used by manager UI.")
    .WithTags("Manager");

app.MapGet("/pending-deletion/applications", (IFeatureRepository featureRepository) =>
    {
        logger.LogDebug("Listing applications pending deletion");
        var featureService = new FeatureService(featureRepository);
        var pending = featureService.GetPendingApplications();
        return Results.Ok(pending);
    })
    .WithDescription("Lists applications currently soft-deleted (pending permanent deletion). Used by manager UI.")
    .WithTags("Manager");

app.MapGet("/not-in-code/features", (IFeatureRepository featureRepository) =>
    {
        logger.LogDebug("Listing features not in their application's code");
        var featureService = new FeatureService(featureRepository);
        return Results.Ok(featureService.GetNotInCodeFeatures());
    })
    .WithDescription("Lists application features hidden because the application registered without them (ADR 0011). Used by manager UI.")
    .WithTags("Manager")
    .Produces<List<NotInCodeFeatureDto>>(StatusCodes.Status200OK);

app.MapDelete("/applications/{applicationName}/features/{featureName}/pending",
        (string applicationName, string featureName, IFeatureRepository featureRepository) =>
        {
            logger.LogDebug("Permanently deleting feature {FeatureName} in app {AppName}", featureName, applicationName);
            var featureService = new FeatureService(featureRepository);
            try
            {
                var result = featureService.PermanentlyDeleteFeature(applicationName, featureName);
                logger.LogInformation(
                    "Feature {FeatureName} in app {AppName} permanently deleted (last used {LastUsedAt:o}, pending since {PendingSince:o})",
                    featureName, applicationName, result.LastUsedAt, result.PendingDeletionSince);
                return Results.Ok(result);
            }
            catch (FeatureNotFoundException)
            {
                logger.LogWarning("Feature {FeatureName} not found in app {AppName} during permanent deletion", featureName, applicationName);
                return Results.NotFound();
            }
            catch (FeatureNotPendingDeletionException ex)
            {
                logger.LogInformation(
                    "Permanent deletion of {FeatureName} in {AppName} skipped — feature was restored: {Message}",
                    featureName, applicationName, ex.Message);
                return Results.Conflict(new { ex.Message });
            }
        })
    .WithDescription("Permanently deletes a feature that is in PendingDeletion state. Returns 409 if the feature was restored between view and confirm.")
    .WithTags("Manager")
    .Produces(StatusCodes.Status200OK)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict);

app.MapDelete("/applications/{applicationName}/pending",
        (string applicationName, IFeatureRepository featureRepository) =>
        {
            logger.LogDebug("Permanently deleting app {AppName}", applicationName);
            var featureService = new FeatureService(featureRepository);
            try
            {
                var result = featureService.PermanentlyDeleteApplication(applicationName);
                logger.LogInformation(
                    "Application {AppName} permanently deleted (last used {LastUsedAt:o}, pending since {PendingSince:o})",
                    applicationName, result.LastUsedAt, result.PendingDeletionSince);
                return Results.Ok(result);
            }
            catch (ApplicationNotFoundException)
            {
                logger.LogWarning("Application {AppName} not found during permanent deletion", applicationName);
                return Results.NotFound();
            }
            catch (FeatureNotPendingDeletionException ex)
            {
                logger.LogInformation(
                    "Permanent deletion of app {AppName} skipped — application was restored: {Message}",
                    applicationName, ex.Message);
                return Results.Conflict(new { ex.Message });
            }
        })
    .WithDescription("Permanently deletes an application (and its features) that is in PendingDeletion state. Returns 409 if it was restored between view and confirm.")
    .WithTags("Manager")
    .Produces(StatusCodes.Status200OK)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict);

app.Run();

partial class Program
{
    /// <summary>Upper bound for one state synchronization request (ADR 0009).</summary>
    internal const int MaxFeatureStatesPerRequest = 1000;
}
