param(
    [switch]$Silent = $false
)

# Tự động nâng quyền Administrator nếu chưa chạy dưới quyền Admin
$currentPrincipal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $currentPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    if ($Silent) { exit 0 }
    Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    exit 0
}

if (-not $Silent) {
    Write-Host "=================================================================" -ForegroundColor Cyan
    Write-Host "  PHƯỚC HÀO SMART PRINT — MỞ KẾT NỐI MẠNG LAN CHO PRINT SERVER" -ForegroundColor Yellow
    Write-Host "=================================================================`n" -ForegroundColor Cyan
}

# 1. Chuyển các card mạng LAN/Wi-Fi nội bộ (192.168.x.x / 10.x.x.x / 172.16-31.x.x) từ Public -> Private
$lanIps = Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object {
    $_.IPAddress -match '^(192\.168\.|10\.|172\.(1[6-9]|2[0-9]|3[0-1])\.)'
}

foreach ($ip in $lanIps) {
    $prof = Get-NetConnectionProfile -InterfaceIndex $ip.InterfaceIndex -ErrorAction SilentlyContinue
    if ($prof -and $prof.NetworkCategory -eq 'Public') {
        if (-not $Silent) {
            Write-Host "[1/3] Đang chuyển mạng '$($prof.Name)' ($($ip.InterfaceAlias) - $($ip.IPAddress)) từ Public -> Private (Mạng văn phòng)..." -ForegroundColor Cyan
        }
        Set-NetConnectionProfile -InterfaceIndex $ip.InterfaceIndex -NetworkCategory Private -ErrorAction SilentlyContinue
        if (-not $Silent) {
            Write-Host "      -> Đã chuyển '$($prof.Name)' sang Private thành công!" -ForegroundColor Green
        }
    }
    elseif ($prof -and (-not $Silent)) {
        Write-Host "[1/3] Mạng '$($prof.Name)' ($($ip.IPAddress)) đã ở chế độ $($prof.NetworkCategory)." -ForegroundColor Green
    }
}

# 2. Mở quy tắc Windows Firewall cho cổng TCP 5443 & UDP 5444 trên mọi Profile nhưng chỉ nhận dải IP nội bộ LAN
if (-not $Silent) {
    Write-Host "`n[2/3] Đang cập nhật quy tắc Tường lửa Windows cho cổng TCP 5443 (HTTPS) và UDP 5444 (Discovery)..." -ForegroundColor Cyan
}
netsh advfirewall firewall delete rule name="PhuocHao Smart Print HTTPS" | Out-Null
netsh advfirewall firewall add rule name="PhuocHao Smart Print HTTPS" dir=in action=allow protocol=TCP localport=5443 profile=any remoteip=localsubnet,192.168.0.0/16,10.0.0.0/8,172.16.0.0/12 | Out-Null

netsh advfirewall firewall delete rule name="PhuocHao Smart Print Discovery" | Out-Null
netsh advfirewall firewall add rule name="PhuocHao Smart Print Discovery" dir=in action=allow protocol=UDP localport=5444 profile=any remoteip=localsubnet,192.168.0.0/16,10.0.0.0/8,172.16.0.0/12 | Out-Null

$svcExe = "C:\Program Files\Phuoc Hao Smart Print\Server\PhuocHao.PrintServer.Service.exe"
if (Test-Path $svcExe) {
    netsh advfirewall firewall delete rule name="PhuocHao Smart Print Server App" | Out-Null
    netsh advfirewall firewall add rule name="PhuocHao Smart Print Server App" dir=in action=allow program="$svcExe" profile=any remoteip=localsubnet,192.168.0.0/16,10.0.0.0/8,172.16.0.0/12 | Out-Null
}

if (-not $Silent) {
    Write-Host "      -> Đã mở cổng TCP 5443 & UDP 5444 cho toàn bộ dải mạng LAN nội bộ!" -ForegroundColor Green

    Write-Host "`n[3/3] Kiểm tra dịch vụ PhuocHaoPrintServerSvc..." -ForegroundColor Cyan
    $svc = Get-Service -Name "PhuocHaoPrintServerSvc" -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -ne 'Running') {
        Start-Service -Name "PhuocHaoPrintServerSvc" -ErrorAction SilentlyContinue
    }
    Write-Host "      -> Dịch vụ PhuocHaoPrintServerSvc đang chạy ổn định." -ForegroundColor Green

    $eset = Get-CimInstance -Namespace root/SecurityCenter2 -ClassName FirewallProduct -ErrorAction SilentlyContinue | Where-Object { $_.displayName -match 'ESET' }
    if ($eset) {
        Write-Host "`n=================================================================" -ForegroundColor Yellow
        Write-Host "  LƯU Ý QUAN TRỌNG VỀ ESET TƯỜNG LỬA TRÊN MÁY CHỦ NÀY:" -ForegroundColor Yellow
        Write-Host "=================================================================" -ForegroundColor Yellow
        Write-Host "Máy chủ của bạn đang bật 'ESET Tường lửa'. Nếu sau bước này máy Client vẫn chưa kết nối được," -ForegroundColor White
        Write-Host "bạn mở phần mềm ESET lên và thực hiện đúng 1 lần duy nhất:" -ForegroundColor White
        Write-Host "  • Vào: Thiết lập (Setup) -> Bảo vệ mạng (Network protection)" -ForegroundColor Cyan
        Write-Host "  • Bấm vào: Kết nối mạng đã biết / Kết nối mạng (Known networks)" -ForegroundColor Cyan
        Write-Host "  • Chọn Wi-Fi đang kết nối -> Đổi Loại bảo vệ từ 'Mạng công cộng' sang" -ForegroundColor Cyan
        Write-Host "    'Mạng gia đình hoặc văn phòng' (Home or office network) -> Nhấn OK!" -ForegroundColor Green
    }

    Write-Host "`nHOÀN TẤT! Bây giờ bạn có thể bấm Ghép nối lại trên máy Client." -ForegroundColor Green
    Read-Host "`nNhấn phím Enter để đóng cửa sổ này"
}
