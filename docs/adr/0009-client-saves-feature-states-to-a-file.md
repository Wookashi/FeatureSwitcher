# 0009. The client saves feature states to a file and starts from it without the Node

- **Status:** Accepted
- **Date:** 2026-12-20
- **Components:** Client, Node

## Context

The client kept the last known feature states in memory only (ADR
[0005](0005-client-keeps-working-when-the-node-is-unavailable.md)). When the Node was unavailable at
startup, an application had two choices, set with `allowStartWithoutNode`:

- not start (the default), so a Node outage stopped restarts, scale-outs and IIS application pool recycles;
- start on the `initialState` values from code instead of the states set in the Manager, for every
  feature, until the Node was reachable again.

Both break the project's stability rule: a Node outage must neither stop the application nor change
feature states without a human decision. A copy of the states from the Manager, kept on disk, removes the
dilemma: the application can start without the Node and still run on the states set in the Manager.

Constraints:

- Feature checks must not get slower or fail because of the file.
- The Node counts every state read as a use of the feature. Cleanup candidates, the unread warning and
  read statistics depend on it, so background reads must not be counted.
- Client endpoints on the Node are open (no Manager signature). They must not reveal anything about other
  applications that a client cannot learn today.
- The file decides feature states during an outage, so nobody but the application's own account may be
  able to write it.
- Older Nodes must keep working with the new client, and the other way round.
- Many client applications run in IIS, where each application pool runs as its own identity.

## Decision

**Startup without the Node** (replaces `allowStartWithoutNode`, which is removed in client 2.0)

- The Node answers: states come from the Node, as before.
- The Node is unavailable and a valid state file exists: the application starts on the states from the
  file; registration is retried in the background (after 5, 15 and 30 seconds, then every minute). Features
  missing from the file use `initialState`.
- The Node is unavailable and there is no valid file (missing, unreadable, for another application or
  environment, or older than `maxStateFileAge`): startup fails, as it did by default before. The client
  never starts on `initialState` values for all features.
- Only transient failures are tolerated: an unreachable Node and 5xx. An environment mismatch or another
  error from a reachable Node stops startup, with or without a file.

**Configuration** (all optional; there is no setting for the startup behaviour itself)

| Setting | Default | Meaning |
|---|---|---|
| `useStateFile` | `true` | `false`: no file is read or written; the application never starts without the Node. |
| `stateFilePath` | see below | Where the file is kept. |
| `maxStateFileAge` | 3 days | An older file is not used. |
| `stateSyncInterval` | 30 minutes | How often the file is refreshed; 1 minute to 24 hours. |

`maxStateFileAge` must not be shorter than `stateSyncInterval`. Values outside these rules throw
`ArgumentException` when the configuration is created.

**Default file location**

- `<LocalApplicationData>/FeatureSwitcher/<application>-<environment>.json`, i.e. a folder only the
  account running the application can write: `~/.local/share` on Linux and in containers,
  `%LOCALAPPDATA%` on Windows, `~/Library/Application Support` on macOS. Characters not allowed in file
  names are replaced in the application and environment names.
- Not the application folder (often read-only, and replaced by deployments) and not the temporary folder
  (writable by every account on the machine, so another account could plant states).
- **IIS:** with "Load User Profile" enabled *and* `setProfileEnvironment` set to `true` for the application
  pool, this is the pool identity's own profile (`C:\Users\<pool>\AppData\Local`), the same place ASP.NET
  Core keeps its Data Protection keys for IIS; the file survives recycles and reboots. Without them the path
  points to the system profile, which the pool cannot write; a test on IIS 10 (2026-12-21) showed that "Load
  User Profile" alone is not enough where `setProfileEnvironment` defaults to `false`. The client recognizes
  IIS (`APP_POOL_ID`) and logs once how to fix it: both settings for the pool, or `stateFilePath` in a
  folder the pool identity can write, outside the site folder.
- When the file cannot be written, the application works as without it. The first failure is logged as a
  warning with the path and the fix; repeated failures are logged at Debug; the first success after a
  failure at Information.

**Synchronization**

- A background task of `AddFeatureFlags` asks the Node for the states of all the application's features
  once after startup and then every `stateSyncInterval`, and writes the file. One request per
  synchronization (see Node below). It also updates the in-memory last known states and closes the
  circuit breaker.
