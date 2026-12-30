# LỊCH SỬ THAY ĐỔI (CHANGELOG)

## [1.1.11] — 2026-12-30

### Hỗ trợ Kéo Giấy Bình Thường Khi In Trang Trắng trên Máy in Phun `EPSON L1210 / L3250` (Đồng bộ Hành vi với Windows Print Share)
- **Khắc phục hiện tượng driver Epson ESC/P-R trong `Session 0` tự nuốt trang trắng (`Win32GdiPrintEngine.cs`)**:
  - Khi in qua Windows Print Share từ Word/Notepad, ứng dụng gửi lệnh văn bản GDI (`TextOutW`) dưới hồ sơ người dùng nên máy vẫn kéo giấy trắng; ngược lại khi xuất qua PDF thuần ảnh raster trắng `100% #FFFFFF` trong dịch vụ nền `Session 0` (`LocalSystem`), bộ lọc *Skip Blank Page* của Epson thấy `0` điểm mực nên bỏ qua lệnh nạp giấy.
  - Bổ sung `IsBitmapRegionCompletelyBlankWhite` & `StampInvisibleBlankPageFeedAnchor`: chỉ kích hoạt khi toàn bộ vùng in của trang trắng `100%` trên máy in phun/laser (tuyệt đối **không** chạm tới trang có nội dung và **không** gõ kim trên máy in kim `LQ-310`), tự động kèm bản ghi GDI `TextOutW(" ")` và điểm neo vi mô `0.28 mm` vô hình với mắt thường (`>92.5%` độ phản xạ trắng) giúp `EPSON L1210` & `EPSON L3250` luôn kéo và đẩy trang giấy trắng ra đúng như cơ chế chia sẻ máy in mặc định của Windows (cả ở chế độ in Màu lẫn Đen trắng).
- **Tách riêng 2 vùng đệm `pDevModeIn` / `pDevModeOut` khi gọi `DocumentPropertiesW` & Chuẩn hóa quyền `runasoriginaluser` trên bộ cài Server**.

## [1.1.10] — 2026-12-30

### Sửa Lỗi Máy in Phun Màu `EPSON L1210 / L3250` Nháy Đèn Nhưng Không Kéo Giấy & Đồng bộ Khay In Không Viền
- **Khắc phục triệt để lỗi driver ESC/P-R của `EPSON L1210 Series` & `EPSON L3250 Series` nhận tín hiệu (sáng đèn) nhưng hủy trang không kéo giấy (`Win32GdiPrintEngine.cs`)**:
  - **Không ép `600 × 600 DPI` ảo vào `DEVMODEW` của đầu phun MicroPiezo `360 DPI`**: Trên các driver Epson ESC/P-R không công bố danh sách DPI công khai (`DC_ENUMRESOLUTIONS == 0`), hệ thống đọc trực tiếp độ phân giải GDI thực tế của đầu phun (`360 × 360 DPI` từ `LOGPIXELSX / LOGPIXELSY`) và bảo toàn nguyên vẹn vùng cấu hình riêng `dmDriverExtra` của Epson (không ghi đè `DM_PRINTQUALITY | DM_YRESOLUTION` bằng giá trị `600` không tồn tại trên phần cứng MicroPiezo). Tương thích tức thì kể cả với các hồ sơ *Cấu hình thông minh* đã lưu từ bản cũ.
  - **Chỉ ghi `dmFormName` (`DM_FORMNAME`) khi là Form đăng ký thật trong Windows Print Spooler (`EnumFormsW`)**: Giữ nguyên 100% cơ chế khóa Form tùy chỉnh `1/2 A4` (`210 × 148.5 mm`, ví dụ `"A5 (IN KIM)"`) cho máy in kim `EPSON LQ-310`, đồng thời không ghi chuỗi hiển thị nội bộ của Epson (`"A4 210 x 297 mm"`, `"10 x 15 cm (4 x 6 in)"`) đè vào `dmFormName` gây lỗi đối chiếu khổ giấy khi `spoolsv.exe` phát lại EMF.
  - **Cắt khung an toàn trong vùng `[0 .. HORZRES] × [0 .. VERTRES]` & Truyền ảnh theo dải ngang `512` dòng (`ComputeSafePrintableClipRect` & `BlitClippedBitmapInBands`)**: Vẫn giữ chính xác tuyệt đối vị trí `1:1 (0.00 mm lệch)` trên mặt giấy của chế độ *Chuẩn 1:1 theo khổ giấy*, nhưng loại bỏ hoàn toàn tọa độ âm `(-PHYSICALOFFSETX, -PHYSICALOFFSETY)` và chia nhỏ bản ghi EMF `StretchDIBits` xuống `~5.6 MB/dải`, chấm dứt hiện tượng tràn/lỗi `DrvStretchBlt` trên driver in phun Epson.
  - **Không ép cờ `DM_DUPLEX` hoặc `DMPAPER_USER (256)` lên máy in phun 1 mặt**: Xóa sạch cờ `DM_DUPLEX` trên máy không hỗ trợ đảo mặt tự động để giữ chuẩn cấu trúc `DEVMODEW`.
