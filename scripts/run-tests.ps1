$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
Push-Location $root
try {
    Write-Host "=== Running Full Unit, Integration & End-to-End Test Suites ===" -ForegroundColor Cyan
    dotnet test PhuocHaoSmartPrint.sln -c Release --logger "console;verbosity=normal"
} finally {
    Pop-Location
}
