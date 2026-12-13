# BL Print Companion

**Drag & Drop-Starter für Java-Web-Start-Anwendungen (JNLP), ohne Administratorrechte.**

Manche ERP-Systeme drucken Bill of Ladings über eine kleine Java-8-Anwendung, die als `.jnlp`-Datei ausgeliefert wird. Seit Oracle Java Web Start abgeschafft hat, müssen Anwender dafür OpenWebStart oder IcedTea-Web selbst installieren und einrichten. In der Praxis scheitert das oft.

BL Print Companion bringt alles mit, was dafür nötig ist:

- **Eclipse Temurin JDK 8** (portabel)
- **IcedTea-Web** (nur die Java-Bibliothek `javaws.jar`; gestartet wird über das von der Eclipse Foundation signierte `javaw.exe`)
- eine einfache Oberfläche: **Datei hineinziehen → Starten**, auf **Deutsch, Englisch und Französisch**, hell oder dunkel passend zu Windows

Anwender müssen weder Java noch Web Start installieren oder konfigurieren: ein Setup per Doppelklick, ganz ohne Adminrechte.

---

## Für Anwender

### Installation (empfohlen)

1. `BLPrintCompanion-Setup.exe` aus dem [neuesten Release](../../releases/latest) herunterladen und doppelklicken.
2. Fertig. Das Setup braucht **keine Administratorrechte** und installiert nach `%LOCALAPPDATA%\Programs\BLPrintCompanion`. Es legt einen Startmenü-Eintrag an und auf Wunsch eine Desktop-Verknüpfung.
3. `.jnlp`-Dateien öffnen sich danach per **Doppelklick** mit dem Companion (abwählbar im Setup).

Das Setup erscheint in Deutsch, Englisch oder Französisch, passend zu Windows.

