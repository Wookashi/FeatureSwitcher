# 0009. The client can save feature states to a file

- **Status:** Accepted
- **Date:** 2026-12-20
- **Components:** Client, Node

## Context

The client keeps the last known feature states in memory only (ADR
[0005](0005-client-keeps-working-when-the-node-is-unavailable.md)). An application that starts while the
Node is unavailable, which is possible with `allowStartWithoutNode: true`, therefore runs on the
`initialState` values from code instead of the states set in the Manager, for every feature, until the Node
is reachable again. This is the main cost of `allowStartWithoutNode`; ADR 0005 listed persisting the state
as not considered yet.

Constraints:

- Feature checks must not get slower or fail because of the file.
- The Node counts every state read as a use of the feature. Cleanup candidates, the unread warning and
  read statistics depend on it, so background reads must not be counted.
- Client endpoints on the Node are open (no Manager signature). They must not reveal anything about other
  applications that a client cannot learn today.
- Older Nodes must keep working with the new client, and the other way round.

## Decision

**Client**

- New optional configuration `stateFilePath`. Not set (default): behaviour as today. Set: the client
  synchronizes and saves feature states as described below.
- New optional configuration `maxStateFileAge`. Not set (default): a file of any age is used, and its age
  is logged at startup. Set: an older file is ignored and features use `initialState`.
- New optional configuration `stateSyncInterval`, default 1 hour, allowed from 1 minute to 24 hours.
  `maxStateFileAge` must not be shorter than `stateSyncInterval`, otherwise the file would be too old most
  of the time. Values outside these rules throw `ArgumentException` when the configuration is created.
- **Synchronization:** a background task of `AddFeatureFlags` asks the Node for the states of all the
  application's features once after startup and then every `stateSyncInterval`, and writes the file. One request per
  synchronization (see Node below). It also updates the in-memory last known states.
- **The file is written only by the synchronization,** not by feature checks. A restart during a Node
  outage can therefore bring back states up to one `stateSyncInterval` old.
- **File content:** JSON with a format version, application name, environment name, the time of the
  synchronization and a map of feature name to state.
- **Atomic write:** a temporary file in the same directory, then a replace. A failed write is logged as a
  warning and retried at the next synchronization; it never reaches the application.
- **Reading at startup** (in `FeatureManager`): state sources in order of priority: the Node, the file,
  `initialState`. The file is used only when the application and environment names match and it is not
  older than `maxStateFileAge`; only features in the current feature list take a state from it. A
  missing, unreadable or mismatched file is logged and ignored.
- **Health check:** while feature states come from the file, it reports `Degraded` with the time of the
  synchronization that produced it.
- The state file works only through `AddFeatureFlags`. Applications that create `FeatureManager` themselves
  keep today's behaviour; supporting them would add parameters to the public constructor.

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
  file is written; everything else works. Synchronization keeps trying every `stateSyncInterval` (one small
  request), so once the Node is updated the file is written without restarting the application.
- Older client with a new Node: no change.

## Alternatives considered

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

- With `stateFilePath` set, an application restarted during a Node outage runs on the states from the last
  synchronization (at most one `stateSyncInterval` old while the Node was reachable) instead of `initialState`.
  `allowStartWithoutNode` becomes much cheaper to use.
- In containers the file must be on a volume, otherwise it is lost with the container; the client README
  has to say so.
- Anyone who can write the file can change feature states for the time of a Node outage; the file needs
  the same protection as the application's configuration.
- Each application instance sends one extra request to the Node per `stateSyncInterval` (by default one
  per hour).
- The Node must be updated before the feature has any effect; this goes into the upgrade notes.
