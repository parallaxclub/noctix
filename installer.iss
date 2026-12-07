; NOCTIX installer — Inno Setup 6
; Собирается через make-installer.bat

#define MyAppName "NOCTIX"
#define MyAppVersion "0.2.0"
#define MyAppPublisher "PARALLAX CLUB"
#define MyAppExeName "NOCTIX.exe"

[Setup]
AppId={{A441D525-5047-4B13-8EF1-C8C39C38569F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright=© 2026 {#MyAppPublisher}
AppComments=Чёрно-белый хаб для музыки, Discord, сайтов и игр

; Что видно в свойствах установщика
VersionInfoVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} Setup
VersionInfoCopyright=© 2026 {#MyAppPublisher}

; Путь установки: можно выбрать любой
DefaultDirName={autopf}\{#MyAppName}
DisableDirPage=no
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
DisableReadyPage=no

; Спросит: установить для всех пользователей (нужен админ) или только для себя
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
UsedUserAreasWarning=no

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

; Внешний вид
WizardStyle=modern
SetupIconFile=noctix.ico
WizardImageFile=installer-assets\wizard.bmp,installer-assets\wizard-2x.bmp
WizardSmallImageFile=installer-assets\wizard-small.bmp,installer-assets\wizard-small-2x.bmp

; Запись в «Параметры → Приложения» (Удаление программ): имя, издатель, версия, иконка, размер, кнопка «Удалить».
; Рядом с программой кладётся свой деинсталлятор (unins000.exe).
Uninstallable=yes
CreateUninstallRegKey=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
UninstallFilesDir={app}

; Если NOCTIX открыт во время обновления — закрыть его
CloseApplications=yes
RestartApplications=no

OutputDir=installer
OutputBaseFilename=NOCTIX-Setup-{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.AutoStart=Запускать NOCTIX вместе с Windows (сразу в трей)
english.AutoStart=Start NOCTIX with Windows (straight to the tray)
russian.OtherOptions=Дополнительно:
english.OtherOptions=Other options:
russian.DeleteUserData=Удалить также настройки NOCTIX и входы в аккаунты (YouTube Music, Discord и др.)?%n%nЕсли планируешь переустановку, лучше нажми «Нет»: тогда всё сохранится.
english.DeleteUserData=Also delete NOCTIX settings and saved sign-ins (YouTube Music, Discord, etc.)?%n%nIf you plan to reinstall, choose No to keep everything.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "{cm:AutoStart}"; GroupDescription: "{cm:OtherOptions}"; Flags: unchecked

[Files]
Source: "dist\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: """{app}\{#MyAppExeName}"" --tray"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[Code]
// NOCTIX живёт в трее и на крестик не закрывается, поэтому перед обновлением и удалением гасим его принудительно.
procedure StopNoctix;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopNoctix;
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopNoctix;
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // Автозапуск мог быть включён и из самого приложения — убираем запись в любом случае.
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#MyAppName}');

    if not UninstallSilent then
    begin
      if MsgBox(CustomMessage('DeleteUserData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DelTree(ExpandConstant('{userappdata}\{#MyAppName}'), True, True, True);
        DelTree(ExpandConstant('{localappdata}\{#MyAppName}'), True, True, True);
      end;
    end;
  end;
end;
