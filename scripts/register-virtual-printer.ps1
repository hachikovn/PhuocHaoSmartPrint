param(
    [ValidateSet("Register", "Uninstall", "Status")]
    [string]$Action = "Register"
)

$ErrorActionPreference = "Stop"
$portName = "PH_SMARTPRINT_19100"
$printerName = "Phước Hào Smart Print"
$driverName = "Microsoft Print To PDF"

switch ($Action) {
    "Register" {
        if (-not (Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue)) {
            Add-PrinterPort -Name $portName -PrinterHostAddress "127.0.0.1" -PortNumber 19100
            Write-Host "[OK] Đã tạo cổng loopback $portName -> 127.0.0.1:19100"
        }
        if (-not (Get-Printer -Name $printerName -ErrorAction SilentlyContinue)) {
            Add-Printer -Name $printerName -DriverName $driverName -PortName $portName -Shared:$false
            Write-Host "[OK] Đã đăng ký máy in ảo '$printerName'"
        } else {
            Set-Printer -Name $printerName -PortName $portName -Shared:$false
            Write-Host "[OK] Đã xác nhận máy in ảo '$printerName'"
        }
        Get-Printer -Name $printerName | Select-Object Name, DriverName, PortName, PrinterStatus, Shared
    }
    "Uninstall" {
        if (Get-Printer -Name $printerName -ErrorAction SilentlyContinue) {
            Remove-Printer -Name $printerName -Confirm:$false
            Write-Host "[OK] Đã gỡ máy in ảo '$printerName'"
        }
        if (Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue) {
            Remove-PrinterPort -Name $portName -Confirm:$false
            Write-Host "[OK] Đã gỡ cổng '$portName'"
        }
    }
    "Status" {
        Get-Printer -Name $printerName -ErrorAction SilentlyContinue | Select-Object Name, DriverName, PortName, PrinterStatus, Shared
    }
}
