; La isla en un clic: «Instalar», y se abre sola. Se compila con: isla.cmd instalador
; Los dibujos de arte/ son capturas de portada.html a cuatro tamaños (#normal y #none).
#if Ver < 0x06060000
  #error Hace falta Inno Setup 6.6 o posterior.
#endif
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
; One window: a button, the progress, and the island opens. Drawn in InitializeWizard.
DisableWelcomePage=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
ShowLanguageDialog=no
; CloseIsland does it, without asking.
CloseApplications=no
VersionInfoVersion={#AppVersion}

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Messages]
SetupAppTitle=Instalar {#AppName}
SetupWindowTitle=Instalar {#AppName}
UninstallAppFullTitle=Desinstalar {#AppName}
ConfirmUninstall=¿Quitar %1 de este equipo?
UninstalledAll=%1 ya no está en este equipo. Gracias por probarla.
UninstalledMost=%1 ya no está en este equipo, aunque han quedado algunos archivos en su carpeta. Puedes borrarlos a mano.

[Files]
Source: "arte\*.png"; Flags: dontcopy
Source: "{#PublishDirectory}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; The first version used another name.
Type: files; Name: "{userprograms}\Winisland.lnk"; Check: OldShortcutIsOurs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\Winisland.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\CDP"; ValueType: dword; ValueName: "DragTrayEnabled"; ValueData: "0"; Check: WantsDropTrayOff

[Run]
; --installed: the island says it is ready, since this window closes by itself.
Filename: "{app}\Winisland.exe"; Parameters: "--installed"; Flags: nowait skipifsilent

[Code]
const
  DropTrayKey = 'Software\Microsoft\Windows\CurrentVersion\CDP';
  BackupKey = 'Software\Winisland\Installer';
  StartupKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

  { Shared with Installation.cs. }
  QuitSignalName = 'Local\Winisland.Quit';
  RunningName = 'Local\Winisland.Desktop';

var
  StartupConfigurationFailed, ForgetData, DropTrayUnsafe: Boolean;
  StartupBox, DropTrayBox: TNewCheckBox;
  Art, ArtBusy: TBitmapImage;
  Subtitle, Note, OptionsLink, Button, Rail, Fill: TLabel;
  Options: TPanel;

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
  if not IsWindows11 or DropTrayUnsafe then Result := False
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

  { Without a backup to go back to, that setting is left alone. It is not worth stopping for. }
  OriginalPresent := 0;
  if RegValueExists(HKCU, DropTrayKey, 'DragTrayEnabled') then begin
    OriginalPresent := 1;
    if not RegQueryDWordValue(HKCU, DropTrayKey, 'DragTrayEnabled', OriginalValue) then DropTrayUnsafe := True
    else if not RegWriteDWordValue(HKCU, BackupKey, 'DropTrayOriginalValue', OriginalValue) then DropTrayUnsafe := True;
  end;
  if not DropTrayUnsafe then
    if not RegWriteDWordValue(HKCU, BackupKey, 'DropTrayOriginalPresent', OriginalPresent) then DropTrayUnsafe := True;
  if DropTrayUnsafe then begin Log('Could not back up the Drop tray setting: leaving it alone.'); Exit; end;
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

{ The window. Inno's own pages stay underneath, hidden: they do the work. }

procedure InstallNow(Sender: TObject);
begin
  if WizardForm.CurPageID = wpWelcome then WizardForm.NextButton.OnClick(WizardForm.NextButton);
end;

procedure ToggleOptions(Sender: TObject);
begin
  Options.Visible := not Options.Visible;
  if Options.Visible then begin
    WizardForm.ClientHeight := Art.Height + Options.Height; WizardForm.Top := WizardForm.Top - Options.Height div 2;
  end else begin
    WizardForm.ClientHeight := Art.Height; WizardForm.Top := WizardForm.Top + Options.Height div 2;
  end;
end;

{ The size drawn closest to this screen's scale, so nothing looks blurred. }
function Picture(Name: String): TBitmapImage;
var
  Size: String;
begin
  if ScaleX(100) <= 110 then Size := '100' else if ScaleX(100) <= 135 then Size := '125' else if ScaleX(100) <= 170 then Size := '150' else Size := '200';
  ExtractTemporaryFile(Name + '-' + Size + '.png');
  Result := TBitmapImage.Create(WizardForm);
  Result.Parent := WizardForm;
  Result.SetBounds(0, 0, WizardForm.ClientWidth, ScaleY(400));
  Result.Stretch := True;
  Result.PngImage.LoadFromFile(ExpandConstant('{tmp}\' + Name + '-' + Size + '.png'));
end;

function Words(Text: String; Top, Size: Integer; Color: TColor): TLabel;
begin
  Result := TLabel.Create(WizardForm);
  Result.Parent := WizardForm;
  Result.AutoSize := False;
  Result.Transparent := True;
  Result.Alignment := taCenter;
  Result.WordWrap := True;
  Result.Font.Name := 'Segoe UI';
  Result.Font.Size := Size;
  Result.Font.Color := Color;
  Result.Caption := Text;
  Result.SetBounds(ScaleX(30), ScaleY(Top), WizardForm.ClientWidth - ScaleX(60), ScaleY(Size * 2 + 6));
end;

function Bar(Width: Integer; Color: TColor): TLabel;
begin
  Result := TLabel.Create(WizardForm);
  Result.Parent := WizardForm;
  Result.AutoSize := False;
  Result.Transparent := False;
  Result.Color := Color;
  Result.SetBounds(ScaleX(130), ScaleY(286), Width, ScaleY(6));
  Result.Visible := False;
end;

function Box(Caption: String; Top: Integer): TNewCheckBox;
begin
  Result := TNewCheckBox.Create(WizardForm);
  Result.Parent := Options;
  Result.SetBounds(ScaleX(40), ScaleY(Top), Options.Width - ScaleX(60), ScaleY(20));
  Result.Caption := Caption;
  Result.Checked := True;
end;

procedure InitializeWizard;
var
  Title: TLabel;
begin
  WizardForm.OuterNotebook.Hide;
  WizardForm.Bevel.Hide;
  { Kept out of sight, not hidden: Enter, Esc and screen readers use them. }
  WizardForm.NextButton.Anchors := [akLeft, akTop];
  WizardForm.CancelButton.Anchors := [akLeft, akTop];
  WizardForm.NextButton.Left := -ScaleX(500);
  WizardForm.CancelButton.Left := -ScaleX(500);
  WizardForm.ClientWidth := ScaleX(560);
  WizardForm.ClientHeight := ScaleY(400);
  WizardForm.Position := poScreenCenter;

  ArtBusy := Picture('instalando'); ArtBusy.Visible := False;
  Art := Picture('inicio');

  Title := Words('{#AppName}', 136, 24, clWhite); Title.Font.Style := [fsBold];
  Subtitle := Words('Tu música, lo que copias y tu agenda, arriba de la pantalla.', 194, 11, clWhite);
  Note := Words('Gratis. Se abre sola al encender el ordenador y se quita cuando quieras.', 334, 9, $FFE6E0);
  OptionsLink := Words('Opciones', 360, 9, clWhite);
  OptionsLink.SetBounds(ScaleX(230), ScaleY(360), ScaleX(100), ScaleY(22));
  OptionsLink.Font.Style := [fsUnderline]; OptionsLink.Cursor := crHand; OptionsLink.OnClick := @ToggleOptions;

  { The button is in the drawing. This is where it can be pressed. }
  Button := Words('', 262, 9, clWhite);
  Button.SetBounds(ScaleX(170), ScaleY(262), ScaleX(220), ScaleY(54));
  Button.Cursor := crHand; Button.OnClick := @InstallNow;

  Rail := Bar(ScaleX(300), $B4756A);
  Fill := Bar(0, clWhite);

  Options := TPanel.Create(WizardForm);
  Options.Parent := WizardForm; Options.BevelOuter := bvNone; Options.Visible := False;
  Options.SetBounds(0, ScaleY(400), WizardForm.ClientWidth, ScaleY(76));
  StartupBox := Box('Abrirla al encender el ordenador', 14);
  DropTrayBox := Box('Que la bandeja de arrastre de Windows no la tape', 42);
  DropTrayBox.Visible := IsWindows11;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpWelcome then begin
    WizardForm.NextButton.Caption := '&Instalar';
    WizardForm.ActiveControl := WizardForm.NextButton;
  end;
  if ((CurPageID = wpPreparing) or (CurPageID = wpInstalling)) and not ArtBusy.Visible then begin
    if Options.Visible then ToggleOptions(nil);
    ArtBusy.Visible := True; Art.Visible := False; Button.Visible := False;
    OptionsLink.Visible := False; Note.Visible := False; Rail.Visible := True; Fill.Visible := True;
    Subtitle.Caption := 'Instalando. Son unos segundos.';
    WizardForm.Refresh;
  end;
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
begin
  if MaxProgress > 0 then Fill.Width := Round(1.0 * Rail.Width * CurProgress / MaxProgress);
end;

{ Nothing has been done yet, so closing the window needs no questions. }
procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if CurPageID = wpWelcome then Confirm := False;
end;
