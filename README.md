# AI IT Service Desk — Backend

## Bắt đầu từ clone sạch

Cần PowerShell 7.4+ và Docker Compose v2 với Linux containers. Dev tạo PostgreSQL riêng, migrate và seed vai trò, API chỉ mở 127.0.0.1:5000. Không dùng dữ liệu thật. Ctrl+C dọn cả dữ liệu tạm. Test chạy bộ domain trên SDK Docker. Chạy độc lập từ gốc repo. Lệnh đầu chạy ứng dụng, lệnh sau kiểm thử nhanh. Bộ kiểm thử đầy đủ ở phần dưới.

~~~powershell
pwsh -File local.ps1 dev
pwsh -File local.ps1 test
~~~

[![Backend quality gates](https://github.com/supportflow-ai/ai-it-service-desk/actions/workflows/ci.yml/badge.svg)](https://github.com/supportflow-ai/ai-it-service-desk/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![PostgreSQL 17](https://img.shields.io/badge/PostgreSQL-17-4169E1?logo=postgresql&logoColor=white)
![Cloudflare R2](https://img.shields.io/badge/Storage-Cloudflare%20R2-F38020?logo=cloudflare&logoColor=white)
![Architecture](https://img.shields.io/badge/Architecture-Modular%20Monolith-0F766E)

Backend .NET của **SupportFlow AI** — hệ thống quản lý và tự động hóa xử lý yêu cầu IT nội bộ ứng dụng AI. Kho này sở hữu toàn bộ API HTTP, nghiệp vụ phân quyền, tiến trình nền, schema/migration PostgreSQL, hợp đồng OpenAPI và bộ kiểm thử tự động.

[Kiến trúc](#kiến-trúc--cấu-trúc-mã-nguồn) · [Bắt đầu nhanh](#bắt-đầu-nhanh) · [Cấu hình](#cấu-hình--ma-trận-năng-lực) · [Kiểm thử](#kiểm-thử--quality-gates) · [Migrator & Phát hành](#migrator-docker--phát-hành) · [Tài liệu](#bản-đồ-tài-liệu)

### Hệ sinh thái SupportFlow AI

| Thành phần | Kho mã nguồn | Phạm vi sở hữu |
| --- | --- | --- |
| **Backend (.NET)** | [supportflow-ai/ai-it-service-desk](https://github.com/supportflow-ai/ai-it-service-desk) | API, nghiệp vụ, phân quyền, Worker, Migrator, schema/migration, hợp đồng HTTP & AI v1 |
| **Frontend (React)** | [supportflow-ai/ai-it-service-desk-web](https://github.com/supportflow-ai/ai-it-service-desk-web) | Giao diện React 19 / TypeScript / Ant Design, đồng bộ kiểu từ OpenAPI baseline |
| **AI Service (FastAPI)** | [supportflow-ai/ai-service](https://github.com/supportflow-ai/ai-service) | Gợi ý phân loại phiếu & embedding nội bộ theo hợp đồng `contracts/ai/v1/openapi.yaml` |
| **Infra & Gateway** | [supportflow-ai/supportflow-ai-infra](https://github.com/supportflow-ai/supportflow-ai-infra) | Docker Compose, NGINX gateway, release manifest (`sources.lock.json`), backup & smoke toàn hệ thống |

---

## Kiến trúc & Cấu trúc mã nguồn

Áp dụng **Modular Monolith** kết hợp **Module-First Clean Architecture** ([ADR-015](docs/adr/ADR-015-module-first-clean-architecture.md)): module là ranh giới ngoài cùng, Clean Architecture là cấu trúc bên trong mỗi module (`Presentation → Application → Domain`, `Infrastructure → Application → Domain`). Ranh giới tầng và module được cưỡng chế ở mức IL bằng `NetArchTest` + `Mono.Cecil` ([ModuleRules.cs](tests/ServiceDesk.ArchitectureTests/ModuleRules.cs)).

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
  Platform/                  # Hạ tầng dùng chung: ApplicationDbContext, 20 EF Migrations, R2ObjectStorageService, Clock
  BuildingBlocks/
    SharedKernel/            # RoleNames, PolicyNames, ICurrentUser, IUserDirectory, IObjectStorageService, ngoại lệ chung
    SharedKernel.Web/        # ApiErrorFilter, ExceptionOrigin
  Modules/
    Identity/                # Application/{Auth,Passwords,Users,Departments,Contracts,Ports} · Infrastructure/{Accounts,Notifications,Persistence,Security,Configurations,Options}
    Ticketing/               # Application/{Crud,Lifecycle,Assignment,Conversation,Attachments,Triage,Sla,SupportTeams,Reports,...}
    Knowledge/               # Application/{Authoring,Reading,Authorization,Contracts,Ports}
    AIAssistance/            # Application/{Triage,Rag,Reports,Contracts,Ports} · chỉ dùng Ticketing qua ModuleRules.Published
contracts/                   # backend/openapi-baseline.json (hợp đồng HTTP) · ai/v1/ (hợp đồng AI v1)
scripts/                     # run_backend.py, start_database_tunnel.py, run_r2_tests.py, validate_*.py, sql/*.sql
tests/                       # Domain.Tests · Application.Tests · ArchitectureTests · IntegrationTests (PostgreSQL thật)
docs/                        # adr/, architecture/, plans/, process/, runbooks/, archive/ (hồ sơ lịch sử)
```

| Module | Nhóm Application | Trách nhiệm chính | Quy tắc / Thiết kế nổi bật |
| --- | --- | --- | --- |
| **Identity** | `Auth`, `Passwords`, `Users`, `Departments` | Đăng ký, đăng nhập, refresh/revoke theo chuỗi phiên, OTP đặt lại mật khẩu, quản trị user & phòng ban | Tách ISP 3 cổng (`IAuthAccountGateway`, `IUserProfileGateway`, `IUserAdminGateway`), khóa dòng người dùng (`FOR UPDATE`), fail-closed JWT security stamp |
| **Ticketing** | `Crud`, `Lifecycle`, `Assignment`, `Conversation`, `Attachments`, `Triage`, `Sla`, `SupportTeams`, `Reports` | Vòng đời phiếu, phân công nhóm/Lead, bình luận & ghi chú nội bộ, tệp đính kèm R2 + ClamAV, SLA, báo cáo CSV | `TicketCommandGuard` + `expectedRevision` (`xmin`), idempotency nguyên tử, phạm vi đọc theo đội ([ADR-016](docs/adr/ADR-016-support-team-routing-and-agent-scope.md)) |
| **Knowledge** | `Authoring`, `Reading` | Bản nháp, xuất bản, tái xuất bản, lưu trữ, lịch sử phiên bản, tìm kiếm (escape `ILike`) & thẻ | `KnowledgePermissions` theo vai trò & tác giả, tách đọc/ghi (`IKnowledgeQueries` / `IKnowledgeWriter`) |
| **AIAssistance** | `Triage`, `Rag`, `Reports` | Phân loại nháp, phân tích AI HITL, duyệt/ghi đè/từ chối, gợi ý RAG, báo cáo hiệu quả AI | Chỉ giao tiếp Ticketing qua `ModuleRules.Published` (`ITicketTriageBridge`), lưu bền PostgreSQL (`ai_analyses`, `ai_suggestions`), mặc định `NoOp` |

---

## Bắt đầu nhanh

### Yêu cầu tiên quyết

| Công cụ | Phiên bản / Ghi chú |
| --- | --- |
| **.NET SDK** | Theo [global.json](global.json) (khóa phụ thuộc qua `packages.lock.json`) |
| **Python** | Theo [.github/workflows/ci.yml](.github/workflows/ci.yml) (`python3` trên Linux/macOS) |
| **PostgreSQL** | 17 (`pgvector/pgvector:0.8.1-pg17-bookworm`) — local hoặc VPS dùng chung |
| **Docker** | Bắt buộc cho `Category=Integration` (Testcontainers PostgreSQL) và build container image |

### 4 bước chạy local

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

3. **Khởi chạy API (và tunnel/Worker nếu cần):**
   ```sh
   # (Tùy chọn) Nếu dùng PostgreSQL trên VPS nhóm, mở terminal riêng:
   python scripts/start_database_tunnel.py

   # Chạy API tại http://localhost:5000 (công cụ Python tự nạp .env vì .NET không đọc .env trực tiếp):
   python scripts/run_backend.py --no-build api

   # (Tùy chọn) Chạy Worker ở terminal riêng:
   python scripts/run_backend.py --no-build worker
   ```

4. **Kiểm tra nhanh:**
   - Swagger UI (Development): `http://localhost:5000/swagger`
   - Health checks: `http://localhost:5000/health/live` (tiến trình) · `http://localhost:5000/health/ready` (kết nối PostgreSQL)
   - Chạy cùng Frontend ([ai-it-service-desk-web](https://github.com/supportflow-ai/ai-it-service-desk-web)): `npm ci && npm run dev` tại `http://localhost:5173` (Vite tự proxy `/api` sang cổng `5000`).

<details>
<summary><strong>Hướng dẫn lấy JWT và thử API trên Swagger (dành cho thành viên mới)</strong></summary>

- `Jwt__SecretKey` là **khóa ký của backend**, tuyệt đối không gửi cho frontend hay dán vào Swagger.
- `token` trong response đăng ký/đăng nhập mới là **JWT người dùng** (`Authorization: Bearer <token>`).
- Các bước:
  1. Gọi `POST /api/auth/register` (mật khẩu ≥ 8 ký tự gồm hoa, thường, số; server luôn cấp vai trò `Requester`) hoặc `POST /api/auth/login`.
  2. Sao chép `token`, nhấn **Authorize** trên Swagger và dán vào.
  3. Gọi `GET /api/auth/me` để kiểm tra phiên; làm mới bằng `POST /api/auth/refresh`, đăng xuất bằng `POST /api/auth/revoke`.
  4. Nhập sai mật khẩu 5 lần sẽ khóa 15 phút; các endpoint auth có giới hạn tần suất theo IP và email (`429 Too Many Requests` + `Retry-After`).

</details>

---

## Cấu hình & Ma trận năng lực

| Nhóm | Biến môi trường chính | Bắt buộc | Quy tắc Fail-Fast & Bảo mật |
| --- | --- | --- | --- |
| **Database** | `Database__ConnectionString` | Có | Staging/Production tách riêng role `servicedesk_migrator` (DDL) và `servicedesk_app` (chỉ DML) |
| **JWT & OTP** | `Jwt__SecretKey`, `Otp__Key` | Có | `Otp__Key` bắt buộc 32 byte Base64 ở mọi môi trường; Production chặn khóa JWT mẫu/ngắn |
| **SMTP (OTP)** | `Email__Smtp__Host`, `FromAddress`, … | Production | Thiếu cấu hình ở Production sẽ chặn startup; hàng đợi đặt lại mật khẩu lưu bền trong PostgreSQL |
| **Storage & Malware** | `R2__Endpoint`, `R2__AccessKeyId`, `R2__SecretAccessKey`, `R2__Bucket`, `Attachments__MalwareScanning__*` | Khi dùng tệp | **Cloudflare R2** ([ADR-017](docs/adr/ADR-017-cloudflare-r2-object-storage.md)) + **ClamAV** fail-closed ([clamd.conf](config/clamav/clamd.conf)); TTL upload 900s / download 300s; GC mặc định `Disabled` |
| **AI Service** | `Ai__Enabled`, `Ai__Endpoint`, `Ai__BearerToken` | Không | Mặc định `false` (`NoOp`, trả `Unavailable`); khi bật `true` bắt buộc origin hợp lệ & token ≥ 32 ký tự |
| **Proxy & CORS** | `AllowedOrigins`, `ReverseProxy__KnownProxies` | Staging/Prod | Khai báo đúng origin Web và IP NGINX gateway để CORS, IP rate-limit và `X-Correlation-Id` chính xác |

Chi tiết quy tắc nạp cấu hình và môi trường xem tại [docs/runbooks/environment-runbook.md](docs/runbooks/environment-runbook.md).

---

## Kiểm thử & Quality Gates

| Tầng kiểm thử | Lệnh chạy (từ gốc repo) | Ghi chú |
| --- | --- | --- |
| **Tài liệu & công cụ** | `python scripts/validate_project_docs.py` <br> `python -m unittest discover -s scripts/tests -p "test_*.py"` | Thư viện chuẩn Python, kiểm phân loại `context-sources.json` & toàn bộ liên kết cục bộ |
| **Hợp đồng AI v1** | `./.venv/Scripts/python.exe scripts/validate_ai_contract.py` | Kiểm OpenAPI 3.1, fixtures & checksum (Linux/macOS dùng `./.venv/bin/python`) |
| **Unit, Architecture & OpenAPI** | `dotnet test src/backend/ServiceDesk.sln -c Release --no-build --filter "Category!=Integration&Category!=R2Live"` | Gồm `Domain.Tests`, `Application.Tests`, 60 luật `ArchitectureTests` (chặn vi phạm Clean/Module/God Port), `IDE0051`/`IDE0052` dead code, và `PublishedApiMatchesBaseline` |
| **PostgreSQL Integration** | `dotnet test src/backend/ServiceDesk.sln -c Release --no-build --filter "Category=Integration"` | Dùng PostgreSQL 17 Testcontainers (yêu cầu Docker đang chạy) |
| **Cloudflare R2 + ClamAV Live** | `python scripts/run_r2_tests.py --no-build` | Yêu cầu đủ 4 biến `R2_TEST__*` cho bucket test riêng (không fallback sang `R2__*`) |

> **Lưu ý:** Không tự sửa `packages.lock.json` để làm build đạt (`--locked-mode` khóa toàn bộ cây phụ thuộc). Trên máy Windows có chính sách Application Control (`0x800711C7`) chặn nạp DLL mới build, chạy `dotnet test` trong container `mcr.microsoft.com/dotnet/sdk:10.0` (kèm `-e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal` khi chạy `Category=Integration`).

---

## Migrator, Docker & Phát hành

### Công cụ `ServiceDesk.Migrator` & tách quyền PostgreSQL

| Lệnh | Mục đích | Lưu ý an toàn |
| --- | --- | --- |
| `migrate` | Áp dụng 20 EF Core migrations | Chạy bằng `servicedesk_migrator`, sau đó chạy `scripts/sql/lockdown_post_migrate.sql` |
| `seed-roles` | Khởi tạo 3 vai trò chuẩn (`Requester`, `Agent`, `Admin`) | Idempotent, chạy sau `migrate` |
| `bootstrap-admin` | Tạo tài khoản Admin đầu tiên (`BootstrapAdmin__*`) | Tiến trình chạy một lần, từ chối tài khoản đã tồn tại |
| `check-production` | Kiểm tra không còn mật khẩu demo mặc định | Chạy trước khi mở lưu lượng Production |
| `seed-demo` | Nạp dữ liệu mẫu (`SeedDemo__Enabled=true`) | Chỉ Development/Test; bị khóa cứng (`demo_seed_forbidden`) trên Staging/Production |

Quy trình cấp quyền và xác minh role PostgreSQL (`scripts/sql/provision_postgres_roles.sql`, `lockdown_post_migrate.sql`, `verify_postgres_roles.sql`, `verify_app_runtime_boundaries.sql`) xem tại [docs/runbooks/postgresql-role-provisioning.md](docs/runbooks/postgresql-role-provisioning.md).

### Build 3 container image

```sh
docker build -f src/backend/Hosts/Api/Dockerfile -t servicedesk-api:local .
docker build -f src/backend/Hosts/Worker/Dockerfile -t servicedesk-worker:local .
docker build -f src/backend/Hosts/Migrator/Dockerfile -t servicedesk-database:local .
```

### CI/CD & Luồng phát hành (`dev → staging → main`)

Workflow [.github/workflows/ci.yml](.github/workflows/ci.yml) gồm 4 job:
1. **`secret_scan`**: Quét bí mật tự động bằng `gitleaks` trên mã nguồn và lịch sử commit gần nhất.
2. **`backend`**: Kiểm tra tài liệu, `restore --locked-mode`, build Release (`TreatWarningsAsErrors`), toàn bộ Unit/Architecture/OpenAPI/PostgreSQL Integration tests, hợp đồng AI v1 và build 3 Docker images.
3. **`r2_live`**: Chạy thủ công (`workflow_dispatch`, `run_r2_live=true`) khi có đủ 4 secrets `R2_TEST_*`.
4. **`publish`**: Chạy thủ công (`workflow_dispatch`, `publish_images=true`) trên `dev`/`main` để đẩy 3 image bất biến lên GHCR kèm **SBOM**, **Provenance** và 3 artifact digest JSON ghép vào release manifest của `supportflow-ai-infra` ([backend-ghcr-traceability.md](docs/runbooks/backend-ghcr-traceability.md)).

---

## Bản đồ tài liệu

| Chủ đề | Nguồn chính (SSOT) |
| --- | --- |
| Quy tắc làm việc & kỹ thuật | [AGENTS.md](AGENTS.md) · [Cẩm nang chung 4 kho](docs/team-handbook.md) · [Quy ước nhánh/commit/PR](docs/process/branch-commit-pr-convention.md) |
| Bản đồ tài liệu & chuẩn viết | [Bản đồ tài liệu](docs/README.md) · [Quy chuẩn tài liệu](docs/process/documentation-standard.md) · [Thuật ngữ](docs/process/technical-glossary.md) |
| Kiến trúc & Quyết định (ADR) | [Mô-đun và luồng xử lý](docs/architecture/backend-modules-and-use-cases.md) · [Danh mục ADR (ADR-001 → ADR-017)](docs/adr/README.md) |
| Hợp đồng API & Phân quyền | [Hợp đồng backend hiện hành](docs/architecture/current-backend-contract.md) · [Ma trận quyền RBAC](docs/architecture/rbac-permission-matrix.md) · [OpenAPI baseline](contracts/backend/openapi-baseline.json) |
| Vận hành, Migration & CI | [Môi trường](docs/runbooks/environment-runbook.md) · [Cấp quyền PostgreSQL](docs/runbooks/postgresql-role-provisioning.md) · [Triển khai & Rollback](docs/runbooks/backend-refactor-rollout.md) · [GitHub Actions](docs/runbooks/github-actions.md) |
| Hồ sơ lịch sử & Bằng chứng cũ | [docs/archive/sprint-1/](docs/archive/sprint-1/README.md) · [docs/archive/reviews/](docs/archive/reviews/README.md) · [docs/archive/artifacts/](docs/archive/artifacts/README.md) |

---

## Quy ước đóng góp & Tương thích

- Tạo nhánh từ `dev` theo mẫu `<loại>/<mô-tả-ngắn-không-dấu>`, viết thông điệp commit và PR bằng tiếng Việt có dấu dạng `<loại>(<phạm vi>): <mô tả tiếng Việt>` ([chi tiết](docs/process/branch-commit-pr-convention.md)).
- Mặc định bảo toàn tương thích hợp đồng HTTP (`openapi-baseline.json`), enum đã lưu và toàn bộ 20 EF Core migrations đã phát hành; không rewrite lịch sử Git.

## Dọn khóa hội thoại

Worker dọn tối đa 250 khóa đã hết hạn mỗi phút mỗi instance, kể cả trên phiếu không còn ghi. Theo dõi số hàng hết hạn và log số khóa đã dọn. Nếu tồn tăng liên tục, đánh giá lại tốc độ trước khi tăng lô. Đặt Receipts__CleanupEnabled=false và khởi động lại Worker để dừng. Đường ghi vẫn kiểm TTL.

Sau mỗi lô, Worker đọc ExpiresAt nhỏ nhất qua ORDER BY và LIMIT 1. Cảnh báo có AgeSeconds và FullBatches nếu còn tồn. Kiểm tra khi tuổi tăng qua ba lượt. Log thông tin báo hết tồn sau khi phục hồi. Số lô tính riêng mỗi Worker.
