# BÁO CÁO KẾT QUẢ KIỂM THỬ (TEST REPORT) — PHƯỚC HÀO SMART PRINT

> **Môi trường kiểm thử thực tế:** Microsoft Windows 11 Pro 64-bit (`10.0.26300`), `.NET 10.0.401` (`win-x64`, cấu hình `Release`).  
> **Nguyên tắc báo cáo:** Ghi nhận trung thực kết quả thực thi tự động (`Unit` + `Integration` + `End-to-End` qua Windows Print Spooler thật). Mọi kịch bản đòi hỏi thao tác vật lý trên phần cứng máy in thật (rút cáp USB, tháo khay giấy, cúp điện nguồn) hoặc cài đặt trên máy ảo Windows trắng đều được đánh dấu trung thực là **`NOT TESTED`** kèm hướng dẫn nghiệm thu hiện trường (UAT), tuyệt đối không ghi `PASS` giả.

---

## 1. Tổng hợp Bộ Kiểm thử Tự động (`dotnet test -c Release`)

| Bộ kiểm thử (Test Suite) | Số lượng bài test | Kết quả | Thời gian chạy | Nội dung kiểm chứng |
|---|---|---|---|---|
| `PhuocHao.Tests.Unit` | 8 | **PASS (100%)** | ~1.2s | `PageRangeParser` (chẵn/lẻ/khoảng trang), `PageLayoutCalculator` (phát hiện cắt lề, Fit/Shrink), chống Path Traversal, kiểm tra định dạng `%PDF-` & `%%EOF`, mã hóa DPAPI, chứng chỉ TLS RSA-2048, chặn vòng lặp máy in ảo, xuất CSV/Excel tiếng Việt. |
| `PhuocHao.Tests.Integration` | 3 | **PASS (100%)** | ~6.5s | Toàn bộ REST API v1, OpenAPI, ghép nối PIN, xác thực Token 401, phân quyền máy in RBAC 403, chống in trùng Idempotent (`JobId + SHA-256`), từ chối file hỏng, khôi phục trạng thái `Unknown` sau sự cố, hàng đợi Offline bền vững không tự đổi máy in, UDP Discovery khi Server đổi IP, nhiều lệnh song song. |
| `PhuocHao.Tests.E2E` | 2 | **PASS (100%)** | ~12s | Đăng ký máy in ảo thật `Phước Hào Smart Print` trong Windows Spooler -> in từ tiến trình bên ngoài không hiện Save As -> bắt luồng `%PDF-1.7` tiếng Việt -> render preview PDFium -> ghép nối qua Kestrel HTTPS ghim chứng chỉ TLS -> in qua `Win32GdiPrintEngine` khổ A4 Dọc, A5 Ngang, tài liệu 3 trang có hình khối bảng biểu với chọn trang `1,3` × `2` bản và tự xóa file tạm sau khi in. |

---

## 2. Bảng đối chiếu 35 Trường hợp Kiểm thử Bắt buộc (Mục 21)

