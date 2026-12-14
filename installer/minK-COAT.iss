; minK COAT & minK Chat Companion Windows Installer (Inno Setup 6)
; Packages minKCoat.exe (Create & Organize Agents Terminal) together with
; minKChat.exe (Optional Standalone Local Chatbot App).

#define MyAppName "minK COAT"
#ifndef MyAppVersion
  #define MyAppVersion "1.2.1"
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
CloseApplications=no
RestartApplications=no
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
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "minK COAT — Create && Organize Agents Terminal"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "minK COAT — Create && Organize Agents Terminal"; Tasks: desktopicon

[UninstallRun]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--uninstall-chat-shortcuts"; Flags: runhidden; RunOnceId: "CleanupMinkChatShortcuts"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch minK COAT to scan hardware & configure a local coder model"; Flags: nowait postinstall skipifsilent

[Code]
type
  TPidArray = array[0..4095] of Cardinal;

function K32EnumProcesses(var lpidProcess: TPidArray; cb: Cardinal; var lpcbNeeded: Cardinal): Boolean;
  external 'K32EnumProcesses@kernel32.dll stdcall';
function OpenProcess(dwDesiredAccess: Cardinal; bInheritHandle: Boolean; dwProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function QueryFullProcessImageNameW(hProcess: THandle; dwFlags: Cardinal; lpExeName: String; var lpdwSize: Cardinal): Boolean;
  external 'QueryFullProcessImageNameW@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function IsExeProcessRunning(const TargetExeName: String): Boolean;
var
  Pids: TPidArray;
  BytesReturned, Count, I, BufLen: Cardinal;
  ProcHandle: THandle;
  PathBuf, FileNameOnly: String;
begin
  Result := False;
  BytesReturned := 0;
  if not K32EnumProcesses(Pids, 16384, BytesReturned) then
    Exit;

  Count := BytesReturned div 4;
  if Count > 4096 then
    Count := 4096;

  for I := 0 to Count - 1 do
  begin
    if Pids[I] = 0 then
      Continue;

    ProcHandle := OpenProcess($1000, False, Pids[I]);
    if ProcHandle <> 0 then
    begin
      try
        BufLen := 1024;
        PathBuf := StringOfChar(' ', 1024);
        if QueryFullProcessImageNameW(ProcHandle, 0, PathBuf, BufLen) and (BufLen > 0) then
        begin
          FileNameOnly := ExtractFileName(Copy(PathBuf, 1, Integer(BufLen)));
          if CompareText(FileNameOnly, TargetExeName) = 0 then
          begin
            Result := True;
            Exit;
          end;
        end;
      finally
        CloseHandle(ProcHandle);
      end;
    end;
  end;
end;

function IsCoatOrChatRunning(): Boolean;
begin
  Result :=
    CheckForMutexes('Local\minK_COAT_Running_Mutex,minK_COAT_Running_Mutex,Local\minK_Chat_Running_Mutex,minK_Chat_Running_Mutex') or
    IsExeProcessRunning('minKCoat.exe') or
    IsExeProcessRunning('minKChat.exe');
end;

function WaitForCoatAndChatToClose(MaxWaitMs: Integer): Boolean;
var
  Elapsed: Integer;
  WasRunning: Boolean;
begin
  Elapsed := 0;
  WasRunning := False;
  while IsCoatOrChatRunning() do
  begin
    WasRunning := True;
    if Elapsed >= MaxWaitMs then
    begin
      Result := False;
      Exit;
    end;
    Sleep(200);
    Elapsed := Elapsed + 200;
  end;

  if WasRunning then
    Sleep(450);

  Result := True;
end;

function PromptUserToCloseCoatAndChat(InitialGraceMs: Integer): Boolean;
var
  Choice: Integer;
begin
  if WaitForCoatAndChatToClose(InitialGraceMs) then
  begin
    Result := True;
    Exit;
  end;

  if WizardSilent then
  begin
    Result := WaitForCoatAndChatToClose(5000);
    Exit;
  end;

  while not WaitForCoatAndChatToClose(0) do
  begin
    Choice := MsgBox(
      'minK COAT or minK Chat is currently running.' + #13#10 + #13#10 +
      'Please close minK COAT and minK Chat, then click Retry to continue installation.',
      mbError,
      MB_RETRYCANCEL);

    if Choice <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;

    if WaitForCoatAndChatToClose(1800) then
    begin
      Result := True;
      Exit;
    end;
  end;

  Result := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpReady then
  begin
    Result := PromptUserToCloseCoatAndChat(600);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not PromptUserToCloseCoatAndChat(1000) then
  begin
    Result := 'minK COAT or minK Chat is still running. Please close them and run Setup again.';
  end;
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  while IsCoatOrChatRunning() do
  begin
    if UninstallSilent then
    begin
      Result := WaitForCoatAndChatToClose(4000);
      Exit;
    end;

    if MsgBox(
      'minK COAT or minK Chat is currently running.' + #13#10 + #13#10 +
      'Please close minK COAT and minK Chat, then click Retry to continue uninstalling.',
      mbError,
      MB_RETRYCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;

    if WaitForCoatAndChatToClose(1800) then
      Break;
  end;
end;
