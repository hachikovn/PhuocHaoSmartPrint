================================================================================
PHƯỚC HÀO SMART PRINT — HƯỚNG DẪN CÀI ĐẶT, GHÉP NỐI, CẬP NHẬT & TƯỜNG LỬA LAN
================================================================================
Đơn vị sở hữu : Công ty TNHH SX-TM Phước Hào
Tác giả       : Đỗ Hồng Minh
SĐT / Zalo    : 0965 924 444  (https://zalo.me/0965924444)
Kho phát hành : https://github.com/hachikovn/PhuocHaoSmartPrint/releases/latest
================================================================================

1. HƯỚNG DẪN CÀI ĐẶT & GHÉP NỐI LẦN ĐẦU
--------------------------------------------------------------------------------
A. Trên Máy chủ cắm máy in (Server):
   1) Cài đặt driver chính hãng của máy in vật lý (Canon, Brother, Epson, HP...)
      và in thử 1 trang trên máy chủ.
   2) Chạy bộ cài "PhuocHao-PrintServer-Setup.exe" với quyền Administrator.
      - Bộ cài tự động đăng ký dịch vụ nền, tự động chuyển mạng LAN/Wi-Fi nội bộ
        sang chế độ Private (Mạng văn phòng) và mở cổng TCP 5443 & UDP 5444 trên
        Windows Firewall cho dải IP mạng nội bộ.
   3) Mở giao diện "Phước Hào Print Server", xem tại thẻ "Thông tin kết nối":
      - Địa chỉ IP Máy chủ (ví dụ: 192.168.100.139:5443) hoặc Hostname cố định.
      - Mã PIN ghép nối 6 chữ số.

B. Trên Máy tính nhân viên (Client):
   1) Chạy bộ cài "PhuocHao-PrintClient-Setup.exe" (KHÔNG cần cài driver máy in).
      - Hệ thống tự tạo máy in ảo "Phước Hào Smart Print" và chạy biểu tượng dưới
        khay hệ thống (System Tray).
   2) Tại tab "Thông tin kết nối & Ghép nối":
      - Bấm "Quét tự động Máy chủ qua LAN (UDP + TCP)" rồi chọn máy chủ tìm thấy
        (hoặc nhập trực tiếp IP:5443 xem trên máy chủ).
      - Nhập Mã PIN 6 số -> bấm "Ghép nối & Ghim chứng chỉ TLS".
   3) Khi cần in từ Word, Excel, Chrome, PDF...:
      - Nhấn Ctrl + P -> chọn máy in "Phước Hào Smart Print" -> chọn máy in đích,
        số bản, khổ giấy trên cửa sổ xem trước -> bấm "In ngay".
      - Đối với máy in kim đục lỗ liên tục (ví dụ EPSON LQ-310 dùng khổ hóa đơn
        1/2 A4 = 210 x 148.5 mm):
        + Phần mềm TỰ ĐỘNG chọn mức Độ đậm nét in "Đậm rõ — Khuyên dùng cho Máy
          in kim LQ-310" (làm dày nét chữ & đường kẻ bảng cả chiều ngang lẫn dọc
          2-3 kim gõ liền nhau). Nếu băng mực đã nhạt, bạn có thể đổi lên mức
          "Siêu đậm — Cho ruy-băng nhạt / nét chữ mảnh" để in đậm tối đa.
        + Chọn đúng khổ giấy 210 x 148.5 mm, để chiều "Chuẩn (Dọc)" và tích
          "Tự cắt khoảng trắng cuối trang" để bỏ nửa trắng cuối trang A4 và dừng
          đúng vạch xé 148.5 mm.
      - Đối với máy in phun (ví dụ EPSON L1210, L3250...):
        + Chế độ mặc định "Chuẩn 1:1 theo khổ giấy — Không cộng dồn lề" giữ đúng
          100% tỷ lệ và lề gốc của Word/Excel/PDF.
        + Khi muốn in tài liệu/bảng biểu sát đều cả 4 mép giấy (không còn lề 2cm
          hai bên): chọn "In sát mép 4 cạnh tối đa — Tự cắt lề trắng & mở rộng
          sát 4 mép" và chỉnh ô "Cách mép giấy (mm)" (0 = sát hết cỡ ~3mm ở khay
          "Nạp giấy sau", hoặc 0mm tràn viền hoàn toàn nếu chọn khay giấy
          "Nạp g.p.sau-ko viền" trên EPSON L1210 / L3250).
        + Khi in ảnh/bản vẽ cần giữ nguyên tỷ lệ 1:1 tuyệt đối: chọn "In sát mép
          (Giữ nguyên tỷ lệ 1:1 — Cho ảnh / bản vẽ)".
      - Cấu hình thông minh (Smart Document Memory): Từ lần in thứ 2 trở đi của
        cùng tệp (hoặc cùng mẫu phiếu đánh số như Phieu_Giao_Hang_001, _002...),
        phần mềm TỰ ĐỘNG chọn sẵn đúng máy in, khổ giấy, khay giấy và cấu hình đã
        dùng trước đó! Chất lượng in & chế độ màu mặc định luôn đặt ở mức "Bình
        thường (Tiêu chuẩn)" — khi cần in tiết kiệm người dùng mới tự chọn.
   4) Xóa / Clear hàng chờ lệnh in đang treo:
      - Phía Client: Mở tab "Hàng đợi của tôi" -> bấm "Clear hàng chờ của tôi"
        (hoặc chuột phải biểu tượng dưới khay hệ thống -> "Clear hàng chờ in của tôi...").
        Server sẽ tự nhận tín hiệu và hủy toàn bộ lệnh đang chờ/treo của RIÊNG máy
        Client đó (tuyệt đối không ảnh hưởng tới lệnh in của các máy Client khác).
      - Phía Server: Tại mục "Hàng đợi in" hoặc "Tổng quan", Quản trị viên có thể
        chọn dọn hàng chờ của 1 máy Client cụ thể hoặc chọn "Tất cả máy Client (Clear hết)".


