$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
Push-Location $root
try {
    Write-Host "=== Building PhuocHaoSmartPrint.sln (Release x64) ===" -ForegroundColor Cyan
    dotnet build PhuocHaoSmartPrint.sln -c Release --nologo
} finally {
    Pop-Location
}
