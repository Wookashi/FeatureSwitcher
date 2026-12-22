# 0007. Manager session is renewed while the user is active

- **Status:** Accepted
- **Date:** 2026-12-20
- **Components:** Manager, Manager Web

## Context

Users report that they have to log in to the Manager too often.

Today the Manager issues a JWT at login, valid for `Jwt:ExpirationMinutes` (default 60). There is no way to
renew it: when it expires, the next API call gets `401` and Manager Web sends the user to the login page,
even in the middle of work. The token is kept in the browser's `localStorage` and sent in the
`Authorization: Bearer` header.

Raising `ExpirationMinutes` alone would reduce logins, but a stolen token would then stay valid for the
whole longer period, and nothing on the server can cut it short. The token also carries the `Admin` role
claim, so a change of a user's rights reaches an issued token only when it expires.

What must not get worse:

- A stolen token must not stay valid longer than it does today.
- A session left alone must still end.
- Existing deployments must keep working without configuration changes.

## Decision

- **New endpoint `POST /api/auth/refresh`.** It needs a valid, not expired token and returns a new token
  with the same shape as the login response.
- **The new token is built from the current user record,** not copied from the old token: the `Admin` role
  is read from the database again. If the user no longer exists, the endpoint returns `401`.
- **Absolute session limit.** At login the token gets a `session_start` claim (Unix time). Renewal copies
  it unchanged and refuses with `401` once `now - session_start` exceeds `Jwt:MaxSessionMinutes`.
  A renewed token never expires later than `session_start + MaxSessionMinutes`.
- **Password change ends other sessions.** The token gets a `pwd` claim: a short fingerprint (first 16
  hex characters of HMAC-SHA-256, keyed with the token signing key) of the user's current password hash.
  The key keeps the claim from revealing anything about the stored hash. Renewal refuses with `401` when the
  fingerprint no longer matches, so after a password change, older tokens are not renewed and expire within
  `ExpirationMinutes`. No database change is needed.
- **Idle limit = token lifetime.** `Jwt:ExpirationMinutes` keeps its meaning; its default goes down from
  60 to 30. A token that is not renewed expires as today, so a session ends after at most
  `ExpirationMinutes` without activity. Token validation has no clock tolerance (`ClockSkew = 0`; the
  default was 5 minutes): the Manager issues and validates its own tokens, and the tolerance would add
  to the idle limit.
- **Every token has an `iat` claim** (issue time), so Manager Web can tell how much of its lifetime is used.
- **Manager Web renews only on user activity.** Activity means pointer or keyboard input in the page.
  Background requests, such as the 30-second Feature Matrix refresh, do not count, otherwise an open tab
  would keep the session alive until the absolute limit. When the token has used more than half of its
  lifetime and there was activity since it was issued, Manager Web calls `/api/auth/refresh` and stores the
  new token. A failed renewal is not an error on its own: the current token is used until it expires, and
  the existing `401` handling then sends the user to the login page.
- **Warning before the absolute limit.** Every token has a `session_end` claim (Unix time): the login time
  plus `MaxSessionMinutes`, or the token's own expiry when renewal is off. Manager Web reads it and, in the
  last 5 minutes, shows a warning with the time the session ends and a "Sign in again" button. Activity cannot
  extend the session at that point, and a change sent after the end is refused with `401`, not carried out.
  The Manager does not use the claim itself: renewal still decides from `session_start`.
- **Configuration.** New setting `Jwt:MaxSessionMinutes` (environment variable `Jwt__MaxSessionMinutes`),
  default 720 (12 hours). `0` turns renewal off: the endpoint returns `401` and the behaviour is the same
  as before this change.
- **Audit log.** Renewals are not written to the audit log; logins still are.
- Token storage does not change: the token stays in `localStorage`. Moving it to an `HttpOnly` cookie is a
  separate decision.

## Alternatives considered

- **Only raise `ExpirationMinutes`** (already possible through configuration). Fewer logins, but a stolen
  token lives as long as the longest session and rights changes take that long to apply.
- **Server-side refresh tokens** (a stored, rotated token per session). Gives logout and revocation per
  session, but needs a new table, a migration, cleanup of old rows and reuse detection. Too much for the
  problem reported; can be added later on top of this endpoint.
- **Renew on every request** (the API returns a new token in a response header). Every response would
  carry a token and the UI would have to pick it up from every call; background polling would keep the
  session alive.
- **`HttpOnly` cookie instead of `localStorage`.** Protects the token from scripts in the page (XSS), but
  does not solve frequent logins and adds CSRF protection, a logout endpoint and changes for API callers.
  Left for a separate decision.

## Consequences

- A user who keeps working logs in once per `MaxSessionMinutes` (by default once per working day). A user
  who leaves the page for longer than `ExpirationMinutes` logs in again, as today.
- A stolen token is valid for at most `ExpirationMinutes` (now 30 minutes by default instead of 60),
  unless the attacker keeps renewing it; renewal stops at the absolute limit, after a password change, or when the user is deleted.
- Removing the `Admin` role applies at the next renewal instead of at token expiry.
- Tokens issued before the upgrade have no `session_start` or `pwd` claim and are not renewed; users log
  in once after the upgrade, at the latest when their token expires.
- API and Manager Web ship in the same image, so there is no mix of old UI with new API or the other way
  round. Scripts that call the API with a token keep working; they may call `/api/auth/refresh` too.
- Operators get one new optional setting; nothing has to change on upgrade. Deployments that set
  `Jwt__ExpirationMinutes` keep their value, which then also is their idle limit.
- Follow-up, not part of this decision: a warning shortly before an idle session ends.