2. XỬ LÝ KHI MÁY CLIENT KHÔNG KẾT NỐI ĐƯỢC TỚI MÁY SERVER (TƯỜNG LỬA / ESET)
--------------------------------------------------------------------------------
Nếu hai máy ping thấy nhau cùng mạng LAN/Wi-Fi nhưng máy Client báo không quét
thấy hoặc không kết nối được tới cổng 5443 của máy Server, nguyên nhân phổ biến
nhất là Tường lửa hoặc Phần mềm diệt virus (ESET, Kaspersky, Bitdefender...) trên
MÁY CHỦ (Server) đang đặt mạng Wi-Fi ở chế độ "Mạng công cộng (Public)".

Cách khắc phục triệt để trên MÁY CHỦ (chỉ cần làm 1 lần duy nhất):

* BƯỚC 1 — Chạy công cụ mở mạng LAN tự động có sẵn:
  Vào Start Menu -> Phước Hào Smart Print -> bấm "Công cụ Mở kết nối LAN cho Server"
  (hoặc chạy file: C:\Program Files\Phuoc Hao Smart Print\Server\Tools\mo-ket-noi-lan-server.bat
  bằng quyền Admin).

* BƯỚC 2 — Nếu máy chủ có cài ESET Security (ESET Tường lửa):
  Mở phần mềm ESET trên máy chủ và thực hiện 3 thao tác:
  1) Vào mục: Thiết lập (Setup) -> Bảo vệ mạng (Network protection).
  2) Bấm vào: Kết nối mạng đã biết / Kết nối mạng (Known networks).
  3) Tìm tên mạng Wi-Fi / LAN đang dùng -> đổi Loại bảo vệ từ "Mạng công cộng
     (Public)" sang "Mạng gia đình hoặc văn phòng (Home or office network)"
     (hoặc chọn "Sử dụng cài đặt Windows") -> nhấn OK!

  (Trường hợp dùng phần mềm diệt virus hãng khác như Kaspersky / Bitdefender /
   Norton: đổi mạng Wi-Fi đang kết nối sang "Trusted / Local Network" hoặc cho
   phép ứng dụng PhuocHao.PrintServer.Service.exe nhận kết nối TCP 5443 & UDP 5444).

