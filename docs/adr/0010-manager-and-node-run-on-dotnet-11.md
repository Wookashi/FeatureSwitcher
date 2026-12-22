# 0010. The Manager and the Node run on .NET 11; the client stays on netstandard2.0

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

- The Manager, the Node, `Shared/Abstraction`, their tests and `Console` target `net11.0`.
- All Microsoft packages of these projects (`Microsoft.Extensions.*`, `Microsoft.EntityFrameworkCore.*`,
  `Microsoft.AspNetCore.*`, `Microsoft.Bcl.Cryptography`) use one 11.x version, today 11.0.1.
- `Swashbuckle.AspNetCore` moves to 11.x: `Microsoft.AspNetCore.OpenApi` 11 requires `Microsoft.OpenApi` 3.x,
  which Swashbuckle 10 does not support.
- The Docker images build on `mcr.microsoft.com/dotnet/sdk:11.0` and run on `mcr.microsoft.com/dotnet/aspnet:11.0`.
- The client stays on `netstandard2.0`, and its Microsoft package references stay on the 10.x line. They
  move to a newer major version only by a separate decision, because that raises the minimum versions in
  every application that uses the client.
- The client tests run on both `net10.0` (the LTS most applications use) and `net11.0`; CI installs both SDKs.
- No schema change: EF Core 11 finds no pending model changes, and the existing migrations stay as they are.

## Alternatives considered

- **Stay on .NET 10 until .NET 12 (LTS, November 2027).** No support advantage either way, since both
  versions reach end of support on the same day. Rejected: the user chose to move now, and the Docker
  images keep the runtime change invisible to operators.
- **Move the client to net11.0 or to Microsoft.Extensions 11.** Rejected: it would drop applications on
  .NET Framework and .NET 10 or force newer framework packages on them, for no gain to the client.
- **Multi-target the Manager and the Node (net10.0 and net11.0).** Rejected: they ship as images with one
  runtime, so a second target only doubles builds and tests.

## Consequences

- Operators of the Docker images do nothing: the runtime is in the image. Anyone running the Manager or the
  Node outside Docker needs the ASP.NET Core 11 runtime.
- Developers need the .NET 11 SDK, and the .NET 10 runtime to run the client tests on net10.0.
- The 11.x support window ends on 2028-11-14; plan the move to .NET 12 (LTS) before then.
- Compatibility between versions is unchanged: the HTTP contracts and databases are the same. The
  Manager–Node compatibility test and the upgrade test from the previous release must pass before the
  images are published, as for any release.
