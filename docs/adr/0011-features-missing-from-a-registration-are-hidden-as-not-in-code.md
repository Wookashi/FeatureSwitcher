# 0011. Features missing from a registration are hidden as not in code

- **Status:** Accepted
- **Date:** 2026-12-23
- **Components:** Node, Manager, Manager Web

## Context

The Node cannot see an application's code. It decides that a feature is gone from it when nothing has
registered or read the feature for 30 days (`NodeConfiguration__FeatureStaleAfter`). Only then is the
application-feature link marked `PendingDeletion`, which hides it from the Manager's feature view. So a
feature removed from the code stays in the view, and can be switched, for a month.

Every registration already carries the application's complete list of features. A registration without a
feature the application registered before is the earliest sign that the feature was removed.

Constraints:

- Nothing may be deleted without an administrator's decision. A downgrade brings the feature back, and its
  state set in the Manager must survive.
- During a rolling deployment, instances of the previous version still read the feature. Their reads must
  keep returning the state set in the Manager, and the state file (ADR
  [0009](0009-client-saves-feature-states-to-a-file.md)) must keep containing it.
- Several programs with different features may register under one application name, for example a web
  site and a worker. Their registrations name different features.
- Registration and state synchronization are open endpoints (no Manager signature, ADR
  [0001](0001-signed-manager-to-node-requests.md)).
- The Node serves many applications. Neither the read path nor the synchronization may gain writes in the
  common case.

## Decision

1. Application-feature links get a third status, `NotInCode` (stored as `2` in the existing `Status`
   column), and a nullable `NotInCodeSince` column.
2. After a registration with a feature list, the Node marks the application's `Active` links to features
   the list does not name as `NotInCode`, with the time. Every name the application sent counts, also one
   skipped for an invalid name. A registration without a feature list hides nothing. Links in
   `PendingDeletion` stay as they are. Each registration that hides features is logged at Information
   with the names.
3. A link returns to `Active` when the application shows that the feature is in its code:
   - a registration that names it;
   - a read of its state, which returns the state like for an `Active` link;
   - a state synchronization that names it. The response includes the feature. This changes the status
     only; it is still not a use of the feature (ADR 0009), so `LastUsedAt` and read counts stay as they
     are.
4. The Manager's feature view does not show `NotInCode` links, because the Node lists only `Active`
   ones. The Node refuses a state change through a `NotInCode` link with 409, so the state is fixed.
   A shared flag (ADR [0004](0004-flags-shared-by-name-on-a-node.md)) can still be switched through an
   application that has it `Active`; the change applies to every application, and the result names the
   applications with the hidden link too.
5. The daily sweep treats `NotInCode` like `Active`: after `FeatureStaleAfter` without use, the link
   becomes `PendingDeletion`, and only an administrator deletes it permanently.
6. `NodeConfiguration__HideFeaturesMissingFromRegistration` (default `true`) turns the hiding on. With
   `false`, registrations hide nothing, and at startup the Node makes every `NotInCode` link `Active`
   again. It is a Node setting because the case it is for, several programs under one application name,
   is a deployment decision.
7. The Node lists the hidden links at `GET /not-in-code/features`, which requires the Manager's signature.
   The Manager passes it on at `GET /api/nodes/{nodeId}/not-in-code/features` for administrators only,
   with `supported: false` for a Node that answers 404 (older than 1.4.0).
8. Manager Web gets an administrator page, Cleanup, with two views: "Not in code" (read-only) and
   "Pending deletion", which replaces the pending-deletion dialog.

### Exceptions to the development rules

These were accepted explicitly on 2026-12-23:

- Registration is no longer purely additive: it changes the status of links it does not name. It still
  deletes nothing and never changes a flag's state.
- The open registration and state-synchronization endpoints now change link statuses. They still never
  change a flag's state, and only affect the calling application's own links.
- The `Status` column gets a new value, and the state synchronization, read-only before, now writes when it
  shows a hidden feature again.

## Alternatives considered

- **A heartbeat from the state synchronization:** record when an instance last named each feature, and
  hide a feature after some hours without it. Correct during rolling deployments and with several programs
  per application, but it adds writes (or in-memory state lost on restart) for every synchronization, and
  hides every feature of an application that is simply down. Rejected for the load and the complexity.
- **Deleting features missing from a registration:** a downgrade would lose the state set in the Manager.
  Rejected.
- **A client option instead of a Node setting:** the client would send whether to hide. Rejected: the
  user wanted one switch per Node.
- **Letting the Manager switch hidden features:** for example to turn a feature off before a downgrade.
  Rejected: a feature that is not in the code should keep its state until it comes back.

## Consequences

- A feature removed from the code disappears from the feature view with the first registration of the new
  version, instead of after 30 days.
- During a rolling deployment the feature can disappear and reappear several times, until the last
  instance of the previous version stops. Reads are not affected.
- Several programs with different features under one application name make features flicker in the view;
  such Nodes need `HideFeaturesMissingFromRegistration=false`.
- Anyone who can reach the Node can send a registration that hides features of an application until its
  next read. A flag's state cannot be changed that way.
- **Downgrading the Node to 1.3.x:** an older Node does not know status `2`, so reads of hidden features
  would answer 404 and applications would use `initialState`. Before a downgrade, start the Node once with
  `HideFeaturesMissingFromRegistration=false`.
- An older Manager does not show the Cleanup page; its feature view hides `NotInCode` features like the new
  one. A new Manager shows that an older Node does not report them.
- The schema change only adds a nullable column.
