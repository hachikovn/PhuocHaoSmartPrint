# BÁO CÁO ĐÁNH GIÁ CHẤT LƯỢNG & AN TOÀN THÔNG TIN (AUDIT REPORT)

> **Dự án:** Phước Hào Smart Print v1.0.0  
> **Ngày rà soát:** 2026-12-04  
> **Phạm vi kiểm toán:** Kiến trúc phần mềm, Cơ chế In Windows, Bảo mật Mạng nội bộ & Dữ liệu, Chất lượng Mã nguồn & Dependency Vulnerabilities.

---

## 1. Đánh giá Tuân thủ Kiến trúc Cốt lõi

| Hạng mục Kiểm toán | Kết quả | Chi tiết Xác minh Kỹ thuật |
|---|---|---|
| **Loại bỏ hoàn toàn SMB/RPC Printer Sharing** | **ĐẠT** | Client giao tiếp 100% qua HTTPS REST API v1 (`5443`) + SignalR; phía Server gọi `EnumPrintersW(PRINTER_ENUM_LOCAL)` và bỏ qua mọi đường dẫn UNC `\\...` để tránh treo RPC mạng. |
| **Tương thích Windows Service (Session 0)** | **ĐẠT** | `Server.PrintEngine` dùng thuần P/Invoke `winspool.drv` + `gdi32.dll` + `pdfium.dll` C ABI; tuyệt đối không sử dụng `System.Printing`, `System.Drawing.Printing` hay Office COM Automation. |
| **Không mở giao diện từ Session 0** | **ĐẠT** | `Client.Service` giao tiếp với `Client.Tray` trong phiên người dùng tương tác thông qua `NamedPipeServerStreamAcl` và lọc chính xác `SessionId`/`UserName` qua `WTSEnumerateSessionsW`. |
| **Không vô hiệu hóa bảo mật Windows** | **ĐẠT** | Không can thiệp Kernel Driver, không tắt Secure Boot, không yêu cầu Test Signing. Tận dụng pipeline v4 đã được Microsoft ký số sẵn (`prnms009.cat` & `tcpmon.dll`). |
| **Chống vòng lặp in vô tận (Anti-Loop)** | **ĐẠT** | Hai tầng bảo vệ: (1) `ClassifyVirtualOrLoopPrinter` tự động khóa chia sẻ `Phước Hào Smart Print` và các máy in xuất tệp; (2) `ExecutePrintJobAsync` chặn cứng bằng mã lỗi `ERR_LOOP_BLOCKED`. |
| **Chống co giãn kép & nhân bản số bản in** | **ĐẠT** | Khóa `DEVMODE.dmScale = 100`; áp dụng `PageRangeParser` 1 lần; chỉ nhân bản `Copies` tại phần cứng (`dmCopies`) hoặc vòng lặp phần mềm, không bao giờ thực hiện đồng thời. |
| **Tuân thủ Nhận diện Thương hiệu** | **ĐẠT** | Sử dụng nguyên bản tệp `Logo-PhuocHao-Tonghop-Final.png` (`Stretch="Uniform"`), giữ nguyên tỷ lệ `1920:272` và mã màu `#20409A` / `#818285`; không chèn watermark vào tài liệu của nhân viên. |

---

## 2. Đánh giá Bảo mật & Quyền riêng tư (Security & Privacy Audit)

1. **Xác thực & Phân quyền (Authentication & RBAC)**:
   - Ghép nối thiết bị bằng mã PIN 6 chữ số có thời hạn (`PairingCodes`) và giới hạn tần suất chống dò mã (`PairingLimiter`: tối đa 12 yêu cầu/phút).
   - Mỗi Client nhận một Bearer Token ngẫu nhiên mật mã 256-bit riêng biệt; Server chỉ lưu mã băm `SHA-256` (`TokenSha256`) và so sánh bằng `CryptographicOperations.FixedTimeEquals` để chống tấn công định thời (Timing Attack).
   - Hỗ trợ thu hồi quyền tức thời (`POST /api/v1/clients/{id}/revoke`) và giới hạn quyền truy cập theo từng máy in (`RestrictToAllowedClients`).
