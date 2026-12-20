# 0004. Flags are shared by name on a Node

- **Status:** Accepted
- **Date:** 2026-06-10 (recorded retroactively 2026-12-20)
- **Components:** Node, Manager, Manager Web, Client

## Context

Until 2026-06-10 a flag on a Node belonged to one application: the `Features` table had an `ApplicationId`
and names were unique per application (`IX_Features_ApplicationId_Name`). Two applications that registered
the same name had two independent flags.

That did not fit how features are rolled out:

- One feature often spans several applications (for example a frontend and a backend) and has to be
  switched on in all of them at once, with one switch.
- Separate flags for the same feature meant duplicates in the Manager and several flags to change instead
  of one.
- Users asked for flags shared between applications.

## Decision

- On each Node, a flag is identified by its name alone (`IX_Features_Name`, unique). Applications that
  register the same name reference one flag and share its state.
- Each application keeps its own application-feature link, which carries its lifecycle (last use, usage
  counts, pending deletion) and its own description and links.
- Changing a shared flag from any application's cell in the Manager changes the one state, and therefore
  every application on that Node that registered the name. The Feature Matrix marks such flags with a
  `Shared` tag and counts them in the summary.
- The first registration creates the flag with that application's initial state. A later application that
  registers the same name gets a link to the existing flag; its initial state does not change the flag's
  state.
- Sharing is per Node, so per environment: flags with the same name on different Nodes stay independent.
- Permanent deletion removes the application's link; the flag itself is deleted only when no other
  application references it.

## Alternatives considered

- **One flag per application (the model before 2026-06-10):** does not support one switch for a feature
  that spans several applications (see Context).
- **Explicit flag groups (opt-in sharing):** a flag is shared only when marked as shared. Rejected because
  it adds configuration on the client side for what the name already expresses.
- **Linking separate flags in the Manager:** flags stay separate on the Node and the Manager changes them
  together. Rejected because the states could still drift apart on the Node.

## Consequences

- A flag name is effectively global within an environment: picking a name that another application already
  uses joins its flag, with that flag's current state, not the application's initial state.
- The upgrade migration (`GroupFeaturesByName`) merged existing flags with the same name: the oldest flag
  (lowest id) survived with its state, the other states were discarded, and usage counts were summed.
- Description and links stay per application, so the Manager shows every application's use of a shared
  flag.
- The client has nothing to configure: the list of features it registers is the source of truth for its
  links.
