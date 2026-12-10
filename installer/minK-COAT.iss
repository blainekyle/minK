; minK COAT & minK Chat Companion Windows Installer (Inno Setup 6)
; Packages minKCoat.exe (Create & Organize Agents Terminal) together with
; minKChat.exe (Optional Standalone Local Chatbot App).

#define MyAppName "minK COAT"
#ifndef MyAppVersion
  #define MyAppVersion "1.2.0"
#endif
#define MyAppPublisher "minK"
#define MyAppExeName "minKCoat.exe"
#ifndef PublishDir
  #define PublishDir "staging\coat-win-x64"
#endif
#ifndef OutputDirectory
  #define OutputDirectory "..\dist"
#endif

[Setup]
AppId={{C94B2E17-83A4-4F62-B8E1-5D7C9A20E4F3}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
SetupIconFile=..\minK.Coat\Assets\mink-coat.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
OutputDir={#OutputDirectory}
OutputBaseFilename=minK-COAT-Setup-{#MyAppVersion}-win-x64

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a Desktop shortcut for minK COAT"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "minK COAT — Create && Organize Agents Terminal"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "minK COAT — Create && Organize Agents Terminal"; Tasks: desktopicon

[UninstallRun]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--uninstall-chat-shortcuts"; Flags: runhidden; RunOnceId: "CleanupMinkChatShortcuts"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch minK COAT to scan hardware & configure a local coder model"; Flags: nowait postinstall skipifsilent