- **Hỗ trợ Xem trước Tràn viền `0.0 mm` khi chọn Khay Không viền Epson (`PrintDialogViewModel.cs`)**:
  - Tự động nhận diện khay **`Nạp g.p.sau-ko viền`** (`BinId = 292` trên `EPSON L1210 / L3250`) để cập nhật khung *Xem trước tài liệu thực tế* về đúng lề phần cứng `0.0 mm` ngay khi đổi khay giấy.

## [1.1.9] — 2026-12-23

### Khởi động Ẩn Hoàn Toàn trên System Tray (Chỉ Hiện Lần Đầu Mới Cài / Khi Bấm Shortcut) & Giữ Kết Nối Vĩnh Viễn Khi Cập Nhật Bản Mới
- **Khởi động ẩn trên Khay hệ thống (System Tray) cho cả Server và Client (`Server.Desktop` & `Client.Tray`)**:
  - Khi khởi động cùng Windows (`--autostart`) hoặc sau khi nâng cấp bản mới (`--postinstall`), cả **Server** và **Client** đều **chỉ hiển thị biểu tượng dưới khay hệ thống (System Tray)**, không tự bật cửa sổ ra màn hình.
  - Loại bỏ hiện tượng đăng ký trùng 2 khóa `HKLM\Run` + `HKCU\Run` khiến tiến trình thứ hai đánh thức cửa sổ quản trị lúc đăng nhập Windows.
  - Giao diện chính chỉ tự động mở ở **lần cài đặt mới đầu tiên** (để xem IP/PIN trên Server hoặc ghép nối lần đầu trên Client), hoặc khi người dùng **chủ động mở từ Shortcut trên Desktop / Start Menu** hay nhấp đúp biểu tượng dưới khay hệ thống (hỗ trợ đánh thức xuyên quyền UAC).
- **Giữ nguyên cấu hình ghép nối 100% qua mọi bản cập nhật — Không cần quét hay nhập lại PIN (`SecurityAndCrypto`, `ClientRuntimeEngine`, `ServerCoreOrchestrator`)**:
  - **Cố định chứng chỉ bảo mật Server (`server-tls.pfx`)**: Chuyển khóa bảo vệ chứng chỉ sang `LocalMachine` DPAPI (`server-tls.machine.pwd` tương thích ngược với bản cũ) và nạp khóa qua `MachineKeySet`, ngăn chặn triệt để việc dịch vụ nền Windows tạo lại chứng chỉ TLS mới khi nâng cấp hoặc khởi động lại Server.
  - **Tự động đồng bộ chứng chỉ bằng chữ ký số hai chiều HMAC (`POST /api/v1/clients/verify-rebind`)**: Ngay cả khi chứng chỉ TLS trên Server từng đổi ở các lần cài trước, Client sử dụng mã băm Token đã ghép nối để xác thực hai chiều không lộ khóa và tự động cập nhật chứng chỉ mới trong tích tắc mà không cần người dùng thao tác.
  - **Sao lưu kép Token ghép nối & Ưu tiên IP LAN vật lý**: Lưu bản sao Token mã hóa `LocalMachine` DPAPI ngay trong `client.db` (`ProtectedAccessToken`) để tự phục hồi nếu tệp token bị khóa, đồng thời ưu tiên card mạng LAN/Wi-Fi vật lý trước các card mạng ảo (`VMware`, `WSL`, `Hyper-V`).
  - **Nâng cấp liền mạch (`/SILENT /CLOSEAPPLICATIONS`) & Thẻ trạng thái kết nối trực quan**: Khi bấm *Tải & Cập nhật ngay*, bộ cài tự nâng cấp gọn gàng và khởi động lại ngầm dưới khay hệ thống; tab *Thông tin kết nối & Ghép nối* của Client hiển thị rõ thẻ xanh **`✓ Đã ghép nối & Kết nối sẵn sàng`**.

## [1.1.8] — 2026-12-09

