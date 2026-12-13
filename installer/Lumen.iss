; Lumen installer (Inno Setup 6). Build: tools\build-setup.ps1
; Per-user install: no admin prompt, nothing written outside the user's own profile.
; Flow: Requirements (a quick check of this PC, never blocking) -> Install -> Lumen opens by itself.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish"
#endif

[Setup]
AppId={{B7E3C2A4-5D19-4F8E-9A61-3C0D8E2F7B15}
AppName=Lumen
AppVersion={#AppVersion}
AppVerName=Lumen {#AppVersion}
AppPublisher=Malthen
AppPublisherURL=https://github.com/mustafamelihcetin/Lumen
AppSupportURL=https://github.com/mustafamelihcetin/Lumen/issues
AppUpdatesURL=https://github.com/mustafamelihcetin/Lumen/releases
AppCopyright=© Malthen
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Lumen Setup
DefaultDirName={localappdata}\Programs\Lumen
DefaultGroupName=Lumen
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\artifacts
OutputBaseFilename=Lumen-Setup-{#AppVersion}
SetupIconFile=..\src\Lumen\Assets\lumen.ico
UninstallDisplayIcon={app}\Lumen.exe
UninstallDisplayName=Lumen
WizardStyle=modern dynamic
WizardSmallImageFile=small-light-55.bmp,small-light-110.bmp
WizardSmallImageFileDynamicDark=small-dark-55.bmp,small-dark-110.bmp
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
ShowLanguageDialog=auto
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=force
RestartApplications=no

[Languages]
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
tr.ButtonNext=&Kur
en.ButtonNext=&Install

[CustomMessages]
tr.ReqTitle=Lumen için gerekenler
tr.ReqSub=Eksik bir şey olsa da kurabilirsin; Lumen ilk açılışta yol gösterir.
tr.ReqOs=Windows 10 / 11, 64 bit
tr.ReqGpu=NVIDIA ekran kartı (16 GB görüntü belleği önerilir)
tr.ReqGpuMissing=NVIDIA ekran kartı bulunamadı. Lumen görselleri ekran kartıyla çizer; NVIDIA olmadan çalışmaz.
tr.ReqComfy=ComfyUI Desktop (görselleri çizen motor)
tr.ReqComfyMissing=ComfyUI Desktop kurulu değil. Ücretsiz: comfy.org/download. Bir kez kurup açman yeterli.
tr.ReqDisk=Modeller için yaklaşık 40 GB boş alan
tr.ReqDiskLow=Boş alan az görünüyor. Modeller ilk kullanımda indirilir ve yaklaşık 40 GB yer kaplar.
tr.ReqPrivacy=Gizlilik: her şey bu bilgisayarda kalır. Lumen yalnızca güncelleme olup olmadığını GitHub'a sorar; bu istekte sana ait hiçbir bilgi gitmez.
tr.Ok=✓
tr.Warn=!
tr.WipeData=Lumen'deki sohbetlerin, görsellerin ve eklediğin fotoğrafların da silinsin mi?%n%nEvet dersen bu bilgisayarda Lumen'den hiçbir iz kalmaz.
en.ReqTitle=What Lumen needs
en.ReqSub=You can install even if something is missing; Lumen shows the way on first start.
en.ReqOs=Windows 10 / 11, 64-bit
en.ReqGpu=NVIDIA graphics card (16 GB video memory recommended)
en.ReqGpuMissing=No NVIDIA graphics card found. Lumen draws on the graphics card and does not run without NVIDIA.
en.ReqComfy=ComfyUI Desktop (the engine that draws)
en.ReqComfyMissing=ComfyUI Desktop is not installed. Free: comfy.org/download. Install and open it once.
en.ReqDisk=About 40 GB free space for the models
en.ReqDiskLow=Free space looks low. The models download on first use and take about 40 GB.
en.ReqPrivacy=Privacy: everything stays on this computer. Lumen only asks GitHub whether an update exists; nothing about you is sent.
en.Ok=✓
en.Warn=!
en.WipeData=Also delete your Lumen chats, pictures and the photos you added?%n%nIf you choose Yes, nothing of Lumen is left on this computer.

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Lumen"; Filename: "{app}\Lumen.exe"
Name: "{userdesktop}\Lumen"; Filename: "{app}\Lumen.exe"

[Run]
Filename: "{app}\Lumen.exe"; Flags: nowait skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
var
  ReqPage: TWizardPage;
  ReqTop: Integer;

function HasNvidia: Boolean;
begin
  Result := FileExists(ExpandConstant('{sys}\nvapi64.dll')) or FileExists(ExpandConstant('{sys}\nvidia-smi.exe'));
end;

function HasComfy: Boolean;
begin
  Result := FileExists(ExpandConstant('{localappdata}\Comfy-Desktop\ComfyUI-Installs\ComfyUI\ComfyUI\main.py'));
end;

function FreeGb: Integer;
var
  FreeMb, TotalMb: Cardinal;
begin
  if GetSpaceOnDisk(ExpandConstant('{localappdata}'), True, FreeMb, TotalMb) then
    Result := FreeMb div 1024
  else
    Result := -1;
end;

{ One requirement: a mark and a line in the theme's own colors; when missing, a second line saying what to do. }
procedure AddRow(Ok: Boolean; Text, Missing: String);
var
  Mark, Main, Note: TNewStaticText;
begin
  Mark := TNewStaticText.Create(ReqPage);
  Mark.Parent := ReqPage.Surface;
  Mark.Top := ReqTop;
  Mark.Left := 0;
  Mark.Font.Style := [fsBold];
  { Green tick reads on both light and dark (3:1+ as a graphic); a warning stays in text color with a note under it. }
  if Ok then
  begin
    Mark.Caption := CustomMessage('Ok');
    Mark.Font.Color := $4EA02E;
  end
  else
    Mark.Caption := CustomMessage('Warn');

  Main := TNewStaticText.Create(ReqPage);
  Main.Parent := ReqPage.Surface;
  Main.Top := ReqTop;
  Main.Left := ScaleX(22);
  Main.Caption := Text;
  ReqTop := ReqTop + Main.Height + ScaleY(4);

  if not Ok then
  begin
    Note := TNewStaticText.Create(ReqPage);
    Note.Parent := ReqPage.Surface;
    Note.Top := ReqTop;
    Note.Left := ScaleX(22);
    Note.Width := ReqPage.SurfaceWidth - ScaleX(22);
    Note.AutoSize := False;
    Note.WordWrap := True;
    Note.Height := ScaleY(30);
    Note.Caption := Missing;
    ReqTop := ReqTop + Note.Height;
  end;
  ReqTop := ReqTop + ScaleY(10);
end;

procedure InitializeWizard;
var
  Gb: Integer;
  Privacy: TNewStaticText;
begin
  ReqPage := CreateCustomPage(wpWelcome, CustomMessage('ReqTitle'), CustomMessage('ReqSub'));
  ReqTop := ScaleY(4);
  Gb := FreeGb;
  AddRow(True, CustomMessage('ReqOs'), '');
  AddRow(HasNvidia, CustomMessage('ReqGpu'), CustomMessage('ReqGpuMissing'));
  AddRow(HasComfy, CustomMessage('ReqComfy'), CustomMessage('ReqComfyMissing'));
  AddRow((Gb < 0) or (Gb >= 40), CustomMessage('ReqDisk'), CustomMessage('ReqDiskLow'));

  Privacy := TNewStaticText.Create(ReqPage);
  Privacy.Parent := ReqPage.Surface;
  Privacy.Top := ReqTop + ScaleY(8);
  Privacy.Left := 0;
  Privacy.Width := ReqPage.SurfaceWidth;
  Privacy.AutoSize := False;
  Privacy.WordWrap := True;
  Privacy.Height := ScaleY(44);
  Privacy.Caption := CustomMessage('ReqPrivacy');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and DirExists(ExpandConstant('{localappdata}\Lumen')) then
    // Only on the user's explicit Yes; a silent uninstall never deletes chats.
    if (not UninstallSilent) and (MsgBox(CustomMessage('WipeData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
      DelTree(ExpandConstant('{localappdata}\Lumen'), True, True, True);
end;
