# Cấp quyền và xác minh PostgreSQL cho Staging

> **Cập nhật ngày:** 2026-12-13  
> **Mốc đối chiếu:** Backend `dev@496019f` (20 EF Core migrations, không thay đổi mã nguồn nghiệp vụ).

Tài liệu này là quy trình chính thức do Backend cung cấp để Infra/DevOps khởi tạo, tách quyền và xác minh hai role PostgreSQL (`servicedesk_migrator`, `servicedesk_app`) trước khi chạy migration và khởi động API/Worker trên Staging.

## 1. Phạm vi và bộ script SQL

Toàn bộ script dùng biến `psql`, tuyệt đối không hardcode mật khẩu và chạy theo chế độ `ON_ERROR_STOP=1`:

| Tệp | Người chạy | Thời điểm chạy | Mục đích |
| --- | --- | --- | --- |
| [provision_postgres_roles.sql](../../scripts/sql/provision_postgres_roles.sql) | Admin PostgreSQL (`servicedesk`) | 1 lần khi bootstrap (an toàn chạy lại idempotent) | Tạo/cập nhật `servicedesk_migrator` & `servicedesk_app`, chuyển owner schema `public` cho `servicedesk_migrator`, cấp quyền DB/schema/object và `ALTER DEFAULT PRIVILEGES` |
| [lockdown_post_migrate.sql](../../scripts/sql/lockdown_post_migrate.sql) | `servicedesk_migrator` (hoặc admin) | Ngay sau mỗi lần `ServiceDesk.Migrator migrate` | Khóa lại quyền trên `"__EFMigrationsHistory"`, thu hồi quyền `PUBLIC` và các quyền `TRUNCATE`/`REFERENCES`/`TRIGGER`/`UPDATE` trên bảng/sequence mới tạo |
| [verify_postgres_roles.sql](../../scripts/sql/verify_postgres_roles.sql) | `servicedesk_migrator` (hoặc admin) | Sau bootstrap và sau mỗi lần `migrate` | Kiểm tra thuộc tính role, không membership chéo, owner schema `public`, `pg_default_acl`, owner toàn bộ object và ma trận quyền hiệu lực |
| [verify_app_runtime_boundaries.sql](../../scripts/sql/verify_app_runtime_boundaries.sql) | `servicedesk_app` | Sau `migrate` + `lockdown_post_migrate.sql` + `seed-roles` | Xác nhận `servicedesk_app` dùng được advisory lock, đọc bảng hệ thống và bị từ chối (`42501`) với mọi thao tác DDL, `CREATE TEMP TABLE`, `TRUNCATE`, đọc `"__EFMigrationsHistory"` |

## 2. Ma trận quyền chuẩn theo từng role

| Đối tượng / Quyền | `servicedesk` (Admin bootstrap) | `servicedesk_migrator` (Migration/Maintenance) | `servicedesk_app` (API & Worker runtime) | `PUBLIC` |
| --- | --- | --- | --- | --- |
| Thuộc tính role | Superuser/Admin (chỉ dùng khi bootstrap) | `LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS` | `LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS` | — |
| Database đích (`servicedesk_staging`) | Toàn quyền | `CONNECT`, `TEMP` | Chỉ `CONNECT` (không `CREATE`, không `TEMP`) | Thu hồi toàn bộ (`REVOKE ALL`) |
| Schema `public` | — | **Owner** (`USAGE`, `CREATE`) | Chỉ `USAGE` (không `CREATE`) | Thu hồi toàn bộ (`REVOKE ALL`) |
| 23 bảng ứng dụng trong `public` | — | Owner | `SELECT`, `INSERT`, `UPDATE`, `DELETE` (không `TRUNCATE`, `REFERENCES`, `TRIGGER`) | Thu hồi toàn bộ |
| Bảng `public."__EFMigrationsHistory"` | — | Owner (đọc/ghi lịch sử migration) | **Không có quyền** (`REVOKE ALL`) | Thu hồi toàn bộ |
| 3 sequences trong `public` | — | Owner | `USAGE`, `SELECT` (không `UPDATE`) | Thu hồi toàn bộ |
| 2 functions + 1 trigger trong `public` | — | Owner | `EXECUTE` | Thu hồi toàn bộ |
| `search_path` mặc định | — | `public` | `public` | — |

