# Architecture Decision Records

Each architectural decision about Feature Switcher is recorded here as one Markdown file, written in English.
A decision is architectural when it changes how the components talk to each other, a public contract
(client API, Node or Manager HTTP API, configuration, storage), the security model, compatibility between
versions, or adds a dependency. Smaller choices stay in code review.

## How to add a decision

1. Copy [template.md](template.md) to `NNNN-short-title.md`, using the next free number (`0001`, `0002`, …).
2. Fill in every section. Name the alternatives you rejected and why.
3. Commit the ADR together with the change it describes, and add it to the index below.

A decision that has been accepted is not edited. To change it, write a new ADR and set the old one's status to
`Superseded by NNNN`.

## Status values

- **Proposed:** under discussion, not implemented yet.
- **Accepted:** decided; the code follows it.
- **Rejected:** considered and turned down; kept so the question is not reopened without new arguments.
- **Superseded by NNNN:** replaced by a later decision.

## Index

| No. | Title | Status | Date |
| --- | --- | --- | --- |
| [0001](0001-signed-manager-to-node-requests.md) | Signed Manager-to-Node requests | Accepted | 2026-12-16 |
| [0002](0002-client-name-format-with-explicit-legacy-opt-in.md) | Client 2.0: required name format with an explicit legacy opt-in | Accepted | 2026-12-20 |
| [0003](0003-feature-definitions-read-once-at-construction.md) | FeatureManager reads feature definitions once at construction | Accepted | 2026-12-20 |
| [0004](0004-flags-shared-by-name-on-a-node.md) | Flags are shared by name on a Node | Accepted | 2026-06-10 |
| [0005](0005-client-keeps-working-when-the-node-is-unavailable.md) | The client keeps working when the Node is unavailable | Accepted | 2026-10-14 |
| [0006](0006-node-liveness-answers-from-memory-only.md) | Node liveness answers from memory only | Accepted | 2026-10-13 |
| [0007](0007-manager-session-renewed-while-the-user-is-active.md) | Manager session is renewed while the user is active | Accepted | 2026-12-20 |
| [0008](0008-manager-refuses-to-start-with-unsafe-token-lifetimes.md) | Manager refuses to start with unsafe token lifetimes | Accepted | 2026-12-20 |
| [0009](0009-client-saves-feature-states-to-a-file.md) | The client saves feature states to a file and starts from it without the Node | Accepted | 2026-12-20 |
| [0010](0010-manager-and-node-run-on-latest-dotnet.md) | The Manager and the Node run on the latest released .NET; the client stays on netstandard2.0 and the oldest supported LTS | Accepted | 2026-12-22 |
| [0011](0011-features-missing-from-a-registration-are-hidden-as-not-in-code.md) | Features missing from a registration are hidden as not in code | Accepted | 2026-12-23 |
