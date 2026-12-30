; Inno Setup Script — Phước Hào Print Client
#ifndef PublishDir
  #define PublishDir "..\..\artifacts\publish\client"
#endif
#ifndef OutputInstallerDir
  #define OutputInstallerDir "..\..\artifacts\installers"
#endif
#ifndef AppVersion
  #define AppVersion "1.1.10"
#endif

[Setup]
AppId={{7B2E94C5-3D18-4A90-8E55-19C4A2F08B02}
AppName=Phước Hào Smart Print — Client
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
AppPublisher=Công ty TNHH SX-TM Phước Hào (Tác giả: Đỗ Hồng Minh)
AppSupportPhone=0965 924 444
AppSupportURL=https://zalo.me/0965924444
AppUpdatesURL=https://github.com/hachikovn/PhuocHaoSmartPrint/releases
DefaultDirName={autopf}\Phuoc Hao Smart Print\Client
DefaultGroupName=Phước Hào Smart Print
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
OutputDir={#OutputInstallerDir}
OutputBaseFilename=PhuocHao-PrintClient-Setup
SetupIconFile=..\..\assets\icons\client.ico
UninstallDisplayIcon={app}\PhuocHao.PrintClient.Tray.exe
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\..\README.txt"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
Root: HKLM; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PhuocHaoSmartPrintClient"; ValueData: """{app}\PhuocHao.PrintClient.Tray.exe"" --autostart"; Flags: uninsdeletevalue

[Icons]
Name: "{group}\Phước Hào Smart Print Client"; Filename: "{app}\PhuocHao.PrintClient.Tray.exe"
Name: "{group}\Cài đặt Phước Hào Print Client"; Filename: "{app}\PhuocHao.PrintClient.Desktop.exe"
Name: "{group}\Hướng dẫn sử dụng (README)"; Filename: "{app}\README.txt"
Name: "{commondesktop}\Phước Hào Print Client"; Filename: "{app}\PhuocHao.PrintClient.Tray.exe"

[Run]
; Ensure Client ProgramData folder & SQLite DB are writable by both LocalSystem Service and interactive Windows Users (*S-1-5-11)
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""New-Item -ItemType Directory -Force -Path 'C:\ProgramData\PhuocHaoSmartPrint\Client\Spool', 'C:\ProgramData\PhuocHaoSmartPrint\Client\Security', 'C:\ProgramData\PhuocHaoSmartPrint\Client\Logs' | Out-Null"""; Flags: runhidden waituntilterminated
Filename: "icacls.exe"; Parameters: """C:\ProgramData\PhuocHaoSmartPrint\Client"" /grant *S-1-5-11:(OI)(CI)M /T /C"; Flags: runhidden waituntilterminated

; Register Virtual Printer "Phước Hào Smart Print" using inbox Microsoft Print To PDF v4 driver + loopback TCP port 19100
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""if (-not (Get-PrinterPort -Name 'PH_SMARTPRINT_19100' -ErrorAction SilentlyContinue)) {{ Add-PrinterPort -Name 'PH_SMARTPRINT_19100' -PrinterHostAddress '127.0.0.1' -PortNumber 19100 }}; if (-not (Get-Printer -Name 'Phước Hào Smart Print' -ErrorAction SilentlyContinue)) {{ Add-Printer -Name 'Phước Hào Smart Print' -DriverName 'Microsoft Print To PDF' -PortName 'PH_SMARTPRINT_19100' -Shared:$false }}"""; Flags: runhidden waituntilterminated

; Install and start Client Background Service
Filename: "sc.exe"; Parameters: "stop PhuocHaoPrintClientSvc"; Flags: runhidden waituntilterminated
Filename: "sc.exe"; Parameters: "create PhuocHaoPrintClientSvc binPath= ""\""{app}\PhuocHao.PrintClient.Service.exe\"""" start= auto DisplayName= ""Phuoc Hao Smart Print Client"""; Flags: runhidden waituntilterminated
Filename: "sc.exe"; Parameters: "config PhuocHaoPrintClientSvc binPath= ""\""{app}\PhuocHao.PrintClient.Service.exe\"""" start= auto"; Flags: runhidden waituntilterminated
Filename: "sc.exe"; Parameters: "failure PhuocHaoPrintClientSvc reset= 86400 actions= restart/5000/restart/15000/restart/30000"; Flags: runhidden waituntilterminated
Filename: "sc.exe"; Parameters: "start PhuocHaoPrintClientSvc"; Flags: runhidden waituntilterminated
Filename: "icacls.exe"; Parameters: """C:\ProgramData\PhuocHaoSmartPrint\Client"" /grant *S-1-5-11:(OI)(CI)M /T /C"; Flags: runhidden waituntilterminated

; Start System Tray Agent (opens Pairing Wizard ONLY on first-time fresh install; stays in System Tray & auto-reconnects on upgrades!)
Filename: "{app}\PhuocHao.PrintClient.Tray.exe"; Parameters: "--postinstall"; Description: "Khởi động Phước Hào Print Client (Chạy ngầm trên khay hệ thống)"; Flags: nowait postinstall runasoriginaluser
Filename: "{app}\README.txt"; Description: "Xem hướng dẫn sử dụng & ghép nối (README.txt)"; Flags: postinstall shellexec skipifsilent unchecked

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/F /IM PhuocHao.PrintClient.Tray.exe"; Flags: runhidden waituntilterminated; RunOnceId: "KillClientTray"
Filename: "taskkill.exe"; Parameters: "/F /IM PhuocHao.PrintClient.Desktop.exe"; Flags: runhidden waituntilterminated; RunOnceId: "KillClientDesktop"
Filename: "sc.exe"; Parameters: "stop PhuocHaoPrintClientSvc"; Flags: runhidden waituntilterminated; RunOnceId: "StopClientSvc"
Filename: "sc.exe"; Parameters: "delete PhuocHaoPrintClientSvc"; Flags: runhidden waituntilterminated; RunOnceId: "DelClientSvc"
; Safely remove ONLY Phước Hào's Virtual Printer and dedicated loopback port — never touches any driver or other printer!
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""if (Get-Printer -Name 'Phước Hào Smart Print' -ErrorAction SilentlyContinue) {{ Remove-Printer -Name 'Phước Hào Smart Print' -Confirm:$false }}; if (Get-PrinterPort -Name 'PH_SMARTPRINT_19100' -ErrorAction SilentlyContinue) {{ Remove-PrinterPort -Name 'PH_SMARTPRINT_19100' -Confirm:$false }}"""; Flags: runhidden waituntilterminated; RunOnceId: "DelVirtualPrinter"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/F /IM PhuocHao.PrintClient.Tray.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec('taskkill.exe', '/F /IM PhuocHao.PrintClient.Desktop.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec('sc.exe', 'stop PhuocHaoPrintClientSvc', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(1500);
  Exec('taskkill.exe', '/F /IM PhuocHao.PrintClient.Service.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;