### Sửa Lỗi Nút Cập Nhật trên App Server, Bổ sung 4 Mức Độ Đậm Nét In Kim & Chế độ In Sát Mép 4 Cạnh Tối Đa
- **Khắc phục triệt để lỗi không bấm được nút Cập nhật trên giao diện Server (`Server.Desktop`)**:
  - Sửa bố cục thanh thông báo cập nhật trong `MainWindow.xaml` sang `<Grid>` 2 cột có tự xuống dòng (`TextWrapping="Wrap"`), chấm dứt tình trạng chuỗi ghi chú bản mới dài đẩy nút **"Tải & Cập nhật ngay"** tràn ra ngoài mép phải cửa sổ.
  - Khi bấm **"Kiểm tra cập nhật"** (trên thanh công cụ, trong tab *Cấu hình hệ thống* hoặc từ khay hệ thống), nếu có bản mới sẽ bật ngay hộp thoại hỏi xác nhận tải và nâng cấp trực tiếp kèm phần trăm tiến trình, tự động đóng sạch tiến trình quản trị để bộ cài Inno Setup nâng cấp trơn tru.
- **Tùy chỉnh 4 Mức Độ Đậm Nét In 2 Chiều cho Máy in Kim `EPSON LQ-310` (`DotMatrixInkDensityMode`)**:
  - Bổ sung hộp chọn **Độ đậm nét in** ngay trên hộp thoại in Client (tự lưu nhớ theo tài liệu): **Bình thường (Gốc)**, **Đậm vừa (Đen đặc 100%)**, **Đậm rõ — Khuyên dùng LQ-310** *(tự động chọn sẵn khi chọn máy in kim)* và **Siêu đậm — Cho ruy-băng nhạt / chữ nhỏ**.
  - Thuật toán làm dày nét bảo toàn lòng chữ 2 chiều (Counter-Safe 2D Boldening): vừa mở rộng nét dọc ở `360 DPI`, vừa tăng nét kẻ bảng ngang & dấu Tiếng Việt ở `180 DPI` lên **2–3 đầu kim gõ liền nhau**, giúp bản in rõ đậm ngay cả khi băng mực đã nhạt mà không làm bít chữ nhỏ (`e`, `a`, `8`).
- **Chế độ `In sát mép 4 cạnh tối đa` & Ô chỉnh `Cách mép giấy (mm)` (`PageFitMode.StretchFillEdgeToEdge`)**:
  - Khử nhiễu điểm bụi biên khi quét hộp nội dung thực (`DetectContentBoundingBoxMm`, đệm `0.15 mm`).
  - Khắc phục hiện tượng còn dư `~2 cm` lề trái/phải khi in tài liệu Word/PDF do khóa cứng tỷ lệ khung: chế độ **In sát mép 4 cạnh tối đa** tự động mở rộng nội dung đã cắt lề trắng chạm sát cả 4 mép vùng in (`~3 mm` trên khổ thường hoặc `0 mm` khổ không viền, đồng thời tự neo sát mép trên đối với trang chỉ có nửa nội dung), đi kèm ô nhập **`Cách mép giấy (mm)`** tùy ý.

## [1.1.7] — 2026-12-09

### Khắc phục Triệt để Lỗi In Mờ trên Máy in Kim (`EPSON LQ-310`) & Lỗi Lề Lớn / Không Sát Viền trên Máy in Phun (`EPSON L1210 / L3250`)
- **Chống in mờ trên Máy in Kim 24-pin (`PdfDocumentService` & `Win32GdiPrintEngine`)**:
  - **Loại bỏ 100% hiện tượng dithering hạt xám thưa (Halftone Checkerboard)**: Khi kết xuất cho máy in kim (`EPSON LQ-310`, `ESC/P2`...), bật cờ `FPDF_RENDER_NO_SMOOTHTEXT | FPDF_RENDER_NO_SMOOTHPATH` kết hợp bộ lọc lượng tử hóa sắc nét `ApplyDotMatrixCrispInkEnhancement` chuyển toàn bộ nét chữ có dấu Tiếng Việt và đường kẻ bảng mảnh màu xám (`lum <= 212`) về **đen đặc tuyệt đối `#000000`**, buộc đầu kim gõ đủ mật độ ruy-băng thay vì rải hạt thưa.
  - **Tăng cường nét mảnh `1px -> 2px` ở `360 DPI` & Tự động khóa độ phân giải `360 × 180 DPI` (Letter Quality)**: Gia cố các nét dọc `1 pixel` (`0.07 mm`) lên `2 pixel` mà không làm bít lòng chữ nhỏ, đồng thời tự động nâng các cấu hình lưu cũ đang dính mức Nháp (`120×72` / `180×180`) lên chuẩn `360 × 180 DPI`.
  - Bổ sung tùy chọn **In đậm sắc nét (Chống mờ cho Máy in kim LQ-310 / Hóa đơn)** trên hộp thoại in Client (tự động bật sẵn khi chọn máy in kim và có thể bật cho mọi máy in hóa đơn/laser cần in đậm).
