# 0005. The client keeps working when the Node is unavailable

- **Status:** Accepted
- **Date:** 2026-10-14 (built up from 2024 to 2026-10-14, see below; recorded retroactively 2026-12-20)
- **Components:** Client

## Context

Applications check flags on hot paths, and the Node or the Manager behind it can be down, slow or
restarting. If a Node outage made feature checks throw, hang or block startup, a feature-flag service would
become a single point of failure for every application that uses it. Stability comes before everything
else in this project.

The behaviour was built in steps: a last known state kept in memory (from the start), `allowStartWithoutNode`
(2026-05-19), a request timeout and circuit breaker (2026-09-27), and background re-registration, per-feature
fallback and a health check (2026-10-14).

## Decision

- A feature check never throws because the Node is unavailable. It returns a fallback state:
  - the last known state, kept in memory, after the Node stops responding;
  - the feature's `initialState` from code when the Node has not been reached since startup;
  - for a feature the Node answers 404 for (not registered there yet): that feature alone falls back, and
    the circuit stays closed for the others.
- Every request to the Node is bounded by `requestTimeout` (default 3 s), independent of the `HttpClient`'s
  own timeout.
- After a failed or timed-out request a circuit breaker opens for `circuitBreakDuration` (default 30 s):
  checks return the cached state at once without contacting the Node.
- By default startup fails when the Node cannot be reached, because running on initial states may be worse
  than not starting. `allowStartWithoutNode: true` is an explicit opt-in to start anyway; registration is
  then retried in the background (after 5, 15 and 30 seconds, then every minute) until it succeeds. Only
  transient failures are tolerated: unreachable Node and 5xx. An environment mismatch or another error from
  a reachable Node still stops startup.
- The ASP.NET Core health check (`AddFeatureSwitcher`) reports `Degraded`, not `Unhealthy`, when states do
  not come from the Node, and sends no request of its own. `IsRegistered`, `IsNodeReachable` and
  `LastNodeContactAt` expose the same information.

## Alternatives considered

- **Throw from feature checks when the Node is unavailable:** every caller would need its own fallback, and
  an outage would turn into application errors.
- **Wait for the Node on every check:** a slow Node would cost each check the full timeout; the circuit
  breaker removes that.
- **Start without the Node by default:** an application started during an outage would silently run on
  initial states for every feature; kept as an explicit opt-in.
- **Report `Unhealthy` by default:** orchestrators would restart the application or take it out of
  rotation, and a restart only resets features to their initial states. Available through
  `failureStatus: HealthStatus.Unhealthy`.

## Consequences

- `initialState` is the state used whenever the current one is unknown, so it must be the value that is
  safe during an outage, not the expected value in the Manager. The client documentation explains how to
  choose it.
- A restart during a Node outage falls back to initial states, because the last known state lives only in
  memory. Keeping it on disk across restarts has not been considered yet; it is a possible future
  extension that would need its own decision.
- During an outage, a state changed in the Manager reaches the application at the latest one
  `circuitBreakDuration` after the Node is back.
- Applications that create `FeatureManager` manually, without `AddFeatureFlags`, must retry
  `RegisterFeaturesOnNodeAsync` themselves.
