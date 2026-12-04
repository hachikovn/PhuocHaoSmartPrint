# KIẾN TRÚC HỆ THỐNG — PHƯỚC HÀO SMART PRINT

> **Sản phẩm:** Phước Hào Smart Print (Server & Client)  
> **Đơn vị sở hữu:** Công ty TNHH SX-TM Phước Hào  
> **Nền tảng:** Windows 10 / Windows 11 (x64) — .NET 10 LTS  
> **Nguyên lý cốt lõi:** Chia sẻ máy in độc lập qua HTTPS REST + SignalR nội bộ LAN, **tuyệt đối không sử dụng Windows Printer Sharing (SMB/RPC)** giữa Client và Server.

---

## 1. Sơ đồ kiến trúc tổng thể

```mermaid
flowchart LR
    subgraph ClientPC["Máy tính Nhân viên (Windows 10/11)"]
        App["Word / Excel / Chrome / PDF / Notepad\n(Nhấn Ctrl + P)"]
        SpoolerC["Windows Print Spooler\nMáy in ảo: 'Phước Hào Smart Print'\n(Inbox v4 PDFRenderFilter + Loopback Port)"]
        VP["Client.VirtualPrinter\n(IPrintCaptureProvider:\nTCP 127.0.0.1:19100 + IPP 127.0.0.1:16631\n+ Spooler JOB_INFO_2 Watcher)"]
        CSvc["Client.Service\n(SQLite Offline Queue,\nCapabilities Cache, Retry,\nDPAPI Token Store, Auto-Healing)"]
        CTray["Client.Tray + Client.Desktop\n(Phiên đăng nhập User:\nHộp thoại In + PDFium Preview,\nSystem Tray, Toast Notifications)"]

        App -->|"GDI / XPS"| SpoolerC
        SpoolerC -->|"Luồng PDF thực + Metadata"| VP
        VP --> CSvc
        CSvc <-->|"Named Pipes IPC\n(Phân quyền theo User/Session)"| CTray
    end

    subgraph LAN["Mạng nội bộ LAN (Không cần Internet)"]
        UDP["UDP Broadcast / Unicast Discovery\n(Port 5444 - ServerId + Cert Fingerprint)"]
        HTTPS["HTTPS TLS 1.2/1.3 (Port 5443)\nREST API v1 + SignalR Hub\n(Pinned Certificate + Per-Client Bearer Token)"]
    end

    subgraph ServerPC["Máy chủ In Phước Hào (Windows 10/11 / Windows Server)"]
        SSvc["Server.Service (Windows Service - Session 0)\nASP.NET Core Web API + SignalR + Auth/RBAC\nSQLite WAL Persistent Queue + Anti-Duplicate\nAuto-Healing Monitor"]
        PE["Server.PrintEngine\nWin32 Native Printing API (winspool.drv + gdi32.dll)\nEnumPrinters / DeviceCapabilities / DEVMODEW\nHeadless PDFium -> CreateDCW / StartDocW / StretchDIBits"]
        SpoolerS["Windows Print Spooler (Server)\nDriver máy in vật lý (USB / Local)"]
        PhysPrinter["Máy in vật lý\n(Canon / HP / Brother / Epson USB)"]
        SDesk["Server.Desktop (WPF Fluent UI)\nQuản trị hệ thống, Máy in, Client,\nHàng đợi, Thống kê, Chẩn đoán"]

        SSvc --> PE
        PE -->|"GDI Raster/Vector Banding\n+ Validated DEVMODEW"| SpoolerS
        SpoolerS -->|"USB00x"| PhysPrinter
        SDesk <-->|"HTTPS Local API + SignalR"| SSvc
    end

    CSvc <-->|"Tự động tìm Server / Đổi IP"| UDP
    UDP <--> SSvc
    CSvc <-->|"Upload PDF + PrintTicket + SHA-256\nNhận trạng thái thời gian thực"| HTTPS
    HTTPS <--> SSvc
```

---

## 2. Luồng xử lý lệnh in 14 bước (End-to-End Print Flow)

