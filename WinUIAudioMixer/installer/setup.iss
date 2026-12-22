#define AppName      "BaumDash"
#define AppVersion   "2.10.0"
#define AppVersionFull "2.10.0"
#define AppPublisher "Bnuss"
#define AppExeName   "WinUIAudioMixer.exe"
#define PublishDir   "..\WinUIAudioMixer\bin\Release\net8.0-windows10.0.22621.0\win-x64\publish"

[Setup]
AppId={{F1E2D3C4-B5A6-4789-9ABC-DEF012345678}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
OutputDir=output
OutputBaseFilename=BaumDash-Setup-{#AppVersionFull}
SetupIconFile=..\WinUIAudioMixer\app.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/ultra64
LZMAUseSeparateProcess=yes
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
CloseApplications=yes
MinVersion=10.0.22621
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible

; Framework-dependent — requires the .NET 8 Desktop Runtime on the target machine.

[Code]
procedure CleanStaleRuntimeFiles();
var
  FindRec: TFindRec;
  AppDir:  String;
  Retries: Integer;
begin
  // Installs from before the framework-dependent switch left a full self-contained
  // .NET runtime behind (hostfxr.dll, hostpolicy.dll, coreclr.dll, WPF assemblies, ...).
  // A .NET apphost checks for hostfxr.dll next to itself BEFORE checking the
  // system-wide install, so a stale local copy silently hijacks resolution and the
  // app fails to launch with "No frameworks were found" even though .NET is present.
  // [Files] only ever adds/overwrites, so these never got swept — wipe every top-level
  // *.dll before the new build's own files (WebView2, MonoPosixHelper) are laid down.
  AppDir := ExpandConstant('{app}');
  if FindFirst(AppDir + '\*.dll', FindRec) then
  begin
    try
      repeat
        // A handle briefly held by AV real-time scanning (or the just-closed old
        // process releasing it) can make the first attempt fail — retry a few times
        // rather than silently leaving a stale hostfxr.dll/coreclr.dll behind.
        Retries := 0;
        while FileExists(AppDir + '\' + FindRec.Name) and (Retries < 10) do
        begin
          DeleteFile(AppDir + '\' + FindRec.Name);
          if FileExists(AppDir + '\' + FindRec.Name) then Sleep(200);
          Retries := Retries + 1;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  OldPath: String;
  OldRegKey: String;
begin
  if CurStep = ssInstall then
  begin
    CleanStaleRuntimeFiles();

    // Remove old Program Files installation left by earlier admin-privilege installs
    OldPath := ExpandConstant('{pf}\BaumDash');
    if DirExists(OldPath) then
      DelTree(OldPath, True, True, True);

    OldPath := ExpandConstant('{pf64}\BaumDash');
    if DirExists(OldPath) then
      DelTree(OldPath, True, True, True);

    // Remove old stable AppId registry entries
    OldRegKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{A3F2E1D0-7B4C-4A8E-9F1D-2C5B6E3A8F90}_is1';
    RegDeleteKeyIncludingSubkeys(HKLM, OldRegKey);
    RegDeleteKeyIncludingSubkeys(HKCU, OldRegKey);
  end;
end;

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked

[Files]
; All published files (self-contained — runtime bundled in exe)
Source: "{#PublishDir}\{#AppExeName}";                DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#PublishDir}\*.dll";                        DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\runtimes\*";                   DestDir: "{app}\runtimes"; Flags: ignoreversion recursesubdirs createallsubdirs

; Config files — never overwrite if user already configured them
Source: "{#PublishDir}\ha-config.json";           DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "{#PublishDir}\baumai-config.json";       DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "{#PublishDir}\chatgpt-config.json";      DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "{#PublishDir}\general-config.json";      DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "{#PublishDir}\weather-config.json";      DestDir: "{app}"; Flags: onlyifdoesntexist

[Icons]
Name: "{group}\{#AppName}";                   Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"
Name: "{group}\Uninstall {#AppName}";         Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}";             Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: nowait postinstall

[UninstallDelete]
Type: files; Name: "{app}\discord-debug.log"
Type: files; Name: "{app}\window-state.json"
; discord-token.txt and discord-refresh-token.txt now live in %AppData%\BaumDash —
; left in place on uninstall so reinstalls don't require re-authorization.
