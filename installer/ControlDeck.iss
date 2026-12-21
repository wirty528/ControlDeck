#ifndef AppVersion
  #define AppVersion "0.2.0-beta"
#endif

#ifndef PublishDir
  #define PublishDir "..\..\release\ControlDeck-v0.2.0-beta-win-x64"
#endif

#ifndef OutputDirPath
  #define OutputDirPath "..\..\release"
#endif

#ifndef IconPath
  #define IconPath "..\src\ControlDeck.App\Assets\ControlDeck.ico"
#endif

[Setup]
AppId={{B8F4C712-9A3E-4D62-8F0A-7C91E3B25D04}
AppName=Control Deck
AppVerName=Control Deck {#AppVersion}
AppPublisher=wirty528
AppPublisherURL=https://github.com/wirty528/ControlDeck
AppSupportURL=https://github.com/wirty528/ControlDeck/issues
AppUpdatesURL=https://github.com/wirty528/ControlDeck/releases
DefaultDirName={autopf}\ControlDeck
DefaultGroupName=Control Deck
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDirPath}
OutputBaseFilename=ControlDeck-Setup-v{#AppVersion}-win-x64
SetupIconFile={#IconPath}
UninstallDisplayIcon={app}\ControlDeck.App.exe
UninstallDisplayName=Control Deck (Пульт управления)
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.LaunchAfterInstall=Запустить Пульт управления (Control Deck)
english.LaunchAfterInstall=Launch Control Deck
russian.AutostartTask=Запускать вместе с Windows (свёрнутым в трей)
english.AutostartTask=Start with Windows (minimized to tray)
russian.DesktopIconTask=Создать ярлык на рабочем столе
english.DesktopIconTask=Create a desktop shortcut

[Tasks]
Name: "autostart"; Description: "{cm:AutostartTask}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "desktopicon"; Description: "{cm:DesktopIconTask}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Control Deck"; Filename: "{app}\ControlDeck.App.exe"; IconFilename: "{app}\Assets\ControlDeck.ico"
Name: "{autodesktop}\Control Deck"; Filename: "{app}\ControlDeck.App.exe"; IconFilename: "{app}\Assets\ControlDeck.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ControlDeck"; ValueData: """{app}\ControlDeck.App.exe"" --tray"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\ControlDeck.App.exe"; Description: "{cm:LaunchAfterInstall}"; Flags: nowait postinstall skipifsilent

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/F /IM ControlDeck.App.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(400);
  Result := '';
end;