1. Nhân viên mở tài liệu trong **Word, Excel, PowerPoint, Chrome, Edge, Foxit/Adobe Reader hoặc Notepad** và nhấn `Ctrl + P`.
2. Chọn máy in **`Phước Hào Smart Print`** trong danh sách máy in của Windows và nhấn **Print**.
3. Windows Print Spooler (`spoolsv.exe`) đưa lệnh vào hàng đợi `Phước Hào Smart Print`, thực thi pipeline v4 chính hãng của Microsoft (`PDFRenderFilter.dll`) chuyển đổi dữ liệu GDI/XPS thành luồng PDF chuẩn (`%PDF-1.7`) mà **không bật hộp thoại Save As** nhờ gắn với cổng loopback chuyên dụng `PH_SMARTPRINT_19100` (`Standard TCP/IP Port` RAW `127.0.0.1:19100`).
4. Đồng thời, `SpoolerJobMetadataWatcher` đọc `JOB_INFO_2` qua `winspool.drv` (`OpenPrinterW`, `EnumJobsW`) để thu thập chính xác: `WindowsJobId`, `UserName`, `SessionId`, `DocumentName`, khổ giấy nguồn, hướng giấy nguồn và số bản từ `DEVMODEW`.
5. `TcpPdfVirtualPrinterProvider` (`IPrintCaptureProvider`) nhận toàn bộ byte PDF từ cổng `127.0.0.1:19100`, tính mã băm **SHA-256**, kiểm tra header `%PDF-`, đếm số trang thực tế qua **PDFium** và lưu an toàn vào thư mục spool cục bộ (`%LOCALAPPDATA%\PhuocHaoSmartPrint\Spool` hoặc `%ProgramData%\PhuocHaoSmartPrint\Client\Spool`) với trạng thái `Captured` -> `AwaitingUserConfirmation`.
6. `Client.Service` gửi sự kiện qua **Named Pipe IPC** đến đúng tiến trình `Client.Tray` đang chạy trong phiên đăng nhập (`SessionId` / `UserName`) của nhân viên vừa nhấn in.
7. `Client.Tray` lập tức kích hoạt cửa sổ **`Phước Hào Print Client` (`PrintDialogWindow`)** hiển thị nổi trên màn hình của người dùng đó.
8. Cửa sổ Client truy vấn danh sách máy in được phân quyền và bộ thông số phần cứng thực tế (`PrinterCapabilitiesDto`) từ `Server.Service` (hoặc dùng bản cache có gắn nhãn cảnh báo nếu Server tạm thời mất kết nối LAN).
9. `PdfPreviewService` (dựa trên **PDFiumCore**) dựng hình từng trang tài liệu thực tế với độ nét cao, cập nhật trực quan khi nhân viên đổi khổ giấy đầu ra, hướng giấy (`Dọc`/`Ngang`), chế độ co giãn (`Vừa vùng in`, `Kích thước thực tế`, `Thu nhỏ trang quá khổ`, `Tỷ lệ tùy chỉnh`), và cảnh báo nếu nội dung vượt vùng in phần cứng.
10. Nhân viên chọn máy in vật lý đích, kiểm tra tùy chọn (chỉ những tính năng phần cứng thực sự hỗ trợ mới được bật) và nhấn **`In ngay`**.
11. Client chuyển trạng thái lệnh sang `PendingUpload` -> `Uploading`, gửi gói multipart/streaming gồm metadata + cấu hình in (`PrintTicketDto`) + file PDF + `JobId (UUID)` + `Sha256Checksum` qua `POST /api/v1/jobs` (HTTPS có ghim chứng chỉ Server).
12. `Server.Service` xác thực Bearer Token của Client, kiểm tra quyền truy cập máy in đích, đối chiếu **Idempotency (`JobId` + `Sha256Checksum`)** chống in trùng, lưu bền vững vào SQLite (`WAL mode`) + thư mục Spool của Server với trạng thái `Received` -> `Queued`.
13. `PrintQueueWorker` của Server gọi `Server.PrintEngine` (`Win32GdiPrintEngine`):
    - Mở máy in vật lý qua `OpenPrinterW`, lấy và hợp nhất `DEVMODEW` gốc của hãng (giữ nguyên `dmDriverExtra` riêng của Canon/HP/Brother/Epson), áp dụng khổ giấy, hướng giấy, khay giấy, chất lượng in, màu sắc, in hai mặt, số bản và xác thực lại bằng `DocumentPropertiesW(..., DM_IN_BUFFER | DM_OUT_BUFFER)`.
    - Tạo ngữ cảnh thiết bị `CreateDCW("WINSPOOL", printerName, null, pDevMode)`.
    - Gọi `StartDocW` -> **thu nhận ngay `WindowsPrintJobId`** và lưu vào SQLite trước khi in xong để phục vụ khôi phục sau sự cố mất điện/restart.
    - Render từng trang được chọn bằng **PDFium (`FPDF_PRINTING | FPDF_ANNOT`)** theo đúng một tầng bố cục duy nhất (tránh lỗi co giãn kép hoặc nhân bản số bản in hai lần) rồi xuất qua `StartPage` -> `StretchDIBits` -> `EndPage` -> `EndDoc`.
