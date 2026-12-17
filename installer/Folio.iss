; Inno Setup script for Folio (https://jrsoftware.org/isinfo.php).
; Build with build\publish.ps1, which publishes the app and then runs ISCC on this file.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif

[Setup]
AppId={{6B7E3C2A-4F1D-4C8B-9E5A-2D7F0A9C1B34}
AppName=Folio
AppVersion={#AppVersion}
AppVerName=Folio {#AppVersion}
AppPublisher=Folio
AppPublisherURL=https://chrizpro.github.io/Folio/
AppSupportURL=https://github.com/chrizpro/Folio/issues
LicenseFile=..\LICENSE
DefaultDirName={autopf}\Folio
DefaultGroupName=Folio
DisableProgramGroupPage=yes
; Installs for the current user without admin rights by default; the dialog offers "all users" too.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\artifacts\installer
OutputBaseFilename=Folio-Setup-{#AppVersion}
SetupIconFile=..\src\Folio.Desktop\Assets\folio.ico
UninstallDisplayIcon={app}\Folio.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ChangesAssociations=yes
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "openwith"; Description: "Add Folio to ""Open with"" for PDF files"; GroupDescription: "File types:"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Folio"; Filename: "{app}\Folio.exe"
Name: "{autodesktop}\Folio"; Filename: "{app}\Folio.exe"; Tasks: desktopicon

[Registry]
; Offer Folio for PDFs without taking over the user's default PDF app.
Root: HKA; Subkey: "Software\Classes\Folio.PDF"; ValueType: string; ValueData: "PDF Document"; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Folio.PDF\DefaultIcon"; ValueType: string; ValueData: "{app}\Folio.exe,0"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Folio.PDF\shell\open\command"; ValueType: string; ValueData: """{app}\Folio.exe"" ""%1"""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "Folio.PDF"; ValueData: ""; Flags: uninsdeletevalue; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\Folio.exe\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\Folio.exe\shell\open\command"; ValueType: string; ValueData: """{app}\Folio.exe"" ""%1"""; Tasks: openwith

[Run]
Filename: "{app}\Folio.exe"; Description: "{cm:LaunchProgram,Folio}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Working copies left in %TEMP% are cleaned by the app; settings in %APPDATA%\Folio are kept on purpose.
Type: filesandordirs; Name: "{app}"
