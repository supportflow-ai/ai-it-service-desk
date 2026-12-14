# Review HTTP contract `rc-20261203-01`

Bằng chứng kế thừa từ Backend `39e29f1` và patch QA local. Draft này dựa trên Backend dev `88f4b63`. Ma trận giữ các policy hiện có. Các quyết định ở cuối cần người phụ trách Backend và Web duyệt trước khi thay baseline.

| Method | Path | Request | Response thành công | Policy | Quyền theo đối tượng | Mã lỗi | Bằng chứng | Quyết định |
|---|---|---|---|---|---|---|---|---|
| POST | `/api/ai/classify-draft` | `title`, `description`, tối đa 200/10.000 ký tự | 200 `RequesterTriageView` với projection rút gọn của classifier | `RequireRequester` gồm Requester, Agent, Admin | Actor xác thực, không nhận ID ticket từ client, dùng payload nháp | 400 dữ liệu, 401 chưa xác thực | QA 200/400/401. Backend test giả lập provider và guard trước khi gọi classifier | Duyệt giới hạn, kết quả provider tắt/lỗi và cách Web xử lý 404 so với lỗi thật. |
| GET | `/api/tickets/{id}/rag-suggestions` | UUID ticket | 200 `RagSuggestionView`; hiện `NoEvidence`, answer null, citations rỗng | `RequireAgent` | `TicketTriageBridge` lọc theo quyền đọc và yêu cầu `CanTriage`. Chủ phiếu có role Agent nhưng chỉ đọc theo quyền owner cũng không có quyền triage | 401, 403 sai role/triage, 404 ngoài scope | Admin 200, Requester 403, Agent không cùng đội 404 | Duyệt công bố trạng thái `NoEvidence` và schema nullable. Retrieval không thuộc phạm vi runtime đã đạt. |
| GET | `/api/reports/ai-performance` | `from`, `to` tùy chọn | 200 `AiPerformanceReportDto` | `RequireAgent` | Aggregate trên mọi `AIAnalysis` trong cửa sổ. Chưa lọc theo đội hoặc actor | 401, 403 sai role, binding ngày sai có thể 400 | Agent 200, Requester 403, đối chiếu query | Chốt Agent được xem toàn hệ thống hay chỉ theo đội. Chốt UTC, mặc định 90 ngày khi cả hai đầu trống và handling `from > to`. |
| GET | `/api/reports/export` | `type` mặc định `sla`, giá trị `sla`/`distribution`, `from`, `to`, `teamId` tùy chọn | 200 CSV UTF-8 BOM, `Content-Disposition: attachment` | `RequireAdmin` | Admin thấy aggregate theo filter, không xuất nội dung từng ticket. Khóa nhóm có ký tự công thức được escape | 400 type/dữ liệu, 401, 403 | Admin 200, Agent 403, type lỗi 400, BOM và disposition thực tế. Unit test CSV formula injection và decimal invariant đạt | Thêm content media `text/csv` vào hợp đồng và chốt filter/CSV cho client. |
| GET | `/api/sla-policies` | Không body | 200 `SlaPolicyDto[]` theo P1–P4 | `RequireAgent` | Bảng ngưỡng tĩnh. Guard HTTP kiểm role, use case yêu cầu actor xác thực | 401, 403 | Agent 200 bốn mục, Requester 403 | Duyệt đơn vị phút, thứ tự và phạm vi role của endpoint. |
| GET | `/api/tickets/{id}/similar` | UUID ticket, `limit` mặc định 5, clamp 1–10 | 200 `TicketDto[]` theo overlap của tiêu đề, chọn từ tối đa 25 ứng viên cùng danh mục | `RequireAgent` | Dùng cùng read scope cho ticket gốc và truy vấn ứng viên. Agent theo phân công, đội hoặc phiếu do chính mình tạo. Admin đọc toàn bộ | 401, 403, 404 ngoài scope, binding `limit` sai có thể 400 | Admin 200, Requester 403, Agent ngoài đội 404. Unit test ranking đạt | Chốt projection cần công bố, giới hạn và việc include-own cho Agent. |
| DELETE | `/api/tickets/{id}/attachments/{attachmentId}` | Hai UUID | 204 không body | `RequireRequester` | Ticket phải trong scope đọc, attachment đúng ticket, chỉ uploader hoặc Admin, kiểm phiếu còn mở trong transaction | 400 yêu cầu/phiếu đóng, 401, 403, 404 sai ticket/scope | QA 404 khi ghép sai ticket, 401 ẩn danh. Trước patch uploader gặp 500 `23503`. Xem bằng chứng re-test DELETE | Patch tháo tham chiếu grant trong transaction và giữ dấu đã dùng. Chốt cam kết xử lý object nếu R2 xóa thất bại khi GC tắt. |
| PUT | `/api/users/{id}/status` | UUID, `isActive` bool, `reason` tùy chọn | 200 `{message}` | `RequireAdmin` và guard Application | Cấm admin tự vô hiệu hóa. Mã hiện tại đọc `isActive` mặc định false nếu trường vắng, `reason` chưa được gateway dùng | 400 `{errors}` cho nghiệp vụ, 401, 403 | Admin 200, self-deactivate 400, Agent 403, `{}` trên tài khoản giả lập trả 200. Đã kích hoạt lại fixture | BLOCKED. Chốt bắt buộc `isActive`, audit `reason`, lỗi khi thiếu trường và chính sách admin cuối cùng. |
| POST | `/api/users/{id}/unlock` | UUID tài khoản, không body | 200 `{message}` | `RequireAdmin` và guard Application | Admin thao tác tài khoản đích. Đây là mở khóa tạm, không phải bật tài khoản bị vô hiệu hóa | 400 `{errors}` kể cả ID không tồn tại, 401, 403 | Admin 200, Agent 403, ID không tồn tại 400 | Duyệt 400 hay 404 và schema lỗi/success. |

