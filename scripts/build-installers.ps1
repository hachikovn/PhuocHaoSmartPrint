param(
    [string]$Version = "",
    [switch]$BumpPatch = $false,
    [string]$ReleaseNotesVi = "Cập nhật tính năng tự động nâng cấp phiên bản mới, thẻ Thông tin kết nối (IP/Hostname + PIN), hỗ trợ kỹ thuật Zalo QR (Đỗ Hồng Minh - 0965 924 444) và tự động kết nối lại 3 lớp khi đổi IP động DHCP."
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

$propsPath     = Join-Path $root "Directory.Build.props"
$enumsPath     = Join-Path $root "src\Shared.Contracts\Enums.cs"
$serverIssPath = Join-Path $root "installers\server\PhuocHaoServer.iss"
$clientIssPath = Join-Path $root "installers\client\PhuocHaoClient.iss"
$manifestPath  = Join-Path $root "release-manifest.json"

# 1. Read current version from Directory.Build.props
[xml]$propsXml = Get-Content $propsPath -Raw -Encoding UTF8
$currentVerStr = $propsXml.Project.PropertyGroup.Version.Trim()

if ([string]::IsNullOrWhiteSpace($Version)) {
    if ($BumpPatch) {
        $parts = $currentVerStr.Split('.')
        $nextPatch = [int]$parts[2] + 1
        $Version = "$($parts[0]).$($parts[1]).$nextPatch"
    } else {
        $Version = $currentVerStr
    }
}

Write-Host "=== PHƯỚC HÀO SMART PRINT — BUILD RELEASE v$Version ===" -ForegroundColor Yellow

# 2. Synchronize version across Directory.Build.props, BrandConstants, and Inno Setup (.iss)
$propsRaw = Get-Content $propsPath -Raw -Encoding UTF8
$propsRaw = $propsRaw -replace '<Version>[^<]+</Version>', "<Version>$Version</Version>"
$propsRaw = $propsRaw -replace '<AssemblyVersion>[^<]+</AssemblyVersion>', "<AssemblyVersion>$Version.0</AssemblyVersion>"
$propsRaw = $propsRaw -replace '<FileVersion>[^<]+</FileVersion>', "<FileVersion>$Version.0</FileVersion>"
[System.IO.File]::WriteAllText($propsPath, $propsRaw, (New-Object System.Text.UTF8Encoding($false)))

$enumsRaw = Get-Content $enumsPath -Raw -Encoding UTF8
$enumsRaw = $enumsRaw -replace 'public const string CurrentVersion = "[^"]+";', "public const string CurrentVersion = `"$Version`";"
[System.IO.File]::WriteAllText($enumsPath, $enumsRaw, (New-Object System.Text.UTF8Encoding($false)))

foreach ($issFile in @($serverIssPath, $clientIssPath)) {
    $issRaw = Get-Content $issFile -Raw -Encoding UTF8
    $issRaw = $issRaw -replace '#define AppVersion "[^"]+"', "#define AppVersion `"$Version`""
    [System.IO.File]::WriteAllText($issFile, $issRaw, (New-Object System.Text.UTF8Encoding($true)))
}

$serverPub = Join-Path $root "artifacts\publish\server"
$clientPub = Join-Path $root "artifacts\publish\client"
$instOut   = Join-Path $root "artifacts\installers"

if (Test-Path $serverPub) { Remove-Item $serverPub -Recurse -Force }
if (Test-Path $clientPub) { Remove-Item $clientPub -Recurse -Force }
New-Item -ItemType Directory -Force -Path $serverPub, $clientPub, $instOut | Out-Null

function Invoke-DotNetPublishWithRetry {
    param([string]$ProjectPath, [string]$OutDir, [string]$Label)
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        dotnet publish $ProjectPath -c Release -r win-x64 --self-contained true -o $OutDir --nologo /nr:false -p:UseSharedCompilation=false
        if ($LASTEXITCODE -eq 0) { return }
        if ($attempt -lt 3) {
            Write-Host "   -> Transient file lock during $Label (attempt $attempt/3), retrying in 2s..." -ForegroundColor DarkYellow
            Start-Sleep -Seconds 2
        }
    }
    throw "dotnet publish $Label failed!"
}

Write-Host "1/5 Publishing Self-Contained Server v$Version (Service + Desktop)..." -ForegroundColor Cyan
Invoke-DotNetPublishWithRetry (Join-Path $root "src\Server.Service\Server.Service.csproj") $serverPub "Server.Service"
Invoke-DotNetPublishWithRetry (Join-Path $root "src\Server.Desktop\Server.Desktop.csproj") $serverPub "Server.Desktop"

