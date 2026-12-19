# Chỉ mục kiến trúc backend

Chỉ mục hiện hành cập nhật ngày 21/11/2026, đối chiếu Backend `dev@b3cc19a`. Xem [mốc mã và hợp đồng](source-baseline.md) và [quy tắc chọn nguồn](../README.md).

## Nguồn đang áp dụng

| Nguồn | Phạm vi |
| --- | --- |
| [Mốc mã nguồn](source-baseline.md) | Mốc đối chiếu của tài liệu hiện hành và cách xác định mã nguồn |
| [Mô-đun và luồng xử lý](backend-modules-and-use-cases.md) | Tổ chức module trước, Clean bên trong module (ADR-015), 12 luồng nghiệp vụ, giao diện công khai và giao dịch |
| [Mẫu một tính năng](feature-template.md) | Bố cục, thứ tự bước của lệnh ghi, hệ lỗi, endpoint và kiểm thử khi viết tính năng backend mới |
| [Hợp đồng backend](current-backend-contract.md) | API, mười mã trạng thái, dữ liệu và quyền đã triển khai tại SHA được ghi |
| [Quy tắc thiết kế bảo mật](security-design-rules.md) | Quyền trước revision, vị trí policy Ticketing, tình huống phủ định |
| [Danh mục ADR](../adr/README.md) | Quan hệ giữa quyết định nền tảng và ADR-011–017 |
| [Ma trận quyền](rbac-permission-matrix.md) | Quyền hiện tại và đích đã duyệt (đã triển khai / đã duyệt chưa triển khai / mở) |
| [Kiểm kê yêu cầu cũ](legacy-requirements-inventory.md) | Yêu cầu trong các tệp `01–08` đã có, đã duyệt chưa làm, còn mở hay thay thế |
| [Quyết định còn mở](pending-business-decisions.md) | Các lựa chọn, quyết định đã có và sai lệch còn cần xử lý |

Tạo ticket hiện tại vẫn là Submitted; JSON status là số. Không đổi sang Draft, bảng enum 0–8 hoặc `/api/v1` chỉ vì gặp yêu cầu đó trong hồ sơ cũ. API/DB đang có được bảo vệ bằng baseline và kiểm thử; thay hợp đồng cần nhiệm vụ và phương án chuyển đổi rõ ràng.

## Các đề xuất cần quyết định trước khi triển khai