## Bảy schema mới

| Schema | Trường và ràng buộc cần review |
|---|---|
| `ClassifyDraftRequest` | `title`, `description`; runtime kiểm non-blank và hai giới hạn. Swagger chưa mô tả đầy đủ required/maxLength. |
| `RagCitationDto` | `articleId`, `title`, `section`, `snippet`, `score`, `version`, `publishedAt`; quyết định phạm vi knowledge và dữ liệu được phép trích khi có retrieval. |
| `RagSuggestionView` | `outcome`, `answer`, `citations`, `model`, `confidence`, `score`, `generatedAt`; duyệt enum/outcome và trường nullable trong `NoEvidence`. |
| `AiConfidenceBandMetricDto` | `band`, `total`, `accepted`, `overridden`, `rejected`, `pending`; duyệt tập band, gồm `Unknown`. |
| `AiPerformanceReportDto` | Tổng analyses, succeeded/failed, accepted/overridden/rejected/pending, `acceptanceRate`, `byConfidenceBand`; duyệt phạm vi và đơn vị tỷ lệ phần trăm. |
| `SlaPolicyDto` | `priority`, `firstResponseMinutes`, `resolutionMinutes`; enum nghiệp vụ P1–P4 và đơn vị phút. |
| `UpdateUserStatusRequest` | `isActive`, `reason`; hiện không có trường required trong schema. Cần quyết định và chỉnh implementation/schema đồng thời. |

OpenAPI đề xuất và diff đi kèm bản review này. Baseline chính thức giữ nguyên. Các thay đổi media/schema và chính sách trên cần chốt trước khi cập nhật baseline và Web snapshot.

## Các quyết định chờ duyệt

### Trạng thái tài khoản và phiên

Draft yêu cầu `isActive` là boolean trong JSON. Body thiếu trường, null hoặc sai kiểu bị HTTP binding trả 400 trước use case. Response 200 tiếp tục có `message`. Lỗi từ use case hiện có `errors`. Tám ca HTTP trên PostgreSQL cách ly xác nhận lỗi binding trả `application/problem+json` với `status: 400`, còn self-deactivate trả `application/json` với `errors`. Test cũng xác nhận stale access và refresh token vẫn bị từ chối sau khi kích hoạt lại.

