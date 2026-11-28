; LinkControl installer (Inno Setup 6)
;
; Build:  iscc /DAppVersion=0.2.0 /DSourceDir=<publish folder> installer\LinkControl.iss
; The GitHub Actions release workflow (.github/workflows/release.yml) does this on every push to main.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\out\publish"
#endif

#define AppName "LinkControl"
#define AppExe "LinkControl.exe"
#define RepoUrl "https://github.com/newblord/LinkControl"

[Setup]
AppId={{8F3B6C2A-5D41-4E8B-9A7C-1E2F3D4C5B6A}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=newblord
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=..\out\installer
OutputBaseFilename=LinkControl-{#AppVersion}-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; Admin is needed for Program Files, the PawnIO driver and the elevated startup task.
PrivilegesRequired=admin
; Matches the app's single-instance mutex, so setup asks you to close a running LinkControl first.
; Closing it normally hands the hub and PSU back to hardware control.
AppMutex=Global\LinkControl.SingleInstance
SetupIconFile=..\src\LinkControl.App\Assets\LinkControl.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}

[Tasks]
Name: "pawnio"; Description: "Install the PawnIO driver for CPU temperature, power and motherboard sensors (recommended)"; GroupDescription: "Sensors:"; Check: not IsPawnIoInstalled
Name: "corsairmanual"; Description: "Stop the Corsair iCUE services and set them to Manual, so they don't take over the hardware at startup"; GroupDescription: "iCUE:"; Flags: unchecked; Check: CorsairServicesExist
Name: "startup"; Description: "Start LinkControl with Windows (minimized to the tray)"; GroupDescription: "Startup:"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{sys}\sc.exe"; Parameters: "stop CorsairService"; Flags: runhidden; Tasks: corsairmanual
Filename: "{sys}\sc.exe"; Parameters: "stop CorsairDeviceControlService"; Flags: runhidden; Tasks: corsairmanual
Filename: "{sys}\sc.exe"; Parameters: "config CorsairService start= demand"; Flags: runhidden; Tasks: corsairmanual
Filename: "{sys}\sc.exe"; Parameters: "config CorsairDeviceControlService start= demand"; Flags: runhidden; Tasks: corsairmanual
Filename: "{sys}\schtasks.exe"; Parameters: "/Create /F /TN ""LinkControl"" /SC ONLOGON /RL HIGHEST /TR ""\""{app}\{#AppExe}\"" --minimized"""; Flags: runhidden; Tasks: startup
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; In-app updates run setup with /SILENT /relaunch=1: start the new version afterwards.
Filename: "{app}\{#AppExe}"; Parameters: "--updated"; Flags: nowait; Check: RelaunchAfterUpdate

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /F /TN ""LinkControl"""; Flags: runhidden; RunOnceId: "DeleteStartupTask"

[Code]
const
  PawnIoKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO';
  ERROR_SUCCESS_REBOOT_REQUIRED = 3010;

var
  RestartNeeded: Boolean;

function IsPawnIoInstalled(): Boolean;
begin
  Result := RegKeyExists(HKLM64, PawnIoKey) or RegKeyExists(HKLM32, PawnIoKey);
end;

function CorsairServicesExist(): Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\CorsairService');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('pawnio') then
  begin
    WizardForm.StatusLabel.Caption := 'Installing the PawnIO driver...';
    if Exec(ExpandConstant('{app}\PawnIO\PawnIO_setup.exe'), '-install -silent', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      if ResultCode = ERROR_SUCCESS_REBOOT_REQUIRED then
        RestartNeeded := True
      else if ResultCode <> 0 then
        SuppressibleMsgBox('The PawnIO driver couldn''t be installed (code ' + IntToStr(ResultCode) + '). ' +
          'LinkControl still works; you can install it later from the System screen.', mbInformation, MB_OK, IDOK);
    end;
  end;
end;

function RelaunchAfterUpdate(): Boolean;
begin
  Result := ExpandConstant('{param:relaunch|0}') = '1';
end;

function NeedRestart(): Boolean;
begin
  Result := RestartNeeded;
end;
