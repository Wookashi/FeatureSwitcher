# Feature Switcher Client

.NET client SDK for Feature Switcher - a distributed feature flag management system.

## Installation

```bash
dotnet add package Wookashi.FeatureSwitcher.Client.Implementation
```

## Quick Start with Dependency Injection

```csharp
using Wookashi.FeatureSwitcher.Client.Implementation;

// Define your features and register with DI
var config = new FeatureSwitcherBasicClientConfiguration(
    applicationName: "MyApp",
    environmentName: "Production",
    nodeAddress: new Uri("http://localhost:8081/"));

services.AddFeatureFlags(
    config,
    new List<IFeatureStateModel>
    {
        new FeatureStateModel("DarkMode", initialState: false,
            description: "Dark theme for the storefront. When OFF: the light theme only."),
        new FeatureStateModel("NewCheckout", initialState: true,
            description: "Single-page checkout. When OFF: the old multi-step flow."),
    });
```

Then inject `IFeatureManager` in your classes:

```csharp
public class MyService
{
    private readonly IFeatureManager _featureManager;

    public MyService(IFeatureManager featureManager)
    {
        _featureManager = featureManager;
    }

    public async Task DoSomethingAsync()
    {
        if (await _featureManager.IsFeatureEnabledAsync("DarkMode"))
        {
            // Feature is enabled
        }
    }
}
```

## Manual Initialization (without DI)

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wookashi.FeatureSwitcher.Client.Implementation;

// 1. Set up HttpClientFactory
var serviceProvider = new ServiceCollection().AddHttpClient().BuildServiceProvider();
var httpClientFactory = serviceProvider.GetRequiredService<IHttpClientFactory>();

// 2. Define your features
var features = new List<IFeatureStateModel>
{
    new FeatureStateModel("DarkMode", initialState: false,
        description: "Dark theme for the storefront. When OFF: the light theme only."),
    new FeatureStateModel("NewCheckout", initialState: true,
        description: "Single-page checkout. When OFF: the old multi-step flow."),
};

// 3. Create and initialize
var featureManager = new FeatureManager(
    applicationName: "MyApp",
    environmentName: "Production",
    nodeAddress: new Uri("http://localhost:8081/"),
    features: features,
    httpClientFactory: httpClientFactory);

await featureManager.RegisterFeaturesOnNodeAsync();

// 4. Check feature states
if (await featureManager.IsFeatureEnabledAsync("DarkMode"))
{
    // Feature is enabled
}
```

## Configuration

`FeatureSwitcherBasicClientConfiguration` parameters:

| Parameter | Description |
|-----------|-------------|
| `applicationName` | Unique identifier for your application |
| `environmentName` | Environment name (e.g., Development, Production) |
| `nodeAddress` | URI of the Feature Switcher Node service |
| `requestTimeout` | Optional. Maximum time to wait for a single request to the Node before treating it as unreachable and falling back to the cached state. Defaults to 3 seconds. |
| `circuitBreakDuration` | Optional. After the Node is found unreachable, how long to keep serving cached state without contacting the Node again. Defaults to 30 seconds. |
| `useStateFile` | Optional. Keep a state file, so the application can start while the Node is unavailable, see [State file](#state-file). `false`: no file, and the application never starts without the Node. Defaults to `true`. |
| `stateFilePath` | Optional. Where the state file is kept. Defaults to `null`: `<LocalApplicationData>/FeatureSwitcher/<application>-<environment>.json`. Must not be set together with `useStateFile: false`. |
| `maxStateFileAge` | Optional. A state file synchronized longer ago is not used. Must not be shorter than `stateSyncInterval`. Defaults to 3 days. |
| `stateSyncInterval` | Optional. How often states are synchronized into the state file, from 1 minute to 24 hours. Defaults to 30 minutes. |

`AddFeatureFlags` also takes the list of features to manage.

## Feature and application names

Names are part of the Node's URLs and are shown in the Manager's feature matrix, so keep them short and
URL-safe; put the explanation in the [description](#describing-features).

**Required format** (since 2.0): at most **50 characters**, ASCII letters, digits, `_`, `-` and `.`,
starting with a letter — for example `NewCheckout`, `billing.retry-v2`. A name outside it (longer, with
diacritics, spaces or other characters) throws `ArgumentException` when the feature or the
`FeatureManager` is created:

```
Feature name 'Płatności' doesn't follow the required format (contains 'ł'): at most 50 characters,
ASCII letters, digits, '_', '-' and '.', starting with a letter. Use a shorter name and put details in the
feature description. To keep the name of an existing flag (a renamed flag is a new flag on the Node, starting
from its initial state), create it with FeatureStateModel.WithLegacyName(...).
```

**Always** (legacy names included; checked at the same moment, throws `ArgumentException`):

| Rule | Why |
|------|-----|
| not empty, no leading or trailing whitespace | such a name produces an invalid URL |
| at most **100 characters** | the Node's database limit |
| none of `/ \ ? # %` or control characters | they break the Node's URLs; the flag could not be read and silently kept its cached state |

