; ---------------------------------------------------------------------------
;  QSPacket: an offline Windows installer.
;
;  Everything needed to run the node with no network travels inside this file:
;  the self-contained application (which carries the .NET runtime), the
;  smallest assistant model, and the Dire Wolf soundcard modem with its CM108
;  PTT helper and data files.
;
;  The assistant model is the one thing a sysop may want bigger. That page
;  offers three choices: keep the included smallest model, fetch one of the
;  other recommended models on the first start of the program, or point at a
;  GGUF already on this computer.
;
;  Written for Inno Setup 6. Build script: packaging/windows/build-installer.ps1
; ---------------------------------------------------------------------------

#ifndef AppVersion
  #define AppVersion "0.1.0-dev"
#endif

; Windows file version: four numbers only, so a release candidate cannot say
; "0.1.0-rc2" here.
#ifndef FileVersion
  #define FileVersion "0.1.0.0"
#endif

; The published application folder, already holding models\ and direwolf\.
#ifndef PayloadDir
  #define PayloadDir "..\..\out\installer-payload"
#endif

#ifndef OutputDir
  #define OutputDir "..\..\out"
#endif

; 0 when the build left the model out, so the page must not offer it.
#ifndef ModelIncluded
  #define ModelIncluded "1"
#endif

#ifndef BaseModelName
  #define BaseModelName "Qwen2.5 0.5B Instruct"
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
// ---------------------------------------------------------------- model pages
//
// Three choices on the first page. Choosing "fetch" or "use a file" opens one
// more page for that answer, and the page that does not apply is skipped.
//
// The catalogue order here matches Setup -> Models. Gemma is listed because it
// can be downloaded on request; its terms are shown at download time and its
// weights are never carried in this installer.
const
  ChoiceIncluded = 0;
  ChoiceDownload = 1;
  ChoiceFile = 2;

var
  ModelPage: TInputOptionWizardPage;
  DownloadPage: TInputOptionWizardPage;
  FilePage: TInputFileWizardPage;
  ModelIds: TArrayOfString;

procedure CreateModelPages;
begin
  ModelPage := CreateInputOptionPage(wpSelectTasks,
    'Assistant model',
    'Choose which assistant model to install',
    'The model is used only by the optional assistant. The node, the BBS and the modem run with no model at all.',
    True, False);

  if '{#ModelIncluded}' = '1' then
    ModelPage.Add('Keep the included model ({#BaseModelName}, about 469 MB). It works with no network.')
  else
    ModelPage.Add('Install with no assistant model. One can be added later in Setup -> Models.');
  ModelPage.Add('Fetch another recommended model after installing. This answer needs an internet connection.');
  ModelPage.Add('Use a model file already on this computer (a .gguf file).');
  ModelPage.Values[ChoiceIncluded] := True;
  ModelPage.Values[ChoiceDownload] := False;
  ModelPage.Values[ChoiceFile] := False;

  DownloadPage := CreateInputOptionPage(ModelPage.ID,
    'Model to fetch',
    'Choose the model to download on the first start',
    'Nothing is downloaded by this installer. The program fetches the model on its first start, checks the pinned SHA-256, and then uses that file.',
    True, False);
  DownloadPage.Add('Qwen2.5 1.5B Instruct (1.1 GB). The model this package used before.');
  DownloadPage.Add('Qwen3 1.7B (1.1 GB). The most reliable of the four at following a short request.');
  DownloadPage.Add('Gemma 3 1B (809 MB). The Gemma Terms of Use are shown at download.');
  DownloadPage.Values[0] := True;
  DownloadPage.Values[1] := False;
  DownloadPage.Values[2] := False;

  FilePage := CreateInputFilePage(DownloadPage.ID,
    'Model file',
    'Choose the model file to copy in',
    'The file is copied into the program''s models folder and named in LLMMODEL, so it is the model the assistant uses.');
  FilePage.Add('&Model file:', 'GGUF model|*.gguf|All files|*.*', '.gguf');

  SetArrayLength(ModelIds, 3);
  ModelIds[0] := 'qwen2.5-1.5b-instruct-q4_k_m';
  ModelIds[1] := 'qwen3-1.7b-q4_k_m';
  ModelIds[2] := 'gemma-3-1b-it-q4_k_m';
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if ModelPage = nil then exit;

  if PageID = DownloadPage.ID then
    Result := ModelPage.SelectedValueIndex <> ChoiceDownload
  else if PageID = FilePage.ID then
    Result := ModelPage.SelectedValueIndex <> ChoiceFile;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if ModelPage = nil then exit;

  // A typed path may use a constant such as {sd}; the page accepts it, and the
  // file is checked once the constant is expanded.
  if CurPageID = FilePage.ID then
  begin
    if not FileExists(ExpandConstant(FilePage.Values[0])) then
    begin
      MsgBox('That file was not found. Type the full path to a .gguf file, or go back and pick one of the other answers.', mbError, MB_OK);
      Result := False;
    end;
  end;
end;

// The note the program reads on its next start: a catalogue id to fetch, or
// "file:<name>" for a model copied in here.
procedure WriteNote(const Value: string);
var
  Folder: string;
begin
  Folder := ExpandConstant('{userappdata}\QSPacket');
  ForceDirectories(Folder);
  if not SaveStringToFile(Folder + '\model-to-install.txt', Value + #13#10, False) then
    MsgBox('The model choice could not be saved. Choose the model in Setup -> Models after the first start.', mbError, MB_OK);
end;

procedure CopyChosenFile;
var
  Source, Target: string;
begin
  Source := ExpandConstant(FilePage.Values[0]);
  ForceDirectories(ExpandConstant('{app}\models'));
  Target := ExpandConstant('{app}\models\') + ExtractFileName(Source);
  if not FileCopy(Source, Target, False) then
  begin
    MsgBox('The model file could not be copied to ' + Target + '. Copy it there yourself, or choose the model in Setup -> Models.', mbError, MB_OK);
    exit;
  end;

  WriteNote('file:' + Target);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then exit;
  if ModelPage = nil then exit;

  if ModelPage.SelectedValueIndex = ChoiceDownload then
    WriteNote(ModelIds[DownloadPage.SelectedValueIndex])
  else if ModelPage.SelectedValueIndex = ChoiceFile then
    CopyChosenFile;
end;

// The welcome page says what this install carries, so the answer on the next
// page is understood before it is made.
procedure InitializeWizard;
var
  Note: string;
begin
  Note := 'QSPacket is installed with everything it needs offline:' + #13#10 +
          '  - the application and the .NET runtime it runs on' + #13#10 +
          '  - the Dire Wolf soundcard modem, with its CM108 PTT helper' + #13#10;
  if '{#ModelIncluded}' = '1' then
    Note := Note + '  - the smallest assistant model ({#BaseModelName}, about 469 MB)' + #13#10;
  Note := Note + #13#10 +
          'A larger assistant model, or your own, can be chosen on the next page or later in ' +
          'Setup -> Models.';
  WizardForm.WelcomeLabel2.Caption := WizardForm.WelcomeLabel2.Caption + #13#10#13#10 + Note;

  CreateModelPages;
end;