Use case từ chối Admin tự vô hiệu hóa. Gateway bảo vệ Admin cuối cùng trong transaction và khóa bản ghi role Admin để tuần tự hóa hai thao tác cạnh tranh. Khi vô hiệu hóa tài khoản đang hoạt động, gateway khóa tài khoản, xoay SecurityStamp và revoke refresh token. Kích hoạt lại gỡ khóa nhưng phiên cũ vẫn hết hiệu lực. Unlock chỉ xử lý khóa tạm. Đề xuất bắt buộc `reason` khi chuyển sang vô hiệu hóa, giới hạn độ dài và ghi sự kiện audit với actor, target, timestamp, trạng thái trước/sau và reason trong cùng transaction. Backend Identity và người phụ trách dữ liệu duyệt giới hạn, quyền xem audit và thời hạn giữ dữ liệu.

### Phạm vi báo cáo AI

Đề xuất Admin đọc toàn hệ thống. Với Agent, áp dụng `TicketReadScope` phía server vào tập `AIAnalysis` trước khi gom nhóm, gồm đội còn hiệu lực hoặc phân công trực tiếp hợp lệ theo policy được duyệt. `teamId` từ client có thể thu hẹp tập đã được cấp quyền. Đề xuất cửa sổ như báo cáo hiện tại, UTC và mặc định 90 ngày khi vắng cả hai mốc. Chốt cách xử lý khoảng thời gian đảo ngược. Nếu truy vấn scoped chưa được duyệt, trình phương án hạn chế aggregate toàn hệ thống cho Admin. Test Draft ghi nhận policy đang chạy trên ba phiếu thuộc hai đội và một phân công trực tiếp. Quyền thực tế chưa thay đổi.

### CSV và response lỗi

Export trả `text/csv`, UTF-8 BOM và `Content-Disposition: attachment`. Tiếp tục escape nội dung có thể thành công thức và dùng decimal invariant. Bản OpenAPI đề xuất ghi schema success và đúng response `message` hoặc `errors` tại các endpoint đã quan sát, giữ `error` nơi runtime xuất đúng cấu trúc này, chẳng hạn 429 Auth. Status lỗi binding hoặc xác thực phải bám runtime của từng operation. Sau khi duyệt, đồng bộ metadata endpoint, baseline và Web snapshot trong cùng kế hoạch, giữ kiểm tra `PublishedApiMatchesBaseline` bắt buộc.

### Cam kết xóa tệp và khôi phục

Đề xuất HTTP 204 xác nhận đã xóa metadata nghiệp vụ, giữ grant consumed và chặn cấp URL tải mới. URL tải đã ký trỏ vào bản sao bất biến có thể còn hiệu lực đến hết TTL. Nếu R2 lỗi sau DB commit hoặc tiến trình dừng ngay sau commit, object gốc có thể còn lại. Test mới tiêm lỗi ở chính biên sau commit. Bài diễn tập dừng tiến trình thật và chạy worker sau restart cần thực hiện khi có outbox.

Đề xuất insert outbox ghi đúng storage key trong transaction xóa metadata. Worker claim bằng lease và xử lý idempotent, coi object đã vắng mặt là thành công. Nếu tiến trình dừng sau khi R2 đã xóa, worker khác tiếp tục sau khi lease hết hạn. Retry lỗi tạm thời với exponential backoff, jitter và giới hạn. Giữ công việc lỗi vĩnh viễn để cảnh báo và xử lý lại có kiểm soát. Theo dõi số việc chờ, tuổi hàng đợi, lease hết hạn, lỗi theo mã và thao tác replay. Không đưa credential hoặc presigned URL vào telemetry. Dùng adapter cố định bucket của môi trường và exact key. SQL kèm theo là đề xuất riêng để review. Không chỉnh migration đã phát hành hoặc bật GC tổng quát.
