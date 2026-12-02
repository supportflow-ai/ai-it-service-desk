# Đề xuất Lộ trình Tính năng Cải thiện sau Go-Live (Post-MVP)

> **Đề xuất:** Tài liệu này mô tả các tính năng cải thiện dự kiến sau khi nghiệm thu MVP đợt 1, không phải hành vi đã triển khai. Các quyết định cần chốt trước khi triển khai được theo dõi tại [bảng quyết định còn mở](../architecture/pending-business-decisions.md).

- **Ngày lập:** 2026-12-02
- **Mốc đối chiếu:** Backend `dev@2565591`
- **Kiến trúc áp dụng:** [ADR-015](../adr/ADR-015-module-first-clean-architecture.md) (Module-First Clean Architecture), bảo vệ ranh giới bằng `ServiceDesk.ArchitectureTests`.

## 1. Ma trận ưu tiên 6 tính năng cải thiện

| Đợt | Tính năng | Module đặt mã | Vấn đề giải quyết | KPI nghiệm thu |
| --- | --- | --- | --- | --- |
| **Wave 1** | **1. Ticket Deflection** | Web (`src/app/router/`) + dùng sẵn `AIAssistance` & `Knowledge` | Giảm 20–40% phiếu L1 lặp lại ngay trên form tạo phiếu | Tỷ lệ deflection (*"Đã giải quyết"* / tổng phiên mở form) |
| **Wave 1** | **2. SLA theo Giờ hành chính** | `Modules/Ticketing` (`Domain/BusinessHoursCalendar.cs`) | Chấm dứt báo vi phạm SLA oan ban đêm/cuối tuần | 0 ca breach sai do ngoài giờ hành chính |
| **Wave 1** | **3. Thông báo Outbox & ChatOps** | Tạo mới `Modules/Notifications` + `SharedKernel` + `Hosts/Worker` | Xóa tình trạng "mù sự kiện" khi có comment, giao phiếu, SLA `AtRisk` | Giảm MTTA trung vị ≥ 25% |
| **Wave 2** | **4. Canned Responses / Macros** | `Modules/Ticketing` (`Domain/CannedResponse.cs`) | Giảm thao tác gõ lặp lại câu hỏi/hướng dẫn chuẩn | Giảm MTTA & MTTR nhóm L1 |
| **Wave 2** | **5. Liên kết sự cố Cha–Con** | `Modules/Ticketing` (`ticket_links`, không phình `Ticket.cs`) | Xử lý hàng loạt khi xảy ra sự cố diện rộng (VPN, Wi-Fi, ERP) | Thời gian xử lý sự cố diện rộng |
| **Wave 2** | **6. Khép kín RAG (`pgvector`) & Tóm tắt bàn giao** | `Modules/Knowledge` (index) + `Modules/AIAssistance` (query) + `ai-service` | Bật thật `RagEvidencePanel` và giảm thời gian đọc lịch sử khi `Transfer` | Tỷ lệ Agent dùng gợi ý RAG; thời gian xử lý phiếu chuyển đội |

---

## 2. Thiết kế chi tiết từng tính năng (Bám sát ADR-015)

### 2.1. Ticket Deflection (Wave 1)
- **Luồng:** Khi Requester nhập tiêu đề (≥ 8 ký tự) trên `CreateTicketPage`, debounce 600ms và gọi song song `POST /api/ai/classify-draft` + `GET /api/knowledge/articles/search?query=...&page=1&pageSize=3`. Ghép nối ở `src/app/router/CreateTicketAiPanel.tsx` để feature `tickets` không phụ thuộc trực tiếp vào `knowledge` hay `ai-assistance`.
- **Rào chắn:** Lỗi/timeout từ API gợi ý phải bị bỏ qua êm ái, tuyệt đối không chặn việc gửi phiếu. Chỉ hiển thị bài `Published`.

