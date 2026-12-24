; 星音·逸 安装程序 (Inno Setup)
#define MyAppName "星音·逸"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "星音·逸"
#define MyAppURL "https://space.bilibili.com/496646974"
#define MyAppExeName "星音·逸.exe"

[Setup]
AppId={{4A7B1C2D-5E6F-4A8B-9C0D-2E3F4A5B6C7D}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
VersionInfoVersion=0.1.0.0
VersionInfoDescription={#MyAppName} 安装程序
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=E:\AI\HoshiOto\installer\output
OutputBaseFilename=星音·逸-Setup-v0.1.0
SetupIconFile=E:\AI\HoshiOto\src\HoshiOto\Assets\hoshioto.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
AllowNoIcons=yes
DisableWelcomePage=no
ShowLanguageDialog=no
SetupLogging=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
Source: "E:\AI\HoshiOto\dist\星音·逸.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "E:\AI\HoshiOto\dist\wwwroot\*"; DestDir: "{app}\wwwroot"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "E:\AI\HoshiOto\dist\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "E:\AI\HoshiOto\dist\docs\Sunshine-Options.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{group}\关于作者（Bilibili）"; Filename: "{#MyAppURL}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\wwwroot"
Type: files; Name: "{app}\README.md"

[Code]
function InitializeSetup(): Boolean;
begin
  if CheckForMutexes('Local\HoshiOto_SingleInstance') then
  begin
    MsgBox('星音·逸 正在运行。' + #13#10 + #13#10 +
           '请先从系统托盘右键“星音·逸”并选择“退出星音·逸”，然后再重新运行安装程序。',
           mbError, MB_OK);
    Result := False;
  end
  else
    Result := True;
end;