The same rules apply to the application name. The limits are available as constants in `NameLimits`
(`FormatMaxLength` = 50, `LegacyMaxLength` = 100).

### Existing flags with names outside the format

Renaming a flag creates a new flag on the Node: its state set in the Manager stays with the old name, and
the new one starts from its `initialState`. So an existing flag can keep its name through an explicit
exception. It is marked `[Obsolete]`, so every use is a compiler warning (CS0618, an error with
`TreatWarningsAsErrors`) that has to be suppressed where the flag is defined:

```csharp
var features = new List<IFeatureStateModel>
{
    new FeatureStateModel("NewCheckout", initialState: true),
#pragma warning disable CS0618 // existing flag, rename when it is retired
    FeatureStateModel.WithLegacyName("New payment module for business customers", initialState: false),
#pragma warning restore CS0618
};
```

For an application name outside the format, set `AllowLegacyApplicationName` on the configuration (or
create the manager with `FeatureManager.CreateWithLegacyApplicationName(...)`, with the same parameters as
the constructor):

```csharp
#pragma warning disable CS0618 // existing application, rename when possible
var configuration = new FeatureSwitcherBasicClientConfiguration("Sklep internetowy", "production", nodeAddress)
{
    AllowLegacyApplicationName = true,
};
#pragma warning restore CS0618
```

The URL-safe rules above still apply to legacy names. At startup the client logs one warning listing the
names that use the exception, so they can be found and replaced as the flags are retired; `WithLegacyName`
and `AllowLegacyApplicationName` are also easy to find in the code. A future major version may remove the
exception. Custom `IFeatureStateModel` and `IFeatureSwitcherBasicClientConfiguration` implementations cannot
use it: their names must follow the format. `FeatureStateModel` is sealed since 2.0, so every instance goes
through these checks. The `FeatureManager` reads each feature name once, when it is created: that checked
name is registered on the Node and used to look the feature up, even if a custom implementation returns a
different name later, and features added to the list after the manager was created are not registered.
The initial state is read at the same time, so every registration sends the same value.

**Upgrading from 1.x:** names that 1.x listed in its startup warning ("don't follow the recommended
format") now throw. Rename the flags you can retire; wrap the others in `WithLegacyName` (and set
`AllowLegacyApplicationName` for the application name) so they keep their state. Classes deriving from
`FeatureStateModel` no longer compile: use `FeatureStateModel` itself or implement `IFeatureStateModel`
(and `IFeatureDetails` for a description and links). The Node and the Manager need no changes.

## Describing features

A feature can carry a description and links (ticket, documentation, runbook, dashboard…). The Manager
shows them when the feature is opened, so whoever switches the flag knows what it does and what
happens when it is turned off. Keep the name short and put its meaning in the description: the name
identifies the flag, the description explains it. Both are optional and set in code, next to the feature
definition; at startup the client logs (Information) the features that have no description.

```csharp
new FeatureStateModel("NewCheckout", initialState: true,
    description: """
        Replaces the legacy multi-step checkout with the single-page flow.

        When OFF:
        - customers are redirected to /checkout/legacy
        - carts stay compatible with both flows
        """,
    links:
    [
        "https://jira.example.com/browse/SHOP-1423",                // just the URL
        new("Rollout plan", "https://wiki.example.com/rollout"),     // title first, then the URL
        new Uri(settings.DashboardUrl),                             // a Uri works too
    ]),
```

The description can span several lines: write it as a raw string literal (`"""…"""`) as above, or with
`\n` in an ordinary string. The `Description` and `Links` properties can also be set in an object
initializer or after the feature is created, for example in a wrapper around the client:

```csharp
var feature = new FeatureStateModel("NewCheckout", initialState: true);
feature.Description = "Single-page checkout. When OFF: the old multi-step flow.";
feature.Links = ["https://jira.example.com/browse/SHOP-1423"];
```

### Formatting

The description is plain text — HTML is never rendered — with a few conventions that read well both in
code and in the Manager:

| In code | In the Manager |
|---------|----------------|
| a blank line | starts a new paragraph |
| lines starting with `- ` | a bullet list |
| other line breaks | kept as they are |
| `https://…` in the text | a clickable link |

Use a raw string literal (`"""…"""`) for multi-line text: C# removes the indentation, so the description
looks the same in code and in the Manager. Line endings, trailing spaces and repeated blank lines are
normalized, so how the file is edited doesn't matter.

A link without a title is shown as host and path (e.g. `jira.example.com/browse/SHOP-1423`), which is
often enough; add a title when the URL says little (`new("Runbook", "https://…")`).

### Shared flags

Details belong to the application: when several applications register the same flag, each describes
its own use of it, and the Manager shows them all. They are sent with every registration, so changing
or removing them in code updates the Manager on the next start. The `FeatureManager` reads and checks
them once, when it is created, and sends that copy with every registration; changes made to a feature's
details afterwards take effect at the next start. Different environments can show
different details while they run different versions of the application.

### Limits

| Field | Limit |
|-------|-------|
| Description | 1000 characters after normalization; no control characters other than line breaks and tabs |
| Links | 5 per feature, no duplicate URLs |
| Link URL | absolute `http` or `https`, no credentials (`user:password@`), 2048 characters |
| Link title | optional, single line, 100 characters |

The limits are available as constants in `FeatureDetailsLimits`.

A definition that breaks a limit throws `ArgumentException` as soon as it is created — at application
startup, or in the first test that builds your feature list — with a message saying which feature and
what to fix, for example:

```
Feature 'NewCheckout': description is 1342 characters long, the limit is 1000. Keep the description short and move details to Links.
Link 'jira.example.com/browse/SHOP-1' must be an absolute http or https URL, e.g. "https://jira.example.com/browse/SHOP-1".
```

Custom feature types can provide details by implementing `IFeatureDetails` next to
`IFeatureStateModel`; `FeatureManager` checks them against the same limits when it is created.

Details need a Node and Manager version that supports them; older Nodes accept the registration and
ignore the details.

## Shared Flags

Flags are shared by name on the Node. If two applications register a feature
with the same name, they both reference the same global flag state. Changing the
flag in the Manager from one application affects every application on that Node
that registered the same flag name.

The client does not manually attach or detach applications from flags. The list
passed to `AddFeatureFlags` or `FeatureManager` is the source of truth for the
application-feature links maintained by the Node.

## Lifecycle on the Node

Registration is **append-only** on the Node. New application-feature links are inserted; features missing from the payload are NOT deleted at registration time, so two services that accidentally share an `applicationName` cannot wipe each other's flags.

Every registration and every state read updates `LastUsedAt` on the application-feature link; state reads are also counted per application and day (registrations are not). The Node aggregates these updates in memory and writes them periodically (every minute by default), so usage shown in the Manager can lag slightly.

A background sweep on the Node periodically marks application-feature links whose `LastUsedAt` is older than the configured stale threshold (default 30 days) as `PendingDeletion`. Applications with no active links can also be marked as `PendingDeletion`. Flags in `PendingDeletion`:

- Disappear from the normal `/applications/{app}/features` listing
- Are **auto-restored** if the client reads or re-registers them
- Can be permanently deleted by an admin through the Manager UI (with a 409-on-race guard so a stale dialog cannot delete a freshly-restored flag)

Permanent deletion removes the application-feature link. The global flag is deleted only when no other application still references it.

So from the client's perspective: flags removed from your application code disappear from that application automatically after the threshold passes without any uses. Shared flags still used by other applications keep their global state.

## How fast a change takes effect

A flag switched in the Manager is written to the Node before the Manager confirms the switch, and the client
asks the Node on every `IsFeatureEnabledAsync` call; the client keeps no cache of its own. So the next feature
check after the switch already returns the new state — on a local setup the Node returned it within about
20 ms of the switch.

A check returns an older state only in these cases:

| Situation | The new state is seen |
|-----------|-----------------------|
| The Node didn't respond shortly before the switch (circuit breaker open) | after at most `circuitBreakDuration` (default 30 seconds), or earlier when a background registration or state synchronization reaches the Node |
| The Node is unreachable | once the Node responds again |
| The application caches the result itself | after the application's cache expires |

Don't cache feature states in your application: a cache of N minutes delays every switch by up to N
minutes, and different instances pick it up at different times. A feature check is one short request to the
Node, bounded by `requestTimeout`; if that is too much for a hot path, read the flag once per request or
operation instead of caching it for minutes.

