# ADR-018 — Vòng đời phiên trên trình duyệt

## Quyết định ngày 18/12/2026

Giữ access token và refresh token trong localStorage của cùng origin trong đợt refactor này. JavaScript cùng origin có thể đọc chúng, vì vậy XSS vẫn có nguy cơ làm lộ phiên. Không đưa token vào log hoặc dữ liệu đo. Logout xóa phiên cục bộ ngay và gửi yêu cầu thu hồi. Nếu mất mạng, thao tác này không bảo đảm máy chủ đã thu hồi.

Mỗi lần đăng nhập hoặc đăng xuất thay đổi phiên. Khi nhận 401, các yêu cầu của cùng phiên dùng chung lần refresh. Web Locks tuần tự hóa các tab. Bên trong khóa, ứng dụng đọc lại storage, tái sử dụng token đã xoay của cùng chủ thể và loại bỏ kết quả đến muộn khi phiên đã đổi. Khi thiếu Web Locks, giao dịch ghi IndexedDB cấp quyền refresh cho một tab trong 20 giây, dài hơn timeout HTTP 15 giây. Chỉ lưu mã chủ ngẫu nhiên và hạn, không lưu thông tin xác thực trong IndexedDB. Tab đóng đột ngột mất quyền khi hết hạn. Không có cả hai cơ chế thì từ chối refresh tự động. Tab bị hệ điều hành đóng băng vượt hạn có thể mất quyền trong lúc chờ phản hồi. Máy chủ tiếp tục phát hiện token đã sử dụng lại.

## Kiểm chứng và chi phí

Trong IdentityHardeningPostgresTests, 5 lần làm nóng và 30 lần gọi endpoint bảo vệ trên PostgreSQL cục bộ cho thấy một truy vấn SecurityStamp mỗi lần xác thực. Thời gian lệnh SQL p50 là 2,455 ms và p95 là 3,595 ms. Đây là thời gian EF ghi nhận cho lệnh đọc, không phải độ trễ toàn yêu cầu. Không thêm cache stamp vì việc đổi quyền phải có hiệu lực ở lần xác thực tiếp theo.

## Kiểm thử đa tab

Trước sửa, hai tab Chromium cùng nhận 401 và thiếu Web Locks đã phát hai yêu cầu refresh. Kiểm thử e2e/session.spec.ts kiểm số lần xoay, dùng lại kết quả và đăng xuất trên cả hai tab. Giữ kiểm tra reuse và SecurityStamp tại máy chủ. Khóa phía trình duyệt không thay thế kiểm soát truy cập.

## Điều kiện xem xét lại

Trước khi chuyển sang cookie HttpOnly cần thiết kế Secure, SameSite, chống CSRF, CORS có credentials, luồng đăng xuất và chuyển đổi phiên cũ, rồi kiểm thử nhiều tab trên các origin triển khai. Chỉ xem xét cache stamp khi có số liệu tải thật, giới hạn độ trễ thu hồi được phê duyệt và cơ chế vô hiệu hóa đồng bộ giữa các replica.
