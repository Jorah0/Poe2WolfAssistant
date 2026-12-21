; PoE2 Assistant installer (Inno Setup 6). Build with build-installer.ps1, which publishes the app first.
; Per-user install, no admin rights. Nothing is written into the Path of Exile 2 folder.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define AppName "PoE2 Assistant"
#define AppExe "Poe2Assistant.exe"

[Setup]
AppId={{6F1B2E8A-4C1D-4E7B-9A3E-2B5D7C9E0F41}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppName}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\artifacts
OutputBaseFilename=Poe2Assistant-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#AppExe}
; Ask to close a running copy before upgrading or uninstalling (the app's single-instance mutex).
AppMutex=Local\Poe2Assistant.SingleInstance
CloseApplications=yes
InfoAfterFile=after-install.txt

[Tasks]
Name: "startup"; Description: "Start with Windows (waits in the tray; the overlay appears while Path of Exile 2 is running)"
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "ollamapull"; Description: "Download the local AI model now (gemma3:12b, about 8 GB, needs Ollama)"; Check: OllamaInstalled

[Files]
Source: "..\artifacts\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; \
  ValueData: """{app}\{#AppExe}"" --tray"; Tasks: startup; Flags: uninsdeletevalue

[Run]
Filename: "{cmd}"; Parameters: "/c ollama pull gemma3:12b"; StatusMsg: "Downloading the local AI model (gemma3:12b)…"; \
  Tasks: ollamapull; Flags: waituntilterminated
Filename: "{app}\{#AppExe}"; Description: "Start {#AppName} now"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{cmd}"; Parameters: "/c taskkill /im {#AppExe} /f"; Flags: runhidden; RunOnceId: "StopApp"

[Code]
var
  GamePage: TInputDirWizardPage;

function OllamaInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{localappdata}\Programs\Ollama\ollama.exe'))
         or FileExists(ExpandConstant('{commonpf}\Ollama\ollama.exe'));
end;

function HasClientLog(Dir: String): Boolean;
begin
  Result := (Dir <> '') and FileExists(AddBackslash(Dir) + 'logs\Client.txt');
end;

{ Every Steam library from libraryfolders.vdf ("path" lines), then the standalone client. }
function FindGameDir: String;
var
  Steam, Line, P: String;
  Lines: TArrayOfString;
  I, Q: Integer;
begin
  Result := '';
  if RegQueryStringValue(HKCU, 'Software\Valve\Steam', 'SteamPath', Steam) then
  begin
    StringChangeEx(Steam, '/', '\', True);
    P := AddBackslash(Steam) + 'steamapps\common\Path of Exile 2';
    if HasClientLog(P) then begin Result := P; exit; end;
    if LoadStringsFromFile(AddBackslash(Steam) + 'steamapps\libraryfolders.vdf', Lines) then
      for I := 0 to GetArrayLength(Lines) - 1 do
      begin
        Line := Trim(Lines[I]);
        if Pos('"path"', Line) = 1 then
        begin
          Line := Trim(Copy(Line, 7, Length(Line)));           { "D:\\SteamLibrary" }
          Q := Length(Line);
          if (Q > 2) and (Line[1] = '"') and (Line[Q] = '"') then
          begin
            Line := Copy(Line, 2, Q - 2);
            StringChangeEx(Line, '\\', '\', True);
            P := AddBackslash(Line) + 'steamapps\common\Path of Exile 2';
            if HasClientLog(P) then begin Result := P; exit; end;
          end;
        end;
      end;
  end;
  P := ExpandConstant('{commonpf32}\Grinding Gear Games\Path of Exile 2');
  if HasClientLog(P) then Result := P;
end;

procedure InitializeWizard;
begin
  GamePage := CreateInputDirPage(wpSelectTasks, 'Path of Exile 2 folder',
    'Where is Path of Exile 2 installed?',
    'The assistant reads the game''s log (logs\Client.txt) from this folder. It never changes anything in it.' + #13#10 +
    'Leave it as found, or browse to the folder that contains PathOfExile.exe and the logs folder.',
    False, '');
  GamePage.Add('');
  GamePage.Values[0] := FindGameDir;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = GamePage.ID) and (GamePage.Values[0] <> '') and not HasClientLog(GamePage.Values[0]) then
    Result := MsgBox('No logs\Client.txt in that folder yet (it appears after the game''s first launch).' + #13#10 +
      'Use this folder anyway?', mbConfirmation, MB_YESNO) = IDYES;
end;

function JsonEscape(S: String): String;
begin
  Result := S;
  StringChangeEx(Result, '\', '\\', True);
  StringChangeEx(Result, '"', '\"', True);
end;

{ First install only: seed settings.json with the game folder. An existing settings file is never touched. }
procedure CurStepChanged(CurStep: TSetupStep);
var
  Dir, SettingsFile: String;
begin
  if (CurStep = ssPostInstall) and (GamePage.Values[0] <> '') then
  begin
    Dir := ExpandConstant('{userappdata}\Poe2Assistant');
    SettingsFile := Dir + '\settings.json';
    if not FileExists(SettingsFile) then
    begin
      ForceDirectories(Dir);
      SaveStringToFile(SettingsFile, '{ "GamePath": "' + JsonEscape(GamePage.Values[0]) + '" }', False);
    end;
  end;
end;
