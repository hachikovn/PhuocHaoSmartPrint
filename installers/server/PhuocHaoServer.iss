; Inno Setup Script — Phước Hào Print Server
#ifndef PublishDir
  #define PublishDir "..\..\artifacts\publish\server"
#endif
#ifndef OutputInstallerDir
  #define OutputInstallerDir "..\..\artifacts\installers"
#endif
#ifndef AppVersion
  #define AppVersion "1.1.11"
#endif

[Setup]
AppId={{8F54A2B1-9C43-4D62-A781-5E290F7B3D01}
AppName=Phước Hào Smart Print — Server
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
AppPublisher=Công ty TNHH SX-TM Phước Hào (Tác giả: Đỗ Hồng Minh)
AppSupportPhone=0965 924 444
AppSupportURL=https://zalo.me/0965924444
AppUpdatesURL=https://github.com/hachikovn/PhuocHaoSmartPrint/releases
DefaultDirName={autopf}\Phuoc Hao Smart Print\Server
DefaultGroupName=Phước Hào Smart Print
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
OutputDir={#OutputInstallerDir}
OutputBaseFilename=PhuocHao-PrintServer-Setup
SetupIconFile=..\..\assets\icons\server.ico
UninstallDisplayIcon={app}\PhuocHao.PrintServer.Desktop.exe
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\..\README.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\scripts\mo-ket-noi-lan-server.ps1"; DestDir: "{app}\Tools"; Flags: ignoreversion
Source: "..\..\scripts\mo-ket-noi-lan-server.bat"; DestDir: "{app}\Tools"; Flags: ignoreversion

[Registry]
Root: HKLM; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PhuocHaoSmartPrintServer"; ValueData: """{app}\PhuocHao.PrintServer.Desktop.exe"" --autostart"; Flags: uninsdeletevalue

[Icons]
Name: "{group}\Phước Hào Print Server"; Filename: "{app}\PhuocHao.PrintServer.Desktop.exe"
Name: "{group}\Hướng dẫn sử dụng & Tường lửa (README)"; Filename: "{app}\README.txt"
Name: "{group}\Công cụ Mở kết nối LAN cho Server"; Filename: "{app}\Tools\mo-ket-noi-lan-server.bat"
Name: "{commondesktop}\Phước Hào Print Server"; Filename: "{app}\PhuocHao.PrintServer.Desktop.exe"

[Run]
; Create restricted ProgramData directory, Updates cache & AdminBridge folder readable by local Admin Console
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""New-Item -ItemType Directory -Force -Path 'C:\ProgramData\PhuocHaoSmartPrint\Server\Spool', 'C:\ProgramData\PhuocHaoSmartPrint\Server\AdminBridge', 'C:\ProgramData\PhuocHaoSmartPrint\Server\Updates' | Out-Null"""; Flags: runhidden waituntilterminated
Filename: "icacls.exe"; Parameters: """C:\ProgramData\PhuocHaoSmartPrint\Server\AdminBridge"" /grant *S-1-5-11:(OI)(CI)RX /T /C"; Flags: runhidden waituntilterminated

; Switch active LAN/Wi-Fi adapters from Public -> Private and open Windows Firewall rules for LAN subnets
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\Tools\mo-ket-noi-lan-server.ps1"" -Silent"; Flags: runhidden waituntilterminated

; Install or upgrade Windows Service (preserving database and queue)
Filename: "sc.exe"; Parameters: "stop PhuocHaoPrintServerSvc"; Flags: runhidden waituntilterminated
Filename: "sc.exe"; Parameters: "create PhuocHaoPrintServerSvc binPath= ""\""{app}\PhuocHao.PrintServer.Service.exe\"""" start= auto DisplayName= ""Phuoc Hao Smart Print Server"""; Flags: runhidden waituntilterminated
Filename: "sc.exe"; Parameters: "config PhuocHaoPrintServerSvc binPath= ""\""{app}\PhuocHao.PrintServer.Service.exe\"""" start= auto"; Flags: runhidden waituntilterminated
Filename: "sc.exe"; Parameters: "failure PhuocHaoPrintServerSvc reset= 86400 actions= restart/5000/restart/15000/restart/30000"; Flags: runhidden waituntilterminated
Filename: "sc.exe"; Parameters: "start PhuocHaoPrintServerSvc"; Flags: runhidden waituntilterminated

; Launch Admin Tray Agent (opens Dashboard automatically ONLY on first-time fresh install; stays in System Tray on upgrades!)
Filename: "{app}\PhuocHao.PrintServer.Desktop.exe"; Parameters: "--postinstall"; Description: "Khởi động Phước Hào Print Server (Chạy ngầm trên khay hệ thống)"; Flags: nowait postinstall runasoriginaluser
Filename: "{app}\README.txt"; Description: "Xem hướng dẫn sử dụng & cấu hình tường lửa ESET/Antivirus (README.txt)"; Flags: postinstall shellexec skipifsilent unchecked

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/F /IM PhuocHao.PrintServer.Desktop.exe"; Flags: runhidden waituntilterminated; RunOnceId: "KillServerUI"
Filename: "sc.exe"; Parameters: "stop PhuocHaoPrintServerSvc"; Flags: runhidden waituntilterminated; RunOnceId: "StopServerSvc"
Filename: "sc.exe"; Parameters: "delete PhuocHaoPrintServerSvc"; Flags: runhidden waituntilterminated; RunOnceId: "DelServerSvc"
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""PhuocHao Smart Print HTTPS"""; Flags: runhidden waituntilterminated; RunOnceId: "DelFwHttps"
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""PhuocHao Smart Print Discovery"""; Flags: runhidden waituntilterminated; RunOnceId: "DelFwUdp"
Filename: "netsh.exe"; Parameters: "advfirewall firewall delete rule name=""PhuocHao Smart Print Server App"""; Flags: runhidden waituntilterminated; RunOnceId: "DelFwApp"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/F /IM PhuocHao.PrintServer.Desktop.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec('sc.exe', 'stop PhuocHaoPrintServerSvc', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(1500);
  Exec('taskkill.exe', '/F /IM PhuocHao.PrintServer.Service.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;