### 2.2. SLA theo Giờ hành chính (Wave 1 — `DEC-10`)
- **Thiết kế:** Thêm bảng `business_hours_policies` (múi giờ `Asia/Ho_Chi_Minh`, khung giờ mặc định T2–T6 `08:30–17:30`) và `business_holidays`. Viết domain service thuần túy `BusinessHoursCalendar.cs` và thêm overload `SlaEvaluator.Evaluate(ticket, evaluatedAt, calendar)` (khi `calendar == null` giữ nguyên hành vi 24/7 UTC để tương thích ngược).
- **API:** `GET/PUT /api/sla-policies/calendar`, `POST/DELETE /api/sla-policies/holidays`.
- **Rào chắn:** Không nhồi logic vào `Ticket.cs`; cache lịch làm việc trong memory (TTL 5 phút) để `SlaEvaluationWorker` không truy vấn lặp.

### 2.3. Thông báo Outbox & ChatOps (Wave 1 — `DEC-11`)
- **Thiết kế:** Đặt cổng `INotificationPublisher` ở `SharedKernel`. Tạo module độc lập `Modules/Notifications` (thêm `"Notifications"` vào `ModuleRules.Modules`) sở hữu bảng `user_notifications` và `notification_outbox` (có `dedup_key` unique). `Ticketing`/`Identity` ghi outbox trong cùng giao dịch DB; `NotificationDispatcherWorker` trong `Hosts/Worker` poll bằng `FOR UPDATE SKIP LOCKED` để gửi Email và Slack/Microsoft Teams Webhook.
- **API:** `GET /api/notifications`, `POST /api/notifications/{id}/read`, `POST /api/notifications/read-all`.
- **Rào chắn:** Không bao giờ gọi SMTP/HTTP trong transaction DB; không để nội dung `InternalNote` lọt vào thông báo gửi `Requester`.

### 2.4. Canned Responses / Macros (Wave 2)
- **Thiết kế:** Bảng `canned_responses` (`shortcut`, `title`, `body`, `category_id`, `support_team_id`, `is_active`) trong `Modules/Ticketing`.
- **API:** `GET/POST/PUT/DELETE /api/canned-responses` (`RequireAgent` đọc theo nhóm; `RequireAdmin`/tác giả ghi).
- **Rào chắn:** Render thuần văn bản, không chèn HTML/script.

### 2.5. Liên kết sự cố Cha–Con (Wave 2)
- **Thiết kế:** Bảng riêng `ticket_links` (`parent_ticket_id`, `child_ticket_id` unique, `CHECK (parent_ticket_id <> child_ticket_id)`) trong `Modules/Ticketing`.
- **API:** `POST /api/tickets/{id}/links`, `DELETE /api/tickets/{id}/links/{childId}`, `GET /api/tickets/{id}/links`. Mở rộng `resolve` thêm cờ tùy chọn `resolveLinkedChildren`.
- **Rào chắn:** Kiểm tra chống vòng lặp liên kết và kiểm quyền trên cả hai phiếu.

### 2.6. Khép kín RAG (`pgvector`) & Tóm tắt bàn giao (Wave 2 — `DEC-12`)
- **Thiết kế:** Chuyển image PostgreSQL sang `pgvector/pgvector:pg16`. `Modules/Knowledge` sở hữu bảng `knowledge_article_chunks` (`embedding vector(384)`) và `KnowledgeIndexWorker` gọi `/v1/knowledge-indexes:prepare` của `ai-service`; công bố `IKnowledgeRetrievalBridge` vào `ModuleRules.Published`. `Modules/AIAssistance` gọi `IKnowledgeRetrievalBridge` để bật thật `GET /api/tickets/{id}/rag-suggestions`, đồng thời bổ sung `POST /api/tickets/{id}/ai-summary` gọi `/v1/tickets:summarize`.
- **Rào chắn:** Chỉ index bài `Published`, xóa sạch chunks khi `Archived`. Giữ nguyên nguyên tắc Human-in-the-loop (AI không tự gửi phản hồi).

## 3. Danh mục Non-Goals (Không triển khai trong lộ trình này)
- **CMDB / Quản lý tài sản CNTT kiểu GLPI:** Đòi hỏi quy trình kiểm kê và agent quét máy; chỉ xem xét lại sau 3–6 tháng vận hành ổn định.
- **Trình dựng Workflow / Custom Fields động:** Phá vỡ sự đơn giản của ma trận trạng thái và kiểm thử.
- **AI tự động đóng phiếu hoặc tự trả lời thẳng cho người yêu cầu:** Rủi ro ảo giác và bảo mật cao.
