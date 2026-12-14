# Bản đồ tài liệu dự án

Trong bộ checkout liên kho, `supportflow-ai-infra/docs/project/README.md` tập hợp phạm vi MVP, luồng nghiệm thu và ranh giới bốn kho. Backend sở hữu API, quy tắc nghiệp vụ, phân quyền và migration. Đọc [hợp đồng backend hiện hành](architecture/current-backend-contract.md) trước khi phối hợp với Frontend hoặc AI Service.

Chỉ mục hiện hành cập nhật ngày 21/11/2026, đối chiếu Backend `dev@b3cc19a`. Mỗi hồ sơ giữ ngày và SHA của lần đối chiếu riêng. [Mốc nguồn và thay đổi từ 13/11](architecture/source-baseline.md)

[Quy chuẩn tài liệu](process/documentation-standard.md) quy định cách viết tiếng Việt, ghi mốc nguồn và cập nhật theo thay đổi. [Bảng thuật ngữ](process/technical-glossary.md) thống nhất cách gọi giữa các tài liệu.

[Bảng mốc mã nguồn](architecture/source-baseline.md) ghi cách xác định mốc đối chiếu. Mã nguồn tổ chức module trước, Clean bên trong module theo [ADR-015](adr/ADR-015-module-first-clean-architecture.md) (đã hợp nhất vào `dev`, ADR chờ nhóm duyệt). Bằng chứng, đề xuất và hồ sơ lịch sử vẫn ghi đường dẫn `src/backend/ServiceDesk.Domain|Application/...` của mốc cũ; dùng chúng để truy vết, không dùng làm vị trí đặt mã mới.

Đọc theo thứ tự: [AGENTS.md](../AGENTS.md) → [kiến trúc hiện hành](architecture/backend-modules-and-use-cases.md) → [hợp đồng đang triển khai](architecture/current-backend-contract.md) → tài liệu của nhiệm vụ. [Hướng dẫn môi trường](runbooks/environment-runbook.md) là nguồn lệnh chạy local và thao tác database.

## Chọn đúng loại nguồn