- **Loại bỏ Cộng dồn 2 Lần Lề & Bổ sung Chế độ In Sát Viền Tối Đa cho Máy in Phun (`PageLayoutCalculator` & `PrintDialogViewModel`)**:
  - **Mặc định mới `Chuẩn 1:1 theo khổ giấy — Không cộng dồn lề` (`PageFitMode.PhysicalSheetMatch`)**: Ánh xạ trực tiếp tọa độ trang PDF `(0, 0) – (210, 297 mm)` khớp `1:1 (100%)` vào gốc tờ giấy vật lý `(-PHYSICALOFFSETX, -PHYSICALOFFSETY)` giống hệt khi in trực tiếp từ Word/Excel/Acrobat, chấm dứt tình trạng thu nhỏ `94–97%` và cộng dồn lề phần cứng vào lề tài liệu trên `EPSON L1210 / L3250`.
  - **Chế độ mới `In sát viền tối đa — Tự cắt hết lề trắng 4 cạnh` (`PageFitMode.TightEdgeToEdge`)**: Tự động quét hộp bao nội dung thực (`DetectContentBoundingBoxMm`), cắt bỏ toàn bộ khoảng lề trắng thừa cả 4 phía (trên/dưới/trái/phải) do ứng dụng gốc chèn vào rồi mở rộng sát mép vùng in tối đa của đầu phun (`~2.9 mm` trên khổ thường hoặc **`0.0 mm` tràn viền** khi chọn khổ giấy *Borderless / Không viền*), hiển thị trực quan ngay trên khung Xem trước.
  - Nâng trần độ phân giải kết xuất GDI lên `720 DPI` giữ nguyên tỷ lệ khung hình chuẩn xác cho máy in phun Epson.

## [1.1.6] — 2026-12-09

### Cấu hình Thông minh Tự Ghi nhớ Tài liệu & Chuyển Mặc định Chất lượng/Màu sang Chế độ Bình thường
- **Cấu hình Thông minh theo Tài liệu (`SmartPrintMemoryService`)**:
  - Tự động ghi nhớ máy in đích, khổ giấy, hướng giấy, khay giấy, chất lượng DPI, chế độ màu, in 2 mặt và tùy chọn cắt khoảng trắng của từng tài liệu đã in (tối đa 300 mẫu gần nhất).
  - Nhận diện thông minh 3 tầng khi mở hộp thoại `Ctrl + P`: **(1)** Khớp mã băm nội dung `SHA-256`, **(2)** Khớp chính xác tên tệp, **(3)** Khớp theo mẫu chứng từ đánh số tự động (ví dụ in `Phieu_Giao_Hang_00125.xlsx` hôm trước -> hôm sau in `Phieu_Giao_Hang_00126.xlsx` tự chọn sẵn ngay máy `EPSON LQ-310` và khổ `210 × 148.5 mm`), đồng thời chống khớp nhầm với tên chung (`Document1`, `Untitled`).
  - Hỗ trợ bật/tắt hoặc xóa lịch sử bộ nhớ thông minh trong tab *Cài đặt & Máy in ảo* của Client.
- **Đổi mặc định Chất lượng in & Chế độ màu từ *Tiết kiệm* sang *Bình thường (Tiêu chuẩn)* (`Win32GdiPrintEngine` & `PrintDialogViewModel`)**:
  - Sắp xếp và chọn mặc định độ phân giải **Bình thường (`300–600 DPI`)** lên đầu danh sách (ví dụ `600×600 DPI` trên Laser, `360×360 DPI` trên in phun Epson, `360×180 DPI` trên LQ-310); các mức *Tiết kiệm / Nháp (`< 300 DPI`)* được chuyển xuống cuối để người dùng chỉ chọn khi thật sự cần.
  - Trên máy in hỗ trợ in màu, mặc định chọn sẵn **Màu tiêu chuẩn (Bình thường)** thay vì *Đen trắng tiết kiệm*, đồng thời mở trần kết xuất gốc lên `600 DPI` sắc nét.

## [1.1.5] — 2026-12-05

### Hỗ trợ Chuẩn Khổ giấy Tùy chỉnh Hóa đơn `1/2 A4` (`210 × 148.5 mm`) cho Máy in Kim `EPSON LQ-310`
- **Giữ nguyên tỷ lệ gốc của khổ giấy rộng theo chiều nạp (`PageLayoutCalculator.cs`)**:
  - Sửa lỗi tự ý hoán đổi `Width`/`Height` theo `minDim`/`maxDim` đối với các khổ giấy đục lỗ liên tục có `Width > Height` ngay ở chế độ nạp dọc (`DMORIENT_PORTRAIT`, ví dụ `210 × 148.5 mm` trên `EPSON LQ-310`), chấm dứt hiện tượng tự xoay ngang 90° lệch khổ.
  - Chống âm tọa độ lề trên (`destTop >= marginTop`) để không bao giờ bị cắt mất tiêu đề đầu phiếu.
