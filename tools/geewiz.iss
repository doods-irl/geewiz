[Setup]
AppId=Geewiz.Editor
AppName=Geewiz
AppVersion={#Version}
DefaultDirName={localappdata}\Programs\Geewiz
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\Editor\Geewiz.Editor.exe

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Geewiz"; Filename: "{app}\Editor\Geewiz.Editor.exe"
