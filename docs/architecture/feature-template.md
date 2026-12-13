# Mẫu một tính năng backend

Trạng thái: hướng dẫn hiện hành cho tính năng mới và khi sửa tính năng cũ trên `dev`. Không yêu cầu di chuyển hoặc đổi tên mã hiện có. Quy tắc ranh giới nằm ở [ADR-015](../adr/ADR-015-module-first-clean-architecture.md) và [AGENTS.md](../../AGENTS.md); hợp đồng HTTP nằm ở [hợp đồng hiện hành](current-backend-contract.md); trách nhiệm từng module nằm ở [mô-đun và luồng xử lý](backend-modules-and-use-cases.md).

Các module hiện viết hơi khác nhau (xem mục 8). Tính năng mới theo mẫu dưới đây, lấy Ticketing làm mẫu tham chiếu.

## 1. Một tính năng, một thư mục, một tệp

```text
Modules/<Module>/Application/<TínhNăng>/<TínhNăng>UseCase.cs
```

Tệp chứa đủ ba thứ, sau các dòng `using` và `namespace ...;`:

1. `<TínhNăng>Command` hoặc `<TínhNăng>Query`: `record` đầu vào của use case. Lệnh ghi có `uint? ExpectedRevision`.
2. `I<TínhNăng>` với đúng một phương thức `ExecuteAsync(..., CancellationToken)`, công khai.
3. `<TínhNăng>UseCase`: `internal sealed`, nhận phụ thuộc qua primary constructor.

Request body HTTP là kiểu của `Presentation`, không đưa xuống Application. DTO trả về dùng chung đặt ở `Application/Contracts`, cổng dữ liệu ở `Application/Ports`.

## 2. Thứ tự bước của lệnh ghi

Mọi lệnh ghi chạy cùng một thứ tự; không tự viết lại khung kiểm tra revision và lưu audit trong use case mới.

| Bước | Việc | Lỗi khi không đạt |
| --- | --- | --- |
| 1 | `ArgumentNullException.ThrowIfNull(command)`, rồi xác định danh tính người gọi qua `AuthenticatedActor` | 400 (lỗi lập trình) hoặc 403 nếu danh tính không dùng được |
| 2 | Kiểm vai trò / phân quyền (`TicketPermissions`, `KnowledgePermissions`) | 403 |
| 3 | Tải thực thể trong phạm vi quyền đọc | 404 (`KeyNotFoundException`), không lộ sự tồn tại |
| 4 | Điều kiện riêng của lệnh (chạy trước kiểm revision) | theo từng lệnh |
| 5 | Kiểm `expectedRevision` | 400 nếu thiếu hoặc bằng 0, 409 (`ConcurrencyConflictException`) nếu cũ |
| 6 | Gọi phương thức của Domain | 400 (`ArgumentException` qua `TicketCommandGuard.ApplyRule`) hoặc mã quy tắc của module |
| 7 | Lưu qua cổng ghi; ghi audit nếu lệnh có audit | 409 khi xung đột lúc lưu |

- Lệnh ghi Ticketing dùng `TicketCommandGuard` (`RequireCurrentRevision`, `ApplyRule`, `SaveWithSystemAuditAsync`) thay vì viết lặp lại các bước kiểm revision, chuyển `InvalidOperationException` thành `ArgumentException` và tạo bản ghi audit hệ thống.
- Tạo mới không có bước 3 và 5. Tạo phiếu giữ ticket và receipt trong cùng một giao dịch (xem [AGENTS.md](../../AGENTS.md)).

## 3. Ngoại lệ nghiệp vụ và ánh xạ HTTP

Mọi endpoint nhóm dưới `ApiErrorFilter` (`ServiceDesk.SharedKernel.Web`) dùng chung bảng ánh xạ ngoại lệ hiện hành trên `dev`:

| Tình huống | Ngoại lệ | HTTP |
| --- | --- | --- |
| Đầu vào thiếu, sai định dạng, ngoài giới hạn hoặc vi phạm quy tắc đã ánh xạ | `ArgumentException` | 400 |
| Không có quyền | `UnauthorizedAccessException` | 403 |
| Không tồn tại hoặc ngoài phạm vi được biết | `KeyNotFoundException` (không có body) | 404 |
| Xung đột ghi đồng thời, trùng `Idempotency-Key` | `ConflictException` / `ConcurrencyConflictException` | 409 |
| Dịch vụ ngoài không khả dụng | `ServiceUnavailableException` | 503 |
| Đang xử lý, nên thử lại | `RetryLaterException` (kèm header `Retry-After`) | 503 |

