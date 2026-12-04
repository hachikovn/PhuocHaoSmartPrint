# PHƯỚC HÀO SMART PRINT
## Hệ thống Quản lý và Chia sẻ Máy in Thông minh qua Mạng LAN

> **Đơn vị sở hữu:** Công ty TNHH SX-TM Phước Hào  
> **Tác giả phát triển:** Đỗ Hồng Minh  
> **Hỗ trợ kỹ thuật (SĐT / Zalo):** [0965 924 444](https://zalo.me/0965924444)  
> **Phiên bản hiện tại:** `1.1.2` (Production-Ready)  
> **Nền tảng:** Windows 10 & Windows 11 (x64) — `.NET 10 LTS`

---

## 1. Giới thiệu Dự án

**Phước Hào Smart Print** là giải pháp quản trị và chia sẻ máy in doanh nghiệp hoạt động độc lập trong mạng nội bộ LAN, được thiết kế chuyên biệt để **thay thế hoàn toàn cơ chế Windows Printer Sharing (SMB/RPC)** vốn thường xuyên phát sinh lỗi mất kết nối (`0x0000011b`, `0x00000709`), lỗi xác thực sau Windows Update, mất dấu khi modem/router cấp lại IP động (DHCP) và bắt buộc cài driver thủ công trên hàng chục máy tính nhân viên.

### Điểm nổi bật cốt lõi
- **Trải nghiệm người dùng tự nhiên 100% (`Ctrl + P`)**: Nhân viên nhấn `Ctrl + P` từ Word, Excel, PowerPoint, Chrome, Edge, Adobe/Foxit Reader hoặc bất kỳ ứng dụng Windows nào, chọn máy in **`Phước Hào Smart Print`** → cửa sổ chọn máy in đích và xem trước tài liệu tự động bật lên mà **không cần lưu hay upload file PDF thủ công**.
- **Không cần cài Driver máy in vật lý trên máy nhân viên**: Chỉ cần cài driver trên duy nhất máy chủ cắm cáp USB/LAN với máy in.
- **Tự động thích ứng 100% với IP động (DHCP) — Ghép nối 1 lần dùng mãi mãi**:
  - **Khi Máy khách (Client) đổi IP động**: Xác thực bằng `DeviceId` + `Bearer Token` mã hóa DPAPI; Server tự động cập nhật IP mới của Client ngay ở nhịp Heartbeat kế tiếp.
  - **Khi Máy chủ (Server) đổi IP động**: Client tự động dò tìm lại qua **3 lớp dự phòng** (1. Windows Hostname / mDNS / NetBIOS → 2. UDP Broadcast cổng `5444` → 3. Quét song song dải mạng `/24` cổng TCP `5443`), đồng thời đối chiếu nghiêm ngặt `ServerId` + vân tay chứng chỉ số `TLS SHA-256` đã ghim để tự cập nhật sang IP mới an toàn tuyệt đối.
- **Tự động Kiểm tra & Cập nhật Phiên bản Mới (`Auto-Update`)**: Mỗi khi phát hành bản mới, các máy Server và Client đang chạy tự động kiểm tra (qua Máy chủ LAN nội bộ hoặc GitHub Releases / `release-manifest.json`), hiển thị thông báo và cho phép nâng cấp tại chỗ chỉ với 1 cú nhấp chuột mà không mất cấu hình.
- **Tự khởi động cùng Windows & Chạy ngầm Khay hệ thống**: Cả Server và Client tự khởi động thu gọn dưới System Tray (`--autostart`); nhấn nút `[X]` tự ẩn gọn xuống khay hệ thống thay vì tắt tiến trình nhận lệnh in.
- **Bền vững & Chống in trùng**: Hàng đợi SQLite chế độ WAL, kiểm tra toàn vẹn `SHA-256`, truyền tải Idempotent theo `JobId`, hỗ trợ hàng đợi Offline khi mất mạng LAN và cơ chế khóa tự động in lại với trạng thái `Unknown` sau sự cố mất điện.

---

## 2. Cấu trúc Thư mục (Monorepo)

```text
PhuocHaoSmartPrint/
├── PhuocHaoSmartPrint.sln
├── Directory.Build.props
├── release-manifest.json          # Thông tin phiên bản mới nhất & mã băm SHA-256 cho Auto-Update
├── src/
│   ├── Shared.Contracts/          # DTO REST API v1, SignalR, Named Pipe IPC, ReleaseManifestDto
│   ├── Shared.Core/               # PDFium Engine, Auto-Update, QR Zalo, DPAPI, TLS Cert, CSV/XLSX
│   ├── Shared.Networking/         # UDP + TCP /24 LAN Discovery, Pinned HTTPS Client, Named Pipes
│   ├── Shared.UI/                 # Giao diện Windows 11 Fluent, Logo Phước Hào & Thẻ Hỗ trợ QR Zalo
│   ├── Server.PrintEngine/        # Win32 Native Print Engine (winspool.drv + gdi32.dll + PDFium)
│   ├── Server.Service/            # Windows Service + ASP.NET Core HTTPS API v1 + SignalR + SQLite
│   ├── Server.Desktop/            # Ứng dụng quản trị Print Server (Thông tin kết nối, Hàng đợi, Báo cáo)
│   ├── Client.VirtualPrinter/     # IPrintCaptureProvider (TCP 19100 + IPP 16631 + Spooler API)
│   ├── Client.Service/            # Dịch vụ nền Client, Hàng đợi Offline, Tự phục hồi IP động 3 lớp
│   ├── Client.Desktop/            # Hộp thoại In tài liệu + PDFium Preview + Cài đặt/Cập nhật/Hỗ trợ
│   └── Client.Tray/               # Ứng dụng khay hệ thống + Kiểm tra cập nhật định kỳ + Toast
├── assets/
│   ├── branding/                  # Logo gốc chính thức Công ty Phước Hào
│   └── icons/                     # Icon ứng dụng và khay hệ thống đa độ phân giải
├── installers/
│   ├── server/                    # Kịch bản Inno Setup PhuocHaoServer.iss
│   └── client/                    # Kịch bản Inno Setup PhuocHaoClient.iss
├── tests/
│   ├── unit/                      # Kiểm thử đơn vị (Layout, PageRange, Crypto, Security, Export)
│   ├── integration/               # Kiểm thử tích hợp REST API, Pairing, RBAC, Offline, Crash Recovery
│   └── e2e/                       # Kiểm thử thực tế End-to-End từ Máy in ảo Windows sang Print Engine
└── scripts/
    ├── build-all.ps1              # Biên dịch toàn bộ Solution (Release x64)
    ├── run-tests.ps1              # Chạy toàn bộ Unit, Integration & E2E Tests
    ├── build-installers.ps1       # Đồng bộ Version, đóng gói 2 bộ cài Setup.exe & sinh release-manifest.json
    ├── publish-release.ps1        # Tự động tăng Version (+1), build bộ cài, commit, tag & push lên GitHub
    └── register-virtual-printer.ps1
```

---

## 3. Cài đặt, Xây dựng & Phát hành Bản cập nhật Mới

### A. Dành cho Quản trị IT / Nhân viên (Cài đặt từ GitHub Releases)
1. Tải gói cài đặt mới nhất tại trang **[GitHub Releases](https://github.com/hachikovn/PhuocHaoSmartPrint/releases/latest)**.
2. **Trên máy chủ cắm máy in**: Chạy `PhuocHao-PrintServer-Setup.exe` (bộ cài tự động chuyển mạng LAN/Wi-Fi nội bộ sang chế độ `Private` và mở tường lửa Windows cho cổng `TCP 5443` & `UDP 5444`), sau đó mở mục **Thông tin kết nối** để xem **IP / Hostname Máy chủ** và **Mã PIN 6 số**.
3. **Lưu ý nếu máy chủ có cài ESET Tường lửa / Antivirus bên thứ ba**: Mở **ESET** → **Thiết lập (`Setup`)** → **Bảo vệ mạng (`Network protection`)** → **Kết nối mạng đã biết (`Known networks`)** → đổi mạng Wi-Fi/LAN đang dùng từ *Mạng công cộng (`Public`)* sang **`Mạng gia đình hoặc văn phòng` (`Home or office network`)** (chi tiết xem thêm trong [README.txt](README.txt)).
4. **Trên máy tính nhân viên**: Chạy `PhuocHao-PrintClient-Setup.exe`, bấm **Quét tự động Máy chủ qua LAN** (hoặc nhập IP Máy chủ) và nhập **Mã PIN 6 số** ở lần đầu tiên.

### B. Quy trình Build & Phát hành Bản cập nhật Tự động (Dành cho Tác giả)
Mỗi khi chỉnh sửa tính năng và muốn phát hành bản mới để các máy đang dùng nhận thông báo cập nhật:

```powershell
# Cách 1 (Khuyên dùng): Tự động tăng số phiên bản (+1 patch, ví dụ 1.1.0 -> 1.1.1),
# biên dịch 2 bộ cài Setup.exe, sinh release-manifest.json (SHA-256), commit, gắn tag và push lên GitHub:
powershell -ExecutionPolicy Bypass -File scripts/publish-release.ps1 -ReleaseNotesVi "Mô tả nội dung cập nhật mới"

# Cách 2: Chỉ định rõ phiên bản cụ thể (ví dụ 1.2.0):
powershell -ExecutionPolicy Bypass -File scripts/publish-release.ps1 -Version "1.2.0" -ReleaseNotesVi "Bổ sung tính năng mới"

# Cách 3: Chỉ build cục bộ ở phiên bản hiện tại và chạy bộ kiểm thử:
powershell -ExecutionPolicy Bypass -File scripts/run-tests.ps1
powershell -ExecutionPolicy Bypass -File scripts/build-installers.ps1
```

---

## 4. Bộ Tài liệu Dự án & Liên hệ Hỗ trợ
- [README.txt](README.txt): Hướng dẫn nhanh cài đặt, ghép nối, cập nhật và mở tường lửa LAN / ESET (đóng gói sẵn trong bộ cài).
- [ARCHITECTURE.md](ARCHITECTURE.md): Kiến trúc chi tiết, sơ đồ luồng dữ liệu và bảo mật.
- [COMPATIBILITY_MATRIX.md](COMPATIBILITY_MATRIX.md): Ma trận tương thích Windows 10/11, Virtual Printer và các dòng driver máy in.
- [DEPLOYMENT_GUIDE.md](DEPLOYMENT_GUIDE.md): Hướng dẫn triển khai, nâng cấp và gỡ cài đặt cho IT.
- [USER_GUIDE_VI.md](USER_GUIDE_VI.md): Hướng dẫn sử dụng tiếng Việt cho nhân viên.
- [TEST_REPORT.md](TEST_REPORT.md) & [AUDIT_REPORT.md](AUDIT_REPORT.md): Báo cáo kiểm thử và đánh giá an toàn thông tin.
- [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md): Danh mục thư viện bên thứ ba và giấy phép thương mại.
- [CHANGELOG.md](CHANGELOG.md): Lịch sử phiên bản.

**Liên hệ Hỗ trợ Kỹ thuật:**
- **Tác giả:** Đỗ Hồng Minh
- **Điện thoại / Zalo:** [0965 924 444](https://zalo.me/0965924444)