- **Tự động cắt phần giấy trắng nửa dưới trang A4 (`PdfDocumentService.cs`)**:
  - Khi in từ phần mềm kế toán / Excel / trình duyệt qua *Microsoft Print To PDF* (mặc định xuất trang A4 `210 × 297 mm` có nội dung phiếu nằm ở nửa trên và nửa dưới trắng), hệ thống tự động nhận diện vùng trắng cuối trang và cắt chuẩn về `210 × 148.5 mm`, giữ nguyên 100% kích thước chữ mà không bị thu nhỏ 50%.
- **Khóa chính xác `dmFormName` & Độ phân giải gốc `360 × 180 DPI` trên `DEVMODEW` (`Win32GdiPrintEngine.cs`)**:
  - Ghi đầy đủ tên Form Windows Spooler (`dmFormName`) + `dmPaperSize` + kiểm chứng kích thước GDI thực tế (`DM_PAPERWIDTH | DM_PAPERLENGTH` dự phòng) để `EPSON LQ-310` dừng giấy đúng vạch xé `148.5 mm` thay vì kéo hết khổ A4 `297 mm`.
  - Mở trần kết xuất gốc lên `360 DPI` khớp 1:1 với đầu kim `360 × 180 DPI` / `180 × 180 DPI` và hiển thị xem trước chuẩn WYSIWYG trên Client.

## [1.1.4] — 2026-12-05

### Bổ sung Tính năng Clear Hàng chờ In Cô lập theo từng Client & Chọn lọc trên Server
- **Phía Máy trạm (`Client.Service`, `Client.Desktop`, `Client.Tray`)**:
  - Bổ sung nút **Clear hàng chờ của tôi** trong tab *Hàng đợi của tôi* và mục **Clear hàng chờ in của tôi...** trên menu chuột phải khay hệ thống.
  - Khi bấm Clear, Client tự động xóa các lệnh chờ cục bộ và gửi yêu cầu bảo mật lên Server để hủy toàn bộ các lệnh đang chờ, tạm dừng, lỗi hoặc đang treo trên Windows Spooler thuộc về **riêng máy Client đó** (hiển thị đồng bộ thời gian thực).
- **Phía Máy chủ (`Server.Service`, `Server.Desktop`, `Server.PrintEngine`)**:
  - Bổ sung endpoint `POST /api/v1/jobs/clear-queue` có kiểm tra cô lập nghiêm ngặt theo định danh Token: **Client A chỉ có thể hủy lệnh của Client A**, mọi yêu cầu chạm sang Client B đều bị chặn `403 Forbidden`.
  - Hỗ trợ hủy triệt để cả tiến trình lệnh in dưới Windows Print Spooler (`JOB_CONTROL_CANCEL` + `JOB_CONTROL_DELETE`) của đúng các lệnh bị hủy mà không ảnh hưởng lệnh đang in của máy khác.
  - Trên giao diện Quản trị Server (tab *Tổng quan*, *Hàng đợi in* và *Máy khách Client*), Quản trị viên có thể tùy chọn **Clear hàng chờ của riêng 1 máy Client cụ thể** hoặc **Tất cả máy Client (Clear hết)**.

## [1.1.3] — 2026-12-04

### Bản vá Ký tự Rác Khổ giấy / Khay giấy từ Driver Máy in Epson/Brother (`DC_PAPERNAMES` & `DC_BINNAMES`)
- Khắc phục triệt để lỗi hiển thị ký tự lạ phía sau tên khổ giấy và khay giấy (ví dụ trên driver `EPSON L1210 / L3250`) do hàm Win32 `DeviceCapabilitiesW` trả về chuỗi kết thúc bằng `\0` nằm trong vùng đệm cố định `64` / `24` ký tự `WCHAR` chưa xóa bộ nhớ thừa:
  - Xóa sạch bộ nhớ đệm (`ZeroMemory`) trước khi gọi `DeviceCapabilitiesW` và cắt chuỗi chính xác tại ký tự kết thúc `\0` đầu tiên trong `Win32GdiPrintEngine.cs`.
  - Không lặp lại hậu tố `(210 × 297 mm)` nếu tên khổ giấy từ hãng đã chứa sẵn kích thước (`A4 210 x 297 mm`).
  - Bổ sung bộ lọc bảo vệ 2 lớp ngay trên `PrintDialogViewModel.cs` phía Client và tinh chỉnh thanh công cụ *Xem trước tài liệu* không bị tràn chữ ở độ phân giải nhỏ.

## [1.1.2] — 2026-12-04