Quy ước:

- Với `ArgumentException` và `UnauthorizedAccessException`, `ApiErrorFilter` kiểm tra `ExceptionOrigin.IsRaisedByApplication(ex)`: chỉ ngoại lệ do mã ServiceDesk ném mới trả thông điệp cho client; ngoại lệ từ .NET hoặc thư viện (như `ArgumentNullException.ThrowIfNull`, EF Core, Npgsql) trả thông điệp chung và ghi log cảnh báo để không lộ chi tiết nội bộ.
- Ngoại lệ nghiệp vụ cần mã HTTP chung thì kế thừa lớp cơ sở trong `ServiceDesk.SharedKernel.Application` (`ConflictException`, `RetryLaterException`, `ServiceUnavailableException`); không thêm `catch` riêng của từng module vào `ApiErrorFilter`.
- Thông điệp lỗi mới viết tiếng Việt có dấu, nói rõ người dùng cần làm gì. Ngoại lệ: thông điệp của Identity giữ tương thích theo hợp đồng hiện có.
- Identity dùng kiểu kết quả (`AuthResult`, `IdentityOperationResult`) cho luồng xác thực để không lộ sự tồn tại của tài khoản; không áp dụng cho module khác.

Body lỗi mặc định do `ApiErrorFilter` trả: `{ "error": "..." }`.

## 4. Domain

- Quy tắc của trường (độ dài, định dạng, chuẩn hóa) đặt trong Domain, dùng thống nhất ở cả tạo mới lẫn cập nhật.
- Phương thức chuyển trạng thái tự kiểm trạng thái nguồn trước khi đổi trạng thái.
- Giá trị enum đã lưu không đổi nghĩa; giá trị chưa dùng được ghi chú bằng XML comment, không dùng `[Obsolete]` nếu cấu hình build coi cảnh báo là lỗi.

## 5. Presentation

- `app.MapGroup("/api/...").AddEndpointFilter<ApiErrorFilter>()`; endpoint chỉ gắn kết dữ liệu, gọi `I<TínhNăng>` và trả kết quả.
- Mỗi endpoint có `RequireAuthorization(...)`, tên (`WithName`) và `Produces` cho các mã trả về.
- Thêm hoặc đổi endpoint thì cập nhật [OpenAPI baseline](../../contracts/backend/openapi-baseline.json) có chủ đích.

## 6. Đăng ký

Đăng ký use case trong `Add<Module>Application` và adapter trong `Add<Module>Infrastructure` của tệp `<Module>Module.cs`. Host chỉ gọi `Add<Module>Module` và `Map...Endpoints`.

## 7. Kiểm thử

| Loại | Kiểm gì | Ở đâu |
| --- | --- | --- |
| Domain | Mỗi quy tắc: ngoại lệ, thông điệp, biên giá trị | `tests/ServiceDesk.Domain.Tests` |
| Application | Mỗi use case: quyền (403, 404), revision (400, 409), quy tắc nghiệp vụ; mock cổng | `tests/ServiceDesk.Application.Tests` |
| Integration | Lưu trữ, đồng thời, hợp đồng HTTP trên PostgreSQL thật | `tests/ServiceDesk.IntegrationTests` |
| Kiến trúc | Chạy sau mọi thay đổi chạm `using` hoặc tham chiếu | `tests/ServiceDesk.ArchitectureTests` |

Số kiểm thử chạy thực tế phải lớn hơn 0.

## 8. Khác biệt hiện có giữa các module

| Khía cạnh | Ticketing (mẫu) | Knowledge | Identity |
| --- | --- | --- | --- |
| Bố cục một tính năng | Một tệp | Ba tệp (`I...`, `...Command`, `...UseCase`) | Một tệp |
| Đầu vào | `Command`, `Query` | `Command`, `Query` | Request DTO từ `Application/Contracts` |
| Thứ tự `using` và `namespace` | `using` trước | `namespace` trước ở nhiều use case | `using` trước |
| Báo lỗi | Ngoại lệ qua `TicketCommandGuard` và `ApiErrorFilter` | Ngoại lệ qua `ApiErrorFilter` (và mã trạng thái riêng tại endpoint nếu cần) | Ngoại lệ cho quyền/đầu vào; kiểu kết quả (Result) cho xác thực |

Không di chuyển tệp chỉ để đồng nhất bố cục; áp dụng mẫu khi tạo tính năng mới hoặc khi đã phải sửa nhiều tệp của tính năng cũ.