Write-Host "2/5 Publishing Self-Contained Client v$Version (Service + Desktop + Tray)..." -ForegroundColor Cyan
Invoke-DotNetPublishWithRetry (Join-Path $root "src\Client.Service\Client.Service.csproj") $clientPub "Client.Service"
Invoke-DotNetPublishWithRetry (Join-Path $root "src\Client.Desktop\Client.Desktop.csproj") $clientPub "Client.Desktop"
Invoke-DotNetPublishWithRetry (Join-Path $root "src\Client.Tray\Client.Tray.csproj")       $clientPub "Client.Tray"

# Locate ISCC.exe (either from NuGet Tools.InnoSetup or global installation)
$isccCandidates = @(
    "$env:USERPROFILE\.nuget\packages\tools.innosetup\7.1.1\tools\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    $found = Get-ChildItem "$env:USERPROFILE\.nuget\packages\tools.innosetup" -Recurse -Filter ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { $iscc = $found.FullName }
}
if (-not $iscc) {
    throw "ISCC.exe (Inno Setup Compiler) not found!"
}

Write-Host "3/5 Compiling PhuocHao-PrintServer-Setup.exe (v$Version)..." -ForegroundColor Cyan
& $iscc "/DAppVersion=$Version" "/DPublishDir=$serverPub" "/DOutputInstallerDir=$instOut" $serverIssPath
if ($LASTEXITCODE -ne 0) { throw "Server installer compilation failed!" }

Write-Host "4/5 Compiling PhuocHao-PrintClient-Setup.exe (v$Version)..." -ForegroundColor Cyan
& $iscc "/DAppVersion=$Version" "/DPublishDir=$clientPub" "/DOutputInstallerDir=$instOut" $clientIssPath
if ($LASTEXITCODE -ne 0) { throw "Client installer compilation failed!" }

$serverSetupFinal = Join-Path $root "installers\server\PhuocHao-PrintServer-Setup.exe"
$clientSetupFinal = Join-Path $root "installers\client\PhuocHao-PrintClient-Setup.exe"
Copy-Item (Join-Path $instOut "PhuocHao-PrintServer-Setup.exe") $serverSetupFinal -Force
Copy-Item (Join-Path $instOut "PhuocHao-PrintClient-Setup.exe") $clientSetupFinal -Force

# If local Server data directory exists on this host, copy Client installer into Server\Updates so LAN Clients can 1-click update over LAN!
$localServerUpdatesDir = "C:\ProgramData\PhuocHaoSmartPrint\Server\Updates"
if (Test-Path "C:\ProgramData\PhuocHaoSmartPrint\Server") {
    try {
        New-Item -ItemType Directory -Force -Path $localServerUpdatesDir | Out-Null
        Copy-Item $clientSetupFinal (Join-Path $localServerUpdatesDir "PhuocHao-PrintClient-Setup.exe") -Force
        Write-Host "   -> Copied PhuocHao-PrintClient-Setup.exe to $localServerUpdatesDir for offline LAN Client auto-updates!" -ForegroundColor DarkGreen
    } catch {
        Write-Host "   -> Note: Run as Administrator if you also want to copy Client installer into $localServerUpdatesDir." -ForegroundColor DarkYellow
    }
}

Write-Host "5/5 Computing SHA-256 & generating release-manifest.json..." -ForegroundColor Cyan
$serverSha = (Get-FileHash $serverSetupFinal -Algorithm SHA256).Hash.ToLowerInvariant()
$clientSha = (Get-FileHash $clientSetupFinal -Algorithm SHA256).Hash.ToLowerInvariant()

$repoBase = "https://github.com/hachikovn/PhuocHaoSmartPrint"
$manifestObj = [ordered]@{
    version               = $Version
    publishedAtUtc        = [DateTimeOffset]::UtcNow.ToString("o")
    releaseNotesVi        = $ReleaseNotesVi
    serverInstallerUrl    = "$repoBase/releases/download/v$Version/PhuocHao-PrintServer-Setup.exe"
    serverInstallerSha256 = $serverSha
    clientInstallerUrl    = "$repoBase/releases/download/v$Version/PhuocHao-PrintClient-Setup.exe"
    clientInstallerSha256 = $clientSha
    releasePageUrl        = "$repoBase/releases/tag/v$Version"
}

$manifestJson = $manifestObj | ConvertTo-Json -Depth 5
[System.IO.File]::WriteAllText($manifestPath, $manifestJson + "`n", (New-Object System.Text.UTF8Encoding($false)))

Write-Host "=== RELEASE v$Version BUILT SUCCESSFULLY ===" -ForegroundColor Green
Get-ChildItem (Join-Path $root "installers") -Recurse -Filter *-Setup.exe | Select-Object FullName, @{N="SizeMB";E={[Math]::Round($_.Length / 1MB, 2)}}
Write-Host "Manifest updated at: $manifestPath" -ForegroundColor Green
