# Mô-đun backend và luồng xử lý nghiệp vụ

Trạng thái: mô tả hiện hành. Đối chiếu mã `dev` tại `07ce07a9dd50bcd143690c7ba1a19cc0048b9508`, cập nhật 2026-11-13. Quyết định nền tảng: [ADR-011](../adr/ADR-011-backend-module-boundaries.md), [ADR-014](../adr/ADR-014-feature-use-cases-and-published-contracts.md), [ADR-015](../adr/ADR-015-module-first-clean-architecture.md). Quyền và phản hồi HTTP chi tiết ở [hợp đồng hiện hành](current-backend-contract.md). Mốc đối chiếu không khẳng định bản làm việc của người đọc đã chứa commit này.

## Chiều phụ thuộc

Mã nguồn tổ chức theo module trước, Clean bên trong module theo [ADR-015](../adr/ADR-015-module-first-clean-architecture.md) (đã hợp nhất vào `dev` qua PR #50–#53; ADR được chấp nhận ngày 13/11/2026). Đối chiếu [bảng mốc nguồn](source-baseline.md) trước khi đọc liên kết mã tương đối.

```mermaid
flowchart TD
    Hosts["API và Worker"] --> Modules["ServiceDesk.Modules.* (Identity, Ticketing, Knowledge, AIAssistance)"]
    Hosts --> Platform["ServiceDesk.Platform (DbContext, migration, Cloudflare R2, đồng hồ)"]
    Migrator["Công cụ Migrator"] --> Platform
    Platform --> Modules
    Modules --> SharedKernel["SharedKernel / SharedKernel.Web"]
```

Trong mỗi module: `Presentation` → `Application` → `Domain` và `Infrastructure` → `Application` → `Domain`. API/Worker gọi `Add<Module>Module` để module tự đăng ký use case và adapter; đăng ký kiểm tra PostgreSQL sẵn sàng thuộc `ServiceDesk.Platform`. Hàm xử lý HTTP nằm trong `Presentation` của module và chỉ gọi giao diện nghiệp vụ. Application không sử dụng EF Core hoặc ngữ cảnh HTTP.

## Trách nhiệm từng mô-đun

| Mô-đun | Sở hữu | Giao diện hoặc kiểu được công khai |
| --- | --- | --- |
| Identity | Đăng ký (có kiểm soát `IRegistrationPolicy`), mật khẩu, vai trò, vô hiệu hóa/mở khóa tài khoản, bảo vệ đăng nhập, hồ sơ bản thân và phòng ban | Mười lăm giao diện nghiệp vụ, dữ liệu yêu cầu/kết quả; tên vai trò và quy tắc HTTP |
| Ticketing | Kiểm tra phiếu, quyền chủ sở hữu, phạm vi truy vấn, phân trang, tạo phiếu nguyên tử, điều phối đội nhóm, báo cáo SLA/CSV, gỡ tệp đính kèm, phiếu tương tự và vòng đời | Ba mươi mốt giao diện nghiệp vụ, lệnh/truy vấn, DTO phiếu và trang; các kiểu danh mục, mức ảnh hưởng, mức khẩn cấp |
| Knowledge | Bài viết tri thức: tạo/sửa bản nháp, xuất bản, lưu trữ, xem chi tiết và tìm kiếm (có escape wildcard `ILike`) theo quyền đọc | Sáu giao diện nghiệp vụ, lệnh/truy vấn, DTO bài viết và trang; trạng thái bài viết |
| AIAssistance | Phân loại nháp (`IClassifyDraft`), phân loại AI HITL, gợi ý RAG (`IGetTicketRagSuggestions`), báo cáo hiệu quả AI (`IGetAiPerformanceReport` qua `IAiPerformanceReportReader` & `AiReportEndpoints`) | Sáu giao diện nghiệp vụ, cổng phân loại/đọc báo cáo; các kiểu Ticketing được cho phép rõ ràng |

`ServiceDesk.SharedKernel` chứa giao diện danh tính hiện tại, đồng hồ, lưu trữ, tên vai trò/chính sách và ngoại lệ nghiệp vụ dùng chung. Nó không chứa thực thể phiếu hoặc kho dữ liệu của mô-đun nào. Ánh xạ EF thuộc `Infrastructure/Configurations` của từng module. Một `ApplicationDbContext` dùng chung gom cấu hình từ các module và giữ các bảng, migration hiện có.

Danh sách kiểu được phép truy cập xuyên mô-đun và ngoại lệ kỹ thuật nằm trong [ModuleRules](../../tests/ServiceDesk.ArchitectureTests/ModuleRules.cs). Khai báo `public` không tự cấp quyền truy cập. Lớp triển khai nghiệp vụ và bộ tích hợp là `internal`; quyền truy cập nội bộ dành cho kiểm thử được giới hạn theo assembly.

## Cập nhật sau refactor (2026-11-07)

Phần này mô tả mã sau PR #50 và PR #51 vào `dev`. Số luồng tại mốc này: Identity 11, Ticketing 19, Knowledge 6; bảng bên dưới chỉ liệt kê 12 luồng ban đầu, danh sách đầy đủ theo endpoint ở [hợp đồng hiện hành](current-backend-contract.md#http-và-danh-tính).

- Identity có Domain riêng: `RefreshToken` (`Issue`, `Revoke`, `IsActiveAt`), `OtpCode` (`Issue`, `IsValid`, `Matches`) và `Department`; ba bảng `refresh_tokens`, `otp_codes`, `departments` ánh xạ trong `Infrastructure/Configurations` của module. Luồng refresh, revoke, đổi/quên/đặt lại mật khẩu, gán vai trò và phòng ban được mô tả ở [hợp đồng hiện hành](current-backend-contract.md#identity-sau-pr-47-48-và-nhánh-refactor).
- Identity công bố `IUserDirectory` trong SharedKernel. `AgentDirectory` của Ticketing tra vai trò và tên hiển thị qua cổng này, không đọc bảng ASP.NET Core Identity; kiểm thử kiến trúc chặn Ticketing, Knowledge, AIAssistance phụ thuộc `Microsoft.AspNetCore.Identity`.
- Tám lệnh ghi Ticketing dùng chung `TicketCommandGuard` (kiểm revision, đổi vi phạm quy tắc Domain thành lỗi 400, lưu kèm audit của hệ thống) và `TicketPermissions` (Agent/Admin, chủ sở hữu hoặc Admin). Kiểm quyền và tải ticket vẫn ở từng use case; thông điệp, thứ tự kiểm và mã HTTP không đổi.
- Endpoint Ticketing tách thành các tệp partial theo nhóm trong `Presentation`; thứ tự đăng ký giữ nguyên nên OpenAPI không đổi.
- Knowledge dùng `KnowledgePermissions` cho quyền soạn/xuất bản/lưu trữ và phạm vi đọc (Admin: mọi bài; Agent: bài đã xuất bản và bài của mình; người khác: bài đã xuất bản).
- PR #51: xoay vòng refresh token, đổi vai trò, đổi mật khẩu đều ghi và thu hồi phiên trong một giao dịch; gán vai trò khóa dòng vai trò Admin. OTP gửi qua SMTP khi có cấu hình `Email:Smtp`.

## Mười hai luồng ban đầu

Đây là số luồng nghiệp vụ, không phải tổng số đường dẫn chẩn đoán hoặc kiểm tra sức khỏe.

| Thao tác HTTP | Giao diện Application | Xử lý chính |
| --- | --- | --- |
| `POST /api/auth/register` | `IRegisterUser` | Tạo tài khoản và vai trò Requester nguyên tử, sau đó cấp token; bỏ qua vai trò bên gọi tự chọn |
| `POST /api/auth/login` | `ILoginUser` | Chuẩn hóa email, khóa dòng tài khoản, xác minh/cập nhật trạng thái đăng nhập, commit rồi cấp token |
| `GET /api/auth/me` | `IGetCurrentUser` | Lấy đúng định danh người đang đăng nhập; không nhận ID thay thế |
| `POST /api/tickets` | `ICreateTicket` | Kiểm tra danh tính/vai trò, tạo thực thể Domain và ghi nguyên tử |
| `GET /api/tickets/me` | `IGetMyTickets` | Kiểm tra phân trang; chỉ truy vấn phiếu của người đang đăng nhập |
| `GET /api/tickets/{id}` | `IGetTicketDetail` | Xác định phạm vi nhìn thấy rõ ràng rồi truy vấn phiếu |
| `POST /api/tickets/{id}/update` | `IUpdateTicket` | Chủ sở hữu hoặc Admin cập nhật phiếu ở Submitted |
| `POST /api/tickets/{id}/claim` | `IClaimTicket` | Kiểm tra Agent; chuyển Submitted sang InProgress |
| `POST /api/tickets/{id}/resolve` | `IResolveTicket` | Agent/Admin chuyển InProgress sang Resolved |
| `POST /api/tickets/{id}/reopen` | `IReopenTicket` | Chủ sở hữu hoặc Admin chuyển Resolved sang InProgress |
| `POST /api/tickets/{id}/close` | `ICloseTicket` | Chủ sở hữu hoặc Admin chuyển Resolved sang Closed |
| `POST /api/tickets/{id}/cancel` | `ICancelTicket` | Chủ sở hữu hoặc Admin chuyển Submitted sang Cancelled |

Mỗi tính năng có thư mục chứa giao diện, dữ liệu đầu vào và lớp triển khai nội bộ; dữ liệu trao đổi dùng chung ở `Contracts`, cổng kỹ thuật ở `Ports`. Các lời gọi dùng trực tiếp `ExecuteAsync` qua đăng ký phụ thuộc. Chưa sử dụng bộ điều phối trung gian hoặc cơ sở dữ liệu đọc riêng.

## Quyền truy cập và các lệnh ghi

Trước B1-PR3, chi tiết dùng `AllTickets` cho Agent/Admin. Tại `dev@3640c33`, Admin dùng `AllTickets` và Agent dùng `AgentTickets` cho phạm vi xử lý. PostgreSQL lọc theo phân công trực tiếp hoặc thành viên của nhóm đang hoạt động trước khi đếm, phân trang và chiếu dữ liệu. Các thao tác công khai cho chủ phiếu còn dùng `OwnTickets(actorId)`, kể cả khi chủ phiếu có vai trò Agent. Phiếu thiếu hoặc ngoài phạm vi của thao tác trả `404`. [Ma trận quyền](rbac-permission-matrix.md) · [ADR-016](../adr/ADR-016-support-team-routing-and-agent-scope.md)

Từ B1-PR3, `ITicketWriter.GetForUpdateAsync` nhận `TicketReadScope` để tải phiếu trong phạm vi trước khi áp dụng quy tắc của từng lệnh. Bộ tích hợp dùng `SingleOrDefaultAsync`; cập nhật phiếu dựa vào revision để phát hiện xung đột.

Các điểm từng cần xử lý gồm quyền nhận xử lý Agent/Admin giữa HTTP và Application, giải quyết tải ID trước khi kiểm tra vai trò và ánh xạ lỗi ghi đồng thời. [Các điểm đã xử lý sau refactor](current-backend-contract.md#các-điểm-đã-xử-lý-sau-refactor)

Mở lại chưa kiểm tra thời gian hoặc lịch sử giải quyết. B1-PR3 kiểm quyền nhóm qua cơ sở dữ liệu ở request hiện tại. Luồng chuyển nhóm được theo dõi trong [bảng quyết định](pending-business-decisions.md); quy tắc xem ghi chú sau chuyển nhóm đã chốt trong ADR-016. PR #82 bổ sung quyền phân công Lead/Admin, tạm dừng, tiếp tục và Worker đánh giá SLA. [Hợp đồng hiện hành](current-backend-contract.md)

## Giao dịch và lưu dữ liệu

Application kiểm tra định danh người gọi độc lập với HTTP. Worker đăng ký danh tính ẩn danh; luồng yêu cầu người dùng phải từ chối khi được gọi từ ngữ cảnh đó.

Đăng nhập dùng giao dịch READ COMMITTED và `FOR UPDATE` trên từng tài khoản. Bộ tích hợp đồng bộ dữ liệu mới đọc vào thực thể đang được theo dõi nếu cần. Số lần sai, trạng thái khóa và đặt lại khi đăng nhập đúng được ghi trong thời gian giữ khóa. Lỗi ghi phải rollback; yêu cầu hủy được kiểm tra trước commit/cấp token.

Tạo phiếu với khóa chống tạo trùng giữ giao dịch, khóa PostgreSQL, biên nhận và phiếu trong cùng bộ tích hợp `ITicketWriter`. Hiệu lực biên nhận 10 phút theo giờ cơ sở dữ liệu; thời gian chờ khóa 5 giây. Thuật toán dấu vân tay, phạm vi chủ sở hữu và phản hồi phát lại được giữ nguyên.

Các lệnh vòng đời gọi quy tắc trên `Ticket`, sau đó `SaveChangesAsync`. Chưa có bản ghi lịch sử nghiệp vụ hoặc cơ chế chống lặp tương tự tạo phiếu cho các lệnh này. `xmin` phát hiện xung đột ở cơ sở dữ liệu; sau refactor, xung đột ghi trả `409`.

## Ranh giới AI

Application sở hữu `TriageRequest`, `TriageResult` và các cổng. Infrastructure sở hữu DTO truyền qua mạng của hợp đồng v1, ánh xạ enum và kiểm tra JSON. Kết quả có cách tạo được kiểm soát và dữ liệu bất biến. Yêu cầu hủy được truyền tiếp; NoOp không tự sinh điểm tin cậy. Bộ tích hợp giả chỉ nằm trong kiểm thử.

Domain kiểm tra định danh ảnh chụp dữ liệu, phiên bản, mã băm, quan hệ sở hữu đề xuất, giá trị enum và quyết định kết thúc. Thuật toán mã băm v2 có giá trị kiểm chứng trong [hợp đồng AI](../../contracts/ai/v1/README.md). Dịch vụ AI phải phản hồi mã băm và các định danh liên kết nguyên trạng.

Ba API triage đã có. AIAssistance đọc và ghi phiếu chỉ qua `ITicketTriageBridge`; Ticketing cài đặt cổng này ở tầng Application và tự kiểm quyền theo người dùng hiện tại. Kết quả phân tích và quyết định HITL được lưu bền trên PostgreSQL qua `PostgresAiAnalysisStore` (hai bảng `ai_analyses`, `ai_suggestions`). Xem [quy tắc triage AI](current-backend-contract.md#triage-ai).
