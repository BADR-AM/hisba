#ifndef MyAppVersion
  #define MyAppVersion "4.4.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish\win-x64-sc"
#endif
#ifndef OutputDirPath
  #define OutputDirPath "..\dist"
#endif

[Setup]
AppId={{8F4C7A2D-4B8F-4A1E-9C1B-5D43F8B21A60}
AppMutex=Local\Hisba_BuffetManager_SingleInstance
AppName=حِسبة | HISBA
AppVerName=حِسبة {#MyAppVersion}
AppVersion={#MyAppVersion}
AppPublisher=BADR-AM
AppPublisherURL=https://github.com/BADR-AM/hisba
AppSupportURL=https://github.com/BADR-AM/hisba/issues
AppUpdatesURL=https://github.com/BADR-AM/hisba/releases
DefaultDirName={autopf}\Hisba
DefaultGroupName=حِسبة (Hisba)
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir={#OutputDirPath}
OutputBaseFilename=Hisba-Setup-{#MyAppVersion}-win-x64
SetupIconFile=..\src\BuffetManager.App\Resources\Hisba.ico
UninstallDisplayIcon={app}\Hisba.exe
UninstallDisplayName=حِسبة | HISBA {#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=yes
RestartApplications=yes
ShowLanguageDialog=auto

[Languages]
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
Type: files; Name: "{app}\MklImports.dll"
Type: files; Name: "{app}\Microsoft.ML.*.dll"
Type: files; Name: "{app}\EchoSharp*.dll"
Type: files; Name: "{app}\OpenTK.*.dll"
Type: files; Name: "{app}\glfw3.dll"
Type: files; Name: "{app}\ggml-metal.metal"
Type: files; Name: "{app}\*.pdb"
Type: filesandordirs; Name: "{app}\runtimes\linux-arm"
Type: filesandordirs; Name: "{app}\runtimes\linux-arm64"
Type: filesandordirs; Name: "{app}\runtimes\linux-x64"
Type: filesandordirs; Name: "{app}\runtimes\macos-arm64"
Type: filesandordirs; Name: "{app}\runtimes\macos-x64"
Type: filesandordirs; Name: "{app}\runtimes\win-arm64"
Type: filesandordirs; Name: "{app}\runtimes\win-x86"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autodesktop}\حِسبة (Hisba)"; Filename: "{app}\Hisba.exe"; IconFilename: "{app}\Hisba.exe"; Comment: "نظام حِسبة لإدارة الحسابات والتربيح"; Tasks: desktopicon
Name: "{group}\حِسبة (Hisba)"; Filename: "{app}\Hisba.exe"; IconFilename: "{app}\Hisba.exe"
Name: "{group}\إلغاء تثبيت حِسبة"; Filename: "{uninstallexe}"

[Run]
Filename: "netsh"; Parameters: "advfirewall firewall delete rule name=""Hisba Local Sync"""; Flags: runhidden; Check: IsAdminInstallMode
Filename: "netsh"; Parameters: "advfirewall firewall add rule name=""Hisba Local Sync"" dir=in action=allow program=""{app}\Hisba.exe"" enable=yes profile=any"; Flags: runhidden; Check: IsAdminInstallMode
Filename: "netsh"; Parameters: "advfirewall firewall delete rule name=""Hisba Local Sync Port 8080"""; Flags: runhidden; Check: IsAdminInstallMode
Filename: "netsh"; Parameters: "advfirewall firewall add rule name=""Hisba Local Sync Port 8080"" dir=in action=allow protocol=TCP localport=8080 enable=yes profile=any"; Flags: runhidden; Check: IsAdminInstallMode
Filename: "{app}\Hisba.exe"; Description: "{cm:LaunchProgram,حِسبة}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "netsh"; Parameters: "advfirewall firewall delete rule name=""Hisba Local Sync"""; Flags: runhidden; Check: IsAdminInstallMode; RunOnceId: "RemoveHisbaFwApp"
Filename: "netsh"; Parameters: "advfirewall firewall delete rule name=""Hisba Local Sync Port 8080"""; Flags: runhidden; Check: IsAdminInstallMode; RunOnceId: "RemoveHisbaFwPort"