- **The file is written only by the synchronization,** not by feature checks. A restart during a Node
  outage can therefore bring back states up to one `stateSyncInterval` old.
- **File content:** JSON with a format version, application name, environment name, the time of the
  synchronization and a map of feature name to state.
- **Atomic write:** a temporary file in the same directory, then a replace, so an interrupted write never
  leaves a broken file.
- **Reading at startup** (in `FeatureManager`): state sources in order of priority: the Node, the file,
  `initialState`. Only features in the current feature list take a state from the file.
- **Logs and health check:** startup logs where the states come from and how old the file is; while states
  come from the file, the health check reports `Degraded` with the time of the synchronization that
  produced it.
- The state file works only through `AddFeatureFlags`. Applications that create `FeatureManager` themselves
  have no file and never start without the Node unless they handle it themselves.

**Node**

- New open client endpoint `POST /applications/{applicationName}/states` with a JSON array of feature
  names in the body. It returns a JSON object with the state of each requested feature that exists for
  the application; unknown names and an unknown application are left out (an unknown application gives
  `{}`), so `404` means only that the Node has no such endpoint.
- It does not count as a use of the features: no change to `LastUsedAt`, read counts or pending deletion
  (a pending feature is not restored by it).
- It reveals only the states of features the caller names, which a client can already read one by one.
  The endpoint is open with `.AllowWithoutManagerSignature()`, tag `Client`, and is added to
  `ExpectedOpenEndpoints` in `NodeEndpointProtectionTests`.
- Request size is limited: at most 1000 names, each validated like feature names at registration.

**Compatibility**

- New client with an older Node: the endpoint answers `404`; one log entry says the Node needs an update. No
  file is written, so the application does not start without the Node; everything else works.
  Synchronization keeps trying every `stateSyncInterval` (one small request), so once the Node is updated
  the file is written without restarting the application.
- Older client with a new Node: no change.
- Client 2.0 removes `allowStartWithoutNode`; code that sets it no longer compiles, so the change is not
  silent.

## Alternatives considered

- **Keep `allowStartWithoutNode` next to the file, or a three-value startup mode** (refuse / with the file /
  with initial states). Starting on initial states is exactly what the stability rule forbids, and two
  settings for one decision are harder to understand. Removed instead.
- **Keep the file opt-in (`stateFilePath` required).** Most applications would keep the old dilemma
  because nobody turns the file on.
- **No default age limit.** With the file on by default, an application switched off for months would come
  back with states from months ago.
- **The temporary folder or the application folder as default location.** See above: writable by other
  accounts, or read-only and replaced by deployments.
- **Reuse the per-feature state endpoint for synchronization.** Every background read would count as a
  use, so unused features would never become cleanup candidates.
- **A marker on the per-feature endpoint (e.g. `?sync=true`) that the Node does not count.** An older Node
  ignores it and counts the reads, and the client cannot tell; statistics would break silently.
- **An endpoint that lists all features of an application.** Anyone who can reach the Node could list the
  feature names of every application.
- **Write the file on every state change seen by feature checks.** Fresher file, but writes on the feature
  check path and a per-feature freshness time; more moving parts than a periodic snapshot.
- **A shared cache (e.g. Redis).** A new dependency for every client user.

## Consequences

- By default, an application restarted, scaled out or recycled during a Node outage starts on the states
  from the last synchronization instead of failing. Without a file it fails as before; it never runs on
  initial states for all features.
- Applications that used `allowStartWithoutNode: true` and keep no file between starts (e.g. containers
  without a volume, the first start after a deployment) no longer start without the Node. This goes into
  the upgrade notes, with the fix: keep the file on a volume, or point `stateFilePath` to persistent
  storage.
- In containers the file must be on a volume, otherwise it is lost with the container; the client README
  has to say so.
- On IIS the file needs "Load User Profile" and `setProfileEnvironment` on the application pool, or an
  explicit `stateFilePath`. IIS in-process hosting does not start an application again after a failed start
  (HTTP 500.30 until the pool is recycled), so there a missing file means a manual recycle once the Node is
  back.
- Anyone who can write the file can change feature states for the time of a Node outage; the default
  location is writable only by the application's own account.
- Each application instance sends one extra request to the Node per `stateSyncInterval` (by default two
  per hour).
- The Node must be updated before the file has any effect; this goes into the upgrade notes.
