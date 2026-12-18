# ADR-018 — Vòng đời phiên trên trình duyệt

## Quyết định ngày 18/12/2026

Web gửi X-Web-Session với giá trị 1 khi đăng ký, đăng nhập, xoay hoặc thu hồi. Access token và refresh token chỉ được phát cho web qua cookie HttpOnly, Secure, SameSite=Strict, Path=/, không có Domain, tiền tố __Host-. Hạn của từng cookie theo cấu hình JWT và thời hạn refresh. Đăng ký chỉ cấp access token. Mỗi lần đăng nhập tạo định danh riêng để phản hồi muộn không ghi đè phiên mới.

Hai trường JSON token và refreshToken giữ kiểu chuỗi trong chế độ web nhưng chỉ chứa mã đối chiếu gồm định danh phiên và SHA-256 của giá trị cookie. Chúng được lưu dưới sd.accessProof và sd.refreshProof. API yêu cầu đồng thời cookie và mã khớp trong Authorization hoặc thân JSON của refresh/revoke. Cookie đơn lẻ không xác thực được. So sánh theo thời gian cố định. Refresh thay cặp cookie và mã. Revoke xóa cả hai và thu hồi refresh ở máy chủ. Nếu mất mạng, logout chỉ bảo đảm xóa mã cục bộ. XSS đang hoạt động vẫn có thể gửi lệnh trong trình duyệt. Không ghi mã, header hoặc cookie vào log.

Client API không gửi header chế độ web vẫn dùng Bearer truyền thống. Web mới từ chối phản hồi đăng nhập kiểu cũ, xóa dữ liệu cũ lúc khởi động và yêu cầu đăng nhập lại. Ưu tiên cùng origin /api, HTTPS và cấu hình CORS theo đúng origin có credentials. Không hỗ trợ triển khai cross-site. Không hạ SameSite hoặc bỏ Secure để khắc phục môi trường sai.

Mỗi lần đăng nhập hoặc đăng xuất thay đổi phiên. Khi nhận 401, các yêu cầu của cùng phiên dùng chung lần refresh. Web Locks tuần tự hóa các tab. Bên trong khóa, ứng dụng đọc lại storage, tái sử dụng token đã xoay của cùng chủ thể và loại bỏ kết quả đến muộn khi phiên đã đổi. Khi thiếu Web Locks, giao dịch ghi IndexedDB cấp quyền refresh cho một tab trong 20 giây, dài hơn timeout HTTP 15 giây. Chỉ lưu mã chủ ngẫu nhiên và hạn, không lưu thông tin xác thực trong IndexedDB. Tab đóng đột ngột mất quyền khi hết hạn. Không có cả hai cơ chế thì từ chối refresh tự động. Tab bị hệ điều hành đóng băng vượt hạn có thể mất quyền trong lúc chờ phản hồi. Máy chủ tiếp tục phát hiện token đã sử dụng lại.

## Kiểm chứng và chi phí

Trong IdentityHardeningPostgresTests, 5 lần làm nóng và 30 lần gọi endpoint bảo vệ trên PostgreSQL cục bộ cho thấy một truy vấn SecurityStamp mỗi lần xác thực. Thời gian lệnh SQL p50 là 2,455 ms và p95 là 3,595 ms. Đây là thời gian EF ghi nhận cho lệnh đọc, không phải độ trễ toàn yêu cầu. Không thêm cache stamp vì việc đổi quyền phải có hiệu lực ở lần xác thực tiếp theo.

## Kiểm thử đa tab

Trước sửa, hai tab Chromium cùng nhận 401 và thiếu Web Locks đã phát hai yêu cầu refresh. Kiểm thử e2e/session.spec.ts kiểm số lần xoay, dùng lại kết quả và đăng xuất trên cả hai tab. Giữ kiểm tra reuse và SecurityStamp tại máy chủ. Khóa phía trình duyệt không thay thế kiểm soát truy cập.

## Phát hành và phục hồi

Nâng backend trước web, làm mới tài nguyên tĩnh. Kiểm thử đăng nhập, yêu cầu thiếu mã, xoay phiên, thu hồi và nhiều tab. Khi phục hồi phải dùng cặp phiên bản tương thích và đăng nhập lại. Không chuyển cookie sang JavaScript. Chỉ xem xét cache stamp sau khi đo tải và xác nhận giới hạn thu hồi quyền.

Tham khảo [OWASP về CSRF](https://cheatsheetseries.owasp.org/cheatsheets/Cross-Site_Request_Forgery_Prevention_Cheat_Sheet.html) và [thuộc tính Set-Cookie](https://developer.mozilla.org/en-US/docs/Web/HTTP/Reference/Headers/Set-Cookie).

## Giới hạn cookie trình duyệt

Đăng nhập web thành công thay thế các cookie phiên có id GUID đã gửi trong request. Đăng ký chỉ dọn access không có refresh. Đăng nhập lỗi không dọn. Bình thường còn một cặp sau login, có thể thêm một access đăng ký. Phản hồi đồng thời có thể để lại cookie của thao tác cũ đến lần login tiếp theo hoặc TTL, nhưng không xóa id mới chưa có lúc gửi. Refresh giữ id, revoke chỉ dọn đúng phiên. Dọn cookie không thu hồi phiên trên thiết bị khác.
