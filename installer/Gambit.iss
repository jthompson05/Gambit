; Gambit's setup program (Inno Setup 6). GitHub Actions builds it for each release; see
; .github/workflows/build.yml. To build it yourself, publish Gambit to ..\out\Gambit first, then:
;   iscc /DAppVersion=1.0.0 installer\Gambit.iss
;
; Installs for the current user only (no administrator prompt) into
; %LOCALAPPDATA%\Programs\Gambit, the same folder install.ps1 uses, with a Start menu shortcut
; and an entry in Settings > Apps that uninstalls it. Your sign-in and settings live in
; %LOCALAPPDATA%\Gambit and are kept when you update or uninstall.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\out\Gambit"
#endif
#define AppUrl "https://github.com/jthompson05/Gambit"

[Setup]
AppId={{6F1C3B2E-8A4D-4C7B-9E21-5D0A7F3C9B64}
AppName=Gambit
AppVersion={#AppVersion}
AppVerName=Gambit {#AppVersion}
AppPublisher=Gambit (unofficial Chess.com app)
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
AppComments=Unofficial Chess.com desktop app
DefaultDirName={localappdata}\Programs\Gambit
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\dist
OutputBaseFilename=Gambit-Setup-{#AppVersion}-x64
SetupIconFile=..\Assets\Gambit.ico
UninstallDisplayIcon={app}\Gambit.exe
UninstallDisplayName=Gambit
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Gambit"; Filename: "{app}\Gambit.exe"; Comment: "Unofficial Chess.com desktop app"
Name: "{userdesktop}\Gambit"; Filename: "{app}\Gambit.exe"; Comment: "Unofficial Chess.com desktop app"; Tasks: desktopicon

[Run]
Filename: "{app}\Gambit.exe"; Description: "Open Gambit"; Flags: nowait postinstall skipifsilent