2. **Bảo mật Đường truyền TLS & Chống Giả mạo Server (Certificate Pinning)**:
   - Mọi kết nối API và SignalR đều chạy trên HTTPS TLS 1.2/1.3 với chứng chỉ RSA-2048 riêng của Server.
   - `PinnedServerHttpClient` xác minh trực tiếp mã băm SHA-256 của chứng chỉ Server khớp với vân tay đã ghim lúc ghép nối (tuyệt đối không bỏ qua kiểm tra chứng chỉ bằng `return true`).
   - Khi Server đổi IP và Client tìm lại qua UDP Discovery, gói tin Beacon phải khớp đồng thời cả `ServerId` lẫn `CertThumbprintSha256`.
3. **Bảo vệ Khóa & Tệp Spool trên Ổ cứng**:
   - Token phía Client và khóa quản trị cục bộ phía Server được mã hóa bằng **Windows DPAPI (`ProtectedData.Protect`)**.
   - Thư mục `Spool` và `Security` được thiết lập quyền NTFS ACL giới hạn cho `SYSTEM`, `Administrators` và chủ sở hữu phiên làm việc.
4. **Kiểm soát Đầu vào & Quyền riêng tư Tài liệu**:
   - Chống **Path Traversal** tuyệt đối qua `AppPaths.EnsureSafeChildPath`.
   - Kiểm tra định dạng thực tế (`%PDF-` header + `%%EOF` trailer + kiểm tra nạp qua PDFium) và giới hạn dung lượng upload (`MaxUploadSizeMb = 100 MB`).
   - Không có bất kỳ API nào cho phép thực thi lệnh hệ thống hay PowerShell từ xa.
   - Không gửi bất kỳ dữ liệu Telemetry nào ra Internet; không ghi nội dung tài liệu vào nhật ký Serilog; tự động xóa tệp PDF nội dung ngay sau khi hoàn tất lệnh in (`RetainSpoolFilesMinutes = 0` mặc định).

---

## 3. Rà soát Lỗ hổng Thư viện (Dependency Vulnerability Scan)

- Đã kiểm tra bằng trình quét lỗ hổng NuGet chính thức của `.NET 10 SDK` (`NU1901`–`NU1904` vulnerability audit).
- Toàn bộ gói `Microsoft.AspNetCore.*`, `Microsoft.EntityFrameworkCore.Sqlite`, `Microsoft.Extensions.Hosting.WindowsServices` đã được nâng cấp lên bản vá bảo mật mới nhất **`10.0.15`**.
- Kết quả biên dịch toàn bộ 14 project ở cấu hình Release: **`0 Warning(s), 0 Error(s)`**, không còn cảnh báo lỗ hổng bảo mật đã biết.

---

## 4. Các Giới hạn Phần cứng & Rủi ro Đã Nhận diện Minh bạch

1. **Giới hạn xác nhận vật lý của máy in (No False "Exactly-Once" Claim)**: Các dòng máy in USB phổ thông thường báo hoàn tất Spooler ngay khi bộ nhớ đệm máy in nhận hết dữ liệu trang trước khi cụm sấy kéo tờ giấy cuối cùng ra khay. Do đó, nếu mất điện đúng thời điểm này, hệ thống chuyển trạng thái sang **`Unknown`** và yêu cầu con người xác nhận trước khi in lại thay vì tự ý in lặp.
2. **Driver Host-Based đời cũ (ví dụ Canon CAPT LBP 2900)**: Một số bản driver CAPT cũ hiển thị hộp thoại trạng thái tương tác khi hết giấy; quản trị viên cần tắt tùy chọn *"Enable Status Monitor"* trong Printer Preferences trên máy chủ nếu vận hành máy chủ ở chế độ không người đăng nhập (chi tiết nêu trong `COMPATIBILITY_MATRIX.md`).