### Kiểm kê đối tượng schema hiện tại (20 migrations)

Đối chiếu từ [ApplicationDbContext](../../src/backend/Platform/Persistence/ApplicationDbContext.cs) và [ModelSnapshot](../../src/backend/Platform/Persistence/Migrations/ApplicationDbContextModelSnapshot.cs):

- **Schema duy nhất:** `public`.
- **23 bảng ứng dụng + 1 bảng `"__EFMigrationsHistory"`:**
  - ASP.NET Core Identity (7 bảng): `AspNetRoles`, `AspNetUsers`, `AspNetRoleClaims`, `AspNetUserClaims`, `AspNetUserLogins`, `AspNetUserRoles`, `AspNetUserTokens`.
  - Nghiệp vụ (16 bảng): `tickets`, `ticket_idempotency`, `ticket_comments`, `ticket_attachments`, `attachment_upload_grants`, `support_teams`, `support_team_members`, `articles`, `article_tags`, `article_versions`, `departments`, `refresh_tokens`, `otp_codes`, `password_reset_jobs`, `ai_analyses`, `ai_suggestions`.
- **3 sequences:** `public.ticket_number_seq`, `public."AspNetRoleClaims_Id_seq"`, `public."AspNetUserClaims_Id_seq"`.
- **2 PL/pgSQL functions + 1 trigger:** `public.next_ticket_number()` (gọi `nextval('public.ticket_number_seq')` làm `DEFAULT` của `tickets.ticket_number`) và `public.refresh_tokens_default_family_id()` + trigger `BEFORE INSERT ON public.refresh_tokens`.
- **Hàm hệ thống runtime sử dụng:** `pg_advisory_xact_lock`, `hashtextextended`, `SET LOCAL lock_timeout` (API/Worker) và `pg_advisory_lock`/`pg_advisory_unlock` (Migrator) — đều thuộc `pg_catalog`, hoạt động bình thường với role không-superuser.
- **Extensions:** `0` (`CREATE EXTENSION` chưa nằm trong migration hiện tại).

## 3. Quy trình triển khai từng bước trên Staging

Thực hiện theo đúng thứ tự sau (thay `<DB_HOST>`, `<DB_PORT>`, `<DB_NAME>` theo môi trường Staging; truyền mật khẩu qua biến môi trường/secret manager):

### Bước 1: Bootstrap role & quyền bằng PostgreSQL admin (`servicedesk`)

```sh
psql -v ON_ERROR_STOP=1 \
  -h <DB_HOST> -p <DB_PORT> -U servicedesk -d <DB_NAME> \
  -v migrator_password="$SERVICEDESK_MIGRATOR_PASSWORD" \
  -v app_password="$SERVICEDESK_APP_PASSWORD" \
  -f scripts/sql/provision_postgres_roles.sql
```

Kiểm tra ngay sau bootstrap (trước khi chạy migration):

```sh
psql -v ON_ERROR_STOP=1 \
  -h <DB_HOST> -p <DB_PORT> -U servicedesk_migrator -d <DB_NAME> \
  -f scripts/sql/verify_postgres_roles.sql
```

### Bước 2: Chạy Migration & Khởi tạo dữ liệu nền bằng `servicedesk_migrator`

Cấu hình `Database__ConnectionString` của job `Migrator` trỏ bằng user **`servicedesk_migrator`** và `DOTNET_ENVIRONMENT=Staging` (xem thêm [quy trình rollout](backend-refactor-rollout.md)):

```sh
# 1. Áp dụng 20 EF Core migrations
ServiceDesk.Migrator migrate

# 2. Khóa quyền __EFMigrationsHistory và xác nhận không lọt quyền PUBLIC/DDL
psql -v ON_ERROR_STOP=1 \
  -h <DB_HOST> -p <DB_PORT> -U servicedesk_migrator -d <DB_NAME> \
  -f scripts/sql/lockdown_post_migrate.sql

# 3. Khởi tạo 3 vai trò chuẩn (Requester, Agent, Admin)
ServiceDesk.Migrator seed-roles

# 4. Tạo tài khoản Admin đầu tiên (chỉ truyền BootstrapAdmin__* cho lệnh một lần này)
ServiceDesk.Migrator bootstrap-admin

# 5. (Khuyến nghị) Xác nhận không tồn tại mật khẩu demo mặc định
ServiceDesk.Migrator check-production
```

