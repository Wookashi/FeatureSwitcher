# 0006. Node liveness answers from memory only

- **Status:** Accepted
- **Date:** 2026-10-13 (memory-only rule tightened 2026-12-19; recorded retroactively 2026-12-20)
- **Components:** Node, Docker

## Context

The Node image's `HEALTHCHECK` called `GET /health` every 10 seconds with a 3-second timeout. `/health`
includes a check of the Manager connection, which can take longer than that timeout. A slow or unavailable
Manager could therefore fail the probe and get a working Node restarted, although the Node serves flags to
applications without the Manager.

Later, the request-signing work (ADR [0001](0001-signed-manager-to-node-requests.md)) added the Manager
signature mode to the health report. Reading it may need the Node's database once after start, which could
again delay the probe.

## Decision

- `GET /health/live` is the liveness endpoint: it answers as long as the Node process serves HTTP.
- It answers only from values already in memory: no database, no Manager, no network, no locks. It runs no
  health checks.
- Anything that needs I/O belongs in `GET /health`: Manager connectivity (`Degraded` while the Manager is
  unavailable, still HTTP 200) and `managerSignatureRequired`. The Manager UI uses `/health`.
- The image's `HEALTHCHECK` and the sample `docker-compose.yml` probe `/health/live`.
- Both endpoints are open (no Manager signature).
- `NodeHealthEndpointTests` enforce the rule.

## Alternatives considered

- **Keep `/health` as the container probe:** the Manager check can exceed the probe timeout and restart a
  healthy Node.
- **Include the signature mode in `/health/live`:** rejected on 2026-12-19, because the database read it may
  need could delay the probe.

## Consequences

- An orchestrator restarts a Node only when its process stops serving HTTP, not when the Manager or the
  database is slow.
- `/health/live` says nothing about the Manager or the database; monitoring that needs those reads
  `/health`.
- Any new field in `/health/live` must come from memory; changes to the Node must keep it that way.
