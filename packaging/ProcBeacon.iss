[Setup]
AppId={{8AE8999E-6C09-40ED-8814-77E81DD5C5D5}
AppName=ProcBeacon
AppVersion={#BuildVersion}
AppVerName=ProcBeacon {#BuildVersion}
DefaultDirName={localappdata}\Programs\ProcBeacon
DefaultGroupName=ProcBeacon
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
PrivilegesRequired=lowest
UninstallDisplayName=ProcBeacon
UninstallDisplayIcon={app}\ProcBeacon.App.exe
SetupIconFile={#IconFile}
OutputDir={#OutputRoot}
OutputBaseFilename={#BundleName}-setup
LicenseFile={#TermsFile}
VersionInfoVersion={#NumericVersion}
VersionInfoTextVersion={#BuildVersion}
VersionInfoProductName=ProcBeacon
VersionInfoProductTextVersion={#BuildVersion}
VersionInfoDescription=ProcBeacon Setup
VersionInfoCopyright=Copyright © 2026 ProcBeacon contributors
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
CloseApplications=no
RestartApplications=no
AppMutex=Local\ProcBeacon.8AE8999E-6C09-40ED-8814-77E81DD5C5D5.Running
SetupMutex=Local\ProcBeacon.8AE8999E-6C09-40ED-8814-77E81DD5C5D5.Setup

[Files]
Source: "{#AppFiles}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\ProcBeacon"; Filename: "{app}\ProcBeacon.App.exe"; WorkingDir: "{app}"