### Bước 3: Xác minh quyền hiệu lực và ranh giới runtime trước khi bật API/Worker

```sh
# 1. Kiểm tra ownership, default ACL và quyền toàn bộ 23 bảng + 3 sequences + 2 functions
psql -v ON_ERROR_STOP=1 \
  -h <DB_HOST> -p <DB_PORT> -U servicedesk_migrator -d <DB_NAME> \
  -f scripts/sql/verify_postgres_roles.sql

# 2. Kiểm tra trực tiếp dưới user servicedesk_app (read + advisory lock PASS, 6 ca DDL/admin FAIL với 42501)
psql -v ON_ERROR_STOP=1 \
  -h <DB_HOST> -p <DB_PORT> -U servicedesk_app -d <DB_NAME> \
  -f scripts/sql/verify_app_runtime_boundaries.sql
```

Chỉ sau khi cả hai script đều báo `ALL ... CHECKS PASSED` mới khởi động API và Worker bằng connection string của `servicedesk_app`.

## 4. Trả lời 5 câu hỏi xác nhận từ Infra & Lưu ý cấu hình Staging

1. **Có cần chạy bootstrap SQL bằng PostgreSQL admin (`servicedesk`) không?**
   - **Có, chạy 1 lần lúc bootstrap.** Cần admin để tạo/cập nhật role, chuyển owner schema `public` cho `servicedesk_migrator`, khóa `PUBLIC` và thiết lập `ALTER DEFAULT PRIVILEGES FOR ROLE servicedesk_migrator IN SCHEMA public`. Sau bước này không dùng admin trong pipeline API/Worker/Migrator.
2. **Migration role (`servicedesk_migrator`) có phải owner của schema `public` không?**
   - **Có, bắt buộc.** Trên PostgreSQL 15+, `PUBLIC` không còn quyền `CREATE` trên `public`. Đặt `servicedesk_migrator` làm owner schema `public` giúp chạy đủ `migrate`, `seed-roles`, `bootstrap-admin`, `check-production` mà không cần `SUPERUSER`.
3. **Runtime role (`servicedesk_app`) có bị giới hạn DDL không?**
   - **Có, cấm hoàn toàn DDL.** Không có `CREATE` trên DB/schema, không có `TEMP`, không có `TRUNCATE`/`REFERENCES`/`TRIGGER` trên bảng, không có `UPDATE` trực tiếp trên sequence, và bị thu hồi toàn quyền trên `public."__EFMigrationsHistory"`.
4. **Có cần migration bổ sung hoặc backfill dữ liệu trước khi bật API không?**
   - **Không** trên database Staging khởi tạo mới. Migration `AddSupportTeams` đã tự seed hàng đợi `MANUAL_TRIAGE` (`5b1f0c2e-7a64-4d3b-9e18-2c6a8f4d1b07`).
   - Lưu ý: `ServiceDesk.Migrator seed-demo` bị khóa cứng trên `Staging` (`demo_seed_forbidden`). Khi tạo tài khoản `Agent` mới trên Staging, Admin cần thêm Agent đó vào nhóm `MANUAL_TRIAGE` qua API (`POST /api/support-teams/{id}/members`) để Agent thấy hàng đợi phiếu (ADR-016).
5. **Có yêu cầu cấu hình đặc biệt nào cho Staging ngoài các biến môi trường hiện tại không?**
   - `Otp__Key`: **bắt buộc** chuỗi Base64 32 byte (API từ chối khởi động nếu thiếu).
   - `Jwt__SecretKey` & `Email__Smtp__Host`: Validator chỉ ép cứng chống khóa mẫu/thiếu SMTP khi `IsProduction()`. Với `DOTNET_ENVIRONMENT=Staging`, Infra cần tự bảo đảm `Jwt__SecretKey` đủ mạnh (>= 32 byte UTF-8, không dùng giá trị mẫu) và cấu hình `Email__Smtp__*` nếu cần kiểm thử luồng Quên mật khẩu/OTP.
   - `AllowedOrigins`, `ReverseProxy__KnownProxies` / `ReverseProxy__KnownNetworks`: bắt buộc cấu hình đúng reverse proxy để CORS và IP rate-limit hoạt động chính xác (không gom mọi client về IP proxy).
   - `R2__*` & `Attachments__MalwareScanning__*`: hoặc để trống bộ `R2__*` (tắt upload), hoặc cấu hình đủ 4 biến (`Endpoint` là origin sạch không kèm path) cùng ClamAV (`Attachments__MalwareScanning__Host`, `Port`).
   - `Ai__Enabled`: giữ `false` (`NoOp`) khi chưa nối `ai-service`.

