# AI IT Service Desk — Backend

Backend .NET của SupportFlow AI, tổ chức theo module trước, Clean Architecture bên trong từng module (Identity, Ticketing, Knowledge, AIAssistance). Kho này sở hữu API, nghiệp vụ, truy cập dữ liệu, tiến trình nền, migration và kiểm thử backend.

Theo `AI-02`, phân loại AI có người duyệt được nghiệm thu cùng Identity và Ticketing. Backend chịu trách nhiệm phân quyền, áp dụng quyết định duyệt và ghi audit. Phần phân loại đã có hợp đồng và adapter, còn thiếu luồng tích hợp từ phiếu đến bước duyệt. Bộ checkout liên kho có phạm vi và tiêu chí nghiệm thu trong `supportflow-ai-infra/docs/project/mvp.md`.

Mốc tài liệu: đối chiếu mã `dev` tại `07ce07a9dd50bcd143690c7ba1a19cc0048b9508`, cập nhật 2026-11-13, sau B1-PR3 (#64, phạm vi đọc phiếu của Agent theo nhóm hỗ trợ), B3 (#65, hạn mức tệp đính kèm và lock timeout) và các đợt gom cấu trúc thư mục (#68, #70, thư mục `Hosts`). Mốc này mô tả mã nguồn, không thay bằng chứng nghiệm thu. Xem [cẩm nang chung](docs/team-handbook.md), [quy chuẩn tài liệu](docs/process/documentation-standard.md) và [bảng thuật ngữ](docs/process/technical-glossary.md).

| Thành phần | Repo |
|---|---|
| Backend | https://github.com/supportflow-ai/ai-it-service-desk |
| Giao diện React | https://github.com/supportflow-ai/ai-it-service-desk-web |
| Dịch vụ phân loại AI và bản ghim hợp đồng | https://github.com/supportflow-ai/ai-service |
| Compose, NGINX và kiểm tra toàn hệ thống qua GitHub Actions | https://github.com/supportflow-ai/supportflow-ai-infra |

Bắt đầu tại [bản đồ tài liệu](docs/README.md) và [hợp đồng backend hiện hành](docs/architecture/current-backend-contract.md). Khi tích hợp, xem [quyền và điều kiện thao tác](docs/architecture/rbac-permission-matrix.md), [phương án tích hợp AI](docs/architecture/ai-integration-plan.md) và [lộ trình chuyển lưu trữ](docs/architecture/r2-storage-plan.md).

[Bảng mốc mã nguồn](docs/architecture/source-baseline.md) ghi mốc đối chiếu của tài liệu hiện hành. Hợp đồng OpenAPI và công cụ Python được công bố cùng mã tương ứng; đối chiếu HEAD và kết quả kiểm thử trước khi tích hợp.

## Khởi chạy backend trên máy phát triển

Chạy các lệnh từ thư mục gốc repo. Cần .NET SDK theo [global.json](global.json), Python theo [workflow](.github/workflows/ci.yml) và một PostgreSQL đã được khởi tạo. Dùng `python3` thay `python` trên Linux/macOS nếu cần.

1. Nếu chưa có `.env`, sao chép [.env.example](.env.example) thành `.env`. Không ghi đè file đã được người quản trị cấp và không đưa bí mật lên GitHub.
2. Điền `Database__ConnectionString` và `Jwt__SecretKey`. Với database dùng chung, nhận thông tin kết nối và khóa SSH riêng từ người phụ trách; xem [hướng dẫn kết nối VPS](docs/runbooks/shared-development-database.md). Không dùng tài khoản ứng dụng để chạy migration.
3. Nếu tạo môi trường riêng mới, tạo khóa ký JWT **một lần**, lưu vào `Jwt__SecretKey` và giữ lại cho những lần chạy sau. Có thể tạo chuỗi ngẫu nhiên tại máy bằng `python -c "import secrets; print(secrets.token_hex(32))"`. Không thay khóa mạnh đang dùng hoặc gửi khóa vào chat.
4. Giữ `DOTNET_ENVIRONMENT=Development`, `ASPNETCORE_ENVIRONMENT=Development` và `ASPNETCORE_URLS=http://localhost:5000` cho cách chạy local bên dưới. Các giá trị này là cấu hình máy phát triển, không phải cấu hình production.

Restore và build:

```sh
dotnet restore src/backend/ServiceDesk.sln --locked-mode
dotnet build src/backend/ServiceDesk.sln -c Release --no-restore
```

Nếu dùng database VPS, mở terminal riêng để giữ đường hầm SSH; bỏ qua bước này nếu dùng PostgreSQL trực tiếp tại máy:

```sh
python scripts/start_database_tunnel.py
```

Mở terminal khác, từ gốc repo khởi chạy API:

```sh
python scripts/run_backend.py --no-build api
```

API chạy tại `http://localhost:5000`; mở `http://localhost:5000/swagger` để thử API trong Development. Kiểm tra `http://localhost:5000/health/live` cho tiến trình và `http://localhost:5000/health/ready` cho kết nối PostgreSQL. Readiness không xác nhận schema/role đã được khởi tạo hoặc object storage sẵn sàng. Dừng API/tunnel bằng Ctrl+C tại terminal tương ứng.

**.NET không tự đọc `.env`.** Công cụ Python nạp file vào tiến trình con, rồi gọi `dotnet run` với `Release` và không dùng launch profile. Biến môi trường đã có ưu tiên hơn file; vì vậy biến cũ trong terminal có thể làm ứng dụng kết nối nhầm đích. Công cụ từ chối hai tên môi trường không khớp nhau. Xem [quy tắc nạp cấu hình](docs/runbooks/environment-runbook.md#nạp-cấu-hình-và-khởi-chạy).

Database mới cần được người phụ trách chạy `migrate` và `seed-roles` bằng công cụ Migrator sau khi xác minh đích. API/Worker không tự thực hiện các bước này. Database dùng chung đã khởi tạo thì thành viên chỉ cần kết nối, không chạy migration lại theo nhánh cá nhân.

Đăng ký, đăng nhập và thao tác ticket không cần object storage. Luồng tệp dùng `R2__Endpoint`, `R2__AccessKeyId`, `R2__SecretAccessKey`, `R2__Bucket`; bucket phải riêng tư và đích phải được xác nhận. URL upload mặc định 900 giây, download 300 giây, cấu hình bằng `R2__UploadExpirySeconds`/`R2__DownloadExpirySeconds`; TTL sai chặn startup. Quên mật khẩu ghi yêu cầu vào PostgreSQL; worker nhúng trong API gửi qua `Email__Smtp__*`. Chưa cấu hình SMTP thì job thất bại, không gửi (xem [.env.example](.env.example)). API bắt buộc khóa OTP riêng; các replica dùng cùng khóa và migration `AddDurablePasswordResetJobs` trước khi khởi động. Phản hồi 200 chỉ xác nhận tiếp nhận, không xác nhận thư đã gửi; queue đầy trả 503. AI mặc định NoOp, không cần khóa hay dịch vụ AI. Nếu cần chạy host Worker cho các tác vụ khác, dùng `python scripts/run_backend.py --no-build worker` ở terminal riêng.

Luồng xác nhận và tải tệp bắt buộc dùng ClamAV qua `Attachments__MalwareScanning__Host`/`Port` trên mạng riêng. Thiếu scanner hoặc scanner lỗi trả 503; tệp không qua kiểm tra không có URL tải. Dùng [cấu hình ClamAV](config/clamav/clamd.conf) để các giới hạn archive/encrypted không bị bỏ qua; vận hành phải cập nhật cơ sở dữ liệu chữ ký. Tệp legacy cũng được quét, download cấp URL cho bản sao riêng đã quét; mỗi URL phát sinh thêm một lần copy và scan. Object quarantine và bản sao chưa dọn vẫn riêng tư, thời hạn dọn chờ chính sách G4-07; không tự triển khai dịch vụ hoặc dùng bucket thật.

Worker đối soát attachment mặc định `Disabled` khi chưa có `Attachments__OrphanRetentionHours` được duyệt. Khi bật, phải dùng migration `20261128152942_AddAttachmentConfirmationLease`, drain host confirm cũ và cấu hình retention lớn hơn TTL download cộng thời gian xử lý; đối soát kiểm DB reference/lease trước xóa object. Không tự bật trên bucket thật; xem [kế hoạch R2](docs/architecture/r2-storage-plan.md).

## JWT là gì và lấy ở đâu?

JWT là chuỗi thông tin xác thực có chữ ký do backend cấp sau khi đăng nhập hoặc đăng ký thành công. Nó chứa danh tính, vai trò và thời hạn; nội dung không được mã hóa để giữ bí mật. Frontend gửi token trong header `Authorization: Bearer <token>` ở các yêu cầu cần đăng nhập.

- `Jwt__SecretKey` là **khóa ký của backend**, không phải token đăng nhập. Không gửi khóa này cho frontend hoặc đặt vào biến `VITE_...`.
- `token` trong response đăng ký/đăng nhập là **JWT của người dùng**. Không cần tạo JWT thủ công hoặc lấy từ một trang web khác.

Để lấy token trong Swagger:

1. Nếu chưa có tài khoản, gọi `POST /api/auth/register` với email, mật khẩu và `fullName` tùy chọn. Mật khẩu cần ít nhất 8 ký tự, có chữ hoa, chữ thường và chữ số. Server chỉ cấp vai trò Requester, bất kể role client gửi lên.
2. Hoặc gọi `POST /api/auth/login` bằng email/mật khẩu của tài khoản đã có.
3. Sao chép trường `token` từ response, nhấn **Authorize** trong Swagger và dán token. Không dán `Jwt__SecretKey`.
4. Gọi `GET /api/auth/me` để kiểm tra phiên. Access token hết hạn thì gọi `POST /api/auth/refresh` với `refreshToken` nhận lúc đăng nhập (mỗi lần làm mới cấp token mới; dùng lại token cũ thu hồi cả chuỗi phiên); đăng xuất bằng `POST /api/auth/revoke`. Chi tiết trong [hợp đồng hiện hành](docs/architecture/current-backend-contract.md#identity-sau-pr-47-48-và-nhánh-refactor).

Frontend tự nhận và gửi token khi người dùng đăng nhập. Không chia sẻ JWT cá nhân cho các thành viên khác. Đăng nhập sai 5 lần sẽ bị khóa 15 phút; API vẫn trả 401 chung. Các endpoint xác thực còn bị giới hạn tần suất theo IP và theo email (trả 429 kèm `Retry-After`).

## Chạy frontend cùng backend

Frontend ở repo riêng `ai-it-service-desk-web`. Trong checkout frontend, dùng Node theo `.nvmrc` rồi chạy:

```sh
npm ci
npm run dev
```

Mở `http://localhost:5173`. Máy chủ phát triển Vite chuyển `/api` sang `http://localhost:5000`, nên giữ API chạy ở terminal backend. Với cấu hình mặc định, không cần đưa JWT hoặc mật khẩu database vào frontend. Nếu đổi địa chỉ API hoặc gọi khác origin, xem cấu hình `VITE_API_BASE_URL` và CORS của hai repo.

## Repo infra có tác dụng gì?

Repo `supportflow-ai-infra` ghép các dịch vụ thành môi trường chạy chung: Compose khai báo container và mạng/volume, NGINX định tuyến frontend và `/api`, cấu hình môi trường xác định các dịch vụ kết nối với nhau, smoke test kiểm tra hệ thống qua gateway. Đây là nơi quản lý cách triển khai và khởi động các thành phần cùng nhau; nghiệp vụ vẫn thuộc backend.

Có thể phát triển backend trực tiếp trên máy với PostgreSQL được cấp mà không chạy cả repo infra. Muốn kiểm chứng đầy đủ hệ thống qua gateway hoặc triển khai các image độc lập thì cần cấu hình infra. Việc có repo infra không có nghĩa các dịch vụ đã được triển khai; môi trường VPS được ghi riêng trong runbook. GitHub Actions kiểm thử, build và chạy smoke theo từng kho. Phát hành GHCR dùng lượt chạy được yêu cầu riêng. Triển khai dùng manifest và runbook Infra. [Vận hành GitHub Actions](docs/runbooks/github-actions.md)

## Kiến trúc

```text
src/backend/
  Hosts/                           # Các project chạy được, mỗi project một Dockerfile
    Api/                           # Host HTTP: ghép module, middleware, health
    Worker/                        # Chương trình xử lý nền
    Migrator/                      # Công cụ migration và khởi tạo có chủ đích
  Platform/                        # Nền tảng dùng chung: ApplicationDbContext, migration, bảo trì DB, R2/S3, đồng hồ
  BuildingBlocks/
    SharedKernel/                  # Vai trò, actor hiện tại, đồng hồ, cổng lưu trữ, ngoại lệ nghiệp vụ dùng chung
    SharedKernel.Web/              # Thành phần HTTP dùng chung cho endpoint (bộ lọc lỗi)
  Modules/
    <Module>/                      # Identity, Ticketing, Knowledge, AIAssistance
      ServiceDesk.Modules.<Module>.csproj
      <Module>Module.cs
      Domain/  Application/  Infrastructure/  Presentation/
tests/                             # Domain, Application, Architecture, Integration
contracts/                         # Baseline HTTP và AI classification v1
```

Mỗi thư mục trong `Modules/` chứa một project. Tên assembly và namespace gốc giữ dạng `ServiceDesk.Modules.<Module>`. Host API đọc người dùng từ HTTP qua `Hosts/Api/Authentication/`. Module Identity sở hữu cấu hình JWT, tài khoản và phiên.

Module là ranh giới ngoài cùng. Bên trong module, Presentation và Infrastructure phụ thuộc Application, còn Application phụ thuộc Domain. Domain và Application độc lập với EF Core, Npgsql và ASP.NET Core. Mỗi module đăng ký dịch vụ qua lớp `<Module>Module` và đặt endpoint trong `Presentation` nếu có API HTTP. API và Worker ghép module qua các điểm đăng ký. AIAssistance dùng ba kiểu phân loại đã công bố của Ticketing. Xem [ADR-015](docs/adr/ADR-015-module-first-clean-architecture.md), [ADR-011](docs/adr/ADR-011-backend-module-boundaries.md) và [ADR-014](docs/adr/ADR-014-feature-use-cases-and-published-contracts.md).

Application tổ chức theo mô-đun và tính năng, mỗi tính năng một thư mục có giao diện `I<TínhNăng>` và lớp `<TínhNăng>UseCase`. Tại mốc 13/11/2026: Identity 11 luồng (đăng ký, đăng nhập, hồ sơ, làm mới/thu hồi phiên, đổi/quên/đặt lại mật khẩu, gán vai trò, danh sách người dùng, phòng ban), Ticketing 19 luồng (tạo, danh sách cá nhân và hàng đợi, chi tiết, cập nhật, nhận/phân công/hủy phân công, giải quyết/mở lại/đóng/hủy, bình luận, ghi chú nội bộ, timeline, tệp đính kèm), Knowledge 6 luồng (bản nháp, xuất bản, lưu trữ, chi tiết, tìm kiếm). Hàm xử lý HTTP gọi giao diện nghiệp vụ; lớp triển khai là `internal`. Các giao diện công khai và cổng tích hợp được kiểm tra riêng bằng kiểm thử kiến trúc. [Tài liệu mô-đun và luồng xử lý](docs/architecture/backend-modules-and-use-cases.md) mô tả trách nhiệm, giao dịch và phạm vi quyền hiện tại.

Quyền, điều kiện chuyển trạng thái, `expectedRevision` và mã lỗi của từng thao tác ticket nằm trong [hợp đồng hiện hành](docs/architecture/current-backend-contract.md). Agent xử lý phiếu thuộc nhóm đang hoạt động mà mình là thành viên hoặc phiếu được phân công trực tiếp theo `DEC-02`. Chủ phiếu có quyền công khai trên phiếu mình tạo, kể cả khi có vai trò Agent. Admin đọc toàn hệ thống. Phiếu ngoài phạm vi của từng thao tác trả `404`. [ADR-016](docs/adr/ADR-016-support-team-routing-and-agent-scope.md)

Identity khóa dòng người dùng trong PostgreSQL khi tạo hoặc thu hồi phiên để các bản API chạy song song vẫn nhất quán.

## Build và test

Cần SDK đúng phiên bản trong [global.json](global.json). Dependency được ghim bằng phiên bản cụ thể và NuGet lockfile.

`packages.lock.json` ghi lại các gói NuGet đã được giải quyết, gồm cả phụ thuộc gián tiếp. `restore --locked-mode` yêu cầu cấu hình dependency khớp lockfile và dừng nếu cần thay đổi lockfile; không tự cập nhật để làm build đạt. Khi chủ động nâng dependency, cập nhật và review lockfile trong cùng thay đổi.

`-c Release` chọn cấu hình biên dịch có tối ưu; nó **không** đặt môi trường thành Production. Backend vẫn chạy Development nếu biến môi trường đặt như trên. `--no-restore` dùng kết quả restore trước đó; `--no-build` dùng kết quả build Release đã có, không tự biên dịch mã mới. Sau khi sửa C#, build lại trước khi chạy với `--no-build`. Có thể bỏ `--no-build` ở công cụ Python để nó tự build khi chạy.

```sh
dotnet restore src/backend/ServiceDesk.sln --locked-mode
dotnet build src/backend/ServiceDesk.sln -c Release --no-restore
dotnet test src/backend/ServiceDesk.sln -c Release --no-build --filter "Category!=Integration&Category!=R2Live"
dotnet test src/backend/ServiceDesk.sln -c Release --no-build --filter "Category=Integration"
python scripts/run_r2_tests.py --no-build
```

Integration tests (`Category=Integration`) dùng PostgreSQL 17 Testcontainers và cần Docker đang hoạt động. Nhóm `Category=R2Live` dùng ClamAV Testcontainers và bucket test Cloudflare R2 riêng qua `R2_TEST__*` (không fallback sang `R2__*`); lưu ý chạy `dotnet test` không truyền `--filter` sẽ chọn cả `R2Live`. Application unit tests không cần database: chúng tham chiếu project module nhưng thay cổng dữ liệu bằng mock.

Đợt củng cố Identity thêm hai migration (`AddOtpFailedAttempts`, `AddRefreshTokenFamily`) và một migration tương thích triển khai cuốn chiếu (`DefaultRefreshTokenFamilyForLegacyWriters`); thứ tự áp dụng và quay lui nằm trong runbook. Xem [runbook kiểm chứng](docs/runbooks/backend-hardening-verification.md) để kiểm tra đúng commit và phân biệt test offline với PostgreSQL thật.

## CI bằng GitHub Actions

[Backend quality gates](.github/workflows/ci.yml) chạy khi mở/cập nhật PR, push vào main/dev/staging hoặc nhánh `codex/**`, và khi chạy thủ công trong tab Actions. Pipeline restore khóa phiên bản, build, unit/architecture/compatibility tests (`Category!=Integration&Category!=R2Live`), integration PostgreSQL thật (`Category=Integration`), kiểm tra AI contract và build ba image API, Worker và Migrator. Job `r2_live` chạy khi chủ động bật `workflow_dispatch` với `run_r2_live=true` (yêu cầu đủ bốn secrets `R2_TEST_*`, thiếu cấu hình thì fail); trên PR/push mặc định và fork PR (không nhận secrets), bước ghi chú xác nhận rõ `R2Live` chưa chạy. Kết quả test TRX và AI contract được lưu thành workflow artifacts.

Frontend và AI Service kiểm thử và build ở kho riêng. Infra dùng SHA Backend/Web đã ghim cho smoke. Job phát hành GHCR của Backend, Web và AI dùng `workflow_dispatch` với `publish_images=true` khi ref và kho thỏa điều kiện trong workflow. Job này cần quyền ghi package để công bố image và hiện vật truy vết. Việc triển khai production theo runbook Infra. [Hướng dẫn CI và phát hành](docs/runbooks/github-actions.md) · [Truy vết image Backend](docs/runbooks/backend-ghcr-traceability.md)

## Database và triển khai

API bắt buộc `Otp__Key`: khóa OTP riêng gồm 32 byte ngẫu nhiên, mã hóa Base64, dùng chung giữa các replica và giữ ổn định qua restart. Không dùng lại khóa JWT. Có thể tạo riêng bằng `python -c "import base64,secrets; print(base64.b64encode(secrets.token_bytes(32)).decode())"` trong terminal cá nhân; không gửi khóa vào chat hoặc đưa vào Git. Đổi khóa OTP làm các mã/payload cũ mất hiệu lực; người dùng yêu cầu mã mới và vẫn chịu hạn mức phát. Worker giữ nguyên mã khi retry; crash sau khi SMTP nhận thư có thể gây thư trùng. Xem [hợp đồng Identity](docs/architecture/current-backend-contract.md#identity-sau-pr-47-48-và-nhánh-refactor).

Production bắt buộc khóa JWT riêng ít nhất 32 byte UTF-8; khóa mẫu/thiếu bị từ chối. Giữ khóa mạnh, issuer và audience đang dùng để duy trì token hợp lệ. Tài khoản demo chỉ được tạo bằng lệnh riêng `seed-demo` trong Development/Test khi được bật rõ ràng, không được seed lúc API/Worker khởi động.

Công cụ `ServiceDesk.Migrator` hỗ trợ `migrate`, `seed-roles`, `seed-demo`, `bootstrap-admin`, `check-production`. Bootstrap Admin chỉ tạo tài khoản mới, nhận credential qua biến môi trường trên tiến trình một lần. Mã lỗi an toàn gồm `demo_seed_forbidden`, `bootstrap_existing_account`, `demo_default_password_present`.

Dockerfile API, Worker và Migrator nằm cạnh từng project trong `src/backend/Hosts/`, build từ gốc repo (image của Migrator vẫn mang tên `servicedesk-database`):

```sh
docker build -f src/backend/Hosts/Api/Dockerfile -t servicedesk-api:local .
docker build -f src/backend/Hosts/Worker/Dockerfile -t servicedesk-worker:local .
docker build -f src/backend/Hosts/Migrator/Dockerfile -t servicedesk-database:local .
```

Gateway và cách ghép hệ thống nằm trong repo infra. `/health/live` kiểm tra tiến trình, `/health/ready` kiểm tra PostgreSQL; `/health` giữ response tương thích. AI không hoạt động không làm readiness thất bại. Quy trình nâng cấp, bảo toàn volume/data và rollback nằm trong [runbook](docs/runbooks/backend-refactor-rollout.md).

## AI contract

Backend mặc định dùng NoOp. Có adapter HTTP tới AI Service khi bật cấu hình. Luồng Ticketing gọi AI và duyệt gợi ý còn chờ tích hợp. Contract chuẩn là `contracts/ai/v1/openapi.yaml`; repo AI ghim commit/checksum của bản phát hành. Backend sở hữu authorization, priority, confidence và mọi quyết định nghiệp vụ/Human-in-the-Loop. AI chỉ trả suggestions; mapper từ chối enum, score, correlation sai và trường lạ.

Chạy validator bằng Python venv theo [hướng dẫn hợp đồng AI](docs/runbooks/environment-runbook.md#python-venv-và-hợp-đồng-ai).

Xem [ADR-012](docs/adr/ADR-012-ai-contract-and-future-transport.md) cho cấu hình xác thực, giới hạn thời gian, thử lại và ngắt tạm kết nối của adapter. Chưa triển khai API quản trị nhóm hỗ trợ, tự đóng phiếu và dọn biên nhận. [Hợp đồng Ticketing và SLA](docs/architecture/current-backend-contract.md)

## Tương thích và lịch sử

Giữ API hiện tại, status enum, scope/replay idempotency và dữ liệu đã lưu. Migration bổ sung sửa độ rộng mã ticket sau 9.999; không reset sequence hoặc đổi số cũ. Không rewrite lịch sử Git. Tài liệu sprint/audit cũ được giữ làm bằng chứng lịch sử; kiến trúc triển khai hiện tại được mô tả bởi ADR-011–014, hợp đồng hiện hành và runbook trên.
