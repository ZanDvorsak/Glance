; Inno Setup script for Glance. Build the package first, then compile this:
;     .\build\publish.ps1
;     .\build\make-installer.ps1
;
; Glance installs a Windows service, "GlanceService" (LocalSystem, automatic start), that owns the USB display and reads the
; sensors; the editor and the tray app run with the user's normal rights. See docs/design/runner-service.md.
; Everything this script starts while elevated is a Windows tool (sc.exe, net.exe, schtasks.exe, taskkill.exe, icacls.exe,
; cmd.exe /d): no .NET program runs elevated with the installing user's environment (review H6/H1).
#define AppName "Glance"
#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#define AppUrl "https://github.com/ZanDvorsak/Glance"

[Setup]
; keep this GUID stable: it identifies the app for upgrades and uninstall
AppId={{6B3F2D0E-5A1C-4C8E-9E57-2F0B7A41D9C3}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppName}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}
; SYSTEM runs Glance.Service.exe from the install folder, so it is always Program Files, never a folder picked by hand (a folder
; created under C:\ or on a data drive inherits "Modify" for all users) and never an earlier custom folder (review H1)
DefaultDirName={autopf}\{#AppName}
DisableDirPage=yes
UsePreviousAppDir=no
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=Glance-Setup-{#AppVersion}
SetupIconFile=..\assets\glance.ico
UninstallDisplayIcon={app}\Glance.App.exe
InfoBeforeFile=before-install.txt
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
; the service, the tray apps and the editor are stopped by the [Code] section below
CloseApplications=no

[Tasks]
Name: "trayatsignin"; Description: "Show my saved theme on the display when I sign in (starts the Glance tray app for every user)"
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[InstallDelete]
; files of older versions that this version no longer ships (an elevated helper among them)
Type: files; Name: "{app}\Glance.SensorHost.*"
; .NET 8 runtime files that the .NET 10 package no longer ships: WPF, its native DLLs and the .NET 8 debugger
; helper. Exact names on purpose: WindowsBase.dll and the WinForms resources in the language folders still ship.
; Each self-contained exe loads only what its .deps.json lists, so these were dead weight next to a SYSTEM service.
Type: files; Name: "{app}\D3DCompiler_47_cor3.dll"
Type: files; Name: "{app}\DirectWriteForwarder.dll"
Type: files; Name: "{app}\PenImc_cor3.dll"
Type: files; Name: "{app}\PresentationCore.dll"
Type: files; Name: "{app}\PresentationFramework.Aero.dll"
Type: files; Name: "{app}\PresentationFramework.Aero2.dll"
Type: files; Name: "{app}\PresentationFramework.AeroLite.dll"
Type: files; Name: "{app}\PresentationFramework.Classic.dll"
Type: files; Name: "{app}\PresentationFramework.dll"
Type: files; Name: "{app}\PresentationFramework.Luna.dll"
Type: files; Name: "{app}\PresentationFramework.Royale.dll"
Type: files; Name: "{app}\PresentationFramework-SystemCore.dll"
Type: files; Name: "{app}\PresentationFramework-SystemData.dll"
Type: files; Name: "{app}\PresentationFramework-SystemDrawing.dll"
Type: files; Name: "{app}\PresentationFramework-SystemXml.dll"
Type: files; Name: "{app}\PresentationFramework-SystemXmlLinq.dll"
Type: files; Name: "{app}\PresentationNative_cor3.dll"
Type: files; Name: "{app}\PresentationUI.dll"
Type: files; Name: "{app}\ReachFramework.dll"
Type: files; Name: "{app}\System.Printing.dll"
Type: files; Name: "{app}\System.Windows.Controls.Ribbon.dll"
Type: files; Name: "{app}\System.Windows.Input.Manipulations.dll"
Type: files; Name: "{app}\System.Windows.Presentation.dll"
Type: files; Name: "{app}\System.Xaml.dll"
Type: files; Name: "{app}\UIAutomationClient.dll"
Type: files; Name: "{app}\UIAutomationClientSideProviders.dll"
Type: files; Name: "{app}\UIAutomationProvider.dll"
Type: files; Name: "{app}\UIAutomationTypes.dll"
Type: files; Name: "{app}\vcruntime140_cor3.dll"
Type: files; Name: "{app}\WindowsFormsIntegration.dll"
Type: files; Name: "{app}\wpfgfx_cor3.dll"
Type: files; Name: "{app}\mscordaccore_amd64_amd64_8.*.dll"
; the WPF resources in each language folder (the folders stay: they keep 4 WinForms resource files each)
Type: files; Name: "{app}\cs\PresentationCore.resources.dll"
Type: files; Name: "{app}\cs\PresentationFramework.resources.dll"
Type: files; Name: "{app}\cs\PresentationUI.resources.dll"
Type: files; Name: "{app}\cs\ReachFramework.resources.dll"
Type: files; Name: "{app}\cs\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\cs\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\cs\System.Xaml.resources.dll"
Type: files; Name: "{app}\cs\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\cs\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\cs\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\cs\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\cs\WindowsBase.resources.dll"
Type: files; Name: "{app}\cs\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\de\PresentationCore.resources.dll"
Type: files; Name: "{app}\de\PresentationFramework.resources.dll"
Type: files; Name: "{app}\de\PresentationUI.resources.dll"
Type: files; Name: "{app}\de\ReachFramework.resources.dll"
Type: files; Name: "{app}\de\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\de\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\de\System.Xaml.resources.dll"
Type: files; Name: "{app}\de\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\de\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\de\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\de\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\de\WindowsBase.resources.dll"
Type: files; Name: "{app}\de\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\es\PresentationCore.resources.dll"
Type: files; Name: "{app}\es\PresentationFramework.resources.dll"
Type: files; Name: "{app}\es\PresentationUI.resources.dll"
Type: files; Name: "{app}\es\ReachFramework.resources.dll"
Type: files; Name: "{app}\es\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\es\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\es\System.Xaml.resources.dll"
Type: files; Name: "{app}\es\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\es\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\es\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\es\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\es\WindowsBase.resources.dll"
Type: files; Name: "{app}\es\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\fr\PresentationCore.resources.dll"
Type: files; Name: "{app}\fr\PresentationFramework.resources.dll"
Type: files; Name: "{app}\fr\PresentationUI.resources.dll"
Type: files; Name: "{app}\fr\ReachFramework.resources.dll"
Type: files; Name: "{app}\fr\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\fr\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\fr\System.Xaml.resources.dll"
Type: files; Name: "{app}\fr\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\fr\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\fr\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\fr\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\fr\WindowsBase.resources.dll"
Type: files; Name: "{app}\fr\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\it\PresentationCore.resources.dll"
Type: files; Name: "{app}\it\PresentationFramework.resources.dll"
Type: files; Name: "{app}\it\PresentationUI.resources.dll"
Type: files; Name: "{app}\it\ReachFramework.resources.dll"
Type: files; Name: "{app}\it\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\it\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\it\System.Xaml.resources.dll"
Type: files; Name: "{app}\it\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\it\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\it\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\it\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\it\WindowsBase.resources.dll"
Type: files; Name: "{app}\it\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\ja\PresentationCore.resources.dll"
Type: files; Name: "{app}\ja\PresentationFramework.resources.dll"
Type: files; Name: "{app}\ja\PresentationUI.resources.dll"
Type: files; Name: "{app}\ja\ReachFramework.resources.dll"
Type: files; Name: "{app}\ja\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\ja\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\ja\System.Xaml.resources.dll"
Type: files; Name: "{app}\ja\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\ja\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\ja\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\ja\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\ja\WindowsBase.resources.dll"
Type: files; Name: "{app}\ja\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\ko\PresentationCore.resources.dll"
Type: files; Name: "{app}\ko\PresentationFramework.resources.dll"
Type: files; Name: "{app}\ko\PresentationUI.resources.dll"
Type: files; Name: "{app}\ko\ReachFramework.resources.dll"
Type: files; Name: "{app}\ko\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\ko\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\ko\System.Xaml.resources.dll"
Type: files; Name: "{app}\ko\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\ko\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\ko\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\ko\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\ko\WindowsBase.resources.dll"
Type: files; Name: "{app}\ko\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\pl\PresentationCore.resources.dll"
Type: files; Name: "{app}\pl\PresentationFramework.resources.dll"
Type: files; Name: "{app}\pl\PresentationUI.resources.dll"
Type: files; Name: "{app}\pl\ReachFramework.resources.dll"
Type: files; Name: "{app}\pl\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\pl\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\pl\System.Xaml.resources.dll"
Type: files; Name: "{app}\pl\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\pl\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\pl\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\pl\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\pl\WindowsBase.resources.dll"
Type: files; Name: "{app}\pl\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\pt-BR\PresentationCore.resources.dll"
Type: files; Name: "{app}\pt-BR\PresentationFramework.resources.dll"
Type: files; Name: "{app}\pt-BR\PresentationUI.resources.dll"
Type: files; Name: "{app}\pt-BR\ReachFramework.resources.dll"
Type: files; Name: "{app}\pt-BR\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\pt-BR\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\pt-BR\System.Xaml.resources.dll"
Type: files; Name: "{app}\pt-BR\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\pt-BR\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\pt-BR\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\pt-BR\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\pt-BR\WindowsBase.resources.dll"
Type: files; Name: "{app}\pt-BR\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\ru\PresentationCore.resources.dll"
Type: files; Name: "{app}\ru\PresentationFramework.resources.dll"
Type: files; Name: "{app}\ru\PresentationUI.resources.dll"
Type: files; Name: "{app}\ru\ReachFramework.resources.dll"
Type: files; Name: "{app}\ru\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\ru\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\ru\System.Xaml.resources.dll"
Type: files; Name: "{app}\ru\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\ru\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\ru\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\ru\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\ru\WindowsBase.resources.dll"
Type: files; Name: "{app}\ru\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\tr\PresentationCore.resources.dll"
Type: files; Name: "{app}\tr\PresentationFramework.resources.dll"
Type: files; Name: "{app}\tr\PresentationUI.resources.dll"
Type: files; Name: "{app}\tr\ReachFramework.resources.dll"
Type: files; Name: "{app}\tr\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\tr\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\tr\System.Xaml.resources.dll"
Type: files; Name: "{app}\tr\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\tr\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\tr\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\tr\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\tr\WindowsBase.resources.dll"
Type: files; Name: "{app}\tr\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\zh-Hans\PresentationCore.resources.dll"
Type: files; Name: "{app}\zh-Hans\PresentationFramework.resources.dll"
Type: files; Name: "{app}\zh-Hans\PresentationUI.resources.dll"
Type: files; Name: "{app}\zh-Hans\ReachFramework.resources.dll"
Type: files; Name: "{app}\zh-Hans\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\zh-Hans\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\zh-Hans\System.Xaml.resources.dll"
Type: files; Name: "{app}\zh-Hans\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\zh-Hans\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\zh-Hans\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\zh-Hans\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\zh-Hans\WindowsBase.resources.dll"
Type: files; Name: "{app}\zh-Hans\WindowsFormsIntegration.resources.dll"
Type: files; Name: "{app}\zh-Hant\PresentationCore.resources.dll"
Type: files; Name: "{app}\zh-Hant\PresentationFramework.resources.dll"
Type: files; Name: "{app}\zh-Hant\PresentationUI.resources.dll"
Type: files; Name: "{app}\zh-Hant\ReachFramework.resources.dll"
Type: files; Name: "{app}\zh-Hant\System.Windows.Controls.Ribbon.resources.dll"
Type: files; Name: "{app}\zh-Hant\System.Windows.Input.Manipulations.resources.dll"
Type: files; Name: "{app}\zh-Hant\System.Xaml.resources.dll"
Type: files; Name: "{app}\zh-Hant\UIAutomationClient.resources.dll"
Type: files; Name: "{app}\zh-Hant\UIAutomationClientSideProviders.resources.dll"
Type: files; Name: "{app}\zh-Hant\UIAutomationProvider.resources.dll"
Type: files; Name: "{app}\zh-Hant\UIAutomationTypes.resources.dll"
Type: files; Name: "{app}\zh-Hant\WindowsBase.resources.dll"
Type: files; Name: "{app}\zh-Hant\WindowsFormsIntegration.resources.dll"

[Files]
Source: "..\dist\Glance\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\Glance.App.exe"
Name: "{autoprograms}\{#AppName} tray app"; Filename: "{app}\Glance.Runner.exe"; Comment: "Shows your saved theme on the display"
Name: "{commonstartup}\{#AppName} tray app"; Filename: "{app}\Glance.Runner.exe"; Comment: "Shows your saved theme on the display"; Tasks: trayatsignin
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\Glance.App.exe"; Tasks: desktopicon

[Run]
; runasoriginaluser: start the tray app and the editor with the normal user token, not the installer's administrator one
Filename: "{app}\Glance.Runner.exe"; Flags: nowait runasoriginaluser skipifsilent; Tasks: trayatsignin
Filename: "{app}\Glance.App.exe"; Description: "Start Glance"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
; no recovery restart while the service is being removed (L4); net.exe waits until it has stopped (it blanks the display)
Filename: "{sys}\sc.exe"; Parameters: "failure GlanceService reset= 0 actions= """""; Flags: runhidden waituntilterminated; RunOnceId: "NoRestart"
Filename: "{sys}\net.exe"; Parameters: "stop GlanceService"; Flags: runhidden waituntilterminated; RunOnceId: "StopService"
Filename: "{sys}\sc.exe"; Parameters: "delete GlanceService"; Flags: runhidden waituntilterminated; RunOnceId: "DelService"
; the elevated sign-in task of Glance 0.1, in case it is still there
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""Glance Runner"" /F"; Flags: runhidden; RunOnceId: "DelTask"
Filename: "{sys}\taskkill.exe"; Parameters: "/IM Glance.App.exe /F"; Flags: runhidden; RunOnceId: "KillApp"
Filename: "{sys}\taskkill.exe"; Parameters: "/IM Glance.Runner.exe /F"; Flags: runhidden; RunOnceId: "KillRunner"
Filename: "{sys}\taskkill.exe"; Parameters: "/IM Glance.Service.exe /F"; Flags: runhidden; RunOnceId: "KillService"

[Code]
const
  GENERIC_READ = $80000000;
  GENERIC_WRITE = $40000000;
  OPEN_EXISTING = 3;
  // SECURITY_SQOS_PRESENT with SECURITY_ANONYMOUS (0): whoever serves the pipe can never act as this elevated installer
  SECURITY_SQOS_PRESENT = $00100000;
  INVALID_FILE_ATTRIBUTES = $FFFFFFFF;
  ERROR_SERVICE_DOES_NOT_EXIST = 1060;
  ERROR_SERVICE_ALREADY_RUNNING = 1056;
  ERROR_SERVICE_NOT_ACTIVE = 1062;

function CreateFileW(lpFileName: String; dwDesiredAccess, dwShareMode: Cardinal; lpSecurityAttributes: Integer;
  dwCreationDisposition, dwFlagsAndAttributes: Cardinal; hTemplateFile: Integer): Integer;
  external 'CreateFileW@kernel32.dll stdcall';
function WriteFile(hFile: Integer; const lpBuffer: AnsiString; nNumberOfBytesToWrite: Cardinal;
  var lpNumberOfBytesWritten: Cardinal; lpOverlapped: Integer): Boolean;
  external 'WriteFile@kernel32.dll stdcall';
function CloseHandle(hObject: Integer): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function WaitNamedPipeW(lpNamedPipeName: String; nTimeOut: Cardinal): Boolean;
  external 'WaitNamedPipeW@kernel32.dll stdcall';
function GetFileAttributesW(lpFileName: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function RunHidden(const Exe, Params: String): Integer;
var
  Code: Integer;
begin
  if not Exec(Exe, Params, '', SW_HIDE, ewWaitUntilTerminated, Code) then Code := -1;
  Log(Exe + ' ' + Params + ' -> ' + IntToStr(Code));
  Result := Code;
end;

function Sc(const Params: String): Integer;
begin
  Result := RunHidden(ExpandConstant('{sys}\sc.exe'), Params);
end;

// Shows (and logs) a step that failed, with its exit code (L4).
procedure ServiceStepFailed(const Step: String; Code: Integer);
begin
  Log('Service step failed: ' + Step + ' (exit code ' + IntToStr(Code) + ')');
  SuppressibleMsgBox('Glance could not ' + Step + ' (exit code ' + IntToStr(Code) + ').' + #13#10#13#10 +
    'The display and the full sensors need the Glance service. Restart Windows and run this setup again; if it keeps failing, ' +
    'the setup log in %TEMP% has the details.', mbError, MB_OK, IDOK);
end;

// tasklist always exits 0, so look for the name in its output; cmd /d skips the user's AutoRun commands
function IsRunning(const Image: String): Boolean;
begin
  Result := RunHidden(ExpandConstant('{cmd}'), '/d /s /c ""' + ExpandConstant('{sys}\tasklist.exe') + '" /FI "IMAGENAME eq ' + Image +
    '" /NH | "' + ExpandConstant('{sys}\find.exe') + '" /I "' + Image + '""') = 0;
end;

// Waits until no Glance.Service.exe runs any more (net.exe can give up before the service has stopped).
function WaitForServiceStopped(Seconds: Integer): Boolean;
var
  I: Integer;
begin
  for I := 1 to Seconds * 2 do
  begin
    if not IsRunning('Glance.Service.exe') then
    begin
      Result := True;
      Exit;
    end;
    Sleep(500);
  end;
  Result := not IsRunning('Glance.Service.exe');
end;

// Glance 0.1.1's runner runs elevated and listens on \\.\pipe\Glance.Runner.Control. Asking it to EXIT lets it blank the
// display before it closes; taskkill (in PrepareToInstall) is only the fallback.
procedure AskOldRunnerToExit();
var
  H, I: Integer;
  Written: Cardinal;
  Asked: Boolean;
begin
  Asked := False;
  if WaitNamedPipeW('\\.\pipe\Glance.Runner.Control', 2000) then
  begin
    H := CreateFileW('\\.\pipe\Glance.Runner.Control', GENERIC_READ or GENERIC_WRITE, 0, 0, OPEN_EXISTING, SECURITY_SQOS_PRESENT, 0);
    if H <> -1 then
    begin
      Asked := WriteFile(H, 'EXIT' + #10, 5, Written, 0);
      CloseHandle(H);
      Log('Asked the old Glance runner to exit: ' + IntToStr(Ord(Asked)));
    end;
  end;
  if Asked then
    for I := 1 to 25 do
    begin
      if not IsRunning('Glance.Runner.exe') then Exit;
      Sleep(200);
    end;
end;

// Glance 0.1's logon task starts Glance.Runner.exe with highest privileges and the user's environment; delete it and check (M3).
procedure RemoveOldTask();
begin
  RunHidden(ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "Glance Runner" /F');
  if RunHidden(ExpandConstant('{sys}\schtasks.exe'), '/Query /TN "Glance Runner"') = 0 then
    SuppressibleMsgBox('The "Glance Runner" sign-in task of Glance 0.1 could not be removed. It would start the Glance tray app ' +
      'with administrator rights. The Glance service removes it at its next start; you can also delete it in Task Scheduler.',
      mbError, MB_OK, IDOK);
end;

// An earlier Glance service (upgrade): no recovery restart, a clean stop (it blanks the display), and only then a kill (L4).
procedure StopOldService();
begin
  if Sc('query GlanceService') = ERROR_SERVICE_DOES_NOT_EXIST then Exit;
  Sc('failure GlanceService reset= 0 actions= ""');
  RunHidden(ExpandConstant('{sys}\net.exe'), 'stop GlanceService');
  if not WaitForServiceStopped(20) then
    RunHidden(ExpandConstant('{sys}\taskkill.exe'), '/IM Glance.Service.exe /F');   // no restart follows: the actions are off
end;

// Files cannot be replaced while Glance runs, so stop everything before installing or upgrading.
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  AskOldRunnerToExit();
  RemoveOldTask();
  StopOldService();
  RunHidden(ExpandConstant('{sys}\taskkill.exe'), '/IM Glance.App.exe /F');
  RunHidden(ExpandConstant('{sys}\taskkill.exe'), '/IM Glance.Runner.exe /F');
  Result := '';
end;

// H1: only SYSTEM and Administrators may change the program folder; users may read and run. Whatever the folder inherited
// before (other software can loosen Program Files rules), the explicit rules replace it; Windows passes them on to every file.
function LockInstallFolder(): Boolean;
var
  Code: Integer;
begin
  Code := RunHidden(ExpandConstant('{sys}\icacls.exe'), '"' + ExpandConstant('{app}') + '" /inheritance:r /grant:r ' +
    '*S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F *S-1-5-32-545:(OI)(CI)RX *S-1-15-2-1:(OI)(CI)RX');
  if Code = 0 then Code := RunHidden(ExpandConstant('{sys}\icacls.exe'), '"' + ExpandConstant('{app}') + '" /setowner *S-1-5-32-544 /T /C /Q');
  Result := Code = 0;
  if not Result then ServiceStepFailed('make the Glance folder changeable by administrators only', Code);
end;

// Creates (or updates) the service, its recovery actions, its permissions and privileges, then starts it. The binary path is
// quoted, so the space in "Program Files" can never be used to start another program. The service sets its own pre-shutdown
// timeout through the service API at start (L5).
procedure InstallService();
var
  Bin: String;
  Code: Integer;
begin
  if not LockInstallFolder() then Exit;   // never register a SYSTEM service in a folder users might change
  Bin := 'binPath= "\"' + ExpandConstant('{app}\Glance.Service.exe') + '\"" start= auto obj= LocalSystem DisplayName= "Glance display service"';
  if Sc('query GlanceService') = ERROR_SERVICE_DOES_NOT_EXIST then
    Code := Sc('create GlanceService ' + Bin)
  else
    Code := Sc('config GlanceService ' + Bin);
  if Code <> 0 then
  begin
    ServiceStepFailed('register the Glance service', Code);   // for example 1072: still marked for deletion until a restart
    Exit;
  end;
  Sc('description GlanceService "Drives the Glance USB display and reads the hardware sensors. Themes are drawn by the signed-in user''s Glance apps."');
  // Windows' default rules plus "start" (RP) for interactive users, so the editor starts it without a prompt; stopping needs an administrator
  Code := Sc('sdset GlanceService D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)');
  if Code <> 0 then ServiceStepFailed('set the Glance service''s permissions', Code);
  // L7: its own service SID, and only the privileges it needs (LocalSystem would otherwise keep every privilege)
  Code := Sc('sidtype GlanceService unrestricted');
  if Code <> 0 then ServiceStepFailed('set the Glance service''s SID type', Code);
  Code := Sc('privs GlanceService SeChangeNotifyPrivilege/SeCreateGlobalPrivilege');
  if Code <> 0 then ServiceStepFailed('limit the Glance service''s privileges', Code);
  // restart after a crash: 5 s, 10 s, then every minute; the count resets after a day
  Code := Sc('failure GlanceService reset= 86400 actions= restart/5000/restart/10000/restart/60000');
  if Code <> 0 then ServiceStepFailed('set the Glance service''s recovery actions', Code);
  Code := Sc('start GlanceService');
  if (Code <> 0) and (Code <> ERROR_SERVICE_ALREADY_RUNNING) then ServiceStepFailed('start the Glance service', Code);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then InstallService();
end;

// Removes the service's log, but never through a link: %ProgramData%\Glance could be a junction a user planted (N6).
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Dir: String;
  Attrs: Cardinal;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  Dir := ExpandConstant('{commonappdata}\Glance');
  Attrs := GetFileAttributesW(Dir);
  if (Attrs = INVALID_FILE_ATTRIBUTES) or ((Attrs and FILE_ATTRIBUTE_REPARSE_POINT) <> 0) then Exit;
  DeleteFile(Dir + '\service.log');
  DeleteFile(Dir + '\service.old.log');
  RemoveDir(Dir);
end;
