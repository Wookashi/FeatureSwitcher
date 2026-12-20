# 0003. FeatureManager reads feature definitions once at construction

- **Status:** Accepted
- **Date:** 2026-12-20 (recorded retroactively 2026-12-20)
- **Components:** Client

## Context

The `FeatureManager` checks feature names (see [0002](0002-client-name-format-with-explicit-legacy-opt-in.md))
and feature details (description and links, `IFeatureDetails`) when it is created. It used to read them
again from the feature objects at every registration and lookup.

A custom `IFeatureStateModel` or `IFeatureDetails` implementation can return different values on each read.
It could pass the checks at construction and later return a name outside the format or an oversized
description, which would be sent to the Node unchecked, including by the background re-registration that
runs after a start without the Node (`allowStartWithoutNode`). A feature added to the caller's list after
construction would also be registered without any check.

## Decision

- At construction the `FeatureManager` reads each feature's name, initial state, description (normalized)
  and links (copied) once, checks that copy, and keeps it.
- Registration and lookups use only that copy, never the feature object's `Name`, `InitialState`,
  `Description` or `Links` again.
- The list of features is copied as well: features added to the caller's list afterwards are not registered.
- The current state (`CurrentLocalState`) is runtime state, not part of the definition, and is still read and
  written on the feature object.

## Alternatives considered

- **Keep reading live values:** leaves the bypass described above open.
- **Check again at every registration:** a failure would surface late, possibly in the background after the
  application has started, and a name could still change between registration and lookup.
- **Accept only `FeatureStateModel`, or require marker interfaces:** would break custom implementations,
  which remain supported.

## Consequences

- What is checked is exactly what is sent and looked up, for every registration.
- Changing a feature's description or links after the manager is created, including on a
  `FeatureStateModel`, takes effect only after the application restarts. Before, a re-registration sent the
  new values.
- The initial state of a `FeatureStateModel` cannot change anyway; for custom implementations it is now fixed
  at construction too.
- No change to the Node or Manager.
