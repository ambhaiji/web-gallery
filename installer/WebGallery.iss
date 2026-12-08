; Web Gallery Windows Installer (Inno Setup 6)
; Builds a per-user AppData installer (no admin required) that installs:
;   - Native WinUI 3 Admin & System Tray app ({localappdata}\Programs\WebGallery\WebGalleryApp.exe)
;   - Headless ASP.NET Core HTTPS/mTLS/mDNS media server ({localappdata}\Programs\WebGallery\server\WebGallery.exe)
; Persistent config (.env) and certificates (certs/) live in {localappdata}\WebGallery and are preserved across upgrades.

#ifndef AppVersion
  #define AppVersion "2.0.0"
#endif
#ifndef StageDir
  #define StageDir "..\dist\stage"
#endif
#ifndef OutDir
  #define OutDir "..\dist"
#endif

[Setup]
AppId={{8E3C4E8A-4D2B-4E1C-9A63-7F8B6D29E412}
AppName=Web Gallery
AppVersion={#AppVersion}
AppVerName=Web Gallery {#AppVersion}
AppPublisher=Web Gallery
AppPublisherURL=https://github.com/ambhaiji/web-gallery
AppSupportURL=https://github.com/ambhaiji/web-gallery/issues
DefaultDirName={autopf}\WebGallery
DefaultGroupName=Web Gallery
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutDir}
OutputBaseFilename=WebGallery-Setup-v{#AppVersion}-win-x64
SetupIconFile=..\desktop\Assets\webgallery.ico
UninstallDisplayIcon={app}\Assets\webgallery.ico
UninstallDisplayName=Web Gallery
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Start Web Gallery automatically when signing into Windows (minimized to System Tray)"; GroupDescription: "Startup:"

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Web Gallery"; Filename: "{app}\WebGalleryApp.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\webgallery.ico"; Comment: "Web Gallery Admin & Media Server"
Name: "{autodesktop}\Web Gallery"; Filename: "{app}\WebGalleryApp.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\webgallery.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "WebGalleryAdmin"; ValueData: """{app}\WebGalleryApp.exe"" --minimized"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\WebGalleryApp.exe"; Description: "Launch Web Gallery Admin"; Flags: nowait postinstall skipifsilent

[Code]
procedure StopRunningWebGallery();
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/F /IM WebGalleryApp.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec('taskkill.exe', '/F /IM WebGallery.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(400);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningWebGallery();
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopRunningWebGallery();
  end;
end;
