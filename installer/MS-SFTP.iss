#define AppVersion GetEnv("MS_SFTP_VERSION")
#define TargetArch GetEnv("MS_SFTP_RUNTIME")
#define PublishDir GetEnv("MS_SFTP_PUBLISH")
#define OutputDir GetEnv("MS_SFTP_OUTPUT")
#define Bootstrapper GetEnv("MS_SFTP_BOOTSTRAPPER")
#if AppVersion == "" || PublishDir == "" || OutputDir == "" || Bootstrapper == ""
  #error "Missing installer build environment"
#endif

#if TargetArch == "win-x64"
  #define ArchLabel "x64"
  #define Allowed "x64compatible"
#elif TargetArch == "win-x86"
  #define ArchLabel "x86"
  #define Allowed "x86compatible"
#elif TargetArch == "win-arm64"
  #define ArchLabel "ARM64"
  #define Allowed "arm64"
#else
  #error "Unsupported TargetArch"
#endif

[Setup]
AppId=MS-SFTP-{#TargetArch}
AppName=MS SFTP ({#ArchLabel})
AppVersion={#AppVersion}
AppPublisher=MS SFTP
DefaultDirName={localappdata}\Programs\MS SFTP ({#ArchLabel})
DefaultGroupName=MS SFTP ({#ArchLabel})
PrivilegesRequired=lowest
MinVersion=10.0.17763
ArchitecturesAllowed={#Allowed}
#if TargetArch == "win-x64" || TargetArch == "win-arm64"
ArchitecturesInstallIn64BitMode={#Allowed}
#endif
OutputDir={#OutputDir}
OutputBaseFilename=MS-SFTP-v{#AppVersion}-{#TargetArch}-Setup
SetupIconFile=..\Assets\MS-SFTP.ico
UninstallDisplayIcon={app}\MS-SFTP.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
DisableProgramGroupPage=yes
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#Bootstrapper}"; DestName: "WebView2Bootstrapper.exe"; Flags: dontcopy noencryption
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\MS SFTP"; Filename: "{app}\MS-SFTP.exe"
Name: "{autodesktop}\MS SFTP ({#ArchLabel})"; Filename: "{app}\MS-SFTP.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\MS-SFTP.exe"; Description: "Launch MS SFTP"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
const
  WebViewKey = 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function HasRuntime(RootKey: Integer): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(RootKey, WebViewKey, 'pv', Version);
  if Result then
    Result := (Version <> '') and (Version <> '0.0.0.0');
end;

function WebViewInstalled: Boolean;
begin
  Result := HasRuntime(HKCU) or HasRuntime(HKLM32) or HasRuntime(HKLM64);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
begin
  Result := '';
  if WebViewInstalled then Exit;
  if SuppressibleMsgBox('Microsoft Edge WebView2 Runtime is required. Install it now? An internet connection is needed.',
      mbConfirmation, MB_YESNO, IDYES) <> IDYES then
  begin
    Result := 'Install Microsoft Edge WebView2 Runtime before continuing.';
    Exit;
  end;
  try
    ExtractTemporaryFile('WebView2Bootstrapper.exe');
    if not Exec(ExpandConstant('{tmp}\WebView2Bootstrapper.exe'), '/silent /install',
        '', SW_HIDE, ewWaitUntilTerminated, ExitCode) then
      Result := 'Unable to start the WebView2 installer.'
    else if not WebViewInstalled then
      Result := Format('WebView2 installation did not complete (exit code %d). Install the runtime and retry.', [ExitCode]);
  except
    Result := 'Unable to prepare the WebView2 installer.';
  end;
end;
