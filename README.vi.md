<div align="center">

# AI IT Service Desk — Backend

**Backend .NET 10 theo kiến trúc Modular Monolith cho hệ thống SupportFlow AI: quản lý phiếu IT phân quyền RBAC, kho tri thức, tự động hóa SLA và phân loại AI có con người duyệt.**

[![Backend quality gates](https://github.com/supportflow-ai/ai-it-service-desk/actions/workflows/ci.yml/badge.svg)](https://github.com/supportflow-ai/ai-it-service-desk/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![PostgreSQL 17](https://img.shields.io/badge/PostgreSQL-17-4169E1?logo=postgresql&logoColor=white)
![Cloudflare R2](https://img.shields.io/badge/Storage-Cloudflare%20R2-F38020?logo=cloudflare&logoColor=white)
![Architecture](https://img.shields.io/badge/Architecture-Modular%20Monolith-0F766E)

[English](README.md) | **Tiếng Việt**

**[✨ Tính năng](#features) • [🏗️ Kiến trúc](#architecture) • [🚀 Bắt đầu nhanh](#quick-start) • [⚙️ Cấu hình](#configuration) • [🧪 Kiểm thử](#testing) • [❓ FAQ](#faq)**

</div>

---

<a id="features"></a>
## ✨ Tính năng & Mô-đun

### Hệ sinh thái SupportFlow AI

| Thành phần | Kho mã nguồn | Phạm vi sở hữu |
| --- | --- | --- |
| **Backend (.NET)** | [supportflow-ai/ai-it-service-desk](https://github.com/supportflow-ai/ai-it-service-desk) | API HTTP, nghiệp vụ, phân quyền RBAC, Worker, Migrator, schema/migration PostgreSQL, hợp đồng HTTP & AI v1 |
| **Frontend (React)** | [supportflow-ai/ai-it-service-desk-web](https://github.com/supportflow-ai/ai-it-service-desk-web) | Giao diện React 19 / TypeScript / Ant Design, đồng bộ kiểu từ OpenAPI baseline |
| **AI Service (FastAPI)** | [supportflow-ai/ai-service](https://github.com/supportflow-ai/ai-service) | Gợi ý phân loại phiếu & embedding RAG nội bộ theo hợp đồng `contracts/ai/v1/openapi.yaml` |
| **Infra & Gateway** | [supportflow-ai/supportflow-ai-infra](https://github.com/supportflow-ai/supportflow-ai-infra) | Docker Compose, NGINX gateway, release manifest (`sources.lock.json`), backup & smoke test toàn hệ thống |

### 4 Mô-đun cốt lõi

| Mô-đun | Nhóm Application | Trách nhiệm chính | Quy tắc / Thiết kế nổi bật |
| --- | --- | --- | --- |
| **Identity** | `Auth`, `Passwords`, `Users`, `Departments` | Đăng ký, đăng nhập, xoay vòng/thu hồi phiên, đặt lại mật khẩu OTP qua SMTP, quản trị user & phòng ban | Tách ISP 3 cổng (`IAuthAccountGateway`, `IUserProfileGateway`, `IUserAdminGateway`), khóa dòng `FOR UPDATE`, fail-closed JWT security stamp, phiên kép ([ADR-018](docs/adr/ADR-018-session-lifecycle.md)) |
| **Ticketing** | `Crud`, `Lifecycle`, `Assignment`, `Conversation`, `Attachments`, `Triage`, `Sla`, `SupportTeams`, `Reports` | Vòng đời phiếu, phân công nhóm/Lead, bình luận & ghi chú nội bộ, tệp đính kèm R2 + ClamAV, SLA, báo cáo CSV | `TicketCommandGuard` + `expectedRevision` (`xmin`), idempotency nguyên tử, phạm vi đọc theo đội ([ADR-016](docs/adr/ADR-016-support-team-routing-and-agent-scope.md)) |
| **Knowledge** | `Authoring`, `Reading` | Bản nháp, xuất bản, tái xuất bản, lưu trữ, lịch sử phiên bản, tìm kiếm từ khóa (escape `ILike`) & thẻ | `KnowledgePermissions` theo vai trò & tác giả, tách đọc/ghi (`IKnowledgeQueries` / `IKnowledgeWriter`) |
| **AIAssistance** | `Triage`, `Rag`, `Reports` | Phân loại nháp, phân tích AI HITL, duyệt/ghi đè/từ chối, gợi ý RAG, báo cáo hiệu quả AI | Chỉ giao tiếp Ticketing qua `ModuleRules.Published` (`ITicketTriageBridge`), lưu bền PostgreSQL (`ai_analyses`, `ai_suggestions`), mặc định `NoOp` |

---

<a id="architecture"></a>
## 🏗️ Kiến trúc & Cấu trúc mã nguồn

Áp dụng **Modular Monolith** kết hợp **Module-First Clean Architecture** ([ADR-015](docs/adr/ADR-015-module-first-clean-architecture.md)): mô-đun là ranh giới ngoài cùng, Clean Architecture là cấu trúc bên trong mỗi mô-đun (`Presentation → Application → Domain`, `Infrastructure → Application → Domain`). Ranh giới tầng và mô-đun được cưỡng chế ở mức IL bằng `NetArchTest` + `Mono.Cecil` ([ModuleRules.cs](tests/ServiceDesk.ArchitectureTests/ModuleRules.cs)).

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
    Api/                     # Host HTTP: Program.cs, Authentication/, Endpoints/, Middleware/, OpenApi/, Dockerfile
    Worker/                  # Host tiến trình nền: SlaEvaluationWorker, AttachmentReconciliationWorker, Dockerfile
    Migrator/                # CLI vận hành DB: migrate, seed-roles, bootstrap-admin, check-production, Dockerfile
  Platform/                  # Hạ tầng dùng chung: ApplicationDbContext, 21 EF Migrations, R2ObjectStorageService, Clock
  BuildingBlocks/
    SharedKernel/            # RoleNames, PolicyNames, ICurrentUser, IUserDirectory, IObjectStorageService, ngoại lệ chung
    SharedKernel.Web/        # ApiErrorFilter, ExceptionOrigin
  Modules/
    Identity/                # Application/{Auth,Passwords,Users,Departments,Contracts,Ports} · Infrastructure/{...}
    Ticketing/               # Application/{Crud,Lifecycle,Assignment,Conversation,Attachments,Triage,Sla,SupportTeams,Reports,...}
    Knowledge/               # Application/{Authoring,Reading,Authorization,Contracts,Ports}
    AIAssistance/            # Application/{Triage,Rag,Reports,Contracts,Ports} · chỉ dùng Ticketing qua ModuleRules.Published
contracts/                   # backend/openapi-baseline.json (hợp đồng HTTP) · ai/v1/ (hợp đồng AI v1)
scripts/                     # run_backend.py, start_database_tunnel.py, run_r2_tests.py, validate_*.py, sql/*.sql
tests/                       # Domain.Tests · Application.Tests · ArchitectureTests · IntegrationTests (PostgreSQL thật)
docs/                        # adr/, architecture/, plans/, process/, runbooks/, archive/
```

---

<a id="quick-start"></a>
## 🚀 Bắt đầu nhanh

### Yêu cầu tiên quyết

| Công cụ | Phiên bản / Ghi chú |
| --- | --- |
| **.NET SDK** | Theo [global.json](global.json) (khóa phụ thuộc qua `packages.lock.json`) |
| **Python** | Theo [.github/workflows/ci.yml](.github/workflows/ci.yml) (`python3` trên Linux/macOS) |
| **PostgreSQL** | 17 (`pgvector/pgvector:0.8.1-pg17-bookworm`) — local hoặc VPS dùng chung |
| **Docker** | Bắt buộc cho `Category=Integration` (Testcontainers PostgreSQL) và build container image |

### Cách A: Chạy cô lập từ clone sạch

Cần PowerShell 7.4+ và Docker Compose v2 với Linux containers. [local.ps1](local.ps1) tự dựng PostgreSQL riêng, chạy migrate và seed vai trò, mở API tại `127.0.0.1:5000` và dọn toàn bộ dữ liệu tạm khi nhấn `Ctrl+C`.

```powershell
pwsh -File local.ps1 dev
pwsh -File local.ps1 test
```

### Cách B: Chạy local đầy đủ (4 bước)

1. **Tạo cấu hình `.env`** từ [.env.example](.env.example) (không commit bí mật lên Git):
   ```sh
   cp .env.example .env
   # Sinh khóa JWT (>= 32 byte UTF-8) và khóa OTP (32 byte Base64, tách riêng với JWT):
   python -c "import secrets; print('Jwt__SecretKey=' + secrets.token_hex(32))"
   python -c "import base64,secrets; print('Otp__Key=' + base64.b64encode(secrets.token_bytes(32)).decode())"
   ```
   Điền `Database__ConnectionString`, `Jwt__SecretKey`, `Otp__Key` và giữ `DOTNET_ENVIRONMENT=Development`, `ASPNETCORE_ENVIRONMENT=Development`, `ASPNETCORE_URLS=http://localhost:5000`.

2. **Restore (khóa phiên bản) & Build Release:**
   ```sh
   dotnet restore src/backend/ServiceDesk.sln --locked-mode
   dotnet build src/backend/ServiceDesk.sln -c Release --no-restore
   ```

3. **Khởi chạy API (và tunnel / Worker nếu cần):**
   ```sh
   # (Tùy chọn) Mở SSH tunnel nếu dùng PostgreSQL trên VPS nhóm:
   python scripts/start_database_tunnel.py

   # Chạy API tại http://localhost:5000:
   python scripts/run_backend.py --no-build api

   # (Tùy chọn) Chạy Worker ở terminal riêng:
   python scripts/run_backend.py --no-build worker
   ```

4. **Kiểm tra nhanh:**
   - Swagger UI (Development): `http://localhost:5000/swagger`
   - Health checks: `http://localhost:5000/health/live` (tiến trình) · `http://localhost:5000/health/ready` (kết nối PostgreSQL)
   - Chạy cùng Frontend ([ai-it-service-desk-web](https://github.com/supportflow-ai/ai-it-service-desk-web)): `npm ci && npm run dev` tại `http://localhost:5173` (Vite tự proxy `/api` sang cổng `5000`).

> [!NOTE]
> Luôn khởi chạy tiến trình local qua `python scripts/run_backend.py` vì .NET không tự đọc tệp `.env`.

> [!TIP]
> Trên máy mới chưa cài PostgreSQL hoặc chưa tạo `.env`, dùng `pwsh -File local.ps1 dev` là cách nhanh nhất để dựng API chạy thử.

---

<a id="configuration"></a>
## ⚙️ Cấu hình & Vận hành

### Ma trận năng lực & Fail-Fast

| Nhóm | Biến môi trường chính | Bắt buộc | Quy tắc Fail-Fast & Bảo mật |
| --- | --- | --- | --- |
| **Database** | `Database__ConnectionString` | Có | Staging/Production tách riêng role `servicedesk_migrator` (DDL) và `servicedesk_app` (chỉ DML) |
| **JWT & OTP** | `Jwt__SecretKey`, `Otp__Key` | Có | `Otp__Key` bắt buộc 32 byte Base64 ở mọi môi trường; Production chặn khóa JWT mẫu/ngắn |
| **SMTP (OTP)** | `Email__Smtp__Host`, `FromAddress`, … | Production | Thiếu cấu hình ở Production sẽ chặn startup; hàng đợi đặt lại mật khẩu lưu bền trong PostgreSQL |
| **Storage & Malware** | `R2__Endpoint`, `R2__AccessKeyId`, `R2__SecretAccessKey`, `R2__Bucket`, `Attachments__MalwareScanning__*` | Khi dùng tệp | **Cloudflare R2** ([ADR-017](docs/adr/ADR-017-cloudflare-r2-object-storage.md)) + **ClamAV** fail-closed ([clamd.conf](config/clamav/clamd.conf)); TTL upload 900s / download 300s; GC mặc định `Disabled` |
| **AI Service** | `Ai__Enabled`, `Ai__Endpoint`, `Ai__BearerToken` | Không | Mặc định `false` (`NoOp`, trả `Unavailable`); khi bật `true` bắt buộc origin hợp lệ & token ≥ 32 ký tự |
| **Proxy & CORS** | `AllowedOrigins`, `ReverseProxy__KnownProxies` | Staging/Prod | Khai báo đúng origin Web và IP NGINX gateway để CORS, IP rate-limit và `X-Correlation-Id` chính xác |

Chi tiết quy tắc nạp cấu hình và môi trường xem tại [docs/runbooks/environment-runbook.md](docs/runbooks/environment-runbook.md).

### Công cụ `ServiceDesk.Migrator` & Tách quyền PostgreSQL

| Lệnh | Mục đích | Lưu ý an toàn |
| --- | --- | --- |
| `migrate` | Áp dụng 21 EF Core migrations | Chạy bằng `servicedesk_migrator`, sau đó chạy `scripts/sql/lockdown_post_migrate.sql` |
| `seed-roles` | Khởi tạo 3 vai trò chuẩn (`Requester`, `Agent`, `Admin`) | Idempotent, chạy sau `migrate` |
| `bootstrap-admin` | Tạo tài khoản Admin đầu tiên (`BootstrapAdmin__*`) | Tiến trình chạy một lần, từ chối tài khoản đã tồn tại |
| `check-production` | Kiểm tra không còn mật khẩu demo mặc định | Chạy trước khi mở lưu lượng Production |
| `seed-demo` | Nạp dữ liệu mẫu (`SeedDemo__Enabled=true`) | Chỉ Development/Test; bị khóa cứng (`demo_seed_forbidden`) trên Staging/Production |

Quy trình cấp quyền và xác minh role PostgreSQL (`provision_postgres_roles.sql`, `lockdown_post_migrate.sql`, `verify_postgres_roles.sql`, `verify_app_runtime_boundaries.sql`) xem tại [docs/runbooks/postgresql-role-provisioning.md](docs/runbooks/postgresql-role-provisioning.md).

### Worker dọn khóa hội thoại

Worker dọn tối đa **250** khóa đã hết hạn mỗi phút mỗi instance (kể cả trên phiếu không còn ghi) và ghi log số khóa đã dọn. Sau mỗi lô, Worker đọc `ExpiresAt` nhỏ nhất (`ORDER BY ... LIMIT 1`), cảnh báo `AgeSeconds` và `FullBatches` nếu tuổi tồn tăng qua ba lượt liên tiếp, và ghi log thông tin khi phục hồi hết tồn. Đặt `Receipts__CleanupEnabled=false` rồi khởi động lại Worker để tạm dừng (đường ghi vẫn tiếp tục kiểm tra TTL).

### Build 3 container image

```sh
docker build -f src/backend/Hosts/Api/Dockerfile -t servicedesk-api:local .
docker build -f src/backend/Hosts/Worker/Dockerfile -t servicedesk-worker:local .
docker build -f src/backend/Hosts/Migrator/Dockerfile -t servicedesk-database:local .
```

---

<a id="testing"></a>
## 🧪 Kiểm thử & Quality Gates

| Tầng kiểm thử | Lệnh chạy (từ gốc repo) | Ghi chú |
| --- | --- | --- |
| **Tài liệu & công cụ** | `python scripts/validate_project_docs.py` <br> `python -m unittest discover -s scripts/tests -p "test_*.py"` | Thư viện chuẩn Python, kiểm phân loại `context-sources.json` & toàn bộ liên kết cục bộ |
| **Hợp đồng AI v1** | `./.venv/Scripts/python.exe scripts/validate_ai_contract.py` | Kiểm OpenAPI 3.1, fixtures & checksum (Linux/macOS dùng `./.venv/bin/python`) |
| **Unit, Architecture & OpenAPI** | `dotnet test src/backend/ServiceDesk.sln -c Release --no-build --filter "Category!=Integration&Category!=R2Live"` | Gồm `Domain.Tests`, `Application.Tests`, 60 luật `ArchitectureTests` (Clean/Module/God Port), `IDE0051`/`IDE0052` dead code, và `PublishedApiMatchesBaseline` |
| **PostgreSQL Integration** | `dotnet test src/backend/ServiceDesk.sln -c Release --no-build --filter "Category=Integration"` | Dùng PostgreSQL 17 Testcontainers (yêu cầu Docker đang chạy) |
| **Cloudflare R2 + ClamAV Live** | `python scripts/run_r2_tests.py --no-build` | Yêu cầu đủ 4 biến `R2_TEST__*` cho bucket test riêng (không fallback sang `R2__*`) |

> [!WARNING]
> Không tự sửa `packages.lock.json` để làm build đạt (`--locked-mode` khóa toàn bộ cây phụ thuộc). Trên máy Windows có chính sách Application Control (`0x800711C7`) chặn nạp DLL mới build, chạy `dotnet test` trong container `mcr.microsoft.com/dotnet/sdk:10.0` (kèm `-e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal` khi chạy `Category=Integration`).

### Luồng CI/CD (`dev → staging → main`)

Workflow [.github/workflows/ci.yml](.github/workflows/ci.yml) gồm 5 job:
1. **`secret_scan`**: Quét bí mật tự động bằng `gitleaks` trên mã nguồn và toàn bộ lịch sử/tag Git đã fetch.
2. **`backend`**: Kiểm tra tài liệu, `restore --locked-mode`, build Release (`TreatWarningsAsErrors`), toàn bộ Unit/Architecture/OpenAPI/PostgreSQL Integration tests, hợp đồng AI v1 và build 3 Docker image.
3. **`r2_live`**: Chạy thủ công (`workflow_dispatch`, `run_r2_live=true`) khi có đủ 4 secrets `R2_TEST_*`.
4. **`publish`**: Chạy thủ công (`workflow_dispatch`, `publish_images=true`) trên `dev`/`main` để đẩy 3 image bất biến lên GHCR kèm **SBOM**, **Provenance** và 3 artifact digest JSON ([backend-ghcr-traceability.md](docs/runbooks/backend-ghcr-traceability.md)).
5. **`notify_infra_staging`**: Gửi yêu cầu triển khai Staging sang `supportflow-ai-infra` khi push lên nhánh `staging`.

---

<a id="faq"></a>
## ❓ FAQ

<details>
<summary><b>1. Làm sao lấy JWT và thử API trên Swagger?</b></summary>
<br/>

- `Jwt__SecretKey` là **khóa ký của backend**, tuyệt đối không gửi cho frontend hay dán vào Swagger.
- `token` trong response đăng ký/đăng nhập mới là **JWT người dùng** (`Authorization: Bearer <token>`).
- Các bước:
  1. Gọi `POST /api/auth/register` (mật khẩu ≥ 8 ký tự gồm hoa, thường, số; server luôn cấp vai trò `Requester`) hoặc `POST /api/auth/login`.
  2. Sao chép `token`, nhấn **Authorize** trên Swagger và dán vào.
  3. Gọi `GET /api/auth/me` để kiểm tra phiên; làm mới bằng `POST /api/auth/refresh`, đăng xuất bằng `POST /api/auth/revoke`.
  4. Nhập sai mật khẩu 5 lần sẽ khóa 15 phút; các endpoint auth có giới hạn tần suất theo IP và email (`429 Too Many Requests` + `Retry-After`).
</details>

<details>
<summary><b>2. Phiên trình duyệt khác gì với client gọi API bằng Bearer token?</b></summary>
<br/>

Theo [ADR-018](docs/adr/ADR-018-session-lifecycle.md), ứng dụng web gửi header `X-Web-Session: 1` khi đăng ký, đăng nhập, xoay hoặc thu hồi phiên. Backend cấp cookie `__Host-` (`HttpOnly`, `Secure`, `SameSite=Strict`) kèm mã đối chiếu SHA-256 (`sd.accessProof` / `sd.refreshProof`) trong JSON; mọi request bảo vệ cần **đồng thời** cookie và mã khớp. Client API thuần không gửi `X-Web-Session: 1` vẫn dùng Bearer token truyền thống.
</details>

<details>
<summary><b>3. Vì sao lệnh <code>seed-demo</code> bị chặn trên Staging và Production?</b></summary>
<br/>

`DatabaseMaintenance.SeedDemoAsync` khóa cứng (`demo_seed_forbidden`) ngoài hai môi trường `Development` và `Test` để mật khẩu mẫu không bao giờ lọt vào Staging/Production. Hãy dùng `bootstrap-admin` để tạo Admin ban đầu và `check-production` để kiểm tra an toàn.
</details>

<details>
<summary><b>4. Chạy <code>dotnet test</code> trên Windows bị lỗi Application Control (<code>0x800711C7</code>) thì xử lý thế nào?</b></summary>
<br/>

Chạy bộ test bên trong container `mcr.microsoft.com/dotnet/sdk:10.0` (tương tự `local.ps1 test` cho Domain tests), và truyền thêm `-e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal` khi chạy `Category=Integration`.
</details>

---

<a id="tech-stack"></a>
## 🛠️ Công nghệ & Bản đồ tài liệu

### Công nghệ sử dụng

| Tầng | Công nghệ | Vai trò |
| --- | --- | --- |
| **Runtime & Web** | .NET 10, ASP.NET Core Minimal APIs | Modular Monolith HTTP API, Background Worker, Migrator CLI |
| **Dữ liệu & ORM** | PostgreSQL 17 (`pgvector`), EF Core | Lưu trữ quan hệ, kiểm soát đồng thời `xmin`, khóa `FOR UPDATE`, 21 migrations |
| **Lưu trữ & Bảo mật** | Cloudflare R2 (`AWSSDK.S3`), ClamAV, JWT + OTP | Presigned PUT/GET tệp đính kèm, quét mã độc fail-closed, phiên web `HttpOnly` + proof |
| **Kiểm thử & Chất lượng** | xUnit, NetArchTest, Mono.Cecil, Testcontainers | Unit/Application tests, kiểm soát ranh giới IL, integration test PostgreSQL & R2 thật |
| **CI/CD & Đóng gói** | GitHub Actions, Gitleaks, Docker, GHCR | Quét bí mật, build Release `--locked-mode`, phát hành image kèm SBOM/Provenance |

### Bản đồ tài liệu (SSOT)

| Chủ đề | Nguồn chính (SSOT) |
| --- | --- |
| Quy tắc làm việc & kỹ thuật | [AGENTS.md](AGENTS.md) · [Cẩm nang chung 4 kho](docs/team-handbook.md) · [Quy ước nhánh/commit/PR](docs/process/branch-commit-pr-convention.md) |
| Bản đồ tài liệu & chuẩn viết | [Bản đồ tài liệu](docs/README.md) · [Quy chuẩn tài liệu](docs/process/documentation-standard.md) · [Thuật ngữ](docs/process/technical-glossary.md) |
| Kiến trúc & Quyết định (ADR) | [Mô-đun và luồng xử lý](docs/architecture/backend-modules-and-use-cases.md) · [Danh mục ADR (ADR-001 → ADR-018)](docs/adr/README.md) |
| Hợp đồng API & Phân quyền | [Hợp đồng backend hiện hành](docs/architecture/current-backend-contract.md) · [Ma trận quyền RBAC](docs/architecture/rbac-permission-matrix.md) · [OpenAPI baseline](contracts/backend/openapi-baseline.json) |
| Vận hành, Migration & CI | [Môi trường](docs/runbooks/environment-runbook.md) · [Cấp quyền PostgreSQL](docs/runbooks/postgresql-role-provisioning.md) · [Triển khai & Rollback](docs/runbooks/backend-refactor-rollout.md) · [GitHub Actions](docs/runbooks/github-actions.md) |
| Hồ sơ lịch sử & Bằng chứng cũ | [docs/archive/sprint-1/](docs/archive/sprint-1/README.md) · [docs/archive/reviews/](docs/archive/reviews/README.md) · [docs/archive/artifacts/](docs/archive/artifacts/README.md) |

---

<a id="contributing"></a>
## 🤝 Đóng góp & Tương thích

- Tạo nhánh từ `dev` theo mẫu `<loại>/<mô-tả-ngắn-không-dấu>`, viết thông điệp commit và PR bằng tiếng Việt có dấu dạng `<loại>(<phạm vi>): <mô tả tiếng Việt>` ([chi tiết](docs/process/branch-commit-pr-convention.md)).
- Mặc định bảo toàn tương thích hợp đồng HTTP (`openapi-baseline.json`), enum đã lưu và toàn bộ 21 EF Core migrations đã phát hành; không rewrite lịch sử Git.
