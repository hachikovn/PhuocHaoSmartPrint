# TÀI LIỆU THAM CHIẾU REST API v1 & SIGNALR — PHƯỚC HÀO SMART PRINT

> Tệp đặc tả chuẩn OpenAPI 3.x được sinh tự động trực tiếp từ Server tại đường dẫn:  
> `GET https://<server-ip>:5443/openapi/v1.json`

---

## 1. Cơ chế Xác thực & Bảo mật

- **Giao thức:** HTTPS TLS 1.2 / 1.3 bắt buộc. Client xác minh chứng chỉ Server bằng **SHA-256 Certificate Fingerprint Pinning**.
- **Header xác thực:** `Authorization: Bearer <token>`
  - **Client Token:** Cấp riêng cho từng máy nhân viên sau khi gọi `POST /api/v1/clients/pair` bằng mã PIN 6 chữ số hợp lệ.
  - **Admin Token:** Lưu mã hóa bằng Windows DPAPI tại `Security/admin-local.token` trên máy chủ phục vụ ứng dụng quản trị `Server.Desktop`.

---

## 2. Danh sách Endpoints REST API v1

| Phương thức & Đường dẫn | Quyền hạn | Mô tả chức năng |
|---|---|---|
| `GET /api/v1/health` | Public | Kiểm tra trạng thái hoạt động của dịch vụ Server và Windows Print Spooler. |
| `GET /api/v1/server/info` | Public | Lấy định danh `ServerId`, tên máy chủ, cổng HTTPS/UDP, vân tay chứng chỉ TLS SHA-256 và chỉ số tổng quan. |
| `POST /api/v1/clients/pair` | Public (Rate-limited) | Ghép nối máy nhân viên bằng mã PIN 6 số, trả về `ClientId`, `AccessToken` và `ServerCertThumbprintSha256`. |
| `POST /api/v1/clients/heartbeat` | Client / Admin | Gửi tín hiệu duy trì kết nối định kỳ kèm thông tin phiên bản và số lệnh Offline đang chờ. |
| `GET /api/v1/printers` | Client / Admin | Lấy danh sách máy in vật lý được phép sử dụng kèm trạng thái và thông số hỗ trợ. |
| `GET /api/v1/printers/{id}/capabilities` | Client / Admin | Đọc chi tiết khổ giấy, khay giấy, DPI, hỗ trợ in màu, in hai mặt và vùng in phần cứng. |
| `GET /api/v1/printers/{id}/status` | Client / Admin | Kiểm tra trực tiếp trạng thái tức thời của máy in từ Windows Spooler. |
| `POST /api/v1/printers/refresh` | Admin | Quét lại toàn bộ máy in cục bộ trên máy chủ. |
| `PUT /api/v1/printers/{id}` | Admin | Cập nhật tên thân thiện, phòng ban, bật/tắt chia sẻ, mặc định, ưu tiên và phân quyền Client. |
| `POST /api/v1/printers/{id}/test-print` | Admin | Xuất trang in thử tiếng Việt ra máy in vật lý. |
| `POST /api/v1/printers/{id}/pause` | Admin | Tạm dừng hoặc tiếp tục hàng đợi Windows Spooler của máy in. |
| `POST /api/v1/jobs` | Client / Admin (Rate-limited) | Gửi lệnh in `multipart/form-data` (`metadata` JSON + tệp `document` PDF), kiểm tra `SHA-256` và chống in trùng Idempotent theo `JobId`. |
| `GET /api/v1/jobs` | Client / Admin | Lấy danh sách hàng đợi đang xử lý. |
| `GET /api/v1/jobs/{id}` | Client / Admin | Xem trạng thái chi tiết của một lệnh in. |
| `POST /api/v1/jobs/{id}/cancel` | Client (chính chủ) / Admin | Hủy lệnh in chưa hoàn tất. |
| `POST /api/v1/jobs/{id}/retry` | Client (chính chủ) / Admin | Thử lại lệnh in gặp lỗi. |
| `POST /api/v1/jobs/{id}/pause` | Admin | Tạm dừng / tiếp tục một lệnh đang chờ. |
| `POST /api/v1/jobs/{id}/priority` | Admin | Thay đổi độ ưu tiên của lệnh trong hàng đợi. |
| `POST /api/v1/jobs/{id}/redirect` | Admin | Chuyển lệnh chưa in sang một máy in vật lý khác (bắt buộc cờ xác nhận). |
| `POST /api/v1/jobs/{id}/resolve-unknown` | Admin | Xác nhận đóng hoặc cho phép in lại đối với lệnh ở trạng thái `Unknown` sau sự cố mất điện. |
| `GET /api/v1/jobs/history` | Client / Admin | Truy vấn lịch sử in có lọc theo thời gian, máy in, phòng ban, từ khóa. |
| `GET /api/v1/statistics` | Admin | Thống kê chi tiết hoạt động 7 ngày gần nhất, theo máy in, máy trạm, người dùng và phòng ban. |
| `GET /api/v1/diagnostics` | Admin | Chạy bộ kiểm tra sức khỏe toàn diện Server & xuất danh sách sự kiện Auto-Healing. |
| `POST /api/v1/diagnostics/restart-spooler` | Admin | Khởi động lại dịch vụ Windows Print Spooler an toàn (kiểm tra lệnh đang chạy + cooldown 5 phút). |

---

## 3. Sự kiện Thời gian thực SignalR (`/hubs/print`)

- `JobUpdated(PrintJobDto)`: Phát ngay khi lệnh in chuyển trạng thái (`Queued` -> `SubmittedToSpooler` -> `Printing` -> `Completed` / `Failed` / `Cancelled`).
- `PrintersUpdated(IReadOnlyList<PrinterInfoDto>)`: Phát khi danh sách hoặc trạng thái máy in thay đổi.
- `ClientsUpdated(IReadOnlyList<ClientNodeDto>)`: Phát tới nhóm `Admins` khi có Client mới ghép nối, đổi thông tin hoặc bị thu hồi quyền.
- `ServerHealthUpdated(ServerInfoDto)`: Phát khi cấu hình tiếp nhận hàng đợi hoặc sức khỏe máy chủ thay đổi.
- `AccessRevoked(string reasonVi)`: Phát riêng tới Client vừa bị Quản trị viên thu hồi quyền kết nối.