14. `SpoolerJobMonitor` theo dõi `GetJobW` trên Windows Print Spooler của Server, phát thông báo thời gian thực qua **SignalR** về `Server.Desktop` và `Client.Tray` (hiển thị Toast Notification khi hoàn tất hoặc báo lỗi tiếng Việt chi tiết khi hết giấy/kẹt giấy/mất kết nối USB). Sau khi hoàn tất, file PDF tạm được xóa theo chính sách bảo mật dữ liệu.

---

## 3. Thiết kế phân tách Module (Monorepo)

| Module | Loại Project | Trách nhiệm chính |
|---|---|---|
| `Shared.Contracts` | Class Library (`net10.0`) | DTO cho REST API v1, sự kiện SignalR, thông điệp Named Pipe IPC, Enums trạng thái lệnh in, bộ quy tắc xác thực dữ liệu. |
| `Shared.Core` | Class Library (`net10.0`) | PDFium wrapper (`PdfDocumentInspector`, `PdfPageRenderer`), thuật toán tính toán khổ giấy & vùng in (`PageLayoutCalculator`), mã hóa DPAPI, quản lý chứng chỉ tự ký TLS & SHA-256 pinning, xuất báo cáo CSV/Excel (`.xlsx` chuẩn OpenXML), cấu hình Serilog. |
| `Shared.Networking` | Class Library (`net10.0`) | Giao thức `UdpDiscoveryServer` / `UdpDiscoveryClient` (xác minh `ServerId` + TLS Fingerprint), `PinnedHttpsClientFactory`, `SignalRRealtimeClient`, cơ chế Heartbeat với Exponential Backoff + Jitter. |
| `Shared.UI` | WPF Library (`net10.0-windows`) | Hệ thống thiết kế Windows 11 Fluent Design, bảng màu thương hiệu Phước Hào (`#20409A`, `#818285`), thành phần hiển thị Logo gốc chuẩn tỷ lệ, Card, StatusBadge, hỗ trợ DPI 100%–200%. |
| `Server.PrintEngine` | Class Library (`net10.0-windows`) | Toàn bộ giao tiếp Win32 Native (`winspool.drv`, `gdi32.dll`), đọc thông số phần cứng thật, chặn vòng lặp máy in ảo, in headless tương thích Windows Service (Session 0), theo dõi `JOB_INFO_2` và kiểm tra sức khỏe Spooler. |
| `Server.Service` | Worker + Web API (`net10.0-windows`) | Windows Service lưu trữ ASP.NET Core Kestrel HTTPS, OpenAPI `/openapi/v1.json`, SignalR Hub `/hubs/print`, EF Core SQLite (`server.db`), hàng đợi bền vững, chống in trùng, RBAC theo Client/Phòng ban, Auto-Healing. |
| `Server.Desktop` | WPF App (`net10.0-windows`) | Ứng dụng quản trị 7 phân hệ: Tổng quan, Máy in, Máy khách, Hàng đợi in, Lịch sử & Thống kê, Cấu hình hệ thống, Bảo trì & Chẩn đoán; tích hợp Trình hướng dẫn cấu hình lần đầu và chế độ Simulation Mode tách biệt rõ ràng. |
| `Client.VirtualPrinter` | Class Library (`net10.0-windows`) | Interface `IPrintCaptureProvider`, `TcpPdfVirtualPrinterProvider` (Chính), `IppLoopbackCaptureProvider` (Dự phòng chuẩn IPP 1.1/2.0), `SpoolerJobMetadataWatcher`, công cụ đăng ký/tự sửa lỗi/gỡ cài đặt máy in ảo an toàn. |
| `Client.Service` | Worker Service (`net10.0-windows`) | Dịch vụ nền phía Client: vận hành Virtual Printer listener, SQLite hàng đợi Offline & bộ nhớ đệm máy in (`client.db`), truyền tải Idempotent có retry, Named Pipe IPC kích hoạt giao diện đúng phiên người dùng. |
| `Client.Desktop` | WPF App/Library (`net10.0-windows`) | Cửa sổ `PrintDialogWindow` (cột thiết lập thông minh + cột xem trước PDF thực tế), cửa sổ Ghép nối Server, Cài đặt Client, Hàng đợi của tôi, Lịch sử in của tôi, Chẩn đoán lỗi. |
| `Client.Tray` | WPF/WinForms Tray (`net10.0-windows`) | Ứng dụng chạy ngầm khay hệ thống trong phiên người dùng, đổi màu icon theo 4 trạng thái (Xanh lá / Vàng / Đỏ / Xanh dương), menu chuột phải đầy đủ, Windows Toast Notification, tự động mở `PrintDialogWindow` khi nhận lệnh in. |

