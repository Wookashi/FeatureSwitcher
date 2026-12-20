# 0008. Manager refuses to start with unsafe token lifetimes

- **Status:** Accepted
- **Date:** 2026-12-20
- **Components:** Manager

## Context

ADR [0007](0007-manager-session-renewed-while-the-user-is-active.md) made `Jwt:ExpirationMinutes` the idle
limit and added `Jwt:MaxSessionMinutes` as the longest session. Neither value was checked:

- `ExpirationMinutes` of 0 or less issues tokens that are already expired, so nobody can log in, and
  nothing tells the operator why.
- Very large values overflow the token dates, so logins fail with an error.
- Large but valid values (days, weeks) were the only way to log in less often before ADR 0007. With
  renewal they are no longer needed, and they keep a stolen token valid that long.

## Decision

- At startup the Manager checks:
  - `Jwt:ExpirationMinutes`: 1–1440 (24 hours);
  - `Jwt:MaxSessionMinutes`: 0–10080 (7 days); `0` turns renewal off.
- A value out of range stops the Manager before it serves requests. For each such value it writes a
  `Critical` log entry naming the setting, its value, the allowed range and the default.
- Values are not clamped silently.

## Alternatives considered

- **Clamp to the limit and log a warning.** The Manager would start, but would behave differently from
  what the operator configured, and the warning is easy to miss.
- **Only reject values that break logins** (≤ 0 or overflowing). Avoids the upgrade step below, but keeps
  allowing token lifetimes of weeks or months, which renewal made unnecessary.

## Consequences

- A setting that locks everyone out, or that makes stolen tokens long-lived, is found when the Manager
  starts, with a message that says what to change.
- **Upgrade step:** a deployment with `Jwt__ExpirationMinutes` above 1440 (for example set high to log in
  less often) does not start after the upgrade until the value is lowered. This is listed in the upgrade
  notes.
- Longer limits need a code change and a new ADR.
