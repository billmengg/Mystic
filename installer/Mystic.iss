; Mystic offline installer (Inno Setup 6): the whole app in one setup.exe. Built by installer\release.ps1 -Offline
; from the edition's folder in build\ (Unity: Mystic > Build).
; Output: build\installer\<FileName>Setup-<version>.exe

#ifndef AppName
  #error Build this with installer\release.ps1, which passes the edition from editions.json
#endif

[Setup]
; Each edition has its own AppId, name and folder, so editions install side by side.
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Mystic
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\build\installer
OutputBaseFilename={#FileName}Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Admin: installs to Program Files and can add the firewall rule for iPhone tracking / VMC.
PrivilegesRequired=admin
UninstallDisplayIcon={app}\Mystic.exe

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"
#ifndef NoNetwork
Name: "firewall"; Description: "Allow Mystic through Windows Firewall (needed for iPhone tracking and VMC)"; GroupDescription: "Network:"
#endif

[Files]
Source: "{#BuildDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\Mystic.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\Mystic.exe"; Tasks: desktopicon

[Run]
; Only the two UDP ports Mystic listens on from the network: 39539 (VMC) and 39572 (iPhone / VTube Studio replies).
#ifndef NoNetwork
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""{#AppName}"" dir=in action=allow program=""{app}\Mystic.exe"" protocol=UDP localport=39539,39572 enable=yes profile=private,public"; Flags: runhidden; Tasks: firewall
#endif
Filename: "{app}\Mystic.exe"; Description: "Start Mystic"; Flags: postinstall nowait skipifsilent

[UninstallRun]
#ifndef NoNetwork
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#AppName}"""; Flags: runhidden; RunOnceId: "RemoveFirewallRule"
#endif