---

## 4. Cơ chế chống co giãn kép & chống nhân bản lệnh in (Single-Layer Rule)

Một lỗi phổ biến của các phần mềm in trung gian là áp dụng lặp số bản in (`Copies`), phạm vi trang (`PageRange`) hoặc tỷ lệ thu phóng (`Scaling`) ở cả tầng ứng dụng lẫn tầng driver. Phước Hào Smart Print giải quyết triệt để như sau:

1. **Khi bắt dữ liệu ở Virtual Printer (`Client.VirtualPrinter`)**: Tài liệu nguồn đã được ứng dụng gốc (Word/Excel/Chrome) xuất ra PDF trung gian đúng số trang đã chọn trong hộp thoại `Ctrl+P` ban đầu. `Client.Desktop` đọc số trang thực của file PDF này làm chuẩn.
2. **Phạm vi trang & Chẵn/Lẻ (`PageRange` + `PageSubset`)**: Chỉ được lọc **đúng một lần duy nhất** tại vòng lặp render của `Server.PrintEngine` trước khi gọi `StartPage(hdc)`.
3. **Số bản in (`Copies`)**:
   - Nếu máy in vật lý hỗ trợ `DC_COPIES >= RequestedCopies` và driver chấp nhận `DEVMODE.dmCopies`: `Server.PrintEngine` gán `dmCopies = RequestedCopies` trong `DEVMODEW` và gửi mỗi trang **1 lần** trong luồng GDI.
   - Nếu driver máy in không hỗ trợ nhân bản phần cứng (`DC_COPIES <= 1`): `Server.PrintEngine` đặt `dmCopies = 1` và thực hiện lặp vòng ngoài theo `Collate` trong luồng GDI. Tuyệt đối không bao giờ vừa gán `dmCopies > 1` vừa lặp trang trong GDI.
4. **Tỷ lệ thu phóng & Khổ giấy (`PageFitMode`)**:
   - `DEVMODEW` gửi xuống driver luôn đặt `dmScale = 100` (tắt scaling tự động của driver).
   - Toàn bộ phép biến đổi từ **Khổ giấy nguồn PDF** sang **Vùng in thực tế (`HORZRES × VERTRES` trừ `PHYSICALOFFSET`)** của **Khổ giấy đích** được tính toán chính xác bằng công thức hình học duy nhất trong `PageLayoutCalculator` (dùng chung cho cả `Client.Desktop` Preview và `Server.PrintEngine` GDI `StretchDIBits`), đảm bảo bản xem trước trên màn hình giống hệt tờ giấy in ra thực tế.

---

## 5. Bảo mật nội bộ LAN & Quyền riêng tư

- **HTTPS bắt buộc (TLS 1.2 / 1.3)**: Khi khởi tạo lần đầu, `Server.Service` sinh chứng chỉ X.509 RSA-2048 gắn SAN cho hostname, localhost và các địa chỉ IP LAN kèm mã định danh cố định `ServerId` (UUID).
- **Certificate Fingerprint Pinning**: Khi ghép nối (`POST /api/v1/clients/pair` bằng mã PIN ghép nối 6 chữ số do Quản trị viên cấp trên Server), Client lưu `ServerCertThumbprint` (SHA-256) và xác minh trực tiếp chứng chỉ Server trong `HttpClientHandler.ServerCertificateCustomValidationCallback` (so khớp chính xác SHA-256 thumbprint đã ghim, **không bao giờ `return true` mù quáng**). Khi Server đổi IP, kết nối TLS vẫn hợp lệ vì xác minh theo `ServerId` + chứng chỉ đã ghim.
- **Lưu trữ khóa an toàn**: Token riêng của từng Client được mã hóa bằng **Windows DPAPI (`ProtectedData`)** gắn theo máy/người dùng.
- **Tối thiểu hóa dữ liệu tài liệu**:
  - Không bao giờ ghi nội dung văn bản tài liệu vào file log.
  - Thư mục Spool giới hạn quyền ACL chặt chẽ.
  - Mặc định xóa ngay file PDF nội dung sau khi lệnh in hoàn tất (`Completed`) hoặc bị hủy (`Cancelled`), chỉ giữ lại siêu dữ liệu thống kê (tên file, số trang, khổ giấy, thời gian, người gửi, máy in, trạng thái) trong SQLite.