| Loại | Nguồn | Cách sử dụng |
| --- | --- | --- |
| Cách làm việc | AGENTS, [cẩm nang chung](team-handbook.md), [nhánh, commit, PR](process/branch-commit-pr-convention.md), [DoR/DoD](process/definition-of-ready-done.md) | Phạm vi thao tác, ngôn ngữ, kiểm chứng và bàn giao |
| Quyết định kiến trúc | [Danh mục ADR](adr/README.md), đặc biệt ADR-011–017 | Ranh giới, quyết định còn hiệu lực và phần bổ sung hoặc thay thế ADR cũ |
| Hành vi đang triển khai | [Hợp đồng backend](architecture/current-backend-contract.md), mã nguồn, [baseline HTTP](../contracts/backend/openapi-baseline.json) và kiểm thử | Đối chiếu tương thích tại cùng SHA; mã hiện tại không tự chứng minh mọi yêu cầu sản phẩm đã đúng |
| Nghiệp vụ tương lai | [Bảng quyết định còn mở](architecture/pending-business-decisions.md), các đề xuất trong [chỉ mục kiến trúc](architecture/README.md) | Đầu vào cho quyết định tiếp theo; không tự mở rộng nhiệm vụ |
| Đích tích hợp đã thống nhất | [Phân loại có người duyệt](architecture/ai-integration-plan.md), [SupportTeam](adr/ADR-016-support-team-routing-and-agent-scope.md#phương-án-supportteam-đã-chốt), [lộ trình R2](architecture/r2-storage-plan.md) | Xác định phần đã có trong mã, phần đã chốt hướng và bằng chứng còn thiếu |
| Vận hành | [Môi trường](runbooks/environment-runbook.md), [cấp quyền PostgreSQL Staging](runbooks/postgresql-role-provisioning.md), [kiểm chứng](runbooks/backend-hardening-verification.md), [triển khai](runbooks/backend-refactor-rollout.md), [CI](runbooks/github-actions.md), [truy vết image GHCR](runbooks/backend-ghcr-traceability.md) | Chạy đúng môi trường và phạm vi được giao |
| Database nhóm | [VPS phát triển dùng chung](runbooks/shared-development-database.md) | Địa chỉ, SSH tunnel, tài khoản ứng dụng và giới hạn vận hành |
| Bằng chứng khởi chạy tại mốc cũ | [Kết quả nạp cấu hình và kết nối giao diện/backend](runbooks/local-startup-verification.md) | Chỉ phản ánh lần chạy ngày 2026-10-19; không mô tả trạng thái môi trường hôm nay |
| Bằng chứng lịch sử | [Reviews](archive/reviews/README.md), [Sprint 1](archive/sprint-1/README.md), [artifacts](archive/artifacts/README.md) | Chỉ chứng minh phạm vi/ngày/SHA ghi trong từng hồ sơ |

Không có quy tắc “mọi tệp trong architecture luôn thắng OpenAPI”. Khi nguồn xung đột, xác định nhiệm vụ được giao, phạm vi, trạng thái và quan hệ thay thế trước. Nếu vẫn chưa có quyết định, ghi rõ hai nguồn và tác động, hỏi phần cần quyết định; tiếp tục phần độc lập. Không sửa mã hoặc baseline chỉ để khớp một nhãn APPROVED cũ.

## Quản lý ngữ cảnh

- Tài liệu đang áp dụng có nguồn sở hữu rõ; cập nhật cùng thay đổi làm nó mất hiệu lực. Mốc SHA mô tả nguồn được đối chiếu, không thay bằng chứng chạy kiểm thử.
- Đề xuất phải dẫn tới quyết định còn mở; chỉ chuyển thành yêu cầu triển khai sau khi được chấp thuận cho phạm vi cụ thể.
- Bản ghi lịch sử giữ nội dung gốc và ngày/SHA. Chú thích mới nằm riêng phía trên, không ký duyệt hoặc sửa số liệu thay tác giả.
- Bộ `ai-it-service-desk-claude-context-pack/` chỉ còn là hồ sơ dựng khung local, bị Git bỏ qua. Không copy prompt/CLAUDE.md cũ ra root. Những bản nguồn cần phục vụ truy vết đã được lưu trong hồ sơ Sprint 1; repo không phụ thuộc bộ local để build hoặc đọc hướng dẫn hiện hành.
- Không sao chép toàn bộ tài liệu thành một gói ngữ cảnh mới. Dùng chỉ mục này và liên kết để tránh các bản nội dung lệch nhau.

## Kiểm tra tài liệu

Hồ sơ hai đợt củng cố đầu tháng 11 ([quyền bình luận và ticket–audit](runbooks/supportflow-hardening-phase-1.md), [attachment, contract, HTTP AI và phát hành](runbooks/supportflow-hardening-phase-2-6.md)) là lịch sử; hướng dẫn kiểm chứng hiện hành nằm ở [runbook kiểm chứng](runbooks/backend-hardening-verification.md).

Chạy từ gốc repo, dùng Python theo workflow (Linux/macOS có thể cần `python3`):

```sh
python scripts/validate_project_docs.py
python -m unittest discover -s scripts/tests -p "test_project_docs.py"
```

Công cụ chỉ dùng thư viện chuẩn, không cần venv hoặc kết nối mạng. Kiểm tra tệp được quản lý trong Git và tệp mới không bị ignore, phân loại nguồn theo [danh mục](context-sources.json), liên kết Markdown tới tệp cục bộ, chú thích lịch sử/đề xuất và nguồn thay thế. Lệnh không kiểm tra URL mạng, anchor hoặc lệnh vận hành bằng cách thực thi chúng. Không coi kiểm tra tĩnh là nghiệm thu ứng dụng.
