; Собирается скриптом build.ps1, который передаёт AppVersion, SourceFolder и OutputFolder.

#define AppName "SLOP"
#define AppExe "SLOP.exe"

[Setup]
AppId={{A2F327ED-906D-47D2-B0E7-763916E5C0CF}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=SLOP
AppMutex=SLOP-running
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\SLOP
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=no
; Права администратора не нужны: по умолчанию ставится для текущего пользователя.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\Slop.App\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir={#OutputFolder}
OutputBaseFilename=SLOP-Setup-{#AppVersion}

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; Файлы прошлой версии, которых нет в новой, не должны остаться рядом.
Type: filesandordirs; Name: "{app}\ui"

[Files]
; Библиотеки распознавания речи приходят для всех систем, а приложение работает только на 64-разрядной Windows.
Source: "{#SourceFolder}\*"; DestDir: "{app}"; Excludes: "*.xml,\runtimes\win-arm64,\runtimes\win-x86,\runtimes\vulkan\linux-*"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
; Имя unins000.exe ничего не говорит пользователю, поэтому рядом лежит понятный ярлык.
Name: "{app}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Parameters: "{code:LaunchParameters}"; Flags: nowait postinstall skipifsilent

[Code]
const
  UninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall';

var
  ServerPage: TInputOptionWizardPage;

function IsSameProgram(DisplayName, Name: String): Boolean;
begin
  // «Jan» подходит к «Jan» и «Jan 0.7», но не к «January».
  Result := (CompareText(DisplayName, Name) = 0) or (Pos(Lowercase(Name) + ' ', Lowercase(DisplayName)) = 1);
end;

function IsListedIn(RootKey: Integer; Name: String): Boolean;
var
  Keys: TArrayOfString;
  DisplayName: String;
  I: Integer;
begin
  Result := False;
  if RegGetSubkeyNames(RootKey, UninstallKey, Keys) then
  begin
    for I := 0 to GetArrayLength(Keys) - 1 do
    begin
      if RegQueryStringValue(RootKey, UninstallKey + '\' + Keys[I], 'DisplayName', DisplayName) and IsSameProgram(DisplayName, Name) then
      begin
        Result := True;
      end;
    end;
  end;
end;

function IsInstalled(Name: String): Boolean;
begin
  Result := IsListedIn(HKCU, Name) or IsListedIn(HKLM64, Name) or IsListedIn(HKLM32, Name);
end;

function IsInPath(FileName: String): Boolean;
begin
  Result := FileSearch(FileName, GetEnv('PATH')) <> '';
end;

// Программа, которая умеет запускать модели: Ollama или то, что приложение подключает вместо неё.
function HasModelServer: Boolean;
begin
  Result := FileExists(ExpandConstant('{localappdata}\Programs\Ollama\ollama.exe'))
    or FileExists(ExpandConstant('{commonpf64}\Ollama\ollama.exe'))
    or IsInPath('ollama.exe') or IsInPath('llama-server.exe') or IsInPath('koboldcpp.exe')
    or IsInstalled('Ollama') or IsInstalled('LM Studio') or IsInstalled('Jan') or IsInstalled('GPT4All');
end;

procedure InitializeWizard;
begin
  ServerPage := CreateInputOptionPage(
    wpSelectTasks,
    'Программа для запуска моделей',
    'На этом компьютере нет ни Ollama, ни похожей программы',
    'SLOP показывает чат и управляет моделями, а вычисления выполняет отдельная программа. '
      + 'Без неё локальные модели не заработают, останутся только облачные.' + #13#10 + #13#10
      + 'Рекомендуем Ollama: она бесплатная, с открытым кодом и сама распределяет модель между видеокартой и ОЗУ. '
      + 'Загрузка займёт около 2 ГБ с ollama.com, подпись установщика будет проверена. Права администратора не нужны.',
    True,
    False);
  ServerPage.Add('Установить Ollama при первом запуске');
  ServerPage.Add('Не сейчас: установить позже можно на странице «Система»');
  ServerPage.SelectedValueIndex := 0;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  // Параметр нужен для проверки мастера на компьютере, где Ollama уже есть.
  Result := (PageID = ServerPage.ID) and (ExpandConstant('{param:AssumeNoServer|0}') <> '1') and HasModelServer;
end;

function LaunchParameters(Param: String): String;
begin
  Result := '';
  if not ShouldSkipPage(ServerPage.ID) and (ServerPage.SelectedValueIndex = 0) then
  begin
    Result := '--setup-ollama';
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataFolder: String;
begin
  DataFolder := ExpandConstant('{localappdata}\SLOP');
  if (CurUninstallStep = usPostUninstall) and DirExists(DataFolder) and not UninstallSilent then
  begin
    if MsgBox('Удалить также чаты, вложения и настройки?' + #13#10 + #13#10
      + 'Ollama, скачанные модели и папка базы знаний в «Документах» останутся в любом случае.',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      DelTree(DataFolder, True, True, True);
    end;
  end;
end;