## 5. Xác nhận tương thích PostgreSQL 17 + pgvector 0.8.1

- **Trạng thái hiện tại:** Toàn bộ 20 migration và runtime hiện tại **tương thích hoàn toàn** với PostgreSQL 17 + pgvector 0.8.1.
- **Lưu ý cho Wave 2 (RAG / `pgvector` sau này):** Hiện tại BE chưa dùng extension `vector` nên **không cần chạy `CREATE EXTENSION vector`** trong đợt bootstrap Staging này. Khi Wave 2 bổ sung migration sử dụng `vector`, nếu extension chưa được đánh dấu trusted trên cụm PostgreSQL thì tài khoản admin (`servicedesk`) sẽ chạy 1 lần `CREATE EXTENSION IF NOT EXISTS vector SCHEMA public;` trước khi `servicedesk_migrator` chạy migration tương ứng.

### Bằng chứng kiểm chứng thực tế

Đã chạy kiểm chứng trọn quy trình ngày `2026-12-13` trên container tạm `pgvector/pgvector:0.8.1-pg17-bookworm` (`PostgreSQL 17.8`, extension `vector=0.8.1` sẵn có) với `DOTNET_ENVIRONMENT=Staging`:

1. `provision_postgres_roles.sql` khi thiếu biến `-v` dừng ngay với mã thoát `3`; khi truyền đủ biến tạo xong 2 role không-superuser và không in mật khẩu ra stdout.
2. `verify_postgres_roles.sql` trước migration đạt (`post_migrate=f`), xác nhận schema `public` thuộc sở hữu `servicedesk_migrator`, `pg_default_acl` có đủ 3 nhóm `r`/`S`/`f` cho `servicedesk_app` và không cấp quyền cho `PUBLIC`.
3. `ServiceDesk.Migrator` (`Release`, `--no-build`) kết nối bằng **`servicedesk_migrator`** chạy thành công tuần tự `migrate` → `lockdown_post_migrate.sql` → `seed-roles` → `bootstrap-admin` → `check-production`.
4. Chạy lại `provision_postgres_roles.sql` + `migrate` + `lockdown_post_migrate.sql` lần 2 đạt idempotent không lỗi.
5. `verify_postgres_roles.sql` sau migration đạt (`post_migrate=t`, xác nhận `23` bảng ứng dụng, `3` sequences, `2` functions do `servicedesk_migrator` sở hữu; `servicedesk_app` chỉ có `SELECT/INSERT/UPDATE/DELETE` trên bảng ứng dụng, `USAGE/SELECT` trên sequences, `EXECUTE` trên functions và bị thu hồi hoàn toàn quyền trên `"__EFMigrationsHistory"`).
6. `verify_app_runtime_boundaries.sql` chạy dưới kết nối **`servicedesk_app`** đạt (`triage_rows=1`, `identity_roles=3`, advisory lock thành công, và toàn bộ 6 phép thử `CREATE TABLE`, `CREATE TEMP TABLE`, `ALTER TABLE`, `DROP TABLE`, `TRUNCATE`, `SELECT __EFMigrationsHistory` đều bị chặn với SQLSTATE `42501`).
7. Thử nghiệm DML trong giao dịch `ROLLBACK` dưới `servicedesk_app` xác nhận sinh mã phiếu `IT-2026-0001` qua `public.next_ticket_number()` + `ticket_number_seq` và kích hoạt trigger `refresh_tokens_default_family_id` thành công. Container tạm đã được dọn sạch sau kiểm thử.