* BƯỚC 3 — Kiểm tra tính năng AP Isolation trên Modem/Router Wi-Fi (nếu có):
  Nếu 2 máy bắt Wi-Fi không ping thấy nhau, hãy tắt mục "AP Isolation / Client
  Isolation" trên trang cấu hình bộ phát Wi-Fi (hoặc tránh nối vào mạng Guest Wi-Fi).


3. CƠ CHẾ TỰ ĐỘNG KHI ĐỔI IP ĐỘNG (DHCP) — GHÉP NỐI 1 LẦN, DÙNG LÂU DÀI
--------------------------------------------------------------------------------
Sau khi ghép nối lần đầu thành công, bạn KHÔNG cần đặt IP tĩnh cho các máy:
- Khi Máy khách (Client) đổi IP động: Client xác thực với Server bằng DeviceId +
  Bearer Token bảo mật (DPAPI), Server tự động cập nhật IP mới của Client.
- Khi Máy chủ (Server) đổi IP động: Client tự động dò tìm lại qua 3 lớp dự phòng:
  (1) Phân giải theo Tên máy cố định (Windows Hostname / mDNS / NetBIOS),
  (2) Gói tin khám phá mạng nội bộ UDP Broadcast (cổng 5444),
  (3) Quét nhanh song song dải mạng /24 cổng TCP 5443.
  Sau đó Client tự kiểm tra khớp ServerId + vân tay chứng chỉ TLS SHA-256 đã ghim
  để tự động cập nhật sang IP mới an toàn 100%.


4. TỰ KHỞI ĐỘNG CÙNG WINDOWS, ẨN KHAY HỆ THỐNG & CẬP NHẬT PHIÊN BẢN MỚI
--------------------------------------------------------------------------------
- Tự khởi động ẩn hoàn toàn trên System Tray:
  + Khi khởi động cùng Windows hoặc sau khi cài bản cập nhật mới, cả Server và
    Client chỉ hiển thị biểu tượng nhỏ dưới khay hệ thống (System Tray), KHÔNG
    tự bật cửa sổ giao diện ra màn hình gây vướng víu.
  + Cửa sổ giao diện chỉ tự hiện duy nhất ở lần đầu tiên mới cài đặt (để ghép
    nối), hoặc khi bạn chủ động nhấp mở từ biểu tượng Shortcut ngoài Desktop /
    Start Menu hay nhấp đúp biểu tượng dưới khay hệ thống.
  + Khi bấm nút đóng [X], cửa sổ thu gọn lại xuống khay hệ thống để luôn sẵn
    sàng phục vụ in ấn.

- Hướng dẫn Cập nhật phiên bản mới (Auto-Update — Không cần ghép nối lại):
  + Ứng dụng trên cả Server và Client tự động kiểm tra bản mới định kỳ từ Máy chủ
    LAN nội bộ hoặc kho chính thức trên GitHub.
  + Nhấn "Tải & Cập nhật ngay": phần mềm tự động nâng cấp gọn gàng, tự chạy lại
    ngầm dưới khay hệ thống và GIỮ NGUYÊN 100% kết nối Server - Client, chứng
    chỉ bảo mật TLS, danh sách máy in và bộ nhớ cấu hình (tuyệt đối không phải
    quét hay nhập lại mã PIN sau khi cài bản mới).


5. LIÊN HỆ HỖ TRỢ KỸ THUẬT
--------------------------------------------------------------------------------
- Tác giả phát triển : Đỗ Hồng Minh
- Điện thoại / Zalo  : 0965 924 444
- Đường dẫn Zalo     : https://zalo.me/0965924444 (hoặc quét mã QR Zalo trong ứng dụng)
================================================================================
