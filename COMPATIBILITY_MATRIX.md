# MA TRẬN TƯƠNG THÍCH — PHƯỚC HÀO SMART PRINT

> Tài liệu này tổng hợp kết quả nghiên cứu và kiểm chứng thực nghiệm (Phase 0 & Phase 1) về hệ điều hành Windows, cơ chế Virtual Printer, kiến trúc Print Engine phía Server và khả năng tương thích của các dòng máy in văn phòng phổ biến.

---

## 1. So sánh & Đánh giá các phương án Virtual Printer trên Windows

| Tiêu chí kỹ thuật | Phương án A (Chính thức): Inbox `Microsoft Print To PDF` v4 + Loopback RAW Port (`127.0.0.1:19100`) + Spooler API | Phương án B (Dự phòng tích hợp): Inbox `Microsoft IPP Class Driver` + Localhost IPP Server (`127.0.0.1:16631`) | Phương án C (Tham chiếu tương lai): Print Support App v4 (`windows.printSupportVirtualPrinterWorkflow`) | Phương án D (Loại bỏ): Kernel/Custom Port Monitor DLL hoặc giám sát thư mục PDF |
|---|---|---|---|---|
| **Windows tối thiểu** | Windows 10 1507 (Build 10240+) & mọi bản Windows 11 | Windows 10 1809 (Build 17763+) & mọi bản Windows 11 | **Windows 11 24H2 (Build 26100+)** (`MinVersion="10.0.26100.0"`) | Phụ thuộc bản build |
| **Tương thích Windows 10 x64** | **Có (100%)** | **Có (100%)** | **KHÔNG** (Không hỗ trợ Windows 10 và Win 11 21H2–23H2) | Rủi ro BSOD / chặn chữ ký |
| **Tương thích Windows 11 x64** | **Có (100% — đã kiểm chứng thực tế trên Build 26300)** | **Có (100%)** | Chỉ từ 24H2 trở lên | Rủi ro chặn bởi Smart App Control / HVCI |
| **Yêu cầu ký số / Secure Boot** | **Không cần tắt Secure Boot hay Test Signing** (Dùng 100% driver hộp sẵn đã ký số bởi Microsoft `prnms009.cat` + `tcpmon.dll`) | **Không cần tắt bảo mật** (Dùng driver Microsoft `prnms012.cat`) | **Bắt buộc đóng gói MSIX có chữ ký số Trusted Root / Store** | Port Monitor DLL tùy chỉnh dễ bị Spooler chặn nếu thiếu chữ ký WHQL/Microsoft |
| **Yêu cầu cài Visual Studio trên máy đích** | **Không** | **Không** | **Không** (nhưng cần cài chứng chỉ gốc nếu sideload MSIX nội bộ) | Không |
| **Định dạng dữ liệu nhận được** | **PDF 1.7 chuẩn vector (`%PDF-1.7`)** qua `PDFRenderFilter.dll` | **PDF chuẩn (`application/pdf`)** qua giao thức RFC 8011 IPP | OpenXPS (`application/oxps`) hoặc PDF | PDF (nhưng bắt user chọn nơi lưu nếu chỉ canh thư mục — vi phạm yêu cầu) |
| **Hộp thoại Save As thủ công** | **Không xuất hiện** (đã kiểm chứng thực tế: chỉ cổng `PORTPROMPT:` mới gọi Save As; cổng TCP RAW đẩy thẳng luồng PDF) | **Không xuất hiện** | Không xuất hiện | Xuất hiện nếu dùng `PORTPROMPT:` |
| **Tự động mở UI trong phiên người dùng** | **Có** (Đối chiếu `JOB_INFO_2.pUserName` / Session + kích hoạt qua Named Pipe IPC sang `Client.Tray`) | **Có** (`requesting-user-name` trong IPP header + Named Pipe IPC) | Có (qua WinRT Foreground Activation) | Khó xác định người dùng nếu nhiều phiên |
| **Xử lý nhiều lệnh in đồng thời** | **Có** (Windows Print Spooler xếp hàng tuần tự và mở kết nối TCP riêng biệt cho từng Job) | **Có** (Mỗi HTTP POST IPP `Print-Job` độc lập) | Có | Rủi ro xung đột file |
| **Quyết định kiến trúc** | **LỰA CHỌN CHÍNH (`TcpPdfVirtualPrinterProvider`)** | **TÍCH HỢP SẴN DỰ PHÒNG (`IppLoopbackCaptureProvider`)** | Hỗ trợ mở rộng qua `IPrintCaptureProvider` | **LOẠI BỎ** |

