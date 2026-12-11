; SvaraSaar installer (Inno Setup 6). Built by packaging\build-installer.ps1 from the portable folder:
;   ISCC.exe /DAppVersion=0.3.30 /DSourceDir=<portable folder> /DOutputDir=<folder> SvaraSaar.iss
; Installs for the current user by default (no admin needed) into %LOCALAPPDATA%\Programs\SvaraSaar;
; the user can choose "all users" instead. Uninstalling keeps the meetings in %LOCALAPPDATA%\SvaraSaar.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=<the portable folder made by build-portable.ps1>
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

[Setup]
AppId={{6E2B9C1A-4F7D-4D8E-9B3A-5C1F0A7E2D41}
AppName=SvaraSaar
AppVersion={#AppVersion}
AppVerName=SvaraSaar {#AppVersion}
AppPublisher=Abby
AppPublisherURL=https://github.com/AbbY2/SvaraSaar
AppSupportURL=https://github.com/AbbY2/SvaraSaar/issues
AppUpdatesURL=https://github.com/AbbY2/SvaraSaar/releases
AppCopyright=Copyright (c) 2026 Abby. MIT License.
VersionInfoVersion={#AppVersion}
VersionInfoDescription=SvaraSaar Setup
DefaultDirName={autopf}\SvaraSaar
DefaultGroupName=SvaraSaar
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
LicenseFile={#SourceDir}\LICENSE
SetupIconFile=..\..\src\SvaraSaar.App\Assets\SvaraSaar.ico
UninstallDisplayIcon={app}\SvaraSaar.exe
UninstallDisplayName=SvaraSaar
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
LZMANumBlockThreads=4
CloseApplications=yes
RestartApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=SvaraSaar-{#AppVersion}-setup-x64

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\SvaraSaar"; Filename: "{app}\SvaraSaar.exe"; Comment: "The essence of every meeting"
Name: "{autodesktop}\SvaraSaar"; Filename: "{app}\SvaraSaar.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\SvaraSaar.exe"; Description: "{cm:LaunchProgram,SvaraSaar}"; Flags: nowait postinstall skipifsilent

[Code]
// The app's own "start at sign-in" switch writes these; remove them so Windows does not try to start a removed exe.
// The meetings, settings and models in %LOCALAPPDATA%\SvaraSaar are kept, so reinstalling picks up where you left off.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'SvaraSaar');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', 'SvaraSaar');
  end;
end;
