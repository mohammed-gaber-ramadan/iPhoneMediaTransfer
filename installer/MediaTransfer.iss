#define AppName "iPhone Media Transfer USB Probe"
#define AppVersion "0.1.0"
[Setup]
AppId={{F1EEC18D-559A-4AF4-A036-7C7D712A7B25}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\iPhoneMediaTransfer
DefaultGroupName={#AppName}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputDir=..\artifacts\installer
OutputBaseFilename=iPhoneMediaTransfer-USB-Probe-0.1.0-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
InfoBeforeFile=DEPENDENCIES.txt
UninstallDisplayIcon={app}\Imt.Desktop.exe
[Files]
Source: "..\artifacts\Desktop\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\Cli\*"; DestDir: "{app}\cli"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\Imt.Desktop.exe"
Name: "{group}\Uninstall"; Filename: "{uninstallexe}"
[Run]
Filename: "{app}\Imt.Desktop.exe"; Description: "Open USB validation application"; Flags: nowait postinstall skipifsilent
; Do not remove user's imported media, SQLite index, settings or logs on uninstall.
