# 0002. Client 2.0: required name format with an explicit legacy opt-in

- **Status:** Accepted
- **Date:** 2026-12-20 (recorded retroactively 2026-12-20)
- **Components:** Client

## Context

Feature and application names are part of the Node's URLs and are shown in the Manager. Client 1.x only
logged a warning through `ILogger` for names outside the recommended format (more than 50 characters,
characters outside ASCII letters, digits, `_`, `-`, `.`). An application that passes no logger, like the
sample Console app, saw nothing, and long or non-ASCII names kept spreading.

Existing flags cannot simply be renamed: a renamed flag is a new flag on the Node and starts again from its
initial state. The goal is to keep existing names working while making new ones outside the format hard
enough to use that teams phase them out.

## Decision

- From client 2.0.0 (both `Client.Abstraction` and `Client.Implementation`), feature and application names
  must follow the format: at most 50 characters, ASCII letters, digits, `_`, `-` and `.`, starting with a
  letter. A name outside it throws `ArgumentException` when the `FeatureStateModel` or `FeatureManager` is
  created; the message names the problem and the way to keep an existing name.
- An existing name is kept only through an explicit, per-name exception, each marked `[Obsolete]` so that
  every use is compiler warning CS0618 (an error with `TreatWarningsAsErrors`):
  - `FeatureStateModel.WithLegacyName(name, initialState)` for a feature;
  - `AllowLegacyApplicationName = true` on `FeatureSwitcherBasicClientConfiguration`, or
    `FeatureManager.CreateWithLegacyApplicationName(...)`, for the application.
- The rules that keep URLs working apply to every name, including legacy ones: not empty, at most 100
  characters, no leading or trailing whitespace, none of `/ \ ? # %` or control characters.
- At startup the client logs one warning listing the names that use the exception.
- Custom `IFeatureStateModel` and `IFeatureSwitcherBasicClientConfiguration` implementations cannot use the
  exception: their names must follow the format.
- `FeatureStateModel` is `sealed`. The `FeatureManager` trusts a `FeatureStateModel` instance as already
  checked (for example its legacy-name marker); a subclass could re-implement the interfaces and return values
  that never went through those checks.

## Alternatives considered

- **Keep the 1.x warning:** invisible to applications without a logger, which is how the problem was found.
- **Reject names outside the format with no exception:** forces renames, and every renamed flag loses its
  state on the Node.
- **One global switch that allows all legacy names:** a single line turns the check off for every new flag
  too; the per-name exception keeps each legacy name visible in code.
- **A Roslyn analyzer:** a separate package to ship and maintain for the same effect; not wanted.
- **`[Experimental]` with a project diagnostic id (e.g. `FS0001`):** works through a polyfill, but
  `[Obsolete]` with CS0618 was chosen as the familiar, standard signal. `ObsoleteAttribute.DiagnosticId`,
  which would give a project-specific id, does not exist on netstandard2.0.
- **Marker interfaces so custom implementations can opt in to legacy names:** rejected; custom
  implementations follow the format.

## Consequences

- A breaking change, hence the major version. After upgrading the package, an application with a name
  outside the format does not start until the name is wrapped in the exception (with
  `#pragma warning disable CS0618`) or renamed.
- Classes deriving from `FeatureStateModel` no longer compile; use `FeatureStateModel` itself or implement
  `IFeatureStateModel`.
- Legacy names are easy to find in code (`WithLegacyName`, `AllowLegacyApplicationName`) and in the startup
  log. A future major version may remove the exception; no version is planned for it.
- Node and Manager are unchanged and keep accepting every name the URL rules allow, so older clients keep
  working.