## Resilience

A feature check never throws because the Node is unavailable: the application keeps working, and the
check returns a fallback state instead of the current one set in the Manager. Which state that is
depends on the situation:

| Situation | `IsFeatureEnabledAsync` returns |
|-----------|---------------------------------|
| The Node responds | the current state set in the Manager |
| The Node stops responding after the feature was read | the **last known** state (kept in memory) |
| The application started without the Node (from the [state file](#state-file)) and hasn't reached it since | the state from the state file; for features missing from it, the **`initialState`** from code |
| The Node responds, but doesn't know the feature (not registered there yet) | the last known state, or `initialState`; other features are not affected |

The last known state lives in memory and in the [state file](#state-file), so a restart while the Node is
unreachable starts on the states from before the restart.

### Choosing `initialState`

`initialState` is the state used whenever the current one is not available, so choose the value that is
**safe** if the Node cannot be reached — not the value you expect to set in the Manager:

- a new feature being rolled out: usually `false`, so an outage doesn't enable an unfinished feature;
- a kill switch that disables something in an emergency: the normal operating state, so an outage
  doesn't switch the feature off;
- a feature that is on everywhere and about to be removed: `true` — or better, remove the flag.

### Starting while the Node is unavailable

`AddFeatureFlags` registers a hosted service that registers the features on the Node at startup. When the
Node is unreachable (or answers with a server error, e.g. its database is busy):

| State file | What happens |
|------------|--------------|
| a usable [state file](#state-file) exists | the application starts on the states from the file; registration is retried in the background (after 5, 15 and 30 seconds, then every minute) |
| no usable file (none yet, too old, unreadable, for another application or environment) | the host fails to start with `NodeUnreachableException`; the log says why |
| `useStateFile: false` | the host fails to start |

The application never starts on the `initialState` values of all its features: running with feature states
nobody set is worse than not starting. A restart policy (e.g. Docker `--restart`, Kubernetes, systemd, the
recovery options of a Windows service) starts it again; once the Node answers, it starts normally.

**Windows service:** `Start-Service` reports success even when the service stops a few
seconds later because it cannot start: the .NET host tells Windows it has started before the client
registers the features. A failed start shows as the state `Stopped` with exit code 1067 and event 7031 in the
System log. With recovery options set (e.g. `sc.exe failure <name> reset= 0 actions= restart/30000`) Windows
starts the service again after the delay.

**IIS does not start it again by itself.** With in-process hosting (the default), a worker process whose
application failed to start keeps answering **HTTP 500.30**, even after the Node is back, until the
application pool is recycled or the site restarted. Give applications in IIS a working state file (see
[IIS](#state-file) below), so they start without the Node; if one still fails to start, recycle its pool once
the Node answers.

**Upgrading from 1.x:** `allowStartWithoutNode` is removed, so code that sets it no longer compiles. Remove
it. Applications that used `allowStartWithoutNode: true` now start without the Node only from a state file:
make sure it survives restarts (a volume in a container; on IIS "Load User Profile" and
`setProfileEnvironment`), otherwise they do not start while the Node is unavailable.

`EnvironmentMismatchException` and other errors returned by a reachable Node always abort startup, with or
without a file, because they indicate misconfiguration. Applications that create `FeatureManager` manually
(without `AddFeatureFlags`) have no state file and have to handle registration failures themselves.

### State file

The client keeps a copy of the feature states set in the Manager on disk. It is on by default:

- **Synchronization:** right after startup and then every `stateSyncInterval` (default 30 minutes), the client
  asks the Node for the states of all its features in one request and writes the file. Feature checks
  never write it. The Node does not count this request as a use of the features, so cleanup candidates
  and read statistics are not affected.
- **At startup** the states come from the Node; if it does not answer, from the file; for features not in
  the file, from `initialState`. The file is used only for the same application and environment and only if
  it was synchronized within `maxStateFileAge` (default 3 days). The log says whether the file was used and
  how old it is.
- **Freshness:** a restart during a Node outage brings back the states of the last synchronization, so
  changes made in the Manager since then (at most one `stateSyncInterval`) are missing until the Node
  answers. While the Node is down nobody can change its flags, so a long outage alone does not make the file
  out of date. The age also grows while the application is stopped (in IIS, an idle pool stops it), and that
  is what `maxStateFileAge` guards against: an application stopped for longer does not start on states that
  may have changed meanwhile.
- **Location:** by default `<LocalApplicationData>/FeatureSwitcher/<application>-<environment>.json`, a folder
  only the account running the application can write: `~/.local/share` on Linux and in containers,
  `%LOCALAPPDATA%` on Windows, `~/Library/Application Support` on macOS. Set `stateFilePath` to keep it
  elsewhere; never in a folder other accounts can write (such as the temporary folder), because whoever can
  write the file can change feature states for the time of a Node outage.
- **Containers:** put the file on a volume (e.g. `stateFilePath: "/data/feature-states.json"` with a volume
  on `/data`), otherwise it is lost with the container and the application cannot start without the Node.
- **IIS:** the default location works only when the application pool has its user profile with the profile's
  environment: enable **Load User Profile** *and* set **`setProfileEnvironment`** to `true` (on some
  servers it is `false` by default; then the path points to `C:\Windows\System32\config\systemprofile`,
  which the pool cannot write). In PowerShell as an administrator:

  ```powershell
  Set-ItemProperty 'IIS:\AppPools\MyPool' -Name processModel.loadUserProfile -Value $true
  Set-ItemProperty 'IIS:\AppPools\MyPool' -Name processModel.setProfileEnvironment -Value $true
  Restart-WebAppPool MyPool
  ```

  The file is then kept in the pool identity's own profile (`C:\Users\<pool>\AppData\Local`) and survives
  recycles and reboots, which matters because every recycle is a startup. If the pool cannot write the file,
  the client logs this once with the fix and the pool's name. Alternatively set `stateFilePath` to a folder
  the pool identity can write, outside the site folder (deployments may replace the site folder).
- **When the file cannot be written** (after a few quick retries, because another process such as an
  antivirus scanner can hold it for a moment) the application works as without it; the first failure is logged as
  a warning with the fix, later ones at Debug, and the first success after a failure at Information.
- **Requires a Node with state synchronization.** With an older Node the client logs a warning once and
  writes no file; everything else works as before. It checks again every `stateSyncInterval`, so after
  the Node is updated the file is written without restarting the application.
- Works only with `AddFeatureFlags`.

```csharp
var config = new FeatureSwitcherBasicClientConfiguration(
    applicationName: "MyApp",
    environmentName: "Production",
    nodeAddress: new Uri("http://localhost:8081/"),
    stateFilePath: "/data/feature-states.json"); // optional; e.g. a volume in a container
```

### Health check

`AddFeatureSwitcher` adds an ASP.NET Core health check that reports whether feature states come from the
Node:

```csharp
services.AddHealthChecks().AddFeatureSwitcher();
```

It is `Healthy` when the features are registered and the latest request to the Node got a response, and
`Degraded` otherwise, with a description saying whether the application uses initial or last known
states, or states from the [state file](#state-file). It sends no request of its own: it reports the outcome of the latest registration and feature
check. The default status `Degraded` is deliberate — the application keeps working, and restarting it or
taking it out of rotation because of a Node outage would only reset features to their initial states.
Pass `failureStatus: HealthStatus.Unhealthy` if your setup requires the current states. The same
information is available on `FeatureManager` as `IsRegistered`, `IsNodeReachable` and `LastNodeContactAt`.

### Bounded requests and circuit breaker

Every request to the Node (registration and feature-state checks) is bounded by `requestTimeout`
(default 3 seconds) regardless of the `HttpClient`'s own timeout, so a Node that stops responding
never blocks your application for longer than that.

If a request to the Node fails or times out, the client opens a circuit breaker for
`circuitBreakDuration` (default 30 seconds): during that window, `IsFeatureEnabledAsync` returns the
cached state immediately without contacting the Node again. This keeps a prolonged Node/Manager
outage from costing every single feature check the full `requestTimeout`. A failed registration opens
it too, so after a start without the Node the first checks return the states from the state file at once.
Once the window elapses,
the next check tries the Node again and closes the breaker on success. Any other successful request
to the Node closes it earlier: a background registration retry or a state file synchronization that
succeeds means feature checks read the Node again right away.

```csharp
var config = new FeatureSwitcherBasicClientConfiguration(
    applicationName: "MyApp",
    environmentName: "Production",
    nodeAddress: new Uri("http://localhost:8081/"),
    requestTimeout: TimeSpan.FromSeconds(2),
    circuitBreakDuration: TimeSpan.FromSeconds(15));
```

## Documentation

For full documentation, visit the [GitHub repository](https://github.com/Wookashi/FeatureSwitcher).

## License

Licensed under the Wookashi.FeatureSwitcher Community License v1.0. See LICENSE.txt for details.