### Tự động Mở Kết nối LAN/Wi-Fi trên Bộ cài Server & Đóng gói Tài liệu Hướng dẫn `README.txt`
- **Bộ cài đặt Server (`PhuocHaoServer.iss` & `mo-ket-noi-lan-server.ps1`)**:
  - Tự động chuyển các card mạng LAN/Wi-Fi nội bộ (`192.168.x.x`, `10.x.x.x`, `172.16-31.x.x`) từ chế độ mặc định `Public` sang `Private` ngay trong quá trình cài đặt/nâng cấp.
  - Tự động mở quy tắc Windows Firewall cho cổng `TCP 5443`, `UDP 5444` và `PhuocHao.PrintServer.Service.exe` trên toàn bộ Profile mạng giới hạn an toàn cho dải IP nội bộ LAN.
  - Đóng gói sẵn công cụ `Tools\mo-ket-noi-lan-server.bat` và tệp `README.txt` vào thư mục cài đặt kèm lối tắt trong Start Menu.
- **Tài liệu `README.txt` & Tối ưu Nhật ký Dịch vụ**:
  - Bổ sung tệp `README.txt` hướng dẫn đầy đủ quy trình cài đặt, ghép nối, tự phục hồi IP động DHCP, cập nhật phiên bản mới và cách chuyển mạng tin cậy trong **ESET Tường lửa** / Antivirus bên thứ ba.
  - Giảm mức ghi log truy vấn SQL định kỳ của `Microsoft.EntityFrameworkCore` xuống `Warning` giúp tệp log máy chủ luôn gọn nhẹ.

## [1.1.1] — 2026-12-04

### Bản vá Lỗi Binding XAML `<Run>` trên Giao diện Quản trị Server (`Server.Desktop`)
- Khắc phục triệt để lỗi WPF `TwoWay binding cannot work on read-only property 'CurrentVersionDisplay'` (do phần tử `<Run Text="{Binding ...}"/>` của WPF mặc định dùng `TwoWay`) bằng cách thiết lập `Mode=OneWay` tường minh cho toàn bộ 15 thẻ `<Run>` trong `MainWindow.xaml`.
- Tăng cường độ an toàn khởi tạo cửa sổ `EnsureMainWindowCreated()` trong `Server.Desktop/App.xaml.cs` để biểu tượng khay hệ thống luôn mở lại được cửa sổ Quản trị trong mọi tình huống.

## [1.1.0] — 2026-12-04

### Cơ chế Tự động Kiểm tra & Cập nhật Phiên bản Mới, Thẻ Thông tin Kết nối, Hỗ trợ QR Zalo & Tự phục hồi IP Động 3 Lớp
- **Cơ chế Tự động Kiểm tra & Cập nhật (`AppUpdateService` & `release-manifest.json`)**:
  - Mỗi lần build phát hành qua `scripts/build-installers.ps1` hoặc `scripts/publish-release.ps1`, hệ thống tự động đồng bộ số phiên bản (`Directory.Build.props`, `BrandConstants`, Inno Setup `.iss`), xuất bộ cài mới và sinh `release-manifest.json` kèm mã băm toàn vẹn `SHA-256`.
  - Cả **Server** và **Client** tự động kiểm tra phiên bản mới định kỳ (qua Máy chủ LAN nội bộ `/api/v1/updates/manifest`, GitHub Releases API và `release-manifest.json`), hiển thị thanh thông báo nâng cấp nổi bật kèm thông báo dưới khay hệ thống và hỗ trợ **Tải & Cập nhật ngay** chỉ với 1 cú nhấp chuột (`/CLOSEAPPLICATIONS` giữ nguyên 100% cấu hình ghép nối và cơ sở dữ liệu).
- **Thông tin Tác giả & Hỗ trợ Kỹ thuật Zalo (`SupportZaloCardControl`)**:
  - Bổ sung thông tin tác giả **Đỗ Hồng Minh**, số điện thoại/Zalo hỗ trợ **0965 924 444**, nút mở trực tiếp cuộc trò chuyện Zalo (`https://zalo.me/0965924444`) và **mã QR Zalo** tạo động sắc nét ngay trên giao diện Server và Client.
- **Nâng cấp Thẻ "Thông tin kết nối" trên Máy chủ**:
  - Đổi thẻ *"Mã ghép nối nhân viên (PIN)"* thành **"Thông tin kết nối"**, hiển thị đầy đủ **Địa chỉ IPv4 LAN**, **Hostname máy chủ**, nút sao chép nhanh địa chỉ kết nối, mã PIN 6 số, hướng dẫn cập nhật Client và làm sạch định dạng địa chỉ IP Client (loại bỏ tiền tố IPv6-mapped `::ffff:`).