| Phạm vi phối hợp | Nguồn chính | Đang chờ |
| --- | --- | --- |
| Phân loại AI có người duyệt theo `AI-02` | [Kế hoạch tích hợp Backend–AI](ai-integration-plan.md) và [ADR-012](../adr/ADR-012-ai-contract-and-future-transport.md) | Quyền xem, thời điểm gọi, cách biểu diễn triage, bằng chứng dùng model tại ứng viên |
| Định tuyến đội hỗ trợ | [Phương án SupportTeam](../adr/ADR-016-support-team-routing-and-agent-scope.md#phương-án-supportteam-đã-chốt) | Chạy pilot có người trực, chốt thẩm quyền bàn giao và kiểm quyền sau khi chuyển đội |
| Đích lưu trữ R2 | [ADR-017](../adr/ADR-017-cloudflare-r2-object-storage.md) và [kế hoạch chuyển đổi](r2-storage-plan.md) | Phiên bản tương thích Backend/Web và bằng chứng cutover |

| Tài liệu | Mốc/phạm vi | Quyết định liên quan |
| --- | --- | --- |
| [Actor và use case](../archive/proposals/01-actor-use-cases.md) | Review ngày 2026-10-09, nguồn `6b124e73…`; mô tả thực tế chỉ đúng tại mốc nguồn | DEC-02 |
| [RBAC](../archive/proposals/02-rbac-permission-matrix.md) | Review cùng mốc; các security findings lịch sử không tự mô tả HEAD | DEC-02, DEC-08 |
| [Domain ticket](../archive/proposals/03-ticket-domain-contract.md) | Đề xuất domain/tương thích, nguồn ghi trong tài liệu | DEC-01 |
| [Vòng đời phiếu](../archive/proposals/04-ticket-lifecycle-policy.md) | Đề xuất ngày 2026-10-10; sáu thao tác đã có sau PR #28 được mô tả riêng trong hợp đồng hiện hành | DEC-01, DEC-03–05 |
| [Assignment/comment](../archive/proposals/05-assignment-and-comment-policy.md) | Đề xuất; chưa có tính năng tương ứng | DEC-02–05 |
| [Attachment](../archive/proposals/06-attachment-security.md) | Đề xuất; chưa duyệt phương thức tải và giới hạn | DEC-06–07 |

Các đề xuất này là đầu vào thảo luận. Không suy ra quyền triển khai từ nhãn READY FOR REVIEW, mã công việc hoặc sự tồn tại của tệp.

## Hồ sơ hợp đồng lịch sử

Tám tệp sau giữ bản ghi ngày 2026-09-29 và **đã được đưa ra khỏi cây tệp hiện tại**; bản gốc nằm ở commit `db756d2` (liên kết ghim bên dưới, chú thích đầu tệp ở mốc đó chỉ rõ nguồn thay thế). Nhãn APPROVED và chỉ dẫn trong bản gốc không thay thế hợp đồng hiện hành hay phê duyệt nhiệm vụ mới. Ánh xạ sang nguồn thay thế nằm ở [bảng kiểm kê](legacy-requirements-inventory.md). Mặc định không đọc các bản này.

| Hồ sơ | Cách tra cứu hiện tại |
| --- | --- |
| [RBAC/API cũ](https://github.com/supportflow-ai/ai-it-service-desk/blob/db756d27f07819cefca208548d8ecc8155fa0d48/docs/architecture/01-rbac-and-api-permission-matrix.md) | Hợp đồng hiện hành, quy tắc bảo mật, DEC-02 |
| [Fields cũ](https://github.com/supportflow-ai/ai-it-service-desk/blob/db756d27f07819cefca208548d8ecc8155fa0d48/docs/architecture/02-ticket-domain-and-field-contract.md) | Hợp đồng hiện hành, DEC-01 |
| [Lifecycle/visibility cũ](https://github.com/supportflow-ai/ai-it-service-desk/blob/db756d27f07819cefca208548d8ecc8155fa0d48/docs/architecture/03-ticket-lifecycle-and-visibility-baseline.md) | Hợp đồng hiện hành; không remap enum |
| [Transition/reopen cũ](https://github.com/supportflow-ai/ai-it-service-desk/blob/db756d27f07819cefca208548d8ecc8155fa0d48/docs/architecture/04-ticket-state-transition-and-reopen-matrix.md) | DEC-03–05 |
| [Comment/privacy cũ](https://github.com/supportflow-ai/ai-it-service-desk/blob/db756d27f07819cefca208548d8ecc8155fa0d48/docs/architecture/05-comment-and-internal-note-privacy-contract.md) | Quy tắc bảo mật, DEC-03 |
| [Assignment cũ](https://github.com/supportflow-ai/ai-it-service-desk/blob/db756d27f07819cefca208548d8ecc8155fa0d48/docs/architecture/06-ticket-assignment-policy.md) | Quy tắc quyền trước revision, DEC-02 |
| [Attachment cũ](https://github.com/supportflow-ai/ai-it-service-desk/blob/db756d27f07819cefca208548d8ecc8155fa0d48/docs/architecture/07-attachment-security-limits-and-policy.md) | DEC-06–07 |
| [Governance/nghiệm thu cũ](https://github.com/supportflow-ai/ai-it-service-desk/blob/db756d27f07819cefca208548d8ecc8155fa0d48/docs/architecture/08-sprint-acceptance-and-governance-record.md) | [Hồ sơ Sprint 1](../archive/sprint-1/README.md), DEC-08 |

Không dùng một thứ bậc tuyệt đối cho toàn bộ thư mục này. Xung đột về sản phẩm cần người quyết định; lỗi trong chỉ dẫn kỹ thuật đã được đính chính tại phần hiện hành. Nhãn lịch sử không chứng minh feature đã có hoặc CI/QA đã đạt trên commit mới.
