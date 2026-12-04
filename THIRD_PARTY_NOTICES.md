# DANH MỤC THƯ VIỆN BÊN THỨ BA & GIẤY PHÉP (THIRD-PARTY NOTICES)

Toàn bộ các thư viện bên thứ ba được sử dụng trong **Phước Hào Smart Print** đều được rà soát kỹ lưỡng để bảo đảm **100% tương thích với môi trường thương mại doanh nghiệp** (chỉ sử dụng giấy phép mở MIT, Apache-2.0, BSD-3-Clause và Inno Setup License; tuyệt đối không sử dụng thư viện ràng buộc GPL/AGPL hay PolyForm Noncommercial).

| STT | Tên gói / Thành phần | Phiên bản | Giấy phép (License) | Mục đích sử dụng trong hệ thống |
|---|---|---|---|---|
| 1 | **.NET Runtime, ASP.NET Core & WPF** (`Microsoft.NETCore.App`, `Microsoft.AspNetCore.App`, `Microsoft.WindowsDesktop.App`) | `10.0.x` | **MIT License** | Nền tảng thực thi ứng dụng Desktop, Windows Service, HTTPS Kestrel API và SignalR. |
| 2 | **Entity Framework Core SQLite** (`Microsoft.EntityFrameworkCore.Sqlite` & `SQLitePCLRaw.bundle_e_sqlite3`) | `10.0.15` / `2.1.x` | **MIT / Apache-2.0 / Public Domain (SQLite)** | Lưu trữ cơ sở dữ liệu hàng đợi bền vững chế độ WAL (`server.db`, `client.db`). |
| 3 | **SignalR Client** (`Microsoft.AspNetCore.SignalR.Client`) | `10.0.15` | **MIT License** | Đồng bộ thời gian thực trạng thái máy in, hàng đợi, kết nối máy trạm và thông báo in xong. |
| 4 | **Windows Services Hosting** (`Microsoft.Extensions.Hosting.WindowsServices`) | `10.0.15` | **MIT License** | Vận hành `Server.Service` và `Client.Service` dưới dạng Windows Service nền (Session 0). |
| 5 | **ASP.NET Core OpenAPI** (`Microsoft.AspNetCore.OpenApi` & `Microsoft.OpenApi`) | `10.0.15` / `2.x` | **MIT License** | Sinh tài liệu đặc tả hợp đồng REST API chuẩn OpenAPI tại `/openapi/v1.json`. |
| 6 | **Windows Data Protection API** (`System.Security.Cryptography.ProtectedData`) | `10.0.15` | **MIT License** | Mã hóa an toàn Token xác thực và khóa chứng chỉ cục bộ bằng Windows DPAPI. |
| 7 | **PDFium / PDFiumCore** (`PDFiumCore`, `bblanchon.PDFium.Win32` — Google Chromium PDFium) | `157.0.8100` | **Apache-2.0 & BSD-3-Clause** | Đếm trang, đọc kích thước trang và dựng hình (render) tài liệu PDF sắc nét cho cả cửa sổ Preview phía Client và bộ in GDI phía Server. |
| 8 | **Serilog** (`Serilog`, `Serilog.AspNetCore`, `Serilog.Sinks.File`, `Serilog.Sinks.Console`) | `4.2.0` / `9.0.0` | **Apache-2.0 License** | Ghi nhật ký hệ thống, kiểm toán Auto-Healing và chẩn đoán sự cố theo ngày. |
| 9 | **MiniExcel** (`MiniExcel`) | `1.39.0` | **Apache-2.0 License** | Xuất báo cáo thống kê và lịch sử in ra định dạng bảng tính Excel `.xlsx` chuẩn OpenXML. |
| 10 | **QRCoder** (`QRCoder` — Raffael Herrmann) | `1.6.0` | **MIT License** | Tạo mã QR Zalo sắc nét ngay trong bộ nhớ (`PngByteQRCode`) để hỗ trợ kỹ thuật nhanh. |
| 11 | **Inno Setup Compiler** (`Tools.InnoSetup` — Jordan Russell) | `7.1.1` | **Inno Setup License** (Cho phép sử dụng miễn phí cho mục đích thương mại) | Đóng gói bộ cài đặt độc lập `PhuocHao-PrintServer-Setup.exe` và `PhuocHao-PrintClient-Setup.exe`. |
| 12 | **xUnit & Microsoft.NET.Test.Sdk** (Chỉ dùng trong môi trường kiểm thử, không đóng gói vào bản phân phối) | `2.9.3` / `17.14.0` | **Apache-2.0 / MIT** | Kiểm thử tự động Unit, Integration và End-to-End. |
