; Compile with Inno Setup 6 after publishing to artifacts\beta4.
[Setup]
AppId=AllyFlow.Windows.x64
AppName=Ally Flow
AppVersion=0.1.0-beta.4
AppPublisher=Ally Flow
DefaultDirName={localappdata}\Programs\Ally Flow
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
DisableProgramGroupPage=yes
DisableDirPage=yes
OutputDir=artifacts
OutputBaseFilename=AllyFlow-Setup-x64
SetupIconFile=src\AllyFlow.App\AllyFlow.ico
UninstallDisplayIcon={app}\AllyFlow.App.exe
WizardStyle=modern
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=no
AppMutex=Local\AllyFlow.App.SingleInstance

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "artifacts\beta4\*"; Excludes: "*.pdb"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "artifacts\PresentMon-LICENSE.txt"; DestDir: "{app}"
Source: "native\third_party\ADLX\ADLX SDK License Agreement.pdf"; DestDir: "{app}"
Source: "{#GetEnv('ALLYFLOW_CRT')}\*.dll"; DestDir: "{app}"

[Icons]
Name: "{userprograms}\Ally Flow"; Filename: "{app}\AllyFlow.App.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\Ally Flow"; Filename: "{app}\AllyFlow.App.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\AllyFlow.App.exe"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,Ally Flow}"; Flags: nowait postinstall skipifsilent
