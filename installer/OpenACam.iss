; OpenACam installer for Windows 11 (Inno Setup 6). Build it with installer\build.ps1, which publishes the
; files into ReleaseDir and passes the version.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef ReleaseDir
  #define ReleaseDir "..\artifacts\release"
#endif
; Google's official Android platform-tools. adb is downloaded at install time, not redistributed.
#define AdbUrl "https://dl.google.com/android/repository/platform-tools-latest-windows.zip"

[Setup]
AppId={{6F0B8E52-3C4D-4A7E-9B1F-2D5C8A9E4F31}
AppName=OpenACam
AppVersion={#AppVersion}
AppVerName=OpenACam {#AppVersion}
AppPublisher=OpenACam contributors
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\OpenACam
DefaultGroupName=OpenACam
DisableProgramGroupPage=yes
; The virtual camera is a COM server loaded by Windows services: it is registered machine-wide.
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; MFCreateVirtualCamera needs Windows 11.
MinVersion=10.0.22000
WizardStyle=modern
SetupIconFile=..\pc\src\OpenAcam.App\Assets\openacam.ico
UninstallDisplayIcon={app}\OpenAcam.exe
LicenseFile=..\LICENSE
OutputDir={#ReleaseDir}\..
OutputBaseFilename=OpenACam-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
en.UsbGroup=USB connections:
es.UsbGroup=Conexiones por USB:
en.DownloadAdb=Download adb (Android platform-tools) from Google
es.DownloadAdb=Descargar adb (platform-tools de Android) desde Google
en.AdbDownloadFailed=adb could not be downloaded (%1). OpenACam still works over Wi-Fi; for USB, install the Android platform-tools and run setup again.
es.AdbDownloadFailed=No se pudo descargar adb (%1). OpenACam funciona igual por Wi-Fi; para USB, instala las platform-tools de Android y vuelve a ejecutar el instalador.
en.DownloadingAdb=Downloading adb
es.DownloadingAdb=Descargando adb
en.DownloadingAdbDescription=The Android platform-tools from Google's servers, needed to connect the phone by USB.
es.DownloadingAdbDescription=Las platform-tools de Android desde los servidores de Google, necesarias para conectar el teléfono por USB.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "adb"; Description: "{cm:DownloadAdb}"; GroupDescription: "{cm:UsbGroup}"; Check: not AdbAvailable

[Files]
Source: "{#ReleaseDir}\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Registered on install, unregistered on uninstall. Frame Server may still hold it then: delete it at the next boot.
Source: "{#ReleaseDir}\virtual-camera\OpenAcam.VirtualCamera.dll"; DestDir: "{app}\VirtualCamera"; Flags: ignoreversion regserver restartreplace uninsrestartdelete
; The phone app; the PC app installs it over USB when the phone lacks it.
Source: "{#ReleaseDir}\OpenACam.apk"; DestDir: "{app}\phone"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Dirs]
Name: "{commonappdata}\OpenAcam\logs"

[Icons]
Name: "{autoprograms}\OpenACam"; Filename: "{app}\OpenAcam.exe"
Name: "{autodesktop}\OpenACam"; Filename: "{app}\OpenAcam.exe"; Tasks: desktopicon

[Run]
; The media source writes its log from Frame Server (LocalService, S-1-5-19) and its monitor (LocalSystem, S-1-5-18).
Filename: "{sys}\icacls.exe"; Parameters: """{commonappdata}\OpenAcam\logs"" /grant *S-1-5-19:(OI)(CI)M *S-1-5-18:(OI)(CI)M"; Flags: runhidden
Filename: "{app}\OpenAcam.exe"; Description: "{cm:LaunchProgram,OpenACam}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Releases the virtual camera DLL so it can be unregistered and deleted. Windows restarts the service on demand.
Filename: "{sys}\net.exe"; Parameters: "stop FrameServerMonitor /y"; Flags: runhidden; RunOnceId: "StopFrameServerMonitor"
Filename: "{sys}\net.exe"; Parameters: "stop FrameServer /y"; Flags: runhidden; RunOnceId: "StopFrameServer"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\adb"
Type: filesandordirs; Name: "{commonappdata}\OpenAcam"

[Code]
var
  DownloadPage: TDownloadWizardPage;

{ adb is already there: the Android SDK, or an earlier OpenACam install. }
function AdbAvailable: Boolean;
begin
  Result := FileExists(ExpandConstant('{localappdata}\Android\Sdk\platform-tools\adb.exe'))
    or FileExists(AddBackslash(WizardDirValue) + 'adb\adb.exe');
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(CustomMessage('DownloadingAdb'), CustomMessage('DownloadingAdbDescription'), nil);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpReady) and WizardIsTaskSelected('adb') then
  begin
    DownloadPage.Clear;
    DownloadPage.Add('{#AdbUrl}', 'platform-tools.zip', '');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
      except
        { Not fatal: Wi-Fi works without adb. }
        if not DownloadPage.AbortedByUser then
          SuppressibleMsgBox(FmtMessage(CustomMessage('AdbDownloadFailed'), [GetExceptionMessage]), mbError, MB_OK, IDOK);
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

{ Frame Server keeps the virtual camera DLL loaded; stop it so an update can replace the file. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\net.exe'), 'stop FrameServerMonitor /y', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\net.exe'), 'stop FrameServer /y', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;

// Unpacks adb.exe and its two DLLs (plus Google's notice) from the downloaded platform-tools into the app's adb folder.
procedure InstallAdb;
var
  ResultCode: Integer;
  Zip, Unpacked, Target: String;
begin
  Zip := ExpandConstant('{tmp}\platform-tools.zip');
  if not FileExists(Zip) then Exit;
  Unpacked := ExpandConstant('{tmp}\platform-tools-unpacked');
  Exec('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -Command "Expand-Archive -LiteralPath ''' + Zip
    + ''' -DestinationPath ''' + Unpacked + ''' -Force"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Target := ExpandConstant('{app}\adb');
  ForceDirectories(Target);
  CopyFile(Unpacked + '\platform-tools\adb.exe', Target + '\adb.exe', False);
  CopyFile(Unpacked + '\platform-tools\AdbWinApi.dll', Target + '\AdbWinApi.dll', False);
  CopyFile(Unpacked + '\platform-tools\AdbWinUsbApi.dll', Target + '\AdbWinUsbApi.dll', False);
  CopyFile(Unpacked + '\platform-tools\NOTICE.txt', Target + '\NOTICE.txt', False);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('adb') then InstallAdb;
end;
