# 0001. Signed Manager-to-Node requests

- **Status:** Accepted
- **Date:** 2026-12-16 (upgrade-order exception 2026-12-19; recorded retroactively 2026-12-20)
- **Components:** Manager, Node

## Context

The Node had no authentication. Anyone who could reach its port could change a flag's state
(`PUT /applications/{app}/features/{feature}`) or permanently delete data (`DELETE .../pending`), bypassing
the Manager's roles, Node assignments and audit log.

Constraints, in order of priority:

- Stability comes before security, and both are required: authentication must never break Manager–Node
  communication.
- Users take no extra steps: no new configuration, no restarts, no manual key rotation.
- The NuGet client keeps talking to the Node exactly as before.

## Decision

The Manager signs every request to a Node with its private key, and the Node verifies the signature with
the Manager's public key, which it fetches from the Manager on its own.

- On first start the Manager generates an ECDSA P-256 (ES256) key pair with a key id (`kid`) and stores it
  in its database.
- The Manager publishes its public keys anonymously as JWKS at `GET /api/node-auth/keys`.
- Every Manager request to a Node carries `Authorization: Bearer <JWT>` bound to the request: `aud` = the
  Node's name, `htm` (method), `htu` (path), `bh` (SHA-256 of the body), `iat`, `exp` = 5 minutes later.
- The Node verifies locally: `alg` must be ES256 (`none` and HS* are rejected), and `aud`, method, path and
  body hash must match; time claims have a 60-second tolerance. Verification is a middleware, not an
  endpoint filter, because model binding would read the body before its hash can be checked.
- An unknown `kid` makes the Node fetch the keys from `ManagerSettings__Url` and verify again. The request
  waits for a fetch that started after it arrived; fetches are limited to one per second, so a real Manager
  is never refused because of a new key.
- The Node stores the last fetched public keys in its database, so it verifies signatures after a restart
  without reaching the Manager.
- **Daily key refresh (2026-12-23):** the Node also fetches the keys once a day. Before, it fetched only at
  startup and for an unknown `kid`, so it kept trusting a retired key until the Manager's next rotation
  (about 60 days after the key was created instead of 37). The daily fetch takes only a list of keys: an
  answer without keys (404, the web UI page) or no answer keeps the known keys and mode, so a proxy error or
  a deployment never changes how the Node verifies.
- A token rejected for its time gets a 401 with the Node's `Date` header. The Manager remembers the clock
  offset for that Node and retries once.
- The Manager rotates its key every 30 days. A new key is published one hour before first use; a retired
  key stays published for 7 days.
- Signature required on: `GET /applications`, `GET /applications/{app}/features/`,
  `PUT /applications/{app}/features/{feature}`, `GET /pending-deletion/features`,
  `GET /pending-deletion/applications` and both `DELETE .../pending`. Left open because the NuGet client
  uses them: `POST /applications` and `GET .../state/`; health checks stay open too.
- **Upgrade order (2026-12-19):** the Manager is upgraded before the Nodes. A new Node refuses unsigned
  requests by default, including from an old Manager. When a Node must go first, `ManagerSettings__AllowUnsignedRequestsUntilManagerSigns=true`
  on that Node accepts unsigned requests until it sees a signing Manager, and the Manager UI marks such a
  Node with an orange padlock. Without the flag nothing switches a Node to unsigned mode: a 404 from a proxy
  or during a deployment does not open it, and a Node without `ManagerSettings__Url` refuses Manager
  requests. Accepting unsigned requests is an explicit decision, never a default.

## Alternatives considered

- **Shared secret agreed at registration:** losing state on either side breaks communication until the
  Node restarts, or requires periodic re-registration.
- **Manager JWT with a symmetric key:** a leak from any one Node gives access to the Manager.
- **mTLS:** too costly to maintain certificates for users.
- **Falling back to unsigned mode automatically when the Manager has no keys endpoint:** rejected on
  2026-12-19 in favour of the explicit flag, so that an outage or a misconfigured proxy cannot open a Node.

## Consequences

- Trust rests on the Manager address in the Node's configuration, which the Node already trusts for
  registration. Nodes hold no secret, so a leak from a Node gives nothing. A captured token only replays the
  same request on the same Node for up to 5 minutes.
- Losing state needs no action: after a Node restart or database loss it fetches the keys on the first
  request; after a Manager database loss the Manager generates a new pair and Nodes fetch it themselves.
- Operators must upgrade the Manager before the Nodes, or set `ManagerSettings__AllowUnsignedRequestsUntilManagerSigns` on a
  Node for the duration of the upgrade and remove it afterwards.
- A new Manager works with old Nodes, which ignore the `Authorization` header.
- Renaming a Node (`NodeConfiguration__Name`) creates a new entry in the Manager; the old entry is refused
  (different `aud`) and has to be deleted.
- Direct calls to the Node's Manager endpoints (outside registration, state reads and health checks) now
  get 401; flags are changed through the Manager.
- Out of scope, for separate decisions: an API key for clients (`NodeConfiguration__ClientApiKey`), a
  dedicated `Node` account or role instead of Admin for registration, and HTTPS between the Manager and Nodes
  (recommended in the documentation).