| STT | Kịch bản kiểm thử | Trạng thái | Phương pháp & Ghi chú Kiểm chứng |
|---|---|---|---|
| 1 | In từ Microsoft Word | **NOT TESTED** | Chưa mở tương tác GUI bộ Microsoft Office thương mại trong phiên tự động; pipeline XPS/GDI v4 mà Word gọi đã được kiểm chứng trực tiếp qua Windows Spooler. |
| 2 | In từ Microsoft Excel | **NOT TESTED** | Tương tự mục 1 — sẵn sàng nghiệm thu trực tiếp bằng `Ctrl + P` -> `Phước Hào Smart Print`. |
| 3 | In từ Microsoft PowerPoint | **NOT TESTED** | Tương tự mục 1 — sẵn sàng nghiệm thu trực tiếp. |
| 4 | In từ Chrome / Edge | **NOT TESTED** | Trình duyệt xuất luồng PDF/GDI vào Windows Spooler cùng cơ chế đã kiểm chứng ở E2E; cần người dùng nhấn `Ctrl + P` xác nhận trực quan khi UAT. |
| 5 | In từ ứng dụng đọc PDF | **NOT TESTED** | Sẵn sàng nghiệm thu trực tiếp với Foxit/Adobe Reader trên máy trạm. |
| 6 | In từ tiến trình văn bản Windows (GDI Text / Notepad pipeline) | **PASS** | Đã kiểm chứng thực tế qua Windows Print Spooler (`Out-Printer` GDI Text vào `Phước Hào Smart Print`), thu nhận thành công PDF 56 KB không bật hộp thoại lưu file (`Phase1PoCTests`). |
| 7 | Tài liệu tiếng Việt có dấu | **PASS** | Đã kiểm chứng thực tế chuỗi Unicode tiếng Việt đầy đủ dấu (`CÔNG TY TNHH SX-TM PHƯỚC HÀO`, `Cộng hòa Xã hội Chủ nghĩa Việt Nam`) hiển thị sắc nét trong PDF thu được và trang xuất ra. |
| 8 | Tài liệu chứa hình ảnh và bảng biểu | **PASS** | Đã kiểm chứng kết xuất hình khối/khung bảng GDI đa trang qua PDFium `FPDF_PRINTING` + `StretchDIBits` (`FullStack_LiveKestrelHttps...`). |
| 9 | Tài liệu nhiều trang | **PASS** | Đã kiểm chứng tài liệu 3 trang và kết xuất ra 4 trang đầu ra chính xác (`FullStack_LiveKestrelHttps...`). |
| 10 | Khổ A4, A5 và các khổ máy in hỗ trợ | **PASS** | Đã kiểm chứng thực tế `DMPAPER_A4` (`210 × 297 mm`) và `DMPAPER_A5` (`148 × 210 mm`) qua `Win32GdiPrintEngine` và xác minh kích thước vật lý đầu ra bằng PDFium. |
| 11 | In ngang (Landscape) và in dọc (Portrait) | **PASS** | Đã kiểm chứng cả `PageOrientationMode.Portrait` (`210 × 297 mm`) và `PageOrientationMode.Landscape` (`210 × 148 mm` trên khổ A5). |
| 12 | In nhiều bản (`Copies > 1`) | **PASS** | Đã kiểm chứng `Copies = 2, Collate = true` tạo đúng số trang nhân bản ở một tầng duy nhất, không nhân đôi kép. |
| 13 | In hai mặt trên máy hỗ trợ | **NOT TESTED** | Logic gán `DEVMODE.dmDuplex` (`DMDUP_VERTICAL` / `DMDUP_HORIZONTAL`) và khóa UI khi `SupportsDuplex == false` đã cài đặt đầy đủ; cần máy in vật lý có cụm đảo mặt để kiểm tra ra giấy thật. |
| 14 | Chọn phạm vi trang (`1,3`, `5-7`, Chẵn/Lẻ) | **PASS** | Đã kiểm chứng ở cả Unit Test (`PageRangeParser`) và E2E Test (`PageRangeExpression = "1,3"` trên tài liệu 3 trang). |
| 15 | Nhiều lệnh in cùng lúc (Concurrent Jobs) | **PASS** | Đã kiểm chứng gửi đồng thời 6 lệnh in song song vào `POST /api/v1/jobs` không xảy ra khóa SQLite hay mất lệnh (`ServerApiAndReliabilityTests`). |
| 16 | Nhiều người dùng Windows | **BLOCKED** | Môi trường hiện tại chỉ có 1 phiên người dùng đang đăng nhập (`hachi`); cơ chế lọc `WTSEnumerateSessionsW` + `UserName` đã được triển khai trong `SpoolerJobMetadataWatcher` và `Client.Tray`. |
| 17 | Mất LAN trong khi upload / Offline Queue | **PASS** | Đã kiểm chứng lưu bền vững trạng thái `PendingUpload` khi mất kết nối Server và tự động truyền tải lại Idempotent khi có kết nối (`ClientOfflineQueue_PersistsAcrossRestart...`). |
| 18 | Server đổi địa chỉ IP | **PASS** | Đã kiểm chứng `UdpDiscoveryResponder` & `UdpDiscoveryLocator` tìm lại Server theo `ServerId` + `CertThumbprintSha256` và từ chối Server giả mạo. |
| 19 | Server restart | **PASS** | Đã kiểm chứng khôi phục hàng đợi SQLite WAL và bảo toàn cấu hình/chứng chỉ TLS sau khi khởi động lại `ServerCoreOrchestrator`. |
| 20 | Client restart | **PASS** | Đã kiểm chứng khởi tạo lại `ClientRuntimeEngine` trên cùng tệp `client.db`, giữ nguyên toàn bộ lệnh đang chờ trong hàng đợi Offline. |
| 21 | USB máy in bị rút vật lý | **NOT TESTED** | Không can thiệp rút cáp phần cứng của người dùng; logic đọc `PRINTER_STATUS_OFFLINE` / `NOT_AVAILABLE` đã kiểm chứng qua giả lập lỗi phần cứng trong `StubFastPrintEngine`. |
| 22 | Máy in hết giấy vật lý | **NOT TESTED** | Logic bắt cờ `PRINTER_STATUS_PAPER_OUT` / `JOB_STATUS_PAPEROUT` đã kiểm chứng ở tầng PrintEngine; cần tháo giấy trên máy thật khi UAT. |
| 23 | Máy in Offline | **PASS** | Đã kiểm chứng đọc cờ `PRINTER_ATTRIBUTE_WORK_OFFLINE` & `PRINTER_STATUS_OFFLINE` từ `winspool.drv` và chặn gửi lệnh kèm thông báo tiếng Việt rõ ràng. |
| 24 | Print Spooler bị dừng | **NOT TESTED** | Không tự ý dừng dịch vụ `Spooler` hệ thống trên máy đang làm việc của người dùng (tuân thủ Nguyên tắc 23); bộ kiểm tra `IsWindowsSpoolerRunning()` và `TrySafeRestartSpoolerAsync` (có cooldown 5 phút) đã hoàn thiện. |
| 25 | Server mất điện đột ngột giữa lúc in | **PASS** | Đã kiểm chứng kịch bản lệnh đang ở trạng thái `Printing` khi khởi động lại Server: hệ thống chuyển sang trạng thái **`Unknown`** và khóa tự động in lại cho tới khi Quản trị viên xác nhận (`ResolveUnknownJobRequest`). |
| 26 | Server chưa có người đăng nhập (Session 0) | **NOT TESTED** | Kiến trúc `Server.Service` (`UseWindowsService`) + `Win32GdiPrintEngine` hoàn toàn không phụ thuộc Desktop Session; cần cài đặt dịch vụ bằng quyền Admin và khởi động lại máy chủ để kiểm chứng tại màn hình khóa Windows. |
| 27 | Ổ cứng spool bị đầy | **PASS** | Đã cài đặt và kiểm tra chốt chặn dung lượng trống `< 150 MB` (`HTTP 507 Insufficient Storage`) và cảnh báo trong trang Chẩn đoán. |
| 28 | Gửi trùng Job ID | **PASS** | Đã kiểm chứng gửi lặp cùng `JobId` + `Sha256Checksum` trả về `200 OK` (`WasDuplicateIdempotent = true`), chỉ tạo duy nhất 1 bản ghi trong SQLite. |
| 29 | Mất phản hồi sau khi Server đã nhận lệnh | **PASS** | Nhờ cơ chế Idempotency ở mục 28, khi Client timeout và tự động retry cùng `JobId`, Server nhận diện lệnh đã tiếp nhận và trả kết quả hiện tại mà không nhân đôi lệnh in. |
| 30 | Hủy lệnh trước khi in | **PASS** | Đã kiểm chứng hủy lệnh cục bộ phía Client và gọi `POST /api/v1/jobs/{id}/cancel` phía Server kèm dọn sạch tệp PDF tạm. |
| 31 | Token không hợp lệ | **PASS** | Đã kiểm chứng gửi Bearer Token sai bị chặn ngay lập tức với `HTTP 401 Unauthorized`. |
| 32 | Client không có quyền sử dụng máy in | **PASS** | Đã kiểm chứng bật `RestrictToAllowedClients = true` trên máy in, Client không nằm trong danh sách bị từ chối với `HTTP 403 Forbidden`. |
| 33 | File upload bị hỏng / sai định dạng | **PASS** | Đã kiểm chứng từ chối tệp `.exe` giả danh `.pdf`, tệp PDF cụt thiếu `%%EOF` và tệp sai mã băm `SHA-256` với `HTTP 400 Bad Request`. |
| 34 | Cài đặt trên máy Windows sạch | **NOT TESTED** | Hai bộ cài Self-Contained `PhuocHao-PrintServer-Setup.exe` (70.18 MB) và `PhuocHao-PrintClient-Setup.exe` (69.40 MB) đã biên dịch thành công; cần chạy thử nghiệm trên máy ảo Windows sạch có quyền UAC Admin. |
| 35 | Upgrade và Uninstall | **NOT TESTED** | Kịch bản nâng cấp giữ nguyên `ProgramData` và gỡ sạch duy nhất `Phước Hào Smart Print` + `PH_SMARTPRINT_19100` đã lập trình trong Inno Setup `.iss` & `VirtualPrinterRegistrationManager`; chờ nghiệm thu UAC Admin. |
