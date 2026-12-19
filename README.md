<div align="center">

# AI IT Service Desk — Backend

**Modular .NET 10 backend powering SupportFlow AI: RBAC ticketing, knowledge base, SLA automation, and human-in-the-loop AI triage.**

[![Backend quality gates](https://github.com/supportflow-ai/ai-it-service-desk/actions/workflows/ci.yml/badge.svg)](https://github.com/supportflow-ai/ai-it-service-desk/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![PostgreSQL 17](https://img.shields.io/badge/PostgreSQL-17-4169E1?logo=postgresql&logoColor=white)
![Cloudflare R2](https://img.shields.io/badge/Storage-Cloudflare%20R2-F38020?logo=cloudflare&logoColor=white)
![Architecture](https://img.shields.io/badge/Architecture-Modular%20Monolith-0F766E)

**English** | [Tiếng Việt](README.vi.md)

**[✨ Features](#features) • [🏗️ Architecture](#architecture) • [🚀 Quick Start](#quick-start) • [⚙️ Configuration](#configuration) • [🧪 Testing](#testing) • [❓ FAQ](#faq)**

</div>

---

<a id="features"></a>
## ✨ Features

### SupportFlow AI Ecosystem

| Component | Repository | Ownership |
| --- | --- | --- |
| **Backend (.NET)** | [supportflow-ai/ai-it-service-desk](https://github.com/supportflow-ai/ai-it-service-desk) | HTTP API, domain logic, RBAC, Worker, Migrator, PostgreSQL schema/migrations, HTTP & AI v1 contracts |
| **Frontend (React)** | [supportflow-ai/ai-it-service-desk-web](https://github.com/supportflow-ai/ai-it-service-desk-web) | React 19 / TypeScript / Ant Design UI, typed against the OpenAPI baseline |
| **AI Service (FastAPI)** | [supportflow-ai/ai-service](https://github.com/supportflow-ai/ai-service) | Ticket classification suggestions & internal RAG embeddings per `contracts/ai/v1/openapi.yaml` |
| **Infra & Gateway** | [supportflow-ai/supportflow-ai-infra](https://github.com/supportflow-ai/supportflow-ai-infra) | Docker Compose, NGINX gateway, release manifest (`sources.lock.json`), backup & system-wide smoke tests |

### Core Modules

| Module | Application Groups | Core Responsibilities | Key Design Highlights |
| --- | --- | --- | --- |
| **Identity** | `Auth`, `Passwords`, `Users`, `Departments` | Registration, login, token rotation/revocation, SMTP OTP password reset, user & department admin | ISP split across 3 ports (`IAuthAccountGateway`, `IUserProfileGateway`, `IUserAdminGateway`), `FOR UPDATE` user locks, fail-closed JWT security stamp, dual-mode session ([ADR-018](docs/adr/ADR-018-session-lifecycle.md)) |
| **Ticketing** | `Crud`, `Lifecycle`, `Assignment`, `Conversation`, `Attachments`, `Triage`, `Sla`, `SupportTeams`, `Reports` | Ticket lifecycle, team/lead assignment, public comments & internal notes, R2 + ClamAV attachments, SLA tracking, CSV reports | `TicketCommandGuard` + `expectedRevision` (`xmin`), atomic idempotency, team-scoped reads ([ADR-016](docs/adr/ADR-016-support-team-routing-and-agent-scope.md)) |
| **Knowledge** | `Authoring`, `Reading` | Drafts, publishing, republishing, archiving, version history, keyword search (`ILike` escaped) & tags | Role & author-aware `KnowledgePermissions`, CQRS split (`IKnowledgeQueries` / `IKnowledgeWriter`) |
| **AIAssistance** | `Triage`, `Rag`, `Reports` | Draft classification, HITL AI analysis, approve/override/reject suggestions, RAG hints, AI effectiveness reports | Communicates with Ticketing solely via `ModuleRules.Published` (`ITicketTriageBridge`), persisted in PostgreSQL (`ai_analyses`, `ai_suggestions`), defaults to `NoOp` |

---

<a id="architecture"></a>
## 🏗️ Architecture

This repository follows a **Modular Monolith** combined with **Module-First Clean Architecture** ([ADR-015](docs/adr/ADR-015-module-first-clean-architecture.md)): modules form the outer boundary, while each module enforces Clean Architecture internally (`Presentation → Application → Domain`, `Infrastructure → Application → Domain`). Layer and module boundaries are enforced at IL level via `NetArchTest` + `Mono.Cecil` ([ModuleRules.cs](tests/ServiceDesk.ArchitectureTests/ModuleRules.cs)).

```mermaid
flowchart LR
    Client["Client / NGINX"] --> Api["Hosts/Api (Middleware, OpenAPI, Endpoints)"]
    Worker["Hosts/Worker"] --> Mods
    Migrator["Hosts/Migrator"] --> Platform
    Api --> Mods["Modules: Identity | Ticketing | Knowledge | AIAssistance"]
    Mods --> SK["BuildingBlocks: SharedKernel / SharedKernel.Web"]
    Api --> Platform["Platform (ApplicationDbContext, Migrations, R2, Clock)"]
    Worker --> Platform
    Platform --> DB[("PostgreSQL 17")]
    Platform --> R2[("Cloudflare R2")]
```

```text
src/backend/
  Hosts/
    Api/                     # HTTP Host: Program.cs, Authentication/, Endpoints/, Middleware/, OpenApi/, Dockerfile
    Worker/                  # Background Host: SlaEvaluationWorker, AttachmentReconciliationWorker, Dockerfile
    Migrator/                # DB CLI: migrate, seed-roles, bootstrap-admin, check-production, Dockerfile
  Platform/                  # Shared infra: ApplicationDbContext, 21 EF Migrations, R2ObjectStorageService, Clock
  BuildingBlocks/
    SharedKernel/            # RoleNames, PolicyNames, ICurrentUser, IUserDirectory, IObjectStorageService, shared exceptions
    SharedKernel.Web/        # ApiErrorFilter, ExceptionOrigin
  Modules/
    Identity/                # Application/{Auth,Passwords,Users,Departments,Contracts,Ports} · Infrastructure/{...}
    Ticketing/               # Application/{Crud,Lifecycle,Assignment,Conversation,Attachments,Triage,Sla,SupportTeams,Reports,...}
    Knowledge/               # Application/{Authoring,Reading,Authorization,Contracts,Ports}
    AIAssistance/            # Application/{Triage,Rag,Reports,Contracts,Ports} · accesses Ticketing via ModuleRules.Published
contracts/                   # backend/openapi-baseline.json (HTTP contract) · ai/v1/ (AI v1 contract)
scripts/                     # run_backend.py, start_database_tunnel.py, run_r2_tests.py, validate_*.py, sql/*.sql
tests/                       # Domain.Tests · Application.Tests · ArchitectureTests · IntegrationTests (real PostgreSQL)
docs/                        # adr/, architecture/, plans/, process/, runbooks/, archive/
```

---

<a id="quick-start"></a>
## 🚀 Quick Start

### Prerequisites

| Tool | Version / Notes |
| --- | --- |
| **.NET SDK** | Per [global.json](global.json) (dependencies pinned via `packages.lock.json`) |
| **Python** | Per [.github/workflows/ci.yml](.github/workflows/ci.yml) (`python3` on Linux/macOS) |
| **PostgreSQL** | 17 (`pgvector/pgvector:0.8.1-pg17-bookworm`) — local or shared VPS |
| **Docker** | Required for `Category=Integration` (Testcontainers PostgreSQL) and container builds |

### Option A: Isolated Run from a Clean Clone

Requires PowerShell 7.4+ and Docker Compose v2 with Linux containers. [local.ps1](local.ps1) provisions an isolated PostgreSQL instance, runs migrations and role seeding, binds the API strictly to `127.0.0.1:5000`, and cleans up temporary data on `Ctrl+C`.

```powershell
pwsh -File local.ps1 dev
pwsh -File local.ps1 test
```

### Option B: Full Local Setup (4 Steps)

1. **Create `.env`** from [.env.example](.env.example) (never commit secrets):
   ```sh
   cp .env.example .env
   # Generate JWT key (>= 32 UTF-8 bytes) and OTP key (32 Base64 bytes, separate from JWT):
   python -c "import secrets; print('Jwt__SecretKey=' + secrets.token_hex(32))"
   python -c "import base64,secrets; print('Otp__Key=' + base64.b64encode(secrets.token_bytes(32)).decode())"
   ```
   Fill in `Database__ConnectionString`, `Jwt__SecretKey`, `Otp__Key`, and keep `DOTNET_ENVIRONMENT=Development`, `ASPNETCORE_ENVIRONMENT=Development`, `ASPNETCORE_URLS=http://localhost:5000`.

2. **Restore (locked) & Build Release:**
   ```sh
   dotnet restore src/backend/ServiceDesk.sln --locked-mode
   dotnet build src/backend/ServiceDesk.sln -c Release --no-restore
   ```

3. **Start the API (and optional DB tunnel / Worker):**
   ```sh
   # (Optional) Open SSH tunnel if using the team's shared PostgreSQL VPS:
   python scripts/start_database_tunnel.py

   # Start API at http://localhost:5000:
   python scripts/run_backend.py --no-build api

   # (Optional) Start background Worker in a separate terminal:
   python scripts/run_backend.py --no-build worker
   ```

4. **Verify endpoints:**
   - Swagger UI (Development): `http://localhost:5000/swagger`
   - Health checks: `http://localhost:5000/health/live` (process) · `http://localhost:5000/health/ready` (PostgreSQL connectivity)
   - With Frontend ([ai-it-service-desk-web](https://github.com/supportflow-ai/ai-it-service-desk-web)): `npm ci && npm run dev` at `http://localhost:5173` (Vite proxies `/api` to port `5000`).

> [!NOTE]
> Always launch local processes with `python scripts/run_backend.py` because .NET does not load `.env` files automatically.

> [!TIP]
> On a fresh machine without local PostgreSQL or `.env` configured, `pwsh -File local.ps1 dev` is the fastest way to spin up a working API.

---

<a id="configuration"></a>
## ⚙️ Configuration & Operations

### Capability & Fail-Fast Matrix

| Area | Key Environment Variables | Required | Fail-Fast & Security Rules |
| --- | --- | --- | --- |
| **Database** | `Database__ConnectionString` | Yes | Staging/Production separate `servicedesk_migrator` (DDL) and `servicedesk_app` (DML-only) roles |
| **JWT & OTP** | `Jwt__SecretKey`, `Otp__Key` | Yes | `Otp__Key` requires 32 Base64 bytes in all environments; Production rejects sample/short JWT keys |
| **SMTP (OTP)** | `Email__Smtp__Host`, `FromAddress`, … | Production | Missing config blocks Production startup; password-reset queue is persisted in PostgreSQL |
| **Storage & Malware** | `R2__Endpoint`, `R2__AccessKeyId`, `R2__SecretAccessKey`, `R2__Bucket`, `Attachments__MalwareScanning__*` | When enabled | **Cloudflare R2** ([ADR-017](docs/adr/ADR-017-cloudflare-r2-object-storage.md)) + fail-closed **ClamAV** ([clamd.conf](config/clamav/clamd.conf)); 900s upload / 300s download TTL; GC defaults to `Disabled` |
| **AI Service** | `Ai__Enabled`, `Ai__Endpoint`, `Ai__BearerToken` | No | Defaults to `false` (`NoOp`, returns `Unavailable`); when `true`, requires valid origin & token ≥ 32 chars |
| **Proxy & CORS** | `AllowedOrigins`, `ReverseProxy__KnownProxies` | Staging/Prod | Must list exact Web origins and NGINX gateway IPs for CORS, IP rate-limiting, and `X-Correlation-Id` |

See [docs/runbooks/environment-runbook.md](docs/runbooks/environment-runbook.md) for full configuration rules.

### `ServiceDesk.Migrator` & PostgreSQL Role Separation

| Command | Purpose | Safety Notes |
| --- | --- | --- |
| `migrate` | Apply all 21 EF Core migrations | Run as `servicedesk_migrator`, then execute `scripts/sql/lockdown_post_migrate.sql` |
| `seed-roles` | Seed the 3 standard roles (`Requester`, `Agent`, `Admin`) | Idempotent; run after `migrate` |
| `bootstrap-admin` | Create initial Admin account (`BootstrapAdmin__*`) | One-time process; rejects if account already exists |
| `check-production` | Verify no default demo passwords remain | Run before opening Production traffic |
| `seed-demo` | Seed sample accounts (`SeedDemo__Enabled=true`) | Development/Test only; hard-blocked (`demo_seed_forbidden`) on Staging/Production |

See [docs/runbooks/postgresql-role-provisioning.md](docs/runbooks/postgresql-role-provisioning.md) for role provisioning and verification SQL scripts (`provision_postgres_roles.sql`, `lockdown_post_migrate.sql`, `verify_postgres_roles.sql`, `verify_app_runtime_boundaries.sql`).

### Conversation Receipt Cleanup Worker

The Worker purges up to **250** expired conversation-receipt keys per minute per instance (including inactive tickets) and logs deleted counts. After each batch, it queries the oldest remaining `ExpiresAt` (`ORDER BY ... LIMIT 1`), emits backlog warnings with `AgeSeconds` and `FullBatches` if age grows across three consecutive passes, and logs recovery once cleared. Set `Receipts__CleanupEnabled=false` and restart the Worker to pause cleanup (the write path continues enforcing TTL).

### Build 3 Container Images

```sh
docker build -f src/backend/Hosts/Api/Dockerfile -t servicedesk-api:local .
docker build -f src/backend/Hosts/Worker/Dockerfile -t servicedesk-worker:local .
docker build -f src/backend/Hosts/Migrator/Dockerfile -t servicedesk-database:local .
```

---

<a id="testing"></a>
## 🧪 Testing & Quality Gates

| Tier | Command (from repo root) | Scope |
| --- | --- | --- |
| **Docs & scripts** | `python scripts/validate_project_docs.py` <br> `python -m unittest discover -s scripts/tests -p "test_*.py"` | Python stdlib; validates `context-sources.json` classification & all local links |
| **AI v1 contract** | `./.venv/Scripts/python.exe scripts/validate_ai_contract.py` | OpenAPI 3.1, fixtures & checksums (Linux/macOS: `./.venv/bin/python`) |
| **Unit, Architecture & OpenAPI** | `dotnet test src/backend/ServiceDesk.sln -c Release --no-build --filter "Category!=Integration&Category!=R2Live"` | `Domain.Tests`, `Application.Tests`, 60 `ArchitectureTests` rules (Clean/Module/God Port), `IDE0051`/`IDE0052` dead code, and `PublishedApiMatchesBaseline` |
| **PostgreSQL Integration** | `dotnet test src/backend/ServiceDesk.sln -c Release --no-build --filter "Category=Integration"` | Real PostgreSQL 17 via Testcontainers (requires running Docker daemon) |
| **Cloudflare R2 + ClamAV Live** | `python scripts/run_r2_tests.py --no-build` | Requires all 4 `R2_TEST__*` variables pointing to a dedicated test bucket (never falls back to `R2__*`) |

> [!WARNING]
> Do not modify `packages.lock.json` manually to force a build (`--locked-mode` pins the entire dependency graph). On Windows machines where Application Control (`0x800711C7`) blocks loading newly built DLLs, run `dotnet test` inside `mcr.microsoft.com/dotnet/sdk:10.0` (add `-e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal` for `Category=Integration`).

### CI/CD Pipeline (`dev → staging → main`)

[.github/workflows/ci.yml](.github/workflows/ci.yml) runs 5 jobs:
1. **`secret_scan`**: Scans source and fetched Git history/tags with `gitleaks`.
2. **`backend`**: Validates docs, runs `restore --locked-mode`, Release build (`TreatWarningsAsErrors`), all Unit/Architecture/OpenAPI/PostgreSQL Integration tests, AI v1 contract checks, and builds all 3 Docker images.
3. **`r2_live`**: Manual opt-in (`workflow_dispatch`, `run_r2_live=true`) when the 4 `R2_TEST_*` secrets are configured.
4. **`publish`**: Manual (`workflow_dispatch`, `publish_images=true`) on `dev`/`main` to push immutable images to GHCR with **SBOM**, **Provenance**, and 3 digest JSON artifacts ([backend-ghcr-traceability.md](docs/runbooks/backend-ghcr-traceability.md)).
5. **`notify_infra_staging`**: Dispatches Staging deployment requests to `supportflow-ai-infra` on `staging` pushes when configured.

---

<a id="faq"></a>
## ❓ FAQ

<details>
<summary><b>1. How do I obtain a JWT and test endpoints in Swagger?</b></summary>
<br/>

- `Jwt__SecretKey` is the **backend signing key** — never share it with the frontend or paste it into Swagger.
- The `token` returned by register/login is the **user JWT** (`Authorization: Bearer <token>`).
- Steps:
  1. Call `POST /api/auth/register` (password ≥ 8 chars with upper, lower, digit; server always assigns `Requester`) or `POST /api/auth/login`.
  2. Copy `token`, click **Authorize** in Swagger, and paste it.
  3. Verify with `GET /api/auth/me`, refresh via `POST /api/auth/refresh`, and sign out via `POST /api/auth/revoke`.
  4. Five failed password attempts lock the account for 15 minutes; auth endpoints enforce IP + email rate limits (`429 Too Many Requests` + `Retry-After`).
</details>

<details>
<summary><b>2. How does the Browser Web Session differ from standard Bearer API clients?</b></summary>
<br/>

Per [ADR-018](docs/adr/ADR-018-session-lifecycle.md), the web app sends `X-Web-Session: 1` on auth lifecycle calls. The backend issues `HttpOnly`, `Secure`, `SameSite=Strict` `__Host-` cookies alongside SHA-256 session proofs (`sd.accessProof` / `sd.refreshProof`) in JSON; protected requests require **both** the cookie and matching proof. API clients that omit `X-Web-Session: 1` continue using standard Bearer tokens.
</details>

<details>
<summary><b>3. Why does <code>seed-demo</code> fail on Staging or Production?</b></summary>
<br/>

`DatabaseMaintenance.SeedDemoAsync` hard-blocks (`demo_seed_forbidden`) outside `Development` and `Test` environments so default demo credentials can never be seeded into Staging or Production. Use `bootstrap-admin` for initial Production/Staging admin setup and `check-production` to verify safety.
</details>

<details>
<summary><b>4. How do I run <code>dotnet test</code> on Windows if Application Control blocks DLLs (<code>0x800711C7</code>)?</b></summary>
<br/>

Run the test suite inside the official `.NET 10 SDK` Linux container (matching `local.ps1 test` for Domain tests), and pass `-e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal` when running `Category=Integration`.
</details>

---

<a id="tech-stack"></a>
## 🛠️ Tech Stack & Documentation

### Tech Stack

| Layer | Technology | Role |
| --- | --- | --- |
| **Runtime & Web** | .NET 10, ASP.NET Core Minimal APIs | Modular Monolith HTTP API, Background Worker, Migrator CLI |
| **Data & ORM** | PostgreSQL 17 (`pgvector`), EF Core | Relational persistence, `xmin` optimistic concurrency, `FOR UPDATE` locking, 21 migrations |
| **Storage & Security** | Cloudflare R2 (`AWSSDK.S3`), ClamAV, JWT + OTP | Presigned PUT/GET attachments, fail-closed malware scan, `HttpOnly` dual-proof web sessions |
| **Quality & Testing** | xUnit, NetArchTest, Mono.Cecil, Testcontainers | Unit/Application tests, IL architecture enforcement, real PostgreSQL & R2 integration |
| **CI/CD & Packaging** | GitHub Actions, Gitleaks, Docker, GHCR | Secret scanning, locked-mode Release builds, SBOM/Provenance container publishing |

### Documentation Map (SSOT)

| Topic | Primary Sources |
| --- | --- |
| Working & engineering rules | [AGENTS.md](AGENTS.md) · [4-Repo Team Handbook](docs/team-handbook.md) · [Branch/Commit/PR Convention](docs/process/branch-commit-pr-convention.md) |
| Doc map & writing standards | [Documentation Map](docs/README.md) · [Documentation Standard](docs/process/documentation-standard.md) · [Technical Glossary](docs/process/technical-glossary.md) |
| Architecture & ADRs | [Backend Modules & Use Cases](docs/architecture/backend-modules-and-use-cases.md) · [ADR Index (ADR-001 → ADR-018)](docs/adr/README.md) |
| API contracts & RBAC | [Current Backend Contract](docs/architecture/current-backend-contract.md) · [RBAC Permission Matrix](docs/architecture/rbac-permission-matrix.md) · [OpenAPI Baseline](contracts/backend/openapi-baseline.json) |
| Operations, Migration & CI | [Environment Runbook](docs/runbooks/environment-runbook.md) · [PostgreSQL Role Provisioning](docs/runbooks/postgresql-role-provisioning.md) · [Rollout & Rollback](docs/runbooks/backend-refactor-rollout.md) · [GitHub Actions](docs/runbooks/github-actions.md) |
| Historical archives | [docs/archive/sprint-1/](docs/archive/sprint-1/README.md) · [docs/archive/reviews/](docs/archive/reviews/README.md) · [docs/archive/artifacts/](docs/archive/artifacts/README.md) |

---

<a id="contributing"></a>
## 🤝 Contributing & Compatibility

- Branch from `dev` using `<type>/<short-kebab-description>`, and write commit/PR messages in accented Vietnamese following `<loại>(<phạm vi>): <mô tả tiếng Việt>` ([details](docs/process/branch-commit-pr-convention.md)).
- Preserve backward compatibility for the HTTP contract (`openapi-baseline.json`), persisted enum values, and all 21 released EF Core migrations; never rewrite Git history.