- **Tự động Kết nối Lại 3 Lớp khi Đổi IP Động DHCP (Zero-Reconfiguration)**:
  - Lưu thêm `PairedServerHostName` khi ghép nối lần đầu và tự động dò tìm 3 lớp khi Server đổi IP động: **(1)** Phân giải Hostname/mDNS/NetBIOS, **(2)** Dò tìm UDP Broadcast `5444`, **(3)** Quét nhanh song song dải `/24` cổng TCP `5443` — kết hợp đối chiếu nghiêm ngặt `ServerId` + vân tay chứng chỉ số `TLS SHA-256` đã ghim.

## [1.0.5] — 2026-12-04

### Tự Khởi động cùng Windows & Thu gọn Xuống Khay Hệ thống khi Bấm `[X]` (Server & Client)
- **Phước Hào Print Server (`Server.Desktop`)**:
  - Bổ sung biểu tượng khay hệ thống (`NotifyIcon`) kèm menu chuột phải đầy đủ các mục quản trị nhanh.
  - Khi bấm nút đóng `[X]`, cửa sổ quản trị tự động ẩn gọn xuống khay hệ thống thay vì thoát (có thể bật/tắt tùy chọn trong tab *Cấu hình hệ thống*, hoặc chọn *Thoát hoàn toàn giao diện Quản trị* từ menu chuột phải khay hệ thống).
  - Bổ sung tính năng tự động khởi động thu gọn dưới khay hệ thống khi đăng nhập Windows (`--autostart`) và cơ chế Single-Instance tự động bật lại cửa sổ đang ẩn khi nhấp đúp shortcut trên màn hình Desktop.
- **Phước Hào Print Client (`Client.Tray` & `Client.Desktop`)**:
  - Đồng bộ cơ chế bấm nút `[X]` trên cửa sổ *Quản lý Phước Hào Print Client* tự động ẩn xuống khay hệ thống thay vì đóng/thoát.
  - Tự khởi động ngầm dưới khay hệ thống cùng Windows (`--autostart`) và tự động gọi cửa sổ lên tiền cảnh khi người dùng bấm lại biểu tượng ứng dụng trên Desktop/Start Menu.

## [1.0.4] — 2026-12-04

### Sửa lỗi Quyền ghi Thư mục `ProgramData\...\Client` khi Ghép nối từ Giao diện Người dùng
- Cấp quyền đọc/ghi (`Modify`) cho nhóm `Authenticated Users` (`*S-1-5-11`) trên thư mục `C:\ProgramData\PhuocHaoSmartPrint\Client` và chuyển sang `DataProtectionScope.LocalMachine` cho `client-bearer.token`, giúp giao diện `Client.Tray`/`Client.Desktop` lưu khóa ghép nối và chia sẻ cơ sở dữ liệu `client.db` mượt mà với dịch vụ nền `PhuocHaoPrintClientSvc` (`LocalSystem`).
- Bổ sung bộ bắt lỗi an toàn `try/catch` và `DispatcherUnhandledException` trên toàn bộ cửa sổ Client, đồng thời gửi thông báo IPC `PairingUpdated` để dịch vụ nền nạp ngay thông tin ghép nối mới.

## [1.0.3] — 2026-12-04

### Sửa lỗi Dò tìm UDP LAN liên máy tính (Winsock `SIO_UDP_CONNRESET`)
- Vô hiệu hóa cờ `SIO_UDP_CONNRESET` trên socket `UdpClient` của `UdpDiscoveryLocator` và tiếp tục lắng nghe phản hồi mạng LAN ngay cả khi cổng `127.0.0.1:5444` cục bộ trên máy Client không có Server, giúp nút **Quét tự động Máy chủ qua LAN (UDP)** luôn nhận đủ phản hồi từ các máy khác trong mạng.

## [1.0.2] — 2026-12-04

### Sửa lỗi Tự làm mới Vòng lặp & Giữ nguyên Vị trí Cuộn Bảng (Scroll Stabilization)
- Ngắt vòng lặp phản hồi giữa sự kiện SignalR `PrintersUpdated` và `LoadDiagnosticsAsync` (`RunDiagnosticsAndAutoHealAsync` chỉ phát sự kiện `PrintersUpdated` khi trạng thái phần cứng/hàng đợi thực sự thay đổi).
- Thay thế thao tác `ObservableCollection.Clear()` bằng thuật toán đồng bộ tại chỗ `SyncCollectionByKey` cho danh sách Máy in, Máy khách và Hàng đợi in — giữ cố định 100% thanh cuộn và dòng đang chọn khi có dữ liệu thời gian thực gửi về.

## [1.0.1] — 2026-12-04

