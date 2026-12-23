<#
.SYNOPSIS
    Tự động tăng phiên bản (mặc định +1 patch, ví dụ 1.1.0 -> 1.1.1), đóng gói bộ cài Server & Client mới,
    cập nhật release-manifest.json (SHA-256), commit + tag Git, push lên GitHub và phát hành GitHub Release!

.EXAMPLE
    .\scripts\publish-release.ps1 -ReleaseNotesVi "Cải thiện tốc độ in và giao diện báo cáo"
    .\scripts\publish-release.ps1 -Version "1.2.0" -ReleaseNotesVi "Bổ sung thống kê theo phòng ban"
#>
param(
    [string]$Version = "",
    [string]$ReleaseNotesVi = "Bản cập nhật nâng cao hiệu năng và độ ổn định Phước Hào Smart Print."
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $root

if ([string]::IsNullOrWhiteSpace($Version)) {
    & (Join-Path $PSScriptRoot "build-installers.ps1") -BumpPatch -ReleaseNotesVi $ReleaseNotesVi
} else {
    & (Join-Path $PSScriptRoot "build-installers.ps1") -Version $Version -ReleaseNotesVi $ReleaseNotesVi
}

$manifest = Get-Content (Join-Path $root "release-manifest.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$newVer = $manifest.version
$tagName = "v$newVer"

Write-Host "`n=== COMMITTING & PUSHING $tagName TO GITHUB ===" -ForegroundColor Cyan
git add -A
git commit -m "chore(release): publish Phuoc Hao Smart Print $tagName"
git tag -f $tagName
git push origin main --tags

$serverExe = Join-Path $root "installers\server\PhuocHao-PrintServer-Setup.exe"
$clientExe = Join-Path $root "installers\client\PhuocHao-PrintClient-Setup.exe"

# Upload installers directly to GitHub Releases if GitHub CLI (gh), GITHUB_TOKEN, or Git Credential Manager is available
$ghCmd = Get-Command gh -ErrorAction SilentlyContinue
$tokenToUse = $env:GITHUB_TOKEN
if ([string]::IsNullOrWhiteSpace($tokenToUse) -and -not $ghCmd) {
    try {
        $credInput = "protocol=https`nhost=github.com`n`n"
        $credOut = $credInput | git credential fill 2>$null
        foreach ($line in $credOut) {
            if ($line -match '^password=(.+)$') {
                $tokenToUse = $Matches[1].Trim()
                break
            }
        }
    } catch { }
}

if ($ghCmd) {
    Write-Host "Uploading installers to GitHub Release $tagName via GitHub CLI..." -ForegroundColor Cyan
    gh release create $tagName $serverExe $clientExe --title "Phước Hào Smart Print $tagName" --notes $ReleaseNotesVi
    Write-Host "GitHub Release $tagName published with installers!" -ForegroundColor Green
}
elseif (-not [string]::IsNullOrWhiteSpace($tokenToUse)) {
    Write-Host "Uploading installers to GitHub Release $tagName via GitHub REST API..." -ForegroundColor Cyan
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $headers = @{
        Authorization = "Bearer $tokenToUse"
        Accept        = "application/vnd.github+json"
        "User-Agent"  = "PhuocHaoSmartPrint-ReleaseScript"
    }
    $body = @{
        tag_name   = $tagName
        name       = "Phước Hào Smart Print $tagName"
        body       = $ReleaseNotesVi
        draft      = $false
        prerelease = $false
    } | ConvertTo-Json -Compress

    $rel = Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/hachikovn/PhuocHaoSmartPrint/releases" -Headers $headers -Body ([System.Text.Encoding]::UTF8.GetBytes($body)) -ContentType "application/json; charset=utf-8"
    $uploadBase = ($rel.upload_url -replace '\{\?name,label\}$', '')

    foreach ($file in @($serverExe, $clientExe)) {
        $fileName = [System.IO.Path]::GetFileName($file)
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            try {
                Write-Host "   -> Uploading $fileName (attempt $attempt/3)..." -ForegroundColor Gray
                Invoke-RestMethod -Method Post -Uri "$($uploadBase)?name=$fileName" -Headers $headers -InFile $file -ContentType "application/octet-stream" -TimeoutSec 600 | Out-Null
                break
            } catch {
                if ($attempt -eq 3) { throw }
                Write-Host "      Upload interrupted, cleaning partial asset & retrying in 3s..." -ForegroundColor DarkYellow
                Start-Sleep -Seconds 3
                try {
                    $curRel = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/hachikovn/PhuocHaoSmartPrint/releases/$($rel.id)" -Headers $headers
                    $partial = $curRel.assets | Where-Object { $_.name -eq $fileName } | Select-Object -First 1
                    if ($partial) {
                        Invoke-RestMethod -Method Delete -Uri "https://api.github.com/repos/hachikovn/PhuocHaoSmartPrint/releases/assets/$($partial.id)" -Headers $headers | Out-Null
                    }
                } catch { }
            }
        }
    }
    Write-Host "GitHub Release $tagName published with installers at $($rel.html_url)!" -ForegroundColor Green
}
else {
    Write-Host "`n[HOÀN TẤT PUSH MANIFEST & TAG $tagName]" -ForegroundColor Green
    Write-Host "- Các máy Server & Client hiện tại sẽ NHẬN ĐƯỢC THÔNG BÁO CẬP NHẬT NGAY qua release-manifest.json!" -ForegroundColor Yellow
    Write-Host "- Để cho phép tải trực tiếp file .exe từ GitHub (hoặc đặt biến môi trường GITHUB_TOKEN cho lần sau), bạn chỉ cần kéo-thả 2 file trong thư mục installers\ lên trang:" -ForegroundColor Yellow
    Write-Host "  https://github.com/hachikovn/PhuocHaoSmartPrint/releases/new?tag=$tagName" -ForegroundColor Cyan
}
