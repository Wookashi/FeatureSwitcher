# 0010. The Manager and the Node run on the latest released .NET; the client stays on netstandard2.0 and the oldest supported LTS

- **Status:** Accepted
- **Date:** 2026-12-22
- **Components:** Manager | Node | Shared | CI | Docker

## Context

The Manager, the Node and the shared libraries targeted .NET 10 (LTS), and the development rules said the
project stays on .NET 10 and installs no 11.x Microsoft packages. .NET 11 was released on 2026-11-10 (latest
patch 11.0.1, 2026-12-08). It is a Standard Term Support release, supported until 2028-11-14: the same day
support for .NET 10 ends, so moving gives newer ASP.NET Core and EF Core, not a longer support window.

The Manager and the Node ship only as Docker images, so their runtime comes with the image and operators
install nothing. The client is different: the NuGet package (netstandard2.0) runs inside the users' own
applications on .NET Framework, .NET 8, .NET 10 and later, and every package it references becomes a
dependency of those applications.

What must not break: existing Manager and Node databases (SQLite, WAL and without), Manager–Node
compatibility in both directions with 1.3.x, and the client's reach.

## Decision

- The Manager, the Node, `Shared/Abstraction`, their tests and `Console` target the latest released major
  version of .NET, whether LTS or STS. Today that is .NET 11 (`net11.0`).
- A new major version is adopted once it is generally available (no previews or release candidates) and the
  packages these projects need (EF Core, ASP.NET Core, Swashbuckle) have stable releases for it. The move is
  an ordinary change: build, tests, the Manager–Node compatibility test and the upgrade test from the
  previous release must pass, as for any release. It needs no new ADR.
- All Microsoft packages of these projects (`Microsoft.Extensions.*`, `Microsoft.EntityFrameworkCore.*`,
  `Microsoft.AspNetCore.*`, `Microsoft.Bcl.Cryptography`) use one version of that major line, today 11.0.1.
- `Swashbuckle.AspNetCore` uses a version that supports that line, today 11.x: `Microsoft.AspNetCore.OpenApi`
  11 requires `Microsoft.OpenApi` 3.x, which Swashbuckle 10 does not support.
- The Docker images build on the matching `mcr.microsoft.com/dotnet/sdk` image and run on the matching
  `mcr.microsoft.com/dotnet/aspnet` image, today `11.0`.
- The client stays on `netstandard2.0`. Its Microsoft package references (`Microsoft.Extensions.*`,
  `System.Text.Json`) use the line of the oldest LTS release of .NET that is still supported, today 10.x. A new
  LTS release does not move them: they move to the next LTS line six months before support for the current
  one ends, in a new client version with an upgrade note. Example: .NET 12 (LTS) comes out in November 2027,
  but the client stays on 10.x until about May 2028, six months before .NET 10 support ends in November 2028.
  Within the line the packages follow the latest patch.
- The client tests run on the client's package line (`net10.0`, the LTS most applications use) and on the
  version the Manager and the Node use (today `net11.0`); CI installs both SDKs.
- No schema change: EF Core 11 finds no pending model changes, and the existing migrations stay as they are.

## Alternatives considered

- **Stay on .NET 10 until .NET 12 (LTS, November 2027).** No support advantage either way, since both
  versions reach end of support on the same day. Rejected: the user chose to move now, and the Docker
  images keep the runtime change invisible to operators.
- **Follow only LTS releases, or pin each major version by its own ADR.** Rejected: the images carry their
  runtime, so following every released version costs operators nothing, and a new ADR for each move would
  only restate this decision.
- **Move the client to net11.0 or to Microsoft.Extensions 11.** Rejected: it would drop applications on
  .NET Framework and .NET 10 or force newer framework packages on them, for no gain to the client.
- **Client packages on the newest LTS line, a fixed time (e.g. six months) after its release.** Rejected: it
  forces newer packages on applications that are still on the previous LTS while that release is supported.
  Following the oldest supported LTS never requires a version an application on a supported LTS lacks.
- **Multi-target the Manager and the Node (net10.0 and net11.0).** Rejected: they ship as images with one
  runtime, so a second target only doubles builds and tests.

## Consequences

- Operators of the Docker images do nothing: the runtime is in the image. Anyone running the Manager or the
  Node outside Docker needs the ASP.NET Core runtime of the version in use, today 11, and a newer one after
  each move; the release notes say so.
- Developers need the SDK of the version in use (today .NET 11), and the .NET 10 runtime to run the client
  tests on net10.0.
- The client's package line moves about every two years, six months before the end of support of the LTS
  release it follows; the next move, to 12.x, is due around May 2028.
- A move of the Manager and the Node happens about once a year, after each November release. Following STS versions too keeps every
  version in use within its support window: .NET 11 is supported until 2028-11-14, a year after .NET 12 is
  released.
- Compatibility between versions is unchanged: the HTTP contracts and databases are the same. The
  Manager–Node compatibility test and the upgrade test from the previous release must pass before the
  images are published, as for any release.
