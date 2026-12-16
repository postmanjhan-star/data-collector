; Windows 10 x64, dual install scope (current user or all users).
; All users requires UAC elevation. Data stays per logged-in Windows user.
#define AppName "HF811 Collector"
#define AppVersion "2.12.0"

[Setup]
AppId={{E28955B5-B36E-4F4B-B73D-5128A25D87C9}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Internal SMT Engineering
DefaultDirName={autopf}\HF811Collector
DefaultGroupName=HF811 Collector
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
UsePreviousPrivileges=no
UsePreviousAppDir=no
MinVersion=10.0
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=HF811Collector-Collector,HF811Collector-Desktop-GUI
CloseApplications=no
SetupMutex=HF811Collector-Setup
OutputDir=..\dist\installer
OutputBaseFilename=HF811Collector-win-x64-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName=HF811 Collector
UninstallDisplayIcon={app}\HF811Collector.Desktop.exe

[Tasks]
Name: "startup"; Description: "登入 Windows 後啟動 Collector 並最小化至系統匣"; Flags: unchecked

    ; Personal data/config are initialized by Collector for the actual signed-in Windows user.
    ; Do not create them from elevated setup: UAC may run under a different admin account.

[Files]
Source: "..\dist\win-x64\HF811Collector.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\win-x64-desktop\HF811Collector.Desktop.exe"; DestDir: "{app}"; Flags: ignoreversion
; Bundle a read-only default template beside the executable. Each logged-in user gets
; their own %LOCALAPPDATA%\HF811Collector\config.json on first launch.
Source: "..\src\config.json"; DestDir: "{app}"; DestName: "config.default.json"; Flags: ignoreversion
Source: "..\server-php\mes\smt_station_collector.html"; DestDir: "{app}\nas"; Flags: ignoreversion
#ifdef StationPageFile
Source: "{#StationPageFile}"; DestDir: "{app}"; DestName: "smt-station-page.txt"; Flags: ignoreversion
#endif
#ifdef StationIniFile
Source: "{#StationIniFile}"; DestDir: "{app}\defaults"; DestName: "SMT_Com_Server.ini"; Flags: ignoreversion
#endif

[Icons]
Name: "{group}\HF811 Collector"; Filename: "{app}\HF811Collector.Desktop.exe"; WorkingDir: "{app}"
Name: "{group}\02 本機模擬掃描器（CLI）"; Filename: "{app}\HF811Collector.exe"; Parameters: "simulator --mode server --interval-ms 200 --repeat-every 5 --no-read-every 10"; WorkingDir: "{app}"
Name: "{group}\03 編輯 HF811 設定"; Filename: "{app}\HF811Collector.Desktop.exe"; WorkingDir: "{app}"
Name: "{group}\04 掃描資料與日誌資料夾"; Filename: "{app}\HF811Collector.exe"; Parameters: "open-data"; WorkingDir: "{app}"
Name: "{group}\05 Collector 狀態 API"; Filename: "http://127.0.0.1:8088/stats"
Name: "{autostartup}\HF811 Collector"; Filename: "{app}\HF811Collector.Desktop.exe"; Parameters: "--background"; Tasks: startup

[Run]
Filename: "{app}\HF811Collector.Desktop.exe"; Description: "開啟 HF811 Collector 設定主視窗"; Flags: nowait postinstall skipifsilent runasoriginaluser
Filename: "{app}\HF811Collector.Desktop.exe"; Parameters: "{code:ResumeArguments}"; Flags: nowait runasoriginaluser; Check: ReopenCollector

[Code]
function OpenProcess(Access: LongWord; Inherit: Boolean; ID: LongWord): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: LongWord): LongWord;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function InitializeSetup(): Boolean;
var
  Parent: THandle;
  PID: Integer;
begin
  Result := True;
  PID := StrToIntDef(ExpandConstant('{param:WAITFORCOLLECTOR|0}'), 0);
  if PID > 0 then begin
    { The GUI releases its mutex before launching Setup. Wait for its executable
      to be unmapped as well. Never terminate a process or force a restart. }
    Parent := OpenProcess($00100000, False, PID);
    if Parent <> 0 then begin
      Result := WaitForSingleObject(Parent, 30000) = 0;
      CloseHandle(Parent);
    end;
  end;
end;

function ResumeArguments(Param: String): String;
begin
  Result := '';
  if WizardSilent and (ExpandConstant('{param:RESUMEBACKGROUND|0}') = '1') then
    Result := '--background';
end;

function ReopenCollector(): Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:REOPEN|0}') = '1');
end;