> [!IMPORTANT]
> **Kết luận kiểm chứng thực tế trên Windows 11 Pro Build 26300:**  
> Ngay cả gói `Microsoft.Office.OneNoteVirtualPrinter` chính chủ của Microsoft cài sẵn trên máy cũng khai báo `TargetDeviceFamily MinVersion="10.0.26100.0"`, xác nhận rằng `printSupportVirtualPrinterWorkflow` không thể chạy trên dàn máy tính nhân viên đang dùng Windows 10 hoặc Windows 11 22H2/23H2. Do đó, việc thiết kế interface `IPrintCaptureProvider` với **`TcpPdfVirtualPrinterProvider` (Chính)** và **`IppLoopbackCaptureProvider` (Dự phòng)** bảo đảm hoạt động 100% trên cả Windows 10 và Windows 11 mà không phải tắt bất kỳ cơ chế bảo mật nào của hệ điều hành.

---

## 2. Ma trận tương thích Hệ điều hành

| Hệ điều hành | Kiến trúc | Phước Hào Print Client | Phước Hào Print Server | Ghi chú triển khai |
|---|---|---|---|---|
| **Windows 11 Pro / Enterprise / Home (24H2, 25H2, Build 26100–26300+)** | x64 | **Hỗ trợ đầy đủ (Đã kiểm chứng thực tế)** | **Hỗ trợ đầy đủ (Đã kiểm chứng thực tế)** | Tương thích Smart App Control, Secure Boot, HVCI |
| **Windows 11 (21H2, 22H2, 23H2)** | x64 | **Hỗ trợ đầy đủ** | **Hỗ trợ đầy đủ** | Sử dụng `Microsoft Print To PDF` / `Microsoft IPP Class Driver` có sẵn |
| **Windows 10 (1809, 1909, 20H2, 21H2, 22H2 LTSC/Pro/Home)** | x64 | **Hỗ trợ đầy đủ** | **Hỗ trợ đầy đủ** | Đảm bảo tính năng Windows `"Microsoft Print to PDF"` đang bật (mặc định bật; bộ cài tự kiểm tra) |
| **Windows Server 2019 / 2022 / 2025** | x64 | Hỗ trợ | **Hỗ trợ đầy đủ** | Khuyên dùng làm máy chủ in trung tâm nếu doanh nghiệp có Server riêng |
| **Windows 32-bit (x86) / Windows 7 / 8.1** | x86 / Cũ | Không hỗ trợ chính thức | Không hỗ trợ chính thức | Hệ điều hành đã ngừng hỗ trợ bởi Microsoft & .NET 10 yêu cầu Win 10+ x64 |

---

## 3. Ma trận tương thích Driver Máy in Vật lý phía Server (Session 0 / Windows Service)

`Server.PrintEngine` sử dụng thuần **Win32 Native API (`winspool.drv` + `gdi32.dll` + PDFium GDI Bitmap Rendering)** thay vì `System.Printing` hay `System.Drawing.Printing`, và bảo toàn vùng nhớ mở rộng `dmDriverExtra` của hãng sản xuất trong cấu trúc `DEVMODEW`.

