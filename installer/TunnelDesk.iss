#ifndef AppVersion
 #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
 #define PublishDir "..\dist\TunnelDesk"
#endif
[Setup]
AppId={{E8F51495-D89C-4092-9D29-68829C033C67}
AppName=TunnelDesk
AppVersion={#AppVersion}
DefaultDirName={autopf}\TunnelDesk
DefaultGroupName=TunnelDesk
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=admin
OutputDir=..\dist
OutputBaseFilename=TunnelDesk-{#AppVersion}-win-x64-setup
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\TunnelDesk.exe
[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,updater\*"
[Icons]
Name: "{group}\TunnelDesk"; Filename: "{app}\TunnelDesk.exe"
Name: "{autodesktop}\TunnelDesk"; Filename: "{app}\TunnelDesk.exe"; Tasks: desktopicon
[Tasks]
Name: desktopicon; Description: "Создать ярлык на рабочем столе"
[Run]
Filename: "{app}\TunnelDesk.exe"; Description: "Запустить TunnelDesk"; Flags: nowait postinstall skipifsilent
Filename: "{app}\TunnelDesk.exe"; Flags: nowait; Check: RestartClientRequested
[Code]
function RestartClientRequested: Boolean;
begin
  Result := ExpandConstant('{param:RESTARTCLIENT|0}') = '1';
end;
