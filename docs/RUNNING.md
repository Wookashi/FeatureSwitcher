# Running Feature Switcher

This guide walks you through running the full Feature Switcher stack from scratch.
If you follow it top to bottom you will end up with a working Manager UI and one or
more Nodes registered to it.

There are three ways to run the stack, in order of how easy they are:

1. **[Docker Compose](#1-docker-compose-recommended)** — one command, brings up the Manager and three Nodes. Start here.
2. **[Plain `docker run`](#2-plain-docker-run-manager--one-node)** — run the published images by hand on a shared network. Good for understanding the moving parts or a custom deployment.
3. **[Local development (no Docker)](#3-local-development-without-docker)** — run the APIs and the web UI from source with the .NET SDK and Node.js.

---

## Architecture in one picture

```
Client Apps (SDK) ──HTTP──> Node (per-environment) ──HTTP──> Manager (central UI + API)
```

- **Manager** — central control plane. Hosts the web UI and REST API, keeps the node registry, manages users (JWT + roles), forwards feature toggles to nodes. Listens on **port 5033**.
- **Node** — one per environment (development, UAT, production…). Client apps register feature flags with it and read their state from it. Each node self-registers with the Manager on startup and accepts flag changes only when they are signed by that Manager (automatic, nothing to configure — see the [README](../README.md#manager--node-request-signing)). Listens on **port 5216**.
- **Client** — the `Wookashi.FeatureSwitcher.Client` NuGet package your .NET app uses to talk to a Node. Not a container.

Both Manager and Node store their data in **SQLite** under `/data`.

---

## 1. Docker Compose (recommended)

### Prerequisites

- [Docker](https://docs.docker.com/get-docker/) and Docker Compose (bundled with Docker Desktop)

That's it — you do **not** need the .NET SDK or Node.js for this path; everything is built inside the containers.

### Step 1 — Start the stack

From the repository root:

```bash
docker-compose up --build
```

This builds and starts four containers:

| Service | Container | URL |
|---------|-----------|-----|
| Manager UI + API | `manager` | http://localhost:8080 |
| Node — Development | `node-dev` | http://localhost:8081 |
| Node — UAT | `node-uat` | http://localhost:8082 |
| Node — Production | `node-prod` | http://localhost:8083 |

Add `-d` to run detached (in the background):

```bash
docker-compose up --build -d
```

> **Expected on first run:** the nodes start before any user exists in the Manager,
> so they **fail to register** and log an authentication error. This is normal —
> you fix it in the next step.

### Step 2 — Create the first admin account

The Manager ships with **no users**. On first launch it redirects you to a setup page.

1. Open **http://localhost:8080** — you'll land on the **Setup** page.
2. Create the initial **Admin** account.
   For local development use **`admin` / `admin`** so it matches the node credentials
   baked into `docker-compose.yml` (`ManagerSettings__Username` / `ManagerSettings__Password`).

### Step 3 — Restart the nodes so they register

Now that an admin exists, restart the nodes so they can authenticate and self-register:

```bash
docker-compose restart node-dev node-uat node-prod
```

Refresh the Manager UI — the three nodes now appear in the Feature Matrix. Done.

### Everyday commands

```bash
# View logs (all services, follow)
docker-compose logs -f

# Logs for one service
docker-compose logs -f manager

# Stop everything (keeps data volumes)
docker-compose down

# Stop and wipe all data (deletes the SQLite volumes)
docker-compose down -v
```

### Where is the data?

Each service persists its SQLite database in a named Docker volume:

| Volume | Contents |
|--------|----------|
| `fs_manager_data` | Manager DB (`/data/fs_manager.db`) — users, nodes, audit log |
| `fs_node_dev_data` | Dev node DB (`/data/fs_node.db`) |
| `fs_node_uat_data` | UAT node DB |
| `fs_node_prod_data` | Prod node DB |

These survive `docker-compose down`. Use `docker-compose down -v` to remove them.

---

## 2. Plain `docker run` (Manager + one Node)

Use this if you want to run the published images directly, e.g. on a server, without
the repo's compose file. The key is that the Node must be able to reach the Manager
by name, so we put both on a shared Docker network.

Images on Docker Hub:
- `wookashi123/featureswitcher-manager`
- `wookashi123/featureswitcher-node`

### Step 1 — Create a network

```bash
docker network create featureswitcher
```

### Step 2 — Start the Manager

```bash
docker run -d \
  --name manager \
  --network featureswitcher \
  -p 8080:5033 \
  -v fs_manager_data:/data \
  -e Jwt__SecretKey="ChangeMe_AtLeast32CharactersLong!!!!" \
  wookashi123/featureswitcher-manager:latest
```

> `Jwt__SecretKey` **must** be set and at least 32 characters — it signs the
> auth tokens. There is no default.

### Step 3 — Create the first admin

Open **http://localhost:8080**, complete the **Setup** page, and create an Admin
account. Pick credentials you'll reuse for the node below (e.g. `admin` / `admin`).

### Step 4 — Start a Node

The node authenticates to the Manager with the admin credentials you just created,
then self-registers. Note `ManagerSettings__Url` uses the **container name** `manager`
(resolvable because both are on the `featureswitcher` network):

```bash
docker run -d \
  --name node-prod \
  --network featureswitcher \
  -p 8081:5216 \
  -v fs_node_prod_data:/data \
  -e NodeConfiguration__Environment="production" \
  -e NodeConfiguration__Name="Production" \
  -e NodeConfiguration__Address="http://node-prod:5216" \
  -e ManagerSettings__Url="http://manager:5033" \
  -e ManagerSettings__Username="admin" \
  -e ManagerSettings__Password="admin" \
  wookashi123/featureswitcher-node:latest
```

Refresh the Manager UI — the node appears once registration succeeds. If you started
the node **before** creating the admin, just restart it: `docker restart node-prod`.

Repeat Step 4 with different `--name`, `-p`, `NodeConfiguration__Environment/Name/Address`,
and volume to add more environments.

---

## 3. Local development (without Docker)

Run the pieces from source when you're developing.

### Prerequisites

- [.NET SDK 11.0](https://dotnet.microsoft.com/download) (the client tests also run on .NET 10, so install its runtime too)
- [Node.js 22+](https://nodejs.org/) (for the Manager web UI; the Manager's Docker image builds it with Node.js 26 LTS)

> **Private NuGet feed note:** restore may try to reach a private feed
> (`nuget.int.cuk.pl`) and fail if it's unreachable. Skip the vulnerability audit with
> `dotnet restore -p:NuGetAudit=false` if you hit this.

### Build and test

```bash
# Build the whole solution
dotnet build FeatureSwitcher.sln

# Run the client SDK tests
dotnet test Client/Tests/Client.Implementation.Tests.csproj
```

### Run the Manager API

```bash
dotnet run --project Manager/Api/Manager.Api.csproj
```

In development the Manager uses a dev-only JWT secret from
`Manager/Api/appsettings.Development.json`, so you don't have to set `Jwt__SecretKey`.

### Run the Manager web UI

In a second terminal:

```bash
cd Manager/Web
npm install
npm run dev
```

Vite serves the UI (default http://localhost:5173) and proxies API calls to the
Manager. Open it, complete the Setup page, and create an admin.

### Run a Node API

In a third terminal:

```bash
dotnet run --project Node/Api/Node.Api.csproj
```

Configure it via `Node/Api/appsettings.Development.json` or environment variables
(`NodeConfiguration__*`, `ManagerSettings__*`). Make sure `ManagerSettings__Url`
points at your running Manager and `ManagerSettings__Username/Password` match the
admin you created.

### Try the console demo

A sample client app lives in `Console/`:

```bash
dotnet run --project Console/Console.csproj
```

---

## Configuration reference

### Manager

| Variable | Default | Description |
|----------|---------|-------------|
| `Jwt__SecretKey` | _(empty — **required**)_ | HMAC signing key for JWTs, **≥ 32 chars** |
| `Jwt__Issuer` | `FeatureSwitcher` | JWT issuer |
| `Jwt__Audience` | `FeatureSwitcher` | JWT audience |
| `Jwt__ExpirationMinutes` | `30` | Token lifetime in minutes. The web UI renews the token while the user is active, so this is also how long a session survives without activity. Allowed: 1–1440 (24 h) |
| `Jwt__MaxSessionMinutes` | `720` | Longest session in minutes, counted from login; renewals stop after that. `0` turns renewal off. Allowed: 0–10080 (7 days) |
| `Database__ConnectionString` | `Data Source=/data/fs_manager.db` | SQLite DB path |
| `AuditLog__Retention` | `365.00:00:00` | How long audit log entries are kept (`d.hh:mm:ss`); older ones are deleted at startup and daily. `00:00:00` keeps them indefinitely |
| `FeatureUsage__UnreadWarningAfter` | `45.00:00:00` | After how long without reads a registered feature is reported as unread in the UI (dimmed cell, "Not read" filter, cleanup hint); recently registered features are not reported. `00:00:00` disables the warning. Keep the nodes' `NodeConfiguration__UsageRetention` at least this long |
| `ASPNETCORE_ENVIRONMENT` | `Production` | Hosting environment |
| `TZ` | `Europe/Warsaw` | Timezone |

Listens on **5033** (HTTP). Mount a volume at **`/data`** to persist the database.

### Node

| Variable | Default | Description |
|----------|---------|-------------|
| `NodeConfiguration__Environment` | `testEnv` | Environment this node serves |
| `NodeConfiguration__Name` | `LocalNode` | Display name shown in the Manager UI |
| `NodeConfiguration__Address` | `http://localhost:5216` | Address the Manager uses to reach this node |
| `NodeConfiguration__ConnectionString` | `Data Source=/data/fs_node.db` | SQLite DB path |
| `NodeConfiguration__FeatureStaleAfter` | `30.00:00:00` | Idle time (`d.hh:mm:ss`) before a flag is marked pending-deletion |
| `NodeConfiguration__FeatureCleanupInterval` | `1.00:00:00` | How often the soft-delete sweep runs |
| `NodeConfiguration__HideFeaturesMissingFromRegistration` | `true` | Hide a flag from the Feature Matrix as no longer in the code when its application registers without it; nothing is deleted and a read or registration with it shows it again (ADR 0011). Set `false` when several programs with different flags register under one application name; at startup with `false`, every hidden flag is shown again |
| `NodeConfiguration__DiagnosticsInterval` | _(not set — disabled)_ | How often memory/GC statistics are logged, e.g. `00:15:00`; not set or `00:00:00` disables |
| `NodeConfiguration__UsageFlushInterval` | `00:01:00` | How often buffered flag usage (last-used time, daily read counts) is written to the database |
| `NodeConfiguration__UsageRetention` | `60.00:00:00` | How long daily read counts are kept; older ones are deleted by the daily sweep. The last read shown in the Manager comes from them, so keep it at least as long as the Manager's `FeatureUsage__UnreadWarningAfter`. `00:00:00` keeps them indefinitely; values below 7 days are raised to 7 |
| `ManagerSettings__Url` | `http://localhost:5033` | URL of the Manager service. The node registers there and fetches from it the keys that verify the Manager's requests; when not set, Manager requests are refused |
| `ManagerSettings__Username` | _(empty)_ | Manager admin username, for self-registration |
| `ManagerSettings__Password` | _(empty)_ | Manager admin password, for self-registration |
| `ManagerSettings__AllowUnsignedRequestsUntilManagerSigns` | `false` | Accept requests without the Manager's signature from a Manager older than request signing. Set it only while upgrading such a Manager; once the node sees the Manager signing, unsigned requests are refused again. Without it, an old Manager — or a node without `ManagerSettings__Url` — cannot change flags on this node |
| `ASPNETCORE_ENVIRONMENT` | `Production` | Hosting environment |
| `TZ` | `Europe/Warsaw` | Timezone |

Listens on **5216** (HTTP). Health endpoints:

- `GET /health/live` — liveness: answers as long as the node serves requests. Use it for
  container/orchestrator probes (the image's built-in `HEALTHCHECK` does). It answers from memory only —
  no database, no Manager, no network — so a slow dependency can never get a working node restarted.
  Keep it that way when changing the node: anything that needs I/O belongs in `/health`.
- `GET /health` — full report including Manager connectivity (`Degraded` while the Manager is
  unavailable, still HTTP 200) and `managerSignatureRequired` (whether the node accepts only requests
  signed by its Manager). Used by the Manager UI to show node status, version and the unsigned-node mark.
  Don't use it as a liveness probe: the Manager check can take longer than a typical probe timeout.

**HTTP or HTTPS between the Manager and the Nodes.** The node accepts flag changes only when they are
signed with a key it fetched from `ManagerSettings__Url`. Over plain `http://` that fetch is not protected:
anyone who can intercept or redirect the traffic can give the node a key of their own and then change its
flags, and can read flag data on the way. `http://` is fine when the Manager and the nodes share a network
only they can reach (for example one Docker network or one host). Otherwise use `https://` for
`ManagerSettings__Url` and for `NodeConfiguration__Address`, for example behind a reverse proxy that
terminates TLS; the containers themselves listen on HTTP.

Mount a volume at **`/data`** to persist the database. Give each node its own volume — see
"Node responds 503 / logs database busy" below.

### API documentation (Swagger)

Swagger is served only in the Development environment, at `/swagger` (e.g. http://localhost:8080/swagger
for the Manager from Docker Compose). To see it in a container, add `-e ASPNETCORE_ENVIRONMENT=Development`
(or `ASPNETCORE_ENVIRONMENT: "Development"` in `docker-compose.yml`). The database stays on the `/data`
volume. Don't use Development in production: it also turns on the dev-only settings from
`appsettings.Development.json`, such as the Manager's dev JWT secret when `Jwt__SecretKey` is not set.

In the Manager's Swagger, sign in with `POST /api/auth/login` and paste the token into **Authorize**. In
a node's Swagger, the endpoints tagged **Client** (used by client applications) work as they are. The
others are marked "Requires the Manager's signature": they accept only requests signed by the node's
Manager and answer 401 from Swagger, so use the Manager's API (`/api/nodes/{nodeId}/…`) for them.

> Configuration keys use the .NET double-underscore convention: `Section__Key`
> maps to the `Section:Key` entry in `appsettings.json`.

---

## Troubleshooting

**A Manager or node container stops right after starting, or keeps restarting.**
The application refused to start, for example because of an invalid setting or a database it
cannot open (a missing or read-only `/data` volume). The container exits instead of hanging, so
a restart policy restarts it. The first error lines of `docker logs <container>` say what to fix,
e.g. `Manager will not start: Jwt__ExpirationMinutes is 0 …`.

**Nodes don't show up in the Manager UI.**
The most common cause is that they started before the admin account existed, or their
credentials don't match. Confirm an admin exists (you completed Setup), confirm the
node's `ManagerSettings__Username/Password` match that admin, then restart the node.
Check the node logs (`docker-compose logs node-dev` or `docker logs node-prod`) for an
authentication error.

**Node logs "authentication failed" / 401 on startup.**
`ManagerSettings__Username` / `ManagerSettings__Password` don't match an existing Admin
account in the Manager. Fix the credentials (or the admin), then restart the node.

**Manager fails to start with a JWT/secret error.**
`Jwt__SecretKey` is missing or shorter than 32 characters. Set it to a long random
string. (Not needed when running locally in the Development environment, which uses a
dev secret.)

**Manager fails to start with "Invalid JWT settings".**
`Jwt__ExpirationMinutes` or `Jwt__MaxSessionMinutes` is out of range; the log line names the setting and
the allowed values. Fix it and start the Manager again.

**Node can't reach the Manager (connection refused).**
With `docker run`, both containers must be on the same network and `ManagerSettings__Url`
must use the Manager's **container name** (`http://manager:5033`), not `localhost`.
`localhost` inside a container refers to that container, not the host.

**Node responds 503 / logs "Database busy".**
The node's SQLite database was locked by another writer for longer than the write timeout
(10 s). The request is answered with `503` and `Retry-After`; clients fall back to their
cached flag state. Within a single node this should not happen under normal load, so check
for something else holding the database:
- each node must have **its own** `/data` volume — never share one database file between
  node containers;
- don't open the database with external tools (e.g. `sqlite3`, DB browsers) while the node
  is running;
- back up with SQLite's online backup instead of copying the file — a plain copy of a WAL
  database can also be inconsistent. The node image doesn't include the `sqlite3` CLI, so run it
  from the host or a helper container mounting the same volume, e.g.:
  ```bash
  docker run --rm -v fs_node_prod_data:/data -v /backup:/backup alpine \
    sh -c "apk add --no-cache sqlite && sqlite3 /data/fs_node.db '.backup /backup/fs_node.db'"
  ```
- slow storage (network volumes) makes every write slower and raises lock contention.

**The Feature Matrix shows "Signature rejected" for a node.**
The node refused the Manager's request signature. The node log says why, in a line like
`Rejected GET /applications from … : Manager signature check failed (WrongAudience)`:
- `WrongAudience` — the node now runs under a different `NodeConfiguration__Name` than the
  Manager entry you are using. A renamed node registers as a new entry; delete the old one.
- `UnknownKey` — the node could not get the Manager's keys. Check that the node's
  `ManagerSettings__Url` points to **this** Manager and that the node can reach it (the node
  log shows "not reachable for its signing keys").
- `clock_skew` — the clocks differ by more than a minute and the automatic correction did not
  help; sync the clocks (NTP) on both hosts.

The Manager keeps you logged in; only the affected node shows the message.

**After upgrading a node, an older Manager can no longer reach it.**
The node log says `The Manager does not sign its requests (older version), so this node refuses
them`. Upgrade the Manager (recommended — always upgrade the Manager first), or set
`ManagerSettings__AllowUnsignedRequestsUntilManagerSigns=true` on the node until the Manager is upgraded, then remove it.

**A flag disappeared from the Feature Matrix right after a deployment.**
Its application registered without it, so the node hides it as no longer in the code (ADR 0011);
the node log says `App … registered without … feature(s) it registered before`. Admins find it on the
Cleanup page, *Not in code*. If the flag is still in use — several programs with different flags register
under the same application name — set `NodeConfiguration__HideFeaturesMissingFromRegistration=false` on
the node and restart it; that shows every hidden flag again.

**Downgrading a node to 1.3.x.**
An older node does not know flags hidden as not in code: reads of them would answer 404 and applications
would fall back to `initialState`. Start the node once with
`NodeConfiguration__HideFeaturesMissingFromRegistration=false` first (it shows them again), then downgrade.

**Calling a node's API directly answers 401.**
Every node endpoint accepts only requests signed by the Manager, except the three the client
library uses (`POST /applications`, `GET …/state/`, `POST /applications/{app}/states`) and the health checks (`/health`,
`/health/live`). Change flags through the Manager UI or the Manager API.

**An application or feature is missing on the node after registration.**
The node refuses names that break its URLs, like the client library does: empty names, names
starting or ending with whitespace, and names containing `/ \ ? # %` or control characters.
An invalid application name refuses the whole registration (HTTP 400 with the reason); an invalid feature name
skips only that feature, the others are registered. The node log names the application, the
feature and the reason. Long names are still accepted and only logged as a warning.

**I want to start completely fresh.**
`docker-compose down -v` removes the data volumes, wiping users, nodes, and flags. The
next `up` will send you back through Setup.

**Restore fails reaching `nuget.int.cuk.pl`.**
That's a private feed. Run restores with `dotnet restore -p:NuGetAudit=false`.

---

## Related docs

- [`README.md`](../README.md) — project overview, roles, flag lifecycle, audit log
- [`Manager/DOCKERHUB.md`](../Manager/DOCKERHUB.md) — Manager image Docker Hub overview
- [`Node/DOCKERHUB.md`](../Node/DOCKERHUB.md) — Node image Docker Hub overview