| Nhóm máy in / Driver phổ biến tại Việt Nam | Ví dụ Model tiêu biểu | Tương thích in qua `Server.PrintEngine` | In khi chưa đăng nhập Windows (Session 0) | Lưu ý kỹ thuật quan trọng |
|---|---|---|---|---|
| **Brother Laser (PCL6 / GDI)** | Brother HL-L2321D, HL-L2360D, HL-L2366DW, MFC-L2701DW | **Tốt (Đã kiểm chứng đọc driver thực tế `Brother HL-L2360D series` trên máy)** | **Có** | Hỗ trợ đầy đủ đọc khay giấy, độ phân giải 600dpi và in hai mặt tự động (`DC_DUPLEX = 1`) |
| **Epson Inkjet (ESC/P-R / GDI v3/v4)** | Epson L3250, L1210, L3110, L1800, L8050 | **Tốt (Đã kiểm chứng đọc driver thực tế `EPSON L3250` & `EPSON L1210` trên máy)** | **Có** (tắt tùy chọn "Epson Status Monitor popup" nếu chạy headless) | Máy in phun màu (`DC_COLORDEVICE = 1`), thường không có bộ đảo mặt tự động (`DC_DUPLEX = 0` -> Client tự động khóa nút In hai mặt) |
| **HP LaserJet (PCL6 / PCLm / UPD)** | HP LaserJet Pro M404dn, M102a, P1102, 107a | **Tốt** | **Có** (với PCL6/UPD; lưu ý một số bản driver host-based cũ của P1102) | Với HP P1102 Smart Install đời cũ, khuyến nghị cài bản driver cơ bản chính hãng HP USB thay vì tiện ích UI tương tác |
| **Canon UFR II / PCL6** | Canon imageCLASS LBP223dw, LBP251dw, MF220, MF244dw | **Tốt (Đã có driver `Canon MF220` & `Canon UFR II B/W` trên máy)** | **Có** | Hoạt động ổn định trong Windows Service |
| **Canon CAPT (Host-based đời cũ)** | **Canon LBP 2900 / LBP 3000 / LBP 3300** | **Có điều kiện** | **Cảnh báo giới hạn driver CAPT (`CAPT Status Window`)** | Driver Canon CAPT (`CNAB4...`) giao tiếp qua dịch vụ `Canon CAPT Service` và đôi khi yêu cầu phiên người dùng tương tác để hiện cửa sổ trạng thái khi hết giấy. Nếu dùng Canon LBP 2900 trên Server không người đăng nhập, cần tắt "Enable Status Monitor" trong Printer Preferences hoặc cấu hình tự động đăng nhập tài khoản dịch vụ hạn chế quyền |
| **Máy in ảo / File Output** | `Microsoft Print to PDF`, `XPS`, `OneNote`, `Foxit PDF`, `Phước Hào Smart Print` | **Tự động nhận diện & Loại trừ khỏi danh sách chia sẻ mặc định** | Không áp dụng | `Server.PrintEngine` gắn cờ `IsVirtualPrinter = true` và khóa chia sẻ đối với chính `Phước Hào Smart Print` để **chống vòng lặp in vô tận 100%** |

---

## 4. Ma trận Màn hình & Tỷ lệ hiển thị (DPI Scaling)

| Độ phân giải | Tỷ lệ DPI Windows | Trạng thái hỗ trợ UI (WPF PerMonitorV2) | Thiết kế đáp ứng |
|---|---|---|---|
| `1366 × 768` (Laptop văn phòng phổ thông) | 100%, 125% | **Hỗ trợ tốt** | Cửa sổ Client mặc định `980 × 660` (Min `880 × 580`), cửa sổ Server mặc định `1240 × 740` (Min `1024 × 640`), cuộn mượt không khuất nút `In ngay` |
| `1920 × 1080` (Full HD) | 100%, 125%, 150% | **Tối ưu chuẩn** | Hiển thị trọn vẹn 4 thẻ KPI, bảng danh sách và biểu đồ 7 ngày không cần cuộn ngang |
| `2560 × 1440` / `3840 × 2160` (2K / 4K) | 150%, 175%, 200% | **Hỗ trợ sắc nét** | Khai báo `<dpiAwareness>PerMonitorV2</dpiAwareness>`, vector icon Segoe Fluent/MDL2 + PDFium render theo hệ số DPI màn hình |
