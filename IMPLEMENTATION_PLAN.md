# KẾ HOẠCH TRIỂN KHAI THEO GIAI ĐOẠN — PHƯỚC HÀO SMART PRINT

## Phase 0: Nghiên cứu & Thiết kế Kiến trúc (Hoàn thành)
- [x] Khảo sát môi trường thực tế: Windows 11 Pro x64 (Build 26300), .NET 10 SDK (`10.0.401`), danh sách driver hộp sẵn và máy in cục bộ.
- [x] Chứng minh giới hạn phiên bản của Print Support App v4 (`MinVersion="10.0.26100.0"`, không hỗ trợ Windows 10 và Windows 11 21H2–23H2).
- [x] Thiết kế interface `IPrintCaptureProvider` với `TcpPdfVirtualPrinterProvider` (Chính) và `IppLoopbackCaptureProvider` (Dự phòng).
- [x] Lập `ARCHITECTURE.md` và `COMPATIBILITY_MATRIX.md`.

## Phase 1: Printing Proof of Concept (Hoàn thành)
- [x] Đăng ký thực tế máy in ảo **`Phước Hào Smart Print`** vào Windows Print Spooler.
- [x] Kiểm chứng in từ tiến trình bên ngoài không hiện hộp thoại Save As, thu nhận PDF `%PDF-1.7` tiếng Việt có dấu kèm metadata `JOB_INFO_1`.
- [x] Kiểm chứng trọn vẹn luồng End-to-End qua PDFium Preview và `Win32GdiPrintEngine` với tùy chọn khổ giấy A4 Dọc và A5 Ngang.

## Phase 2: Hệ thống Lõi (Hoàn thành)
- [x] Hoàn thành `Shared.Contracts`, `Shared.Core`, `Shared.Networking`.
- [x] Hoàn thành `Server.PrintEngine` thuần Win32 P/Invoke (`winspool.drv` + `gdi32.dll` + PDFium), khóa vòng lặp máy in ảo và loại trừ kết nối SMB `\\...`.
- [x] Hoàn thành `Server.Service` (REST API v1, OpenAPI, SignalR, SQLite WAL, Pairing PIN, Bearer Auth, RBAC).

## Phase 3: Giao diện Người dùng & Nhận diện Thương hiệu (Hoàn thành)
- [x] Hoàn thành `Shared.UI` Windows 11 Fluent Design với logo gốc `Logo-PhuocHao-Tonghop-Final.png` và bảng màu `#20409A` / `#818285`.
- [x] Hoàn thành `Server.Desktop` 7 phân hệ quản trị + xuất CSV/Excel + Simulation Mode tách biệt.
- [x] Hoàn thành `Client.Desktop` (`PrintDialogWindow` 2 cột + PDFium Preview trực tiếp + `ClientSettingsAndQueueWindow`) và `Client.Tray` (4 trạng thái màu + Toast Notification).

## Phase 4: Độ tin cậy, Chế độ Offline, Auto-Healing & Bảo mật (Hoàn thành)
- [x] Hoàn thành hàng đợi Offline phía Client (`client.db`), cảnh báo dữ liệu cache và kiểm tra lại khả năng phần cứng trước khi gửi.
- [x] Hoàn thành cơ chế chống in trùng Idempotent (`JobId + SHA-256`) và trạng thái `Unknown` sau mất điện/khởi động lại.
- [x] Hoàn thành Auto-Healing có cooldown 5 phút và nhật ký kiểm toán.
- [x] Gia cố bảo mật TLS Certificate Pinning, Windows DPAPI, Rate Limiting, Path Traversal guard và tự xóa file tạm sau khi in.

## Phase 5: Kiểm thử Toàn diện, Đóng gói Bộ cài & Tài liệu Nghiệm thu (Hoàn thành)
- [x] Vượt qua 100% các bài kiểm thử tự động `PhuocHao.Tests.Unit`, `PhuocHao.Tests.Integration`, `PhuocHao.Tests.E2E` ở cấu hình `Release`.
- [x] Đóng gói thành công hai bộ cài đặt độc lập Self-Contained `win-x64`:
  - `installers/server/PhuocHao-PrintServer-Setup.exe`
  - `installers/client/PhuocHao-PrintClient-Setup.exe`
- [x] Hoàn thiện đầy đủ 11 tài liệu bắt buộc của dự án.