### Bản vá Kết nối Dịch vụ Windows Service & Tinh chỉnh Giao diện
- **Sửa lỗi kết nối giữa `Server.Desktop` và dịch vụ nền `PhuocHaoPrintServerSvc` (`LocalSystem`)**:
  - Bổ sung cơ chế trao đổi khóa quản trị cục bộ sử dụng `DataProtectionScope.LocalMachine` (`AdminBridge/admin-local.machine.token`) và tự động xác minh vân tay chứng chỉ TLS từ Kestrel `127.0.0.1:5443`, giúp giao diện quản trị chạy ở phiên người dùng kết nối tức thời với dịch vụ nền chạy dưới quyền `NT AUTHORITY\SYSTEM`.
- **Nâng cấp bộ cài đặt Inno Setup (`PrepareToInstall`)**:
  - Tự động dừng tiến trình giao diện và dịch vụ cũ trước khi ghi đè tệp khi cài đặt nâng cấp tại chỗ (In-place Upgrade).
- **Tinh chỉnh Giao diện Quản trị & Client**:
  - Hiển thị chuẩn bộ icon vector `Segoe Fluent Icons / Segoe MDL2 Assets` trên thanh điều hướng bên trái và các nút chức năng.
  - Cố định bố cục `DockPanel` (`LastChildFill="False"`) cho toàn bộ thanh tiêu đề bảng và loại bỏ các địa chỉ IP tự động APIPA `169.254.x.x`.

## [1.0.0] — 2026-12-04

### Phát hành chính thức lần đầu (Initial Enterprise Release)
- **Máy in ảo Windows (`Client.VirtualPrinter`)**:
  - Triển khai kiến trúc `IPrintCaptureProvider` với `TcpPdfVirtualPrinterProvider` (sử dụng driver hộp sẵn Microsoft Print To PDF v4 + cổng RAW loopback `127.0.0.1:19100` + `SpoolerJobMetadataWatcher`) và `IppLoopbackCaptureProvider` dự phòng chuẩn IPP (`127.0.0.1:16631`).
  - Hỗ trợ in trực tiếp bằng `Ctrl + P` từ mọi phần mềm Windows (Word, Excel, PowerPoint, Chrome, Edge, PDF Reader, Notepad) mà không xuất hiện hộp thoại Save As thủ công.
- **Bộ máy in vật lý phía Máy chủ (`Server.PrintEngine`)**:
  - Giao tiếp thuần Win32 Native (`winspool.drv` & `gdi32.dll`) + PDFium kết xuất ảnh in độ nét cao, hoạt động ổn định trong Windows Service (Session 0) mà không phụ thuộc `System.Printing`, `System.Drawing.Printing` hay Microsoft Office.
  - Tự động phát hiện thông số phần cứng thực tế (khổ giấy, khay giấy, độ phân giải, in màu, in hai mặt tự động) và chặn 100% vòng lặp in vào máy in ảo.
  - Đảm bảo quy tắc Single-Layer đối với tỷ lệ thu phóng, số bản in và phạm vi trang.
- **Dịch vụ Lõi & Độ tin cậy (`Server.Service` & `Client.Service`)**:
  - Cung cấp REST API v1 qua HTTPS có ghim vân tay chứng chỉ TLS SHA-256 (Certificate Pinning), tài liệu OpenAPI `/openapi/v1.json` và kênh thời gian thực SignalR `/hubs/print`.
  - Ghép nối bảo mật bằng mã PIN 6 số, cấp Bearer Token riêng cho từng Client lưu bằng Windows DPAPI.
  - Tự động dò tìm Server trong mạng LAN qua UDP Discovery (`5444`) và tự động kết nối lại khi Server đổi IP.
  - Hàng đợi bền vững SQLite chế độ WAL, chống in trùng Idempotent theo `JobId + SHA-256`, xử lý an toàn trạng thái `Unknown` sau mất điện/khởi động lại, hỗ trợ hàng đợi Offline phía Client và Auto-Healing có kiểm toán.
- **Giao diện Quản trị & Nhân viên (`Server.Desktop`, `Client.Desktop`, `Client.Tray`, `Shared.UI`)**:
  - Thiết kế theo phong cách Windows 11 Fluent Design với bảng màu thương hiệu Công ty TNHH SX-TM Phước Hào (`#20409A`, `#818285`) và nhúng nguyên bản logo gốc.
  - Hỗ trợ màn hình từ `1366 × 768` đến `4K` với tỷ lệ DPI `100%`–`200%` (`PerMonitorV2`).
- **Đóng gói Triển khai (`installers/`)**:
  - Phát hành hai bộ cài đặt độc lập tích hợp sẵn runtime (`Self-Contained win-x64`): `PhuocHao-PrintServer-Setup.exe` và `PhuocHao-PrintClient-Setup.exe`.
