; Built by build.ps1, which passes the version and fills ..\artifacts\app first.
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

[Setup]
AppId={{6B0B0C53-6D0B-4C6B-9C43-6C1D6B4B7E21}
AppName=DdnsWindows
AppVersion={#AppVersion}
AppVerName=DdnsWindows {#AppVersion}
AppPublisher=DdnsWindows contributors
AppPublisherURL=https://github.com/inanbd/DdnsWindows
AppSupportURL=https://github.com/inanbd/DdnsWindows/issues
DefaultDirName={autopf}\DdnsWindows
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\artifacts
OutputBaseFilename=DdnsWindows-{#AppVersion}-setup
SetupIconFile=..\src\DdnsWindows.App\Assets\app.ico
UninstallDisplayIcon={app}\DdnsWindows.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; PrepareToInstall closes the running copy itself.
CloseApplications=no

[Tasks]
Name: "trayicon"; Description: "Show the tray icon when I sign in"

[Files]
Source: "..\artifacts\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\DdnsWindows"; Filename: "{app}\DdnsWindows.exe"

[Run]
Filename: "{app}\DdnsWindows.exe"; Parameters: "--enable-startup --tray"; Flags: nowait runasoriginaluser; Tasks: trayicon
Filename: "{app}\DdnsWindows.exe"; Description: "Open DdnsWindows"; Flags: postinstall nowait skipifsilent runasoriginaluser

[Code]
procedure CloseTrayIcon;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM DdnsWindows.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  CloseTrayIcon;
  Exec(ExpandConstant('{sys}\net.exe'), 'stop DdnsWindows', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep <> ssPostInstall then
    Exit;

  WizardForm.StatusLabel.Caption := 'Starting the service...';
  if not Exec(ExpandConstant('{app}\DdnsWindows.Service.exe'), 'install', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    SuppressibleMsgBox('The files were installed, but the DdnsWindows service could not be started.' + #13#10#13#10 +
      'To see why, open a terminal as administrator and run:' + #13#10 +
      '"' + ExpandConstant('{app}\DdnsWindows.Service.exe') + '" install', mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  Parameters: String;
begin
  if CurUninstallStep <> usUninstall then
    Exit;

  CloseTrayIcon;
  Exec(ExpandConstant('{app}\DdnsWindows.exe'), '--disable-startup', '', SW_HIDE, ewWaitUntilTerminated, Code);

  Parameters := 'uninstall';
  if SuppressibleMsgBox('Do you also want to delete your settings and saved credentials?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
    Parameters := Parameters + ' --delete-data';
  Exec(ExpandConstant('{app}\DdnsWindows.Service.exe'), Parameters, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;
