; Windows installer (Inno Setup 6). Built by scripts/publish.ps1 after dotnet publish:
;   ISCC.exe /DAppVersion=1.0.0 /DSourceDir=<folder containing Branches.exe> /DOutputDir=<artifacts> Branches.iss
; Installs for the current user by default (%LocalAppData%\Programs\Branches) without requesting administrator privileges.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\artifacts\Branches-win-x64-portable"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts"
#endif

[Setup]
; Do not change AppId: the installer uses it to find the previous version during upgrades.
AppId={{20A9E579-15EB-4300-9097-FFED587B2268}
AppName=Branches
AppVersion={#AppVersion}
AppVerName=Branches {#AppVersion}
AppPublisher=Dmitry Perepelkin
DefaultDirName={autopf}\Branches
DefaultGroupName=Branches
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; While Branches is running (including minimized to the tray), the installer asks to close it. The name is SingleInstance.MutexName.
AppMutex=Branches.SingleInstance
CloseApplications=yes
SetupIconFile=..\..\src\Branches.App\Assets\app.ico
UninstallDisplayIcon={app}\Branches.exe
UninstallDisplayName=Branches
OutputDir={#OutputDir}
OutputBaseFilename=Branches-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
; Inno draws the windows11 style itself: at 150% scale, native modern-style checkboxes are clipped on the left and the second task's label
; disappears. dynamic selects a light or dark appearance to match Windows.
WizardStyle=modern dynamic windows11
ShowLanguageDialog=auto

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
english.StartupGroup=Startup:
russian.StartupGroup=Запуск:
german.StartupGroup=Start:
spanish.StartupGroup=Inicio:
english.AutoStart=Start Branches in the tray when I sign in to Windows
russian.AutoStart=Запускать Branches в трее при входе в Windows
german.AutoStart=Branches beim Anmelden bei Windows im Infobereich starten
spanish.AutoStart=Iniciar Branches en la bandeja al iniciar sesión en Windows

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "{cm:AutoStart}"; GroupDescription: "{cm:StartupGroup}"

[Files]
Source: "{#SourceDir}\Branches.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Branches"; Filename: "{app}\Branches.exe"
Name: "{autodesktop}\Branches"; Filename: "{app}\Branches.exe"; Tasks: desktopicon

[Registry]
; Autostart minimized to the tray (Program.TrayArgument). HKA is HKCU for a per-user install and HKLM for all users.
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Branches"; \
    ValueData: """{app}\Branches.exe"" --tray"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\Branches.exe"; Description: "{cm:LaunchProgram,Branches}"; Flags: nowait postinstall skipifsilent
