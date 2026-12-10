; ---------------------------------------------------------------------------
;  QSPacket: an offline Windows installer.
;
;  Everything the node needs on a machine with no network is inside this file:
;  the self-contained application, the assistant's base model, and the Dire Wolf
;  soundcard modem (with its CM108 PTT helper and data files). A sysop who wants
;  another assistant model uses Setup -> Models inside the app, which downloads
;  only what they ask for.
;
;  Written for Inno Setup 6. One install, no separate runtimes to find: the
;  .NET runtime travels inside the application folder.
;
;  Build script: packaging/windows/build-installer.ps1
;  It passes everything below on the ISCC command line, so this file holds no
;  version number and no paths that go stale.
; ---------------------------------------------------------------------------

#ifndef AppVersion
  #define AppVersion "0.1.0-dev"
#endif

; Windows file version: four numbers only, so a release candidate cannot say
; "0.1.0-rc2" here.
#ifndef FileVersion
  #define FileVersion "0.1.0.0"
#endif

; The published application folder, already containing models\ and direwolf\.
#ifndef PayloadDir
  #define PayloadDir "..\..\out\installer-payload"
#endif

#ifndef OutputDir
  #define OutputDir "..\..\out"
#endif

#ifndef ModelIncluded
  #define ModelIncluded "1"
#endif

[Setup]
AppId={{8E2C4B71-9F4A-4B2E-9C39-6C7B5D1A2F04}
AppName=QSPacket
AppVersion={#AppVersion}
AppVerName=QSPacket {#AppVersion}
AppPublisher=QSPacket Project
AppPublisherURL=https://github.com/Rob277/QSPacket
AppSupportURL=https://github.com/Rob277/QSPacket/issues
AppUpdatesURL=https://github.com/Rob277/QSPacket/releases
VersionInfoVersion={#FileVersion}
DefaultDirName={autopf}\QSPacket
DefaultGroupName=QSPacket
DisableProgramGroupPage=yes
; A node's settings live in %APPDATA%\QSPacket, never in the program folder, so
; a per-user install needs no administrator rights at all.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=qspacket.ico
UninstallDisplayIcon={app}\QSPacket.exe
UninstallDisplayName=QSPacket {#AppVersion}
LicenseFile=..\..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=qspacket-{#AppVersion}-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The disk-space page would only say what the file is already sized for.
DisableReadyPage=no
; Assistant weights are large; keep the progress text honest about it.
ShowLanguageDialog=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: checkedonce
Name: "autostart"; Description: "Start QSPacket when this computer starts"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
; The application, with its model and its modem, is already laid out in the
; payload folder by the build script.
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\QSPacket"; Filename: "{app}\QSPacket.exe"; WorkingDir: "{app}"
Name: "{group}\QSPacket folder"; Filename: "{app}"
Name: "{autodesktop}\QSPacket"; Filename: "{app}\QSPacket.exe"; WorkingDir: "{app}"; Tasks: desktopicon
Name: "{userstartup}\QSPacket"; Filename: "{app}\QSPacket.exe"; WorkingDir: "{app}"; Tasks: autostart

[Run]
Filename: "{app}\QSPacket.exe"; Description: "Start QSPacket now"; Flags: nowait postinstall skipifsilent
Filename: "{app}\direwolf\LICENSE"; Description: "Read the Dire Wolf licence (GPL-2.0)"; Flags: shellexec nowait postinstall skipifsilent unchecked

[UninstallDelete]
; Nothing outside {app} is touched: the node's settings, mail and licences stay
; in %APPDATA%\QSPacket, so an uninstall never destroys a sysop's mailbox.
Type: filesandordirs; Name: "{app}"

[Code]
// A first-run note that names what was installed, so the sysop does not have to
// guess whether the model and the modem are there.
procedure InitializeWizard;
var
  Note: string;
begin
  Note := 'QSPacket is installed with everything it needs offline:' + #13#10 +
          '  - the application and the .NET runtime it runs on' + #13#10 +
          '  - the Dire Wolf soundcard modem, with its CM108 PTT helper' + #13#10;
  if '{#ModelIncluded}' = '1' then
    Note := Note + '  - the base assistant model (about 1.1 GB)' + #13#10;
  Note := Note + #13#10 +
          'Other assistant models, or your own, can be chosen inside the app in Setup -> Models. ' +
          'Nothing else is downloaded to start the node.';
  WizardForm.WelcomeLabel2.Caption := WizardForm.WelcomeLabel2.Caption + #13#10#13#10 + Note;
end;