**Deinstallieren:** Einstellungen → Apps → „BL Print Companion“. Die eingerichteten ERP-Server und die Spracheinstellung bleiben erhalten, falls später neu installiert wird (`%LOCALAPPDATA%\BLPrintCompanion\`).

> Hatte jemand `.jnlp` vorher selbst einem anderen Programm zugewiesen (z. B. OpenWebStart), behält Windows diese Wahl. Dann einmal Rechtsklick auf die Datei → „Öffnen mit“ → „BL Print Companion“ → „Immer“.

### Ohne Installation (portabel)

1. `BLPrintCompanion.zip` herunterladen und **vollständig entpacken** (nicht aus dem ZIP heraus starten).
2. `BLPrintCompanion.exe` starten.

### Bedienung

Die Bill-of-Lading-Datei aus dem ERP doppelklicken oder ins Fenster ziehen und auf **Drucken starten** klicken. Alternativ kann die `.jnlp`-Datei auch direkt auf `BLPrintCompanion.exe` gezogen werden.

**Sprache:** Die App startet in der Sprache von Windows (Deutsch, Englisch oder Französisch, sonst Englisch). Oben rechts lässt sie sich umschalten; die Wahl wird gemerkt.

**Updates:** Gibt es eine neue Version, erscheint oben rechts ein Knopf **„Update“**. Ein Klick lädt die neue Version, prüft sie und startet die App neu. Läuft die App aus einer ISO oder einem schreibgeschützten Ordner, öffnet sich stattdessen die Download-Seite.

> **Windows 11 / Smart App Control:** Falls Windows den Start blockiert, einmalig `RUN THIS FIRST.cmd` ausführen (siehe [Signieren](#signieren)).

---

## Sicherheitsmodell

Eine `.jnlp`-Datei lädt Programmcode aus dem Internet und führt ihn aus. Deshalb gilt:

| Schutz | Umsetzung |
|---|---|
| **Freigabeliste statt Warnung** | Gestartet wird nur, wenn **jede** Adresse in der Datei (`codebase`, `href`, `jar`, `nativelib`, `extension`, `icon`, …) per `https://` auf einem freigegebenen Server liegt (siehe unten). Alles andere wird **blockiert**, ohne „Trotzdem fortfahren“. |
| **Echte XML-Prüfung** | Die Datei wird als XML gelesen, nicht per Textsuche. DTDs und externe Entitäten werden nie geladen (kein XXE). Lokale Pfade (`file:`, `C:\…`, UNC) und Adressen mit Benutzerdaten (`https://erp@evil…`) werden abgelehnt. |
| **Keine Manipulation nach der Prüfung** | Gestartet wird eine private Kopie der **geprüften Bytes**, nicht die Originaldatei. |
| **Isolierte Java-Konfiguration** | IcedTea-Web bekommt eigene Konfigurations- und Cache-Ordner unter `%LOCALAPPDATA%\BLPrintCompanion`. Die globalen Java-Einstellungen des Benutzers und andere Java-Anwendungen bleiben unberührt. |
| **Keine Klick-Fallen** | Sicherheitsabfragen von IcedTea-Web werden nicht angezeigt, sondern automatisch **abgelehnt**. |
| **Herausgeber-Prüfung** | Vor dem Start lädt die App das Haupt-JAR vom freigegebenen Server (nur `https://`, keine Weiterleitungen, max. 200 MB), liest das Signatur-Zertifikat und trägt **nur diesen Herausgeber** in die isolierte IcedTea-Vertrauensliste ein. Unsignierte JARs werden nicht vertrauenswürdig gemacht. |
| **Nur signierte Programme starten** | Gestartet wird `javaw.exe` aus Temurin (signiert) mit `javaws.jar`. Die unsignierte `javaws.exe` von IcedTea wird nicht mehr ausgeliefert, damit Smart App Control sie nicht blockieren kann. |
| **Keine Geheimnisse im Log** | Tokens und Parameter aus Adressen (`?jnlp.token=…`) werden in Logs, Meldungen und Fehlerdetails geschwärzt. |
| **Saubere Umgebung** | Java startet mit einer minimalen Umgebung. `JAVA_TOOL_OPTIONS`, `_JAVA_OPTIONS`, `CLASSPATH` usw. aus dem Benutzerprofil werden nicht übernommen. |
| **Geprüfte Abhängigkeiten** | `build.ps1` lädt Temurin und IcedTea-Web nur mit SHA256-Prüfung (Temurin: Prüfsumme aus der Adoptium-API, IcedTea-Web: fest im Skript). |
| **Signierte Updates** | Updates werden nur angeboten, wenn `release.json` mit **demselben Schlüssel** signiert ist wie die laufende EXE. `release.json` enthält den SHA256 des Update-Pakets. Wer nur Release-Dateien austauschen kann, aber `codesign.pfx` nicht besitzt, kann kein Update verteilen (siehe [Wo liegt der Signaturschlüssel?](#wo-liegt-der-signaturschlüssel)). |
| **Keine Adminrechte** | Die EXE fordert per Manifest nie erhöhte Rechte an. |
| **Schutz vor Schadobjekten** | Druckanwendungen wie der eDoc-Client lesen Druckdaten als serialisierte Java-Objekte und bringen Bibliotheken mit bekannten Gadget-Ketten mit (z. B. commons-collections 3.2.1). Java startet deshalb mit einem prozessweiten Deserialisierungsfilter (`jdk.serialFilter`), der diese Klassen sperrt. Es ist eine reine Sperrliste: Druckdaten (JasperPrint, Listen, `byte[]`) bleiben erlaubt. Abgewehrte Objekte stehen als Warnung im Log. |
| **JNDI ohne Fremdcode** | JNDI darf keinen Code von fremden Adressen nachladen (`trustURLCodebase=false`, `useCodebaseOnly=true`), ausdrücklich gesetzt statt nur auf den Java-Standard verlassen. |
| **Anmeldeticket nicht liegen lassen** | Die JNLP-Datei des ERP enthält Benutzerkennung und Sitzungstoken. Nach einem erfolgreichen Start wird sie aus dem **Download-Ordner** in den **Papierkorb** verschoben (wiederherstellbar). Dateien an anderen Orten bleiben unangetastet. Abschalten: `"recycleJnlpAfterLaunch": false` in `%LOCALAPPDATA%\BLPrintCompanion\preferences.json`. |

**Bekannte Grenzen:**
- Ist die installierte EXE **unsigniert**, gibt es keinen Schlüssel zum Prüfen. Updates werden dann nur über HTTPS und SHA256 abgesichert.
- Jeder Herausgeber, dessen signiertes JAR auf einem freigegebenen Server liegt, wird vertraut. Die Freigabeliste ist also die eigentliche Grenze.
- Eine erlaubte JNLP-Datei kann über `<extension>` eine weitere JNLP-Datei vom erlaubten Server nachladen. Deren Inhalt kann der Companion vor dem Start nicht prüfen.
- Wohin sich die Druckanwendung **nach** dem Start verbindet, prüft der Companion nicht. Beim eDoc-Client steht diese Adresse verschlüsselt in der JNLP (`jnlp.ip`/`jnlp.port`).
- Der Deserialisierungsfilter sperrt **bekannte** Gadget-Klassen. Er ersetzt nicht, dass der Hersteller seine Bibliotheken aktualisiert und eingehende Objekte selbst filtert.

### Freigabeliste: Ersteinrichtung beim ersten Start

Das Repository und die Releases sind öffentlich und enthalten **keine** Server-Adressen. Beim ersten Start fragt die App deshalb nach den ERP-Servern:

1. Die IT schickt dem Benutzer eine **Server-Datei** (Vorlage: [`config/server-list.example.txt`](config/server-list.example.txt)), z. B. `BL-Print-Server.txt`:
   ```
   erp.example.com
   erp-test.example.com
   ```
2. Der Benutzer klickt **„Datei laden…“** oder zieht die Datei ins Fenster. Alternativ tippt oder kopiert er die Adressen ins Eingabefeld.
3. Die App zeigt, welche Server freigegeben werden, und speichert sie mit **„Speichern“**.

Details:
- Akzeptiert werden Servernamen, komplette Links (`https://erp.example.com/app/…`, der Server wird herausgezogen), `*.example.com`, Kommentare mit `#` und das JSON-Format von `settings.local.json`. Der Dateiinhalt wird nur als Text gelesen, maximal 64 KB und 50 Server.
- Abgelehnt werden IP-Adressen, `localhost`, Top-Level-Domains (`com`), Adressen mit Benutzerdaten (`https://erp@evil…`) und andere Protokolle. Solange ein Eintrag nicht erkannt wird, bleibt „Speichern“ gesperrt. Wird versehentlich eine BL-Datei geladen, sagt die App das.
- Gespeichert wird in `%LOCALAPPDATA%\BLPrintCompanion\settings.local.json`. Updates und Neuinstallationen ändern daran nichts. Ändern lässt sich die Liste später über das Zahnrad → **„Ändern…“**.
- Wird beim ersten Start eine BL-Datei geöffnet, erscheint zuerst die Einrichtung und danach die Datei.

**Alternativ für die IT:** Ein Paket mit fertiger Freigabeliste baut `.\build.ps1 -Package Zip -LocalSettings` aus `config\settings.local.json` (Vorlage: `config/settings.local.example.json`, per `.gitignore` ausgeschlossen). Dann entfällt die Abfrage. Für solche Pakete wird kein `release.json` erzeugt, und in GitHub Actions ist `-LocalSettings` gesperrt.

Geladen und zusammengeführt werden: `engine_room\settings.json` (Release) → `engine_room\settings.local.json` (internes Paket) → `%LOCALAPPDATA%\BLPrintCompanion\settings.local.json` (Ersteinrichtung).

> Die Freigabeliste schützt davor, dass eine **untergeschobene** BL-Datei Code von einem fremden Server startet. Wer einen Benutzer dazu bringt, einen fremden Server in die Einrichtung einzutragen, umgeht sie. Deshalb weist der Dialog darauf hin, nur Adressen der IT zu verwenden.

---

## Updates und Releases

### So funktioniert es

```
GitHub Actions (wöchentlich oder manuell)
  └─ neues Temurin JDK 8?  ──nein──▶ nichts tun
        │ ja
        ▼
  build.ps1: Download + SHA256-Prüfung, Tests, Build, Signatur
        ▼
  GitHub Release vJJJJ.M.T.N
    ├─ BLPrintCompanion.zip       komplettes Paket
    ├─ release.json               Version, SHA256 des ZIP, Komponenten
    ├─ release.json.sig           Signatur von release.json
    └─ SHA256SUMS.txt
        ▼
  App beim Start: …/releases/latest/download/release.json
    ├─ neuer?  Signatur passt zum Zertifikat der eigenen EXE?
    └─ ja ▶ Update-Knopf ▶ Download ▶ SHA256 prüfen ▶ Dateien tauschen ▶ Neustart
```

- Die App nutzt die Download-Links von GitHub, nicht die API. Dadurch gibt es **keine Rate-Limits**, auch wenn viele PCs hinter derselben Firmen-IP sitzen.
- Beim Einspielen werden die alten Dateien in `*.old-update` umbenannt. Schlägt etwas fehl, wird **alles zurückgerollt**. `engine_room\logs` bleibt erhalten.
- Läuft die Druckanwendung noch, wird das Update erst nach dem Schließen ausgeführt.

### Einrichtung (einmalig)

1. **Repository öffentlich machen.** Die App lädt Updates ohne Anmeldung herunter.
2. **Standard-Branch prüfen.** Geplante Workflows laufen nur auf dem Standard-Branch (z. B. `main`), und Releases werden nur von dort erstellt.
3. **Umgebung `release` anlegen** unter *Settings → Environments → New environment* und dort die **Environment-Secrets** eintragen (nicht als Repository-Secrets, dann bekommt nur der Release-Job sie):
   - `CODESIGN_PFX_BASE64`: Inhalt von `codesign.pfx` als Base64:
     `[Convert]::ToBase64String([IO.File]::ReadAllBytes("codesign.pfx")) | Set-Clipboard`
   - `CODESIGN_PFX_PASSWORD`: das Passwort dazu.

   Ohne diese Secrets entsteht nur ein **Entwurf (Draft)**, der nicht an die Apps verteilt wird. Unter *Deployment branches* den Standard-Branch eintragen; optional *Required reviewers*, wenn jedes Release vorher bestätigt werden soll.
4. **Erstes Release** über *Actions → Release → Run workflow* starten.
5. Installationen, die älter sind als die erste Version mit Updater, einmalig von Hand aktualisieren.

> **Wichtig:** Alle Releases müssen mit **derselben** `codesign.pfx` signiert werden, die auch die verteilten EXE-Dateien signiert hat. Mit einem neuen Zertifikat lehnen bestehende Installationen Updates ab und müssen einmalig von Hand aktualisiert werden (inklusive `RUN THIS FIRST.cmd`).

### Wo liegt der Signaturschlüssel?

Hier musst du zwischen Komfort und Schutz abwägen:

| Variante | Komfort | Schutz bei übernommenem GitHub-Konto |
|---|---|---|
| **PFX als GitHub-Secret** (Releases vollautomatisch) | hoch | **eingeschränkt**: Wer Schreibrechte auf das Repo hat, kann einen Workflow schreiben, der mit dem Secret signiert. |
| **PFX nur lokal** (`.\build.ps1 -Package Zip -Sign`, Dateien aus `dist\` von Hand als Release hochladen) | geringer | **voll**: Ohne die PFX-Datei lässt sich kein gültiges Update erzeugen. |

Bei der Secret-Variante sollten zusätzlich gelten:
- **Zwei-Faktor-Anmeldung** für alle Konten mit Schreibrechten.
- **Branch-Schutz** für den Standard-Branch.
- Optional **Required reviewers** in der Umgebung `release`.

### Versionsschema

`JJJJ.M.T.N`, z. B. `2026.12.18.7`. N ist die fortlaufende Nummer des Workflow-Laufs, lokale Builds haben N = 0.

### Workflows

| Workflow | Auslöser | Zweck |
|---|---|---|
| `ci.yml` | jeder Push / Pull Request | Build, Unit-Tests, Syntaxprüfung der PowerShell-Skripte |
| `release.yml` | dienstags, wenn ein neues Temurin 8 erschienen ist, oder manuell | Tests, Build und Release mit signiertem Update-Manifest (unsigniert nur als Entwurf) |
| `dependabot.yml` | monatlich | Pull Requests für neue Versionen von GitHub Actions und NuGet-Paketen |

Die GitHub Actions sind auf Commit-SHAs gepinnt (Schutz vor manipulierten Tags).

---

## Build

**Voraussetzungen:** Windows 10/11, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), Internetzugang beim ersten Build.

```powershell
.\build.ps1                         # interaktiv (oder build.bat doppelklicken)
.\build.ps1 -Package Setup,Zip      # ohne Rückfragen (wie der Release-Workflow)
.\build.ps1 -UpdateRuntime          # neuestes Temurin JDK 8 laden
.\build.ps1 -Sign                   # EXE + release.json signieren (siehe unten)
.\build.ps1 -Version 2026.12.18.1   # Versionsnummer vorgeben
```

Ablauf:

1. Werkzeuge prüfen (.NET 10 SDK).
2. **Temurin JDK 8** und **IcedTea-Web** nach `dependencies\` laden, falls sie fehlen. Beide werden per SHA256 geprüft. Ist eine neuere Temurin-Version verfügbar, gibt das Skript einen Hinweis aus.
3. Unit-Tests ausführen und die EXE kompilieren (self-contained, eine Datei).
4. Den portablen Ordner `dist\BLPrintCompanion\` erzeugen und JDK sowie IcedTea verschlanken (Lizenzdateien bleiben erhalten).
5. Optional signieren.
6. Pakete erstellen (mehrere möglich):
   - **Setup:** `dist\BLPrintCompanion-Setup.exe` mit [Inno Setup](https://jrsoftware.org/isinfo.php). Ist Inno Setup ≥ 6.3 nicht installiert, lädt das Skript die festgelegte Version, prüft SHA256 und die Signatur des Herstellers und installiert sie ohne Adminrechte nach `dependencies\innosetup\`. Mit `-Sign` wird auch das Setup signiert. Skript: `installer\BLPrintCompanion.iss`.
   - **ZIP:** zusätzlich entsteht `dist\release.json` (mit `-Sign` auch signiert) für die In-App-Updates.
   - **ISO:** nur noch für Sonderfälle; aus einer ISO heraus sind keine In-App-Updates möglich.

   Für alle Pakete wird `dist\SHA256SUMS.txt` geschrieben.

**Internes Setup mit eurer Freigabeliste:** `config\settings.local.json` anlegen (Vorlage `config\settings.local.example.json`) und `.\build.ps1 -Package Setup -LocalSettings` ausführen. Benutzer dieses Setups müssen beim ersten Start nichts einrichten. Das Setup nie öffentlich hochladen.

Entwicklung ohne Build-Skript:

```powershell
dotnet build BLPrintCompanion.slnx
dotnet test  BLPrintCompanion.slnx
```

Die Kernlogik (`src/BLPrintCompanion.Core`) ist plattformunabhängig und wird auch unter Linux getestet. Die WPF-Oberfläche lässt sich dank `EnableWindowsTargeting` überall kompilieren, läuft aber nur unter Windows.

### Projektstruktur

```
├── src/
│   ├── BLPrintCompanion.Core/      JNLP-Prüfung, Freigabeliste, IcedTea-Konfiguration, Updates
│   └── JnlpLauncher/               WPF-Oberfläche (BLPrintCompanion.exe), Styles.xaml + Theme.cs (Design)
├── tests/
│   └── BLPrintCompanion.Core.Tests/
├── .github/                        CI, Release-Workflow, Dependabot
├── config/settings.json            öffentliche Grundeinstellungen (wird nach engine_room\ kopiert)
├── config/settings.local.example.json  Vorlage für ein internes Paket mit Freigabeliste (echte Datei nie committen)
├── config/server-list.example.txt  Vorlage für die Server-Datei, die Benutzer beim ersten Start laden
├── installer/BLPrintCompanion.iss  Inno-Setup-Skript (Installation pro Benutzer, ohne Adminrechte)
├── build.ps1 / build.bat           Build-Pipeline
├── create_cert.ps1                 selbstsigniertes Code-Signing-Zertifikat erzeugen
├── RUN THIS FIRST.cmd              Zertifikat auf Ziel-PCs installieren
├── LICENSE                         MIT
└── THIRD-PARTY-NOTICES.md
```

---

## Signieren

Ohne Signatur zeigt Windows beim ersten Start eine SmartScreen-Warnung, und **Smart App Control** (Windows 11) blockiert die EXE unter Umständen ganz.

### Option A: Selbstsigniertes Zertifikat (kostenlos, sofort)

1. Einmalig `.\create_cert.ps1` ausführen (optional `-Subject "CN=Mein Name"`). Das erzeugt `codesign.pfx`.
   Das Zertifikat ist bewusst eingeschränkt: Es dient nur zum Code-Signing (`CA=false`) und kann keine weiteren Zertifikate ausstellen.
2. `.\build.ps1 -Sign` legt `engine_room\BLPrintCompanion.cer` und `RUN THIS FIRST.cmd` mit in den Ausgabeordner.
3. Auf jedem Ziel-PC einmalig `RUN THIS FIRST.cmd` ausführen (keine Adminrechte nötig). Das Skript prüft den beim Build eingetragenen **Fingerabdruck** und lehnt Zertifizierungsstellen ab. Nur genau dieses Zertifikat wird für den **aktuellen Benutzer** als vertrauenswürdig installiert. Eine ausgetauschte `.cer`-Datei wird nicht installiert.

> `codesign.pfx` und das Passwort sicher aufbewahren und **niemals** einchecken. Wer die PFX-Datei besitzt, kann Programme signieren, denen alle PCs mit installiertem Zertifikat vertrauen.

### Option B: SignPath Foundation (kostenlos für Open Source)

Die [SignPath Foundation](https://signpath.org) signiert Open-Source-Projekte kostenlos mit einem öffentlich vertrauenswürdigen Zertifikat. Dann entfallen `RUN THIS FIRST.cmd` und die Zertifikatsinstallation ganz.

Voraussetzungen sind unter anderem ein öffentliches Repository, eine OSI-anerkannte Lizenz und Builds über CI (z. B. GitHub Actions). Die aktuellen Bedingungen stehen auf der Website.

---

## Fehlerbehebung

| Problem | Lösung |
|---|---|
| „Datei blockiert“ | Der Server aus der Meldung ist nicht freigegeben. Ist es ein legitimer ERP-Server: Zahnrad → „Ändern…“ und eintragen. |
| Einrichtung erscheint bei jedem Start | Es wurde noch nichts gespeichert. Server-Datei laden und „Speichern“ klicken. |
| „Konfiguration fehlerhaft“ | `engine_room\settings.json` und die `settings.local.json`-Dateien prüfen (gültiges JSON, Hosts ohne `https://` und ohne Pfad). |
| „Java-Runtime nicht gefunden“ | Der Ordner `engine_room\runtime\` ist unvollständig (die Meldung nennt die fehlende Datei). Den kompletten Ordner neu verteilen. |
| „Herausgeber konnte nicht geprüft werden“ | Das Haupt-JAR war nicht erreichbar oder nicht signiert. Netzwerk/Proxy prüfen; Details über „Details kopieren“. |
| Firmen-Proxy | IcedTea-Web nutzt standardmäßig die Proxy-Einstellungen des Browsers und fällt sonst auf eine direkte Verbindung zurück. Bei Verbindungsproblemen hinter einem Proxy bitte melden. |
| Logs | `%LOCALAPPDATA%\BLPrintCompanion\logs\` (Zahnrad → „Protokolle öffnen“). Tokens werden geschwärzt. Logs werden 30 Tage aufbewahrt. |
| IcedTea-Konfiguration | `%LOCALAPPDATA%\BLPrintCompanion\icedtea\` (wird bei jedem Start neu geschrieben) |
| Windows SmartScreen warnt beim Setup („Unbekannter Herausgeber“) | Das Setup ist nur selbstsigniert. „Weitere Informationen“ → „Trotzdem ausführen“. Mit SignPath (siehe [Signieren](#signieren)) entfällt die Warnung. |
| `.jnlp` öffnet sich nicht mit dem Companion | Rechtsklick → „Öffnen mit“ → „BL Print Companion“ → „Immer“. Windows lässt eine frühere Wahl des Benutzers nicht von Programmen überschreiben. |
| Kein Update-Knopf, obwohl es ein Release gibt | Log prüfen. `REJECTED: … signature` bedeutet: Das Release ist nicht oder mit einem anderen Zertifikat signiert. |

---

## Lizenz

BL Print Companion steht unter der [MIT-Lizenz](LICENSE). Lizenzhinweise für die mitgelieferten Komponenten (Temurin, IcedTea-Web, .NET) stehen in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
