; BL Print Companion - Setup ohne Administratorrechte (Inno Setup 6)
;
; Installiert fuer den aktuellen Benutzer nach %LOCALAPPDATA%\Programs\BLPrintCompanion:
;   - Startmenue-Eintrag, optional Desktop-Verknuepfung
;   - optional: .jnlp-Dateien per Doppelklick mit BL Print Companion oeffnen (nur fuer diesen Benutzer)
;   - Deinstallation ueber "Apps & Features"
; Der Ordner ist fuer den Benutzer beschreibbar, daher funktionieren die In-App-Updates weiter.
;
; Gebaut von build.ps1 (-Package Setup); Werte kommen per ISCC /D...:
;   AppVersion  Versionsnummer JJJJ.M.T.N
;   SourceDir   fertiger portabler Ordner (dist\BLPrintCompanion)
;   OutputDir   Zielordner fuer BLPrintCompanion-Setup.exe
;   RepoUrl     Projektseite (fuer "Apps & Features")
;
; Alle Texte: Deutsch, Englisch, Franzoesisch. Die Sprache folgt der Windows-Sprache.

#ifndef AppVersion
  #define AppVersion "0.0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\BLPrintCompanion"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif
#ifndef RepoUrl
  #define RepoUrl "https://github.com/bmhamburg/BLPrintCompanion"
#endif

#define AppName "BL Print Companion"
#define AppExe "BLPrintCompanion.exe"
; Fest! Muss gleich bleiben, sonst erkennt Windows Updates nicht als dieselbe App.
; Gleicher Wert in BLPrintCompanion.Core/InstallInfo.cs (ein Test prueft das).
#define AppGuid "020B2817-732A-44EF-BED0-B78DA7873F7C"
#define ProgId "BLPrintCompanion.jnlp"

[Setup]
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup

; Ohne Adminrechte: nur fuer den aktuellen Benutzer, keine UAC-Abfrage
PrivilegesRequired=lowest
DefaultDirName={autopf}\BLPrintCompanion
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
DisableWelcomePage=yes
UsePreviousAppDir=yes
UsePreviousTasks=yes

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

OutputDir={#OutputDir}
OutputBaseFilename=BLPrintCompanion-Setup
SetupIconFile=..\src\JnlpLauncher\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
ChangesAssociations=yes
; Laufende App vor dem Ersetzen schliessen (Windows Restart Manager)
CloseApplications=yes
RestartApplications=no
SetupLogging=yes

; Sprache automatisch nach Windows; Auswahl nur, wenn keine passt
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=auto

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
en.AssocGroup=BL files:
de.AssocGroup=BL-Dateien:
fr.AssocGroup=Fichiers BL :
en.AssocTask=Open BL files (.jnlp) with BL Print Companion on double-click
de.AssocTask=BL-Dateien (.jnlp) per Doppelklick mit BL Print Companion öffnen
fr.AssocTask=Ouvrir les fichiers BL (.jnlp) par double-clic avec BL Print Companion
en.FileTypeName=Bill of Lading file (JNLP)
de.FileTypeName=Bill-of-Lading-Datei (JNLP)
fr.FileTypeName=Fichier de connaissement (JNLP)
en.AppComment=Print Bills of Lading
de.AppComment=Bill of Lading drucken
fr.AppComment=Imprimer les connaissements

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "jnlpassoc"; Description: "{cm:AssocTask}"; GroupDescription: "{cm:AssocGroup}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs overwritereadonly uninsremovereadonly

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "{cm:AppComment}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "{cm:AppComment}"; Tasks: desktopicon

[Registry]
; Dateizuordnung nur fuer den aktuellen Benutzer (HKCU\Software\Classes, keine Adminrechte)
Root: HKA; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueName: ""; ValueData: "{cm:FileTypeName}"; Flags: uninsdeletekey; Tasks: jnlpassoc
Root: HKA; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: jnlpassoc
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: jnlpassoc
Root: HKA; Subkey: "Software\Classes\.jnlp"; ValueType: string; ValueName: ""; ValueData: "{#ProgId}"; Flags: uninsdeletevalue; Tasks: jnlpassoc
Root: HKA; Subkey: "Software\Classes\.jnlp\OpenWithProgids"; ValueType: string; ValueName: "{#ProgId}"; ValueData: ""; Flags: uninsdeletevalue; Tasks: jnlpassoc
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".jnlp"; ValueData: ""

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[InstallDelete]
; Reste frueherer signierter Pakete (Zertifikat wird nicht mehr auf den PCs installiert)
Type: files; Name: "{app}\RUN THIS FIRST.cmd"
Type: files; Name: "{app}\engine_room\BLPrintCompanion.cer"

[UninstallDelete]
Type: files; Name: "{app}\RUN THIS FIRST.cmd"
; Dateien, die erst durch In-App-Updates entstanden sind (Inno kennt nur die urspruenglich installierten)
Type: filesandordirs; Name: "{app}\engine_room"
Type: filesandordirs; Name: "{app}\.update-staging"
; Sperrdateien (Einzelinstanz/Update); bleiben nur nach einem Absturz liegen
Type: files; Name: "{app}\.update-lock"
Type: files; Name: "{app}\.in-use"
Type: files; Name: "{app}\*.old-update"
; Arbeitsdaten des Benutzers. Freigegebene Server (settings.local.json) und die Sprache bleiben erhalten,
; damit eine Neuinstallation ohne erneute Einrichtung funktioniert.
Type: filesandordirs; Name: "{localappdata}\BLPrintCompanion\icedtea"
Type: filesandordirs; Name: "{localappdata}\BLPrintCompanion\launch"
Type: filesandordirs; Name: "{localappdata}\BLPrintCompanion\updates"
Type: filesandordirs; Name: "{localappdata}\BLPrintCompanion\logs"
