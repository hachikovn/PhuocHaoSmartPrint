# HƯỚNG DẪN TRIỂN KHAI DÀNH CHO QUẢN TRỊ VIÊN — PHƯỚC HÀO SMART PRINT

> Tài liệu này hướng dẫn cài đặt, cấu hình, nâng cấp và gỡ cài đặt hệ thống **Phước Hào Smart Print** trong mạng nội bộ LAN của Công ty TNHH SX-TM Phước Hào. Không yêu cầu cài đặt Visual Studio, .NET SDK hay kết nối Internet trên các máy tính văn phòng.

---

## 1. Yêu cầu hệ thống

| Thành phần | Máy chủ In (Print Server) | Máy tính Nhân viên (Print Client) |
|---|---|---|
| **Hệ điều hành** | Windows 10 (1809+) hoặc Windows 11 (x64) / Windows Server 2019+ | Windows 10 (1809+) hoặc Windows 11 (x64) |
| **RAM / Ổ cứng trống** | Tối thiểu 4 GB RAM, trống ít nhất 2 GB ổ cứng C: | Tối thiểu 4 GB RAM, trống ít nhất 500 MB ổ cứng |
| **Kết nối mạng** | Cùng mạng nội bộ LAN với máy tính nhân viên (không cần Internet) | Cùng mạng LAN (Wi-Fi hoặc dây mạng nội bộ) |
| **Driver máy in vật lý** | **Cần cài đặt** driver chính hãng của máy in cắm USB trên máy này | **KHÔNG CẦN CÀI** bất kỳ driver máy in vật lý nào |

> [!TIP]
> Bạn có thể tắt chức năng **Windows Printer Sharing** cũ trên máy chủ để tránh xung đột SMB/RPC — Phước Hào Smart Print hoạt động hoàn toàn độc lập qua cổng HTTPS nội bộ `5443` và UDP `5444`.

---

## 2. Cài đặt trên Máy chủ In (Máy cắm cáp USB với máy in)

1. Đảm bảo máy in vật lý đã cắm cáp USB vào máy chủ, bật nguồn và in thử được từ Windows trên chính máy chủ đó.
2. Nhấp đúp chạy tệp bộ cài **`PhuocHao-PrintServer-Setup.exe`** và nhấn **Yes** khi Windows hỏi quyền Quản trị viên (UAC).
3. Nhấn **Next -> Install -> Finish**. Bộ cài sẽ tự động thực hiện toàn bộ:
   - Sao chép phần mềm tự chứa (Self-Contained, không cần tải thêm runtime).
   - Đăng ký và khởi chạy dịch vụ nền Windows Service **`PhuocHaoPrintServerSvc`** (tự chạy ngay cả khi khởi động lại máy mà chưa đăng nhập Windows).
   - Mở quy tắc Windows Firewall an toàn chỉ trong mạng nội bộ (`Private, Domain`) cho cổng TCP `5443` (HTTPS API) và UDP `5444` (LAN Discovery).
   - Mở cửa sổ quản trị **Phước Hào Print Server** trên màn hình.
4. Trên giao diện **Phước Hào Print Server**:
   - Vào mục **Quản lý máy in**: kiểm tra các máy in USB đã có dấu tích **Chia sẻ**, đặt tên gợi nhớ (ví dụ: `Canon LBP 2900 – Kế toán`, `Brother HL-L2360D – Văn phòng`) và nhấn **Lưu cấu hình máy in**.
   - Quay lại mục **Tổng quan hệ thống**: ghi lại **Mã ghép nối nhân viên (PIN 6 chữ số)** để nhập trên các máy nhân viên.

---

## 3. Cài đặt trên Máy tính Nhân viên (Client)

1. Sao chép tệp **`PhuocHao-PrintClient-Setup.exe`** sang máy tính nhân viên và nhấp đúp chạy cài đặt.
2. Nhấn **Next -> Install -> Finish**. Bộ cài sẽ tự động:
   - Tạo máy in ảo **`Phước Hào Smart Print`** trong danh sách máy in của Windows.
   - Đăng ký dịch vụ nền **`PhuocHaoPrintClientSvc`** và cấu hình biểu tượng khay hệ thống tự khởi động cùng Windows.
   - Tự động mở cửa sổ **Ghép nối với Máy chủ**.
3. Trong cửa sổ **Chọn Server & Ghép nối**:
   - Nhấn nút **Quét tự động Máy chủ qua LAN (UDP)** -> chọn máy chủ vừa tìm thấy (hoặc nhập trực tiếp địa chỉ IP máy chủ nếu mạng công ty chia VLAN chặn broadcast).
   - Nhập **Mã PIN 6 số** hiển thị trên màn hình Server -> nhấn **Ghép nối & Ghim chứng chỉ TLS**.
   - Biểu tượng dưới khay hệ thống góc phải dưới màn hình chuyển sang **màu xanh lá** là hoàn tất!

---

## 4. Nâng cấp phiên bản & Gỡ cài đặt an toàn

- **Nâng cấp (Upgrade)**: Chạy trực tiếp bản cài đặt mới đè lên máy đã cài. Bộ cài tự động dừng dịch vụ cũ, cập nhật tệp thực thi và **giữ nguyên toàn bộ cơ sở dữ liệu cấu hình, chứng chỉ ghép nối và hàng đợi chưa in** trong `C:\ProgramData\PhuocHaoSmartPrint`.
- **Gỡ cài đặt (Uninstall)**: Mở *Settings -> Installed apps* của Windows, chọn *Phước Hào Smart Print* -> *Uninstall*. Bộ gỡ cài đặt chỉ xóa đúng dịch vụ của phần mềm và máy in ảo `Phước Hào Smart Print` (cùng cổng `PH_SMARTPRINT_19100`), **cam kết không xóa hay làm ảnh hưởng bất kỳ máy in và driver nào khác của Windows**.

---

## 5. Lưu ý về Ký số (Code Signing) khi triển khai số lượng lớn

- Cơ chế máy in ảo của hệ thống sử dụng 100% thành phần đã được Microsoft ký số sẵn trong Windows (`prnms009.cat` & `tcpmon.dll`), nên **không bao giờ yêu cầu tắt Secure Boot hay bật Test Signing**.
- Đối với hai tệp bộ cài `.exe`, để không xuất hiện hộp thoại cảnh báo xanh *Windows SmartScreen* khi tải qua mạng nội bộ, doanh nghiệp có thể ký số thêm cho `PhuocHao-PrintServer-Setup.exe` và `PhuocHao-PrintClient-Setup.exe` bằng chứng chỉ OV/EV Code Signing của công ty thông qua `signtool.exe`.
