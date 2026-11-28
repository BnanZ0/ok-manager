; OK-Manager full installer. Built by tools\build-release.ps1, which passes:
;   /DAppVersion=1.2.3 /DAppNumericVersion=1.2.3 /DSourceDir=<publish dir> /DOutputDir=<dist> /DOutputBaseName=<name>
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef AppNumericVersion
  #define AppNumericVersion AppVersion
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif
#ifndef OutputBaseName
  #define OutputBaseName "OK-Manager-v" + AppVersion + "-setup"
#endif

#define AppName "OK-Manager"
#define AppExe "ScriptManager.App.exe"

[Setup]
; Fixed id: upgrades and the uninstall entry stay the same across versions.
AppId={{6C1E4E37-4D57-4C31-9B0F-0A6E5E1C9A27}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=ok-oldking
AppPublisherURL=https://github.com/ok-oldking/ok-manager
AppSupportURL=https://github.com/ok-oldking/ok-manager/issues
AppUpdatesURL=https://github.com/ok-oldking/ok-manager/releases
VersionInfoVersion={#AppNumericVersion}
; The app runs as administrator and keeps its data (installed projects, state.json, logs) next to the exe,
; so the default is a plain folder outside Program Files. The user can pick another folder.
PrivilegesRequired=admin
DefaultDirName={sd}\OK-Manager
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseName}
SetupIconFile=..\src\ScriptManager.App\Assets\avalonia-logo.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

; The Simplified Chinese translation is not part of every Inno Setup install (it was long "unofficial"),
; so use it from wherever it is and fall back to English only.
#if FileExists(AddBackslash(CompilerPath) + "Languages\ChineseSimplified.isl")
  #define ChineseIsl "compiler:Languages\ChineseSimplified.isl"
#elif FileExists(AddBackslash(CompilerPath) + "Languages\Unofficial\ChineseSimplified.isl")
  #define ChineseIsl "compiler:Languages\Unofficial\ChineseSimplified.isl"
#elif FileExists(AddBackslash(SourcePath) + "ChineseSimplified.isl")
  #define ChineseIsl AddBackslash(SourcePath) + "ChineseSimplified.isl"
#endif

[Languages]
#ifdef ChineseIsl
Name: "chinesesimplified"; MessagesFile: "{#ChineseIsl}"
#endif
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallDelete]
; Leftovers of in-app updates. User data (installed\, downloads\, logs\, state.json) is kept.
Type: files; Name: "{app}\*.old"
Type: files; Name: "{app}\update-cleanup.txt"
