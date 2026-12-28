; La isla en dos clics: «Instalar» y «Abrir». Se compila con: isla.cmd instalador
#ifndef PublishDirectory
  #error PublishDirectory must point to a self-contained publish.
#endif
#ifndef InstallerOutputDirectory
  #define InstallerOutputDirectory "..\dist\installer"
#endif
#ifndef AppName
  #define AppName "Isla"
#endif
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef AppRuntime
  #define AppRuntime "win-x64"
#endif
#ifndef AppPublisher
  #define AppPublisher "Isla"
#endif
#ifndef AppUrl
  #define AppUrl ""
#endif

[Setup]
; Its own identity, so it never mixes with the original Winisland.
AppId={{8B1F6C52-3D0E-4C6B-9C5E-2A7D1E94F0B3}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
DefaultDirName={localappdata}\Programs\Winisland Isla
DefaultGroupName={#AppName}
PrivilegesRequired=lowest
MinVersion=10.0.19041
#if AppRuntime == "win-arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
OutputDir={#InstallerOutputDirectory}
; Without the version in the name, one download link works for every release.
OutputBaseFilename=Instalar-Isla{#AppRuntime == "win-arm64" ? "-arm64" : ""}
SetupIconFile=..\src\Winisland\Assets\Winisland.ico
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\Winisland.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
WizardImageFile=portada.bmp
; One page with everything there is to decide, then the progress, then the end.
DisableWelcomePage=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
CloseApplications=force
CloseApplicationsFilter=Winisland.exe
RestartApplications=no
VersionInfoVersion={#AppVersion}

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Messages]
SetupAppTitle=Instalar {#AppName}
SetupWindowTitle=Instalar {#AppName}
UninstallAppFullTitle=Desinstalar {#AppName}
WelcomeLabel1=Vas a instalar {#AppName}
FinishedHeadingLabel={#AppName} ya está instalada
FinishedLabel=Está arriba, en el centro de la pantalla. Deja el ratón encima para abrirla.%n%nPara cambiar algo o quitarla, pulsa la rueda de la isla.
FinishedLabelNoIcons=Está arriba, en el centro de la pantalla. Deja el ratón encima para abrirla.%n%nPara cambiar algo o quitarla, pulsa la rueda de la isla.
ClickFinish=
ConfirmUninstall=¿Quitar %1 de este equipo?
UninstalledAll=%1 ya no está en este equipo. Gracias por probarla.
UninstalledMost=%1 ya no está en este equipo, aunque han quedado algunos archivos en su carpeta. Puedes borrarlos a mano.

[Files]
Source: "{#PublishDirectory}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; The first version used another name.
Type: files; Name: "{userprograms}\Winisland.lnk"; Check: OldShortcutIsOurs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\Winisland.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\CDP"; ValueType: dword; ValueName: "DragTrayEnabled"; ValueData: "0"; Check: WantsDropTrayOff

[Run]
Filename: "{app}\Winisland.exe"; Description: "Abrir {#AppName}"; Flags: nowait postinstall skipifsilent

[Code]
const
  DropTrayKey = 'Software\Microsoft\Windows\CurrentVersion\CDP';
  BackupKey = 'Software\Winisland\Installer';
  StartupKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

  { Shared with Installation.cs. }
  QuitSignalName = 'Local\Winisland.Quit';
  RunningName = 'Local\Winisland.Desktop';

var
  StartupConfigurationFailed, ForgetData: Boolean;
  StartupBox, DropTrayBox: TNewCheckBox;

function OpenEvent(Access: LongWord; Inherit: BOOL; Name: String): THandle; external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): BOOL; external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';

{ For the first version, which does not know the signal. Only the installed copy, never another one. }
procedure EndInstalledCopy;
var
  Locator, Service, Found, One: Variant;
  I: Integer;
begin
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\cimv2');
    Found := Service.ExecQuery('SELECT * FROM Win32_Process WHERE Name = "Winisland.exe"');
    for I := 0 to Found.Count - 1 do begin
      One := Found.ItemIndex(I);
      if not VarIsNull(One.ExecutablePath) then
        if CompareText(One.ExecutablePath, ExpandConstant('{app}\Winisland.exe')) = 0 then One.Terminate();
    end;
    Sleep(1000);
  except
    Log('Could not end the installed copy: ' + GetExceptionMessage);
  end;
end;

{ Asks the running island to close, and waits. False if it is still there. }
function CloseIsland: Boolean;
var
  Signal: THandle;
  Tries: Integer;
begin
  Signal := OpenEvent($0002, False, QuitSignalName);
  if Signal <> 0 then begin SetEvent(Signal); CloseHandle(Signal); end;
  Tries := 0;
  while CheckForMutexes(RunningName) and (Signal <> 0) and (Tries < 50) do begin Sleep(200); Tries := Tries + 1; end;
  if CheckForMutexes(RunningName) then EndInstalledCopy;
  Result := not CheckForMutexes(RunningName);
  { The mutex goes a moment before the process does. }
  if Result and (Signal <> 0) then Sleep(700);
end;

{ In a silent install, /ARRANQUE=0 and /BANDEJA=0 stand for the two boxes. }
function WantsStartup: Boolean;
begin
  if WizardSilent then Result := ExpandConstant('{param:ARRANQUE|1}') = '1' else Result := StartupBox.Checked;
end;

function OldShortcutIsOurs: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\Winisland.exe'));
end;

function SendMessageTimeout(Wnd: HWND; Msg, WParam: LongWord;
  LParam: String; Flags, Timeout: LongWord; var MessageResult: LongWord): LongInt;
  external 'SendMessageTimeoutW@user32.dll stdcall';

function IsWindows11: Boolean;
var
  Version: TWindowsVersion;
begin
  GetWindowsVersionEx(Version);
  Result := Version.Build >= 22000;
end;

function WantsDropTrayOff: Boolean;
begin
  if not IsWindows11 then Result := False
  else if WizardSilent then Result := ExpandConstant('{param:BANDEJA|1}') = '1'
  else Result := DropTrayBox.Checked;
end;

procedure NotifyDropTrayChanged;
var
  MessageResult: LongWord;
begin
  { Notify the shell without closing Explorer or interrupting file operations. }
  SendMessageTimeout($FFFF, $001A, 0, DropTrayKey, $0002, 1000, MessageResult);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  OriginalValue, OriginalPresent: Cardinal;
begin
  Result := '';
  CloseIsland;
  if not WantsDropTrayOff then Exit;
  { Keep the first install's backup across upgrades and reinstalls. }
  if RegQueryDWordValue(HKCU, BackupKey, 'DropTrayOriginalPresent', OriginalPresent) then begin
    Log('Preserving an existing Drop tray backup.');
    Exit;
  end;

  OriginalPresent := 0;
  if RegValueExists(HKCU, DropTrayKey, 'DragTrayEnabled') then begin
    if not RegQueryDWordValue(HKCU, DropTrayKey, 'DragTrayEnabled', OriginalValue) then begin
      Result := 'No se ha podido leer el ajuste de la bandeja de arrastre de Windows. Desmarca esa casilla e inténtalo otra vez.';
      Exit;
    end;
    OriginalPresent := 1;
    if not RegWriteDWordValue(HKCU, BackupKey, 'DropTrayOriginalValue', OriginalValue) then begin
      Result := 'No se ha podido guardar el ajuste anterior de la bandeja de arrastre de Windows. Desmarca esa casilla e inténtalo otra vez.';
      Exit;
    end;
  end;
  if not RegWriteDWordValue(HKCU, BackupKey, 'DropTrayOriginalPresent', OriginalPresent) then
    Result := 'No se ha podido guardar el ajuste anterior de la bandeja de arrastre de Windows. Desmarca esa casilla e inténtalo otra vez.';
  Log(Format('Saved Drop tray original presence: %d', [OriginalPresent]));
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  StartupChoice: String;
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then begin
    if WantsDropTrayOff then NotifyDropTrayChanged;
    { In-app updates preserve the saved preference; an interactive install
      applies the choice from its Tasks page. The app owns the logon task and
      atomically saves the setting without starting any windows. }
    if ExpandConstant('{param:UPDATE|0}') = '1' then StartupChoice := 'preserve'
    else if WantsStartup then StartupChoice := 'true'
    else StartupChoice := 'false';
    if not Exec(ExpandConstant('{app}\Winisland.exe'), '--configure-startup ' + StartupChoice,
      ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then begin
      StartupConfigurationFailed := True;
      RaiseException('No se ha podido configurar el inicio con Windows.');
    end;
    if ResultCode <> 0 then begin
      StartupConfigurationFailed := True;
      RaiseException('No se ha podido guardar la preferencia de inicio. Inténtalo otra vez.');
    end;
  end;
end;

function GetCustomSetupExitCode: Integer;
begin
  if StartupConfigurationFailed then Result := 1 else Result := 0;
end;

{ Takes out what the island left elsewhere, before its files go. }
procedure CleanUp(Parameters: String);
var
  ResultCode: Integer;
begin
  if not Exec(ExpandConstant('{app}\Winisland.exe'), Parameters, ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then ResultCode := -1;
  Log(Format('Clean up: %d', [ResultCode]));
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  ForgetData := ExpandConstant('{param:BORRARDATOS|0}') = '1';
  while Result and not CloseIsland do
    Result := SuppressibleMsgBox('La isla sigue abierta. Ciérrala con el botón derecho en su icono, junto al reloj, y pulsa Reintentar.',
      mbError, MB_RETRYCANCEL, IDCANCEL) = IDRETRY;
end;

{ From Windows' own settings nobody has asked yet. The island asks before it gets here. }
procedure InitializeUninstallProgressForm;
begin
  if not UninstallSilent then
    ForgetData := MsgBox('¿Borrar también lo que has guardado en la isla?' + #13#10#13#10 +
      'Copias, notas, ajustes y lo que quede en la bandeja. No se puede recuperar.' + #13#10#13#10 +
      'Si piensas volver a instalarla, pulsa No.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  CurrentValue, OriginalValue, OriginalPresent: Cardinal;
  StartupCommand, InstalledStartupCommand: String;
  Restored: Boolean;
begin
  if CurUninstallStep = usUninstall then begin
    if ForgetData then CleanUp('--clean-up --forget') else CleanUp('--clean-up');
    Exit;
  end;
  { Asked from the island, Inno says nothing at the end. A goodbye tells it is over. }
  if (CurUninstallStep = usDone) and (ExpandConstant('{param:BORRARDATOS|}') <> '') then
    SuppressibleMsgBox('{#AppName} ya no está en este equipo. Gracias por probarla.', mbInformation, MB_OK, IDOK);
  if CurUninstallStep <> usPostUninstall then Exit;
  Restored := True;
  Log('Restoring the saved Drop tray state after uninstall.');
  if RegQueryDWordValue(HKCU, BackupKey, 'DropTrayOriginalPresent', OriginalPresent) then begin
    Log(Format('Saved Drop tray original presence: %d', [OriginalPresent]));
    { Respect a subsequent change the user made in Windows Settings. }
    if RegQueryDWordValue(HKCU, DropTrayKey, 'DragTrayEnabled', CurrentValue) and (CurrentValue = 0) then begin
      if OriginalPresent = 0 then
        Restored := RegDeleteValue(HKCU, DropTrayKey, 'DragTrayEnabled')
      else if RegQueryDWordValue(HKCU, BackupKey, 'DropTrayOriginalValue', OriginalValue) then
        Restored := RegWriteDWordValue(HKCU, DropTrayKey, 'DragTrayEnabled', OriginalValue)
      else
        Restored := False;
      NotifyDropTrayChanged;
    end;
    if Restored then begin
      Log(Format('Cleared Drop tray original value: %d', [Ord(RegDeleteValue(HKCU, BackupKey, 'DropTrayOriginalValue'))]));
      Log(Format('Cleared Drop tray original presence: %d', [Ord(RegDeleteValue(HKCU, BackupKey, 'DropTrayOriginalPresent'))]));
      Log(Format('Removed empty Drop tray backup key: %d', [Ord(RegDeleteKeyIfEmpty(HKCU, BackupKey))]));
    end else
      Log('Could not restore the Windows Drop tray setting; its backup has been kept.');
  end;
  InstalledStartupCommand := '"' + ExpandConstant('{app}\Winisland.exe') + '" --background';
  if RegQueryStringValue(HKCU, StartupKey, 'Winisland', StartupCommand) and
     (CompareText(StartupCommand, InstalledStartupCommand) = 0) then
    RegDeleteValue(HKCU, StartupKey, 'Winisland');
end;

function Box(Caption: String; Top: Integer): TNewCheckBox;
begin
  Result := TNewCheckBox.Create(WizardForm);
  Result.Parent := WizardForm.WelcomePage;
  Result.Left := WizardForm.WelcomeLabel2.Left;
  Result.Top := Top;
  Result.Width := WizardForm.WelcomeLabel2.Width;
  Result.Height := ScaleY(20);
  Result.Caption := Caption;
  Result.Checked := True;
end;

procedure InitializeWizard;
var
  Bottom: Integer;
begin
  Bottom := WizardForm.WelcomePage.ClientHeight - ScaleY(64);
  { Without Inno's own closing line, which talks about a button that is not there. }
  WizardForm.WelcomeLabel2.Caption := 'Música, portapapeles, capturas, agenda y más, en una isla arriba de la pantalla.' + #13#10#13#10 +
    'Pulsa Instalar y ya está. No hacen falta permisos de administrador, y se quita cuando quieras desde sus Ajustes.';
  WizardForm.WelcomeLabel2.Height := Bottom - WizardForm.WelcomeLabel2.Top - ScaleY(8);
  StartupBox := Box('Abrirla al encender el ordenador', Bottom);
  DropTrayBox := Box('Que la bandeja de arrastre de Windows no la tape', Bottom + ScaleY(26));
  DropTrayBox.Visible := IsWindows11;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpWelcome then begin
    WizardForm.NextButton.Caption := '&Instalar';
    WizardForm.ActiveControl := WizardForm.NextButton;
  end;
  if CurPageID = wpFinished then WizardForm.NextButton.Caption := '&Terminar';
end;
