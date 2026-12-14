<#
.SYNOPSIS
    Build-Pipeline fuer BL Print Companion (portabel, kein Installer).

.DESCRIPTION
    Ergebnis: dist\BLPrintCompanion\ - ein Ordner, der direkt verteilt werden kann,
    und auf Wunsch dist\BLPrintCompanion-Setup.exe (Installation ohne Adminrechte).

      BLPrintCompanion\
        BLPrintCompanion.exe              Startet per Doppelklick (kein Admin noetig)
        THIRD-PARTY-NOTICES.md            Lizenzhinweise (Temurin, IcedTea-Web, .NET)
        engine_room\settings.json         Freigabeliste der erlaubten ERP-Server
        engine_room\runtime\jre8\         Eclipse Temurin JDK 8
        engine_room\runtime\icedtea\      IcedTea-Web (javaws.jar, gestartet ueber jre8\bin\javaw.exe)
        (Logs und Einstellungen: %LOCALAPPDATA%\BLPrintCompanion\)

    Abhaengigkeiten werden bei Bedarf automatisch heruntergeladen und per SHA256 geprueft:
      - Temurin JDK 8: neueste Version ueber die offizielle Adoptium-API (Pruefsumme aus der API)
      - IcedTea-Web:   fest gepinnte Version mit fest hinterlegter Pruefsumme

.PARAMETER Package
    Setup | Zip | Iso | None | Ask (Standard: Ask = interaktive Abfrage). Mehrere moeglich: -Package Setup,Zip
    Setup: BLPrintCompanion-Setup.exe (Inno Setup 6, wird bei Bedarf geprueft heruntergeladen),
           installiert ohne Adminrechte nach %LOCALAPPDATA%\Programs\BLPrintCompanion.
    Zip:   Paket fuer die In-App-Updates (mit release.json), dazu BLPrintCompanion-app.zip ohne
           Java-Laufzeit fuer Installationen, deren Laufzeit bereits dem Release entspricht.

.PARAMETER UpdateRuntime
    Laedt die neueste Temurin-8-Version, auch wenn dependencies\jre8 bereits existiert.

.PARAMETER Sign
    Signiert die EXE und das Update-Manifest (release.json) mit codesign.pfx (erstellt mit
    create_cert.ps1). Das Passwort wird verdeckt abgefragt und nie auf der Kommandozeile
    uebergeben. In CI kann es ueber die Umgebungsvariable CODESIGN_PFX_PASSWORD kommen.

.PARAMETER LocalSettings
    Legt config\settings.local.json (firmenspezifische Freigabeliste, nicht im Repository)
    als engine_room\settings.local.json bei. Fuer die Verteilung innerhalb der Firma.
    Solche Pakete enthalten Firmendaten: es wird KEIN release.json erzeugt, damit sie nicht
    versehentlich als oeffentliches GitHub-Release landen.

.PARAMETER Version
    Versionsnummer JJJJ.M.T.N (Standard: heutiges Datum, N=0). Der Release-Workflow setzt N
    auf die fortlaufende Build-Nummer.

.EXAMPLE
    .\build.ps1                          # interaktiv
    .\build.ps1 -Package Zip             # ohne Rueckfragen, ZIP erzeugen
    .\build.ps1 -Package Setup,Zip       # Setup.exe + ZIP (wie der Release-Workflow)
    .\build.ps1 -UpdateRuntime -Sign     # neuestes JDK 8 + signieren
    .\build.ps1 -Package Zip -LocalSettings   # Paket fuer die eigene Firma
#>

[CmdletBinding()]
param(
    [ValidateSet("Ask", "Setup", "Zip", "Iso", "None")]
    [string[]]$Package = @("Ask"),
    [switch]$UpdateRuntime,
    [switch]$Sign,
    [string]$SignCert = "",
    [switch]$SkipTests,
    [switch]$LocalSettings,
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"
$ProgressPreference    = "SilentlyContinue"   # beschleunigt Invoke-WebRequest in PS 5.1 erheblich
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path

# -- Gepinnte Abhaengigkeiten --------------------------------------------------
$IcedTeaVersion = "1.8.8"
$IcedTeaUrl     = "https://github.com/AdoptOpenJDK/IcedTea-Web/releases/download/icedtea-web-$IcedTeaVersion/icedtea-web-$IcedTeaVersion.win.bin.zip"
$IcedTeaSha256  = "058df8ed0f7dd782625912685148f0a75b3d2eccb0d7a90ecab6b917555ea580"
$TemurinApi     = "https://api.adoptium.net/v3/assets/latest/8/hotspot?architecture=x64&image_type=jdk&os=windows&vendor=eclipse"
# Inno Setup (nur fuer -Package Setup), signiert von Pyrsys B.V. (Inno-Setup-Entwickler)
$InnoVersion    = "6.7.4"
$InnoUrl        = "https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe"
$InnoSha256     = "a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c"
$InnoSigner     = "O=Pyrsys B.V."
$TimestampUrl   = "http://timestamp.digicert.com"   # RFC 3161; http ist hier ueblich, die Antwort ist selbst signiert

# -- Pfade ---------------------------------------------------------------------
$SrcDir       = Join-Path $Root "src\JnlpLauncher"
$CsprojFile   = Join-Path $SrcDir "JnlpLauncher.csproj"
$TestProject  = Join-Path $Root "tests\BLPrintCompanion.Core.Tests\BLPrintCompanion.Core.Tests.csproj"
$SettingsFile = Join-Path $Root "config\settings.json"
$LocalSettingsFile = Join-Path $Root "config\settings.local.json"
$NoticesFile  = Join-Path $Root "THIRD-PARTY-NOTICES.md"
$LicenseFile  = Join-Path $Root "LICENSE"
$BuildDir     = Join-Path $Root "build"
$PublishDir   = Join-Path $BuildDir "publish"
$DownloadDir  = Join-Path $BuildDir "downloads"
$DistDir      = Join-Path $Root "dist"
$OutDir       = Join-Path $DistDir "BLPrintCompanion"
$DepsDir      = Join-Path $Root "dependencies"
$Jre8Dir      = Join-Path $DepsDir "jre8"
$IcedTeaDir   = Join-Path $DepsDir "icedtea"
$InnoDir      = Join-Path $DepsDir "innosetup"
$InnoScript   = Join-Path $Root "installer\BLPrintCompanion.iss"

function Write-Step($text)  { Write-Host ""; Write-Host $text -ForegroundColor Yellow }
function Write-Ok($text)    { Write-Host "  OK: $text" -ForegroundColor Green }
function Write-Info($text)  { Write-Host "  $text" -ForegroundColor Gray }
function Write-Warn($text)  { Write-Host "  WARNUNG: $text" -ForegroundColor Yellow }

function Get-DirSizeMB($path) {
    [math]::Round(((Get-ChildItem $path -Recurse -File -ErrorAction SilentlyContinue |
        Measure-Object -Property Length -Sum).Sum) / 1MB, 1)
}

function Invoke-VerifiedDownload([string]$Url, [string]$Sha256, [string]$OutFile) {
    New-Item -ItemType Directory -Path (Split-Path $OutFile) -Force | Out-Null
    Write-Info "Download: $Url"
    Invoke-WebRequest -Uri $Url -OutFile $OutFile -UseBasicParsing
    $actual = (Get-FileHash -Path $OutFile -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $Sha256.ToLowerInvariant()) {
        Remove-Item $OutFile -Force
        throw "SHA256-Pruefung fehlgeschlagen fuer $Url`n  erwartet: $Sha256`n  erhalten: $actual"
    }
    Write-Ok "SHA256 geprueft ($actual)"
}

# Entpackt ein ZIP mit genau einem Wurzelordner und legt dessen INHALT nach $Destination
# (lose Dateien neben dem Wurzelordner, z.B. sign.txt bei IcedTea-Web, werden ignoriert)
function Expand-SingleRootZip([string]$ZipFile, [string]$Destination) {
    $tmp = Join-Path $BuildDir ("extract-" + [guid]::NewGuid().ToString("N"))
    Expand-Archive -Path $ZipFile -DestinationPath $tmp -Force
    $rootDirs = @(Get-ChildItem $tmp -Directory)
    $src = if ($rootDirs.Count -eq 1) { $rootDirs[0].FullName } else { $tmp }
    if (Test-Path $Destination) { Remove-Item $Destination -Recurse -Force }
    New-Item -ItemType Directory -Path (Split-Path $Destination) -Force | Out-Null
    Move-Item -Path $src -Destination $Destination
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
}

# Schreibt release.json (UTF-8 ohne BOM) und - falls ein Zertifikat vorhanden ist - eine
# RSA-SHA256-Signatur (PKCS#1 v1.5, Base64) ueber die exakten Dateibytes nach release.json.sig.
# Die App prueft diese Signatur gegen das Zertifikat, mit dem sie selbst signiert ist.
function Write-ReleaseManifest([string]$Path, [System.Collections.IDictionary]$Data, $SigningCert) {
    $json = $Data | ConvertTo-Json
    [System.IO.File]::WriteAllText($Path, $json, (New-Object System.Text.UTF8Encoding($false)))
    if ($SigningCert) {
        $rsa = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($SigningCert)
        if (-not $rsa) { throw "Das Zertifikat enthaelt keinen privaten RSA-Schluessel." }
        $bytes = [System.IO.File]::ReadAllBytes($Path)
        $sig = $rsa.SignData($bytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256,
                             [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
        [System.IO.File]::WriteAllText("$Path.sig", [Convert]::ToBase64String($sig), [System.Text.Encoding]::ASCII)
    }
}

function Get-InstalledJavaVersion {
    $release = Join-Path $Jre8Dir "release"
    if (-not (Test-Path $release)) { return $null }
    $line = Get-Content $release | Where-Object { $_ -like "JAVA_VERSION=*" } | Select-Object -First 1
    if ($line) { return $line.Substring(13).Trim('"') } else { return $null }
}

function Get-Java8Update([string]$v) {
    if ($v -match '(?:1\.8\.0_|8u)(\d+)') { return [int]$Matches[1] } else { return $null }
}

Write-Host ""
Write-Host "  ==========================================" -ForegroundColor Cyan
Write-Host "    BL Print Companion - Build"               -ForegroundColor Cyan
Write-Host "  ==========================================" -ForegroundColor Cyan

# Sucht Inno Setup >= 6.3 (ISCC.exe). Fehlt es, wird die gepinnte Version geprueft (SHA256 + Signatur)
# heruntergeladen und ohne Adminrechte portabel nach dependencies\innosetup installiert.
function Get-InnoCompiler {
    $candidates = @(
        (Join-Path $InnoDir "ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) {
            # ISCC.exe traegt die Version je nach Ausgabe in FileVersion oder nur in ProductVersion
            $vi = (Get-Item $c).VersionInfo
            $v = [Version]::new([Math]::Max($vi.FileMajorPart, $vi.ProductMajorPart),
                $(if ($vi.FileMajorPart -gt 0) { $vi.FileMinorPart } else { $vi.ProductMinorPart }))
            if ($v -ge [Version]"6.3") { Write-Ok "Inno Setup $v ($c)"; return $c }
            Write-Info "Inno Setup $v ist zu alt (mind. 6.3): $c"
        }
    }
    $installer = Join-Path $BuildDir "innosetup-$InnoVersion.exe"
    Invoke-VerifiedDownload -Url $InnoUrl -Sha256 $InnoSha256 -OutFile $installer
    $sig = Get-AuthenticodeSignature -FilePath $installer
    if ($sig.Status -ne "Valid" -or $sig.SignerCertificate.Subject -notlike "*$InnoSigner*") {
        throw "Signatur des Inno-Setup-Installers ungueltig: $($sig.Status) $($sig.SignerCertificate.Subject)"
    }
    Write-Ok "Signatur geprueft ($($sig.SignerCertificate.Subject))"
    if (Test-Path $InnoDir) { Remove-Item $InnoDir -Recurse -Force }
    $p = Start-Process -FilePath $installer -Wait -PassThru -ArgumentList @(
        "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CURRENTUSER", "/PORTABLE=1", "/DIR=`"$InnoDir`"")
    $iscc = Join-Path $InnoDir "ISCC.exe"
    if ($p.ExitCode -ne 0 -or -not (Test-Path $iscc)) { throw "Inno Setup konnte nicht installiert werden (Exit $($p.ExitCode))." }
    Write-Ok "Inno Setup $InnoVersion portabel installiert ($InnoDir)"
    return $iscc
}

# -- [1/6] Werkzeuge -----------------------------------------------------------
Write-Step "[1/6] Pruefe Werkzeuge..."
try { $sdk = (& dotnet --version) } catch { $sdk = $null }
if (-not $sdk -or ([int]($sdk.Split('.')[0]) -lt 10)) {
    throw ".NET 10 SDK fehlt (gefunden: '$sdk'): https://dotnet.microsoft.com/download/dotnet/10.0"
}
Write-Ok ".NET SDK $sdk"
if (-not (Test-Path $CsprojFile))   { throw "Projektdatei fehlt: $CsprojFile" }
if (-not (Test-Path $SettingsFile)) { throw "Grundeinstellungen fehlen: $SettingsFile" }
if ($LocalSettings) {
    if ($env:GITHUB_ACTIONS) { throw "-LocalSettings ist in GitHub Actions nicht erlaubt (Firmendaten gehoeren nicht in oeffentliche Releases)." }
    if (-not (Test-Path $LocalSettingsFile)) {
        throw "$LocalSettingsFile fehlt -> Vorlage config\settings.local.example.json kopieren und Server eintragen."
    }
}
New-Item -ItemType Directory -Path $BuildDir -Force | Out-Null

# -- [2/6] Abhaengigkeiten -----------------------------------------------------
Write-Step "[2/6] Abhaengigkeiten (Temurin JDK 8, IcedTea-Web)..."

# Temurin JDK 8
$javaExe = Join-Path $Jre8Dir "bin\java.exe"
$installed = Get-InstalledJavaVersion
$latest = $null
try {
    $assets = Invoke-RestMethod -Uri $TemurinApi -UseBasicParsing
    $latest = @($assets)[0]
} catch {
    Write-Warn "Adoptium-API nicht erreichbar: $($_.Exception.Message)"
}

$needJdk = $UpdateRuntime -or -not (Test-Path $javaExe)
if ($latest -and $installed -and -not $needJdk) {
    $iu = Get-Java8Update $installed; $lu = Get-Java8Update $latest.version.openjdk_version
    if ($iu -and $lu -and $iu -lt $lu) {
        Write-Warn "Installiert: $installed, verfuegbar: $($latest.version.openjdk_version) -> mit -UpdateRuntime aktualisieren"
    }
}

if ($needJdk) {
    if (-not $latest) { throw "JDK 8 fehlt und die Adoptium-API ist nicht erreichbar." }
    $pkg = $latest.binary.package
    Write-Info "Temurin $($latest.version.openjdk_version) ($($pkg.name))"
    $zip = Join-Path $DownloadDir $pkg.name
    Invoke-VerifiedDownload -Url $pkg.link -Sha256 $pkg.checksum -OutFile $zip
    Expand-SingleRootZip -ZipFile $zip -Destination $Jre8Dir
    $installed = Get-InstalledJavaVersion
}
if (-not (Test-Path $javaExe)) { throw "java.exe fehlt: $javaExe" }
if (-not (Test-Path (Join-Path $Jre8Dir "lib\tools.jar"))) {
    throw "In $Jre8Dir liegt nur ein JRE. IcedTea-Web benoetigt ein JDK 8 (mit lib\tools.jar)."
}
Write-Ok "Temurin JDK $installed"

# IcedTea-Web (gestartet wird nur javaws.jar ueber das signierte javaw.exe des JDK)
$javawsJar = Join-Path $IcedTeaDir "share\icedtea-web\javaws.jar"
if (-not (Test-Path $javawsJar)) {
    $zip = Join-Path $DownloadDir "icedtea-web-$IcedTeaVersion.win.bin.zip"
    Invoke-VerifiedDownload -Url $IcedTeaUrl -Sha256 $IcedTeaSha256 -OutFile $zip
    Expand-SingleRootZip -ZipFile $zip -Destination $IcedTeaDir
}
if (-not (Test-Path $javawsJar)) { throw "javaws.jar fehlt: $javawsJar" }
Write-Ok "IcedTea-Web ($IcedTeaDir)"

# -- [3/6] Tests + Kompilieren -------------------------------------------------
Write-Step "[3/6] Tests und Kompilierung..."

# Nur eine aus DIESEM Projekt laufende Instanz beenden (sperrt sonst die EXE)
Get-Process -Name "BLPrintCompanion" -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase) } |
    ForEach-Object { Write-Info "Beende laufende Instanz (PID $($_.Id))"; $_ | Stop-Process -Force }
& dotnet build-server shutdown | Out-Null

if (Test-Path $PublishDir) { Remove-Item $PublishDir -Recurse -Force }

if (-not $SkipTests) {
    & dotnet test $TestProject -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "Unit-Tests fehlgeschlagen." }
    Write-Ok "Unit-Tests"
}

if (-not $Version) {
    $now = Get-Date
    $Version = "{0}.{1}.{2}.0" -f $now.Year, $now.Month, $now.Day
}
$parsedVersion = $null
if (-not [Version]::TryParse($Version, [ref]$parsedVersion) -or $parsedVersion.Revision -lt 0 -or
    @($parsedVersion.Major, $parsedVersion.Minor, $parsedVersion.Build, $parsedVersion.Revision | Where-Object { $_ -gt 65534 }).Count -gt 0) {
    throw "Ungueltige Version '$Version' (erwartet: JJJJ.M.T.N, jede Zahl <= 65534)."
}
Write-Info "Version: $Version"
& dotnet publish $CsprojFile -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:Version=$Version -o $PublishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish fehlgeschlagen." }

$ExePath = Join-Path $PublishDir "BLPrintCompanion.exe"
if (-not (Test-Path $ExePath)) { throw "BLPrintCompanion.exe nicht gefunden nach publish." }
Write-Ok ("BLPrintCompanion.exe ({0} MB)" -f [math]::Round((Get-Item $ExePath).Length / 1MB, 1))

# -- [4/6] Portabler Ordner ----------------------------------------------------
Write-Step "[4/6] Erstelle portablen Ordner..."
if (Test-Path $OutDir) { Remove-Item $OutDir -Recurse -Force }
$RuntimeOut = Join-Path $OutDir "engine_room\runtime"
New-Item -ItemType Directory -Path $RuntimeOut -Force | Out-Null

Copy-Item $ExePath (Join-Path $OutDir "BLPrintCompanion.exe")
Copy-Item $SettingsFile (Join-Path $OutDir "engine_room\settings.json")
if ($LocalSettings) {
    Copy-Item $LocalSettingsFile (Join-Path $OutDir "engine_room\settings.local.json")
    Write-Ok "Firmen-Freigabeliste beigelegt (engine_room\settings.local.json)"
}
if (Test-Path $NoticesFile) { Copy-Item $NoticesFile $OutDir }
if (Test-Path $LicenseFile) { Copy-Item $LicenseFile (Join-Path $OutDir "LICENSE.txt") }
Copy-Item -Path $Jre8Dir    -Destination (Join-Path $RuntimeOut "jre8")    -Recurse
Copy-Item -Path $IcedTeaDir -Destination (Join-Path $RuntimeOut "icedtea") -Recurse

# IcedTea-Web verschlanken: Doku, Quellcode und die unsignierten Starter (bin\*.exe) werden nicht benoetigt.
# Die App startet javaws.jar direkt mit dem signierten javaw.exe (gleicher Classpath wie javaws.exe).
$IceOut = Join-Path $RuntimeOut "icedtea"
$before = Get-DirSizeMB $IceOut
foreach ($rel in @("bin", "icedtea-web-docs", "share\doc", "share\man", "netx.src.zip", "plugin.src.zip", "sign.txt")) {
    $p = Join-Path $IceOut $rel
    if (Test-Path $p) { Remove-Item $p -Recurse -Force; Write-Info "Entfernt: icedtea\$rel" }
}
Write-Ok "IcedTea-Web: $before MB -> $(Get-DirSizeMB $IceOut) MB"

# JDK verschlanken. LICENSE, ASSEMBLY_EXCEPTION, THIRD_PARTY_README und legal\ bleiben erhalten (GPL-Pflicht).
$JreOut = Join-Path $RuntimeOut "jre8"
$before = Get-DirSizeMB $JreOut
$removeJdk = @(
    "db", "include", "man", "sample", "demo", "src.zip",
    "jre\lib\deploy", "jre\lib\oblique-fonts", "jre\plugin",
    "javaws.exe", "bin\javaws.exe", "jre\bin\javaws.exe", "jre\lib\javaws.jar", "jre\lib\deploy.jar"
)
foreach ($rel in $removeJdk) {
    $p = Join-Path $JreOut $rel
    if (Test-Path $p) { Remove-Item $p -Recurse -Force; Write-Info "Entfernt: jre8\$rel" }
}
foreach ($pattern in @("*javafx*", "*jfxrt*", "*jfxmedia*", "*jfxwebkit*")) {
    Get-ChildItem $JreOut -Recurse -File -Filter $pattern -ErrorAction SilentlyContinue |
        ForEach-Object { Remove-Item $_.FullName -Force; Write-Info "Entfernt: $($_.Name)" }
}
Write-Ok "JDK: $before MB -> $(Get-DirSizeMB $JreOut) MB"

# Alles da, was die App zur Laufzeit braucht? (siehe IcedTeaRuntime.FindMissingFile)
foreach ($needed in @("jre8\bin\javaw.exe", "jre8\bin\keytool.exe", "icedtea\share\icedtea-web\javaws.jar")) {
    if (-not (Test-Path (Join-Path $RuntimeOut $needed))) { throw "Im Paket fehlt: engine_room\runtime\$needed" }
}
Write-Ok "Portabler Ordner: $(Get-DirSizeMB $OutDir) MB"

# -- [5/6] Signieren (optional) ------------------------------------------------
Write-Step "[5/6] Code Signing..."
$DistExe = Join-Path $OutDir "BLPrintCompanion.exe"
$SigningCert = $null
$PfxFile = if ($SignCert) { $SignCert } else { Join-Path $Root "codesign.pfx" }

if (-not ($Sign -or $SignCert)) {
    Write-Info "Uebersprungen (ohne -Sign)."
} elseif (-not (Test-Path $PfxFile)) {
    throw "$PfxFile nicht gefunden -> erst .\create_cert.ps1 ausfuehren."
} else {
    if ($env:CODESIGN_PFX_PASSWORD) {
        $pfxPassword = ConvertTo-SecureString $env:CODESIGN_PFX_PASSWORD -AsPlainText -Force
    } else {
        $pfxPassword = Read-Host "  PFX-Passwort" -AsSecureString
    }
    $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::UserKeySet
    $cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($PfxFile, $pfxPassword, $flags)
    try {
        $result = Set-AuthenticodeSignature -FilePath $DistExe -Certificate $cert -HashAlgorithm SHA256 `
            -TimestampServer $TimestampUrl -IncludeChain Signer
        if (-not $result.SignerCertificate) { throw "Signierung fehlgeschlagen: $($result.StatusMessage)" }
        Write-Ok "Signiert von $($cert.Subject) (gueltig bis $($cert.NotAfter.ToString('yyyy-MM-dd')))"

        $SigningCert = $cert   # wird spaeter noch fuer release.json gebraucht
    } catch {
        $cert.Dispose()
        throw
    }
}

# -- [6/6] Paket -----------------------------------------------------------------
Write-Step "[6/6] Distributionspaket..."
if ($Package -contains "Ask") {
    Write-Host "    [1] Setup.exe  (Installation ohne Adminrechte, Desktop-Verknuepfung, .jnlp per Doppelklick)" -ForegroundColor Cyan
    Write-Host "    [2] ZIP        (portabel, Benutzer muss vor dem Start entpacken)" -ForegroundColor Gray
    Write-Host "    [3] ISO        (Doppelklick oeffnet ein Laufwerk; keine In-App-Updates)" -ForegroundColor Gray
    Write-Host "    [4] Keins" -ForegroundColor Gray
    switch (Read-Host "  Auswahl (1/2/3/4, Enter = 1)") {
        "2"     { $Package = @("Zip") }
        "3"     { $Package = @("Iso") }
        "4"     { $Package = @("None") }
        default { $Package = @("Setup") }
    }
}

$IsoPath   = Join-Path $DistDir "BLPrintCompanion.iso"
$ZipPath   = Join-Path $DistDir "BLPrintCompanion.zip"
$AppZipPath = Join-Path $DistDir "BLPrintCompanion-app.zip"
$SetupPath = Join-Path $DistDir "BLPrintCompanion-Setup.exe"
# keine veralteten Pakete liegen lassen
if ((Test-Path $ZipPath) -and $Package -notcontains "Zip") { Remove-Item $ZipPath -Force }
if ((Test-Path $AppZipPath) -and $Package -notcontains "Zip") { Remove-Item $AppZipPath -Force }
if ((Test-Path $SetupPath) -and $Package -notcontains "Setup") { Remove-Item $SetupPath -Force }

if ($Package -contains "Setup") {
    $iscc = Get-InnoCompiler
    if (Test-Path $SetupPath) { Remove-Item $SetupPath -Force }
    $repoUrl = "https://github.com"
    if ((Get-Content $SettingsFile -Raw) -match '"updateRepository"\s*:\s*"([A-Za-z0-9._-]+/[A-Za-z0-9._-]+)"') {
        $repoUrl = "https://github.com/$($Matches[1])"
    }
    & $iscc /Q "/DAppVersion=$Version" "/DSourceDir=$OutDir" "/DOutputDir=$DistDir" "/DRepoUrl=$repoUrl" $InnoScript
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $SetupPath)) { throw "Setup konnte nicht erstellt werden (ISCC Exit $LASTEXITCODE)." }
    if ($SigningCert) {
        $result = Set-AuthenticodeSignature -FilePath $SetupPath -Certificate $SigningCert -HashAlgorithm SHA256 `
            -TimestampServer $TimestampUrl -IncludeChain Signer
        if (-not $result.SignerCertificate) { throw "Signierung des Setups fehlgeschlagen: $($result.StatusMessage)" }
    }
    Write-Ok ("BLPrintCompanion-Setup.exe ({0} MB{1})" -f [math]::Round((Get-Item $SetupPath).Length / 1MB, 1),
        $(if ($SigningCert) { ", signiert" } else { ", NICHT signiert" }))
}

if ($Package -contains "Iso") {
    if (Test-Path $IsoPath) {
        $mounted = Get-DiskImage -ImagePath $IsoPath -ErrorAction SilentlyContinue
        if ($mounted -and $mounted.Attached) { Dismount-DiskImage -ImagePath $IsoPath | Out-Null }
        Remove-Item $IsoPath -Force
    }

    $fsi = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
    $fsi.FileSystemsToCreate = 4  # UDF
    $fsi.VolumeName = "BLPrintCompanion"
    $fsi.Root.AddTree($OutDir, $false)
    $result = $fsi.CreateResultImage()
    $imageStream = $result.ImageStream

    if (-not ("IStreamHelper" -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
public static class IStreamHelper {
    public static void WriteToFile(object comStream, string path) {
        var stream = (IStream)comStream;
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write)) {
            byte[] buf = new byte[65536];
            IntPtr bytesReadPtr = Marshal.AllocHGlobal(sizeof(int));
            try {
                while (true) {
                    stream.Read(buf, buf.Length, bytesReadPtr);
                    int bytesRead = Marshal.ReadInt32(bytesReadPtr);
                    if (bytesRead <= 0) break;
                    fs.Write(buf, 0, bytesRead);
                }
            } finally { Marshal.FreeHGlobal(bytesReadPtr); }
        }
    }
}
"@
    }
    [IStreamHelper]::WriteToFile($imageStream, $IsoPath)
    foreach ($o in @($imageStream, $result, $fsi)) {
        [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($o) | Out-Null
    }
    Write-Ok ("BLPrintCompanion.iso ({0} MB)" -f [math]::Round((Get-Item $IsoPath).Length / 1MB, 1))
}
if ($Package -contains "Zip") {
    if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($OutDir, $ZipPath,
        [System.IO.Compression.CompressionLevel]::Optimal, $true)
    Write-Ok ("BLPrintCompanion.zip ({0} MB)" -f [math]::Round((Get-Item $ZipPath).Length / 1MB, 1))

    # Kleineres Programmpaket fuer In-App-Updates: alles ausser engine_room\runtime (Java-Laufzeit).
    # Gleicher Aufbau wie das volle Paket (Stammordner BLPrintCompanion\).
    if (Test-Path $AppZipPath) { Remove-Item $AppZipPath -Force }
    Add-Type -AssemblyName System.IO.Compression
    $runtimePrefix = (Join-Path $OutDir "engine_room\runtime") + "\"
    $rootName = Split-Path $OutDir -Leaf
    $appZip = [System.IO.Compression.ZipFile]::Open($AppZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        Get-ChildItem $OutDir -Recurse -File -Force |
            Where-Object { -not $_.FullName.StartsWith($runtimePrefix, [StringComparison]::OrdinalIgnoreCase) } |
            ForEach-Object {
                $entry = $rootName + "/" + $_.FullName.Substring($OutDir.Length).TrimStart('\').Replace('\', '/')
                [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($appZip, $_.FullName, $entry,
                    [System.IO.Compression.CompressionLevel]::Optimal)
            }
    } finally { $appZip.Dispose() }
    Write-Ok ("BLPrintCompanion-app.zip ({0} MB, ohne Java-Laufzeit)" -f [math]::Round((Get-Item $AppZipPath).Length / 1MB, 1))
}
if ($Package -contains "None") { Write-Info "Kein Paket." }

# Update-Manifest fuer die In-App-Updates (nur zusammen mit dem ZIP sinnvoll)
$ManifestPath = Join-Path $DistDir "release.json"
foreach ($old in @($ManifestPath, "$ManifestPath.sig", "$ManifestPath.keysig")) { if (Test-Path $old) { Remove-Item $old -Force } }
if ($LocalSettings -and (Test-Path $ZipPath)) {
    Write-Info "Kein release.json: Dieses Paket enthaelt Firmendaten und ist nur fuer die interne Verteilung."
} elseif (Test-Path $ZipPath) {
    $commit = $env:GITHUB_SHA
    if (-not $commit) { try { $commit = (& git -C $Root rev-parse HEAD 2>$null) } catch { $commit = $null } }
    $manifest = [ordered]@{
        version   = $Version
        tag       = "v$Version"
        asset     = "BLPrintCompanion.zip"
        sha256    = (Get-FileHash $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        temurin   = $installed
        icedtea   = $IcedTeaVersion
        commit    = $commit
        published = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    }
    if (Test-Path $AppZipPath) {
        # Nur nutzbar, wenn temurin/icedtea oben genau der installierten Laufzeit entsprechen (prueft die App)
        $manifest.appAsset  = "BLPrintCompanion-app.zip"
        $manifest.appSha256 = (Get-FileHash $AppZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    Write-ReleaseManifest -Path $ManifestPath -Data $manifest -SigningCert $SigningCert
    if ($SigningCert) { Write-Ok "release.json + release.json.sig (signiert)" }
    else { Write-Warn "release.json ist NICHT mit dem Zertifikat signiert (ohne -Sign). Signierte Installationen lehnen dieses Update ab." }
    Write-Info "Update-Signatur (release.json.keysig): dotnet run --project tools\UpdateSigning -- sign dist\release.json --key update-signing.key"
}
if ($SigningCert) { $SigningCert.Dispose() }

# Pruefsummen fuer die Weitergabe
$hashTargets = @($DistExe) + @($SetupPath, $IsoPath, $ZipPath, $AppZipPath | Where-Object { Test-Path $_ })
$hashLines = $hashTargets | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_ -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path $_ -Leaf)
}
$hashLines | Set-Content -Path (Join-Path $DistDir "SHA256SUMS.txt") -Encoding ASCII

Write-Host ""
Write-Host "  ==========================================" -ForegroundColor Green
Write-Host "    Build abgeschlossen ($Version)"            -ForegroundColor Green
Write-Host "  ==========================================" -ForegroundColor Green
Write-Host "    dist\BLPrintCompanion\    portabler Ordner" -ForegroundColor Cyan
if (Test-Path $SetupPath) { Write-Host "    dist\BLPrintCompanion-Setup.exe  Installation ohne Adminrechte" -ForegroundColor Cyan }
if (Test-Path $IsoPath) { Write-Host "    dist\BLPrintCompanion.iso" -ForegroundColor Cyan }
if (Test-Path $ZipPath) { Write-Host "    dist\BLPrintCompanion.zip" -ForegroundColor Cyan }
if (Test-Path $AppZipPath) { Write-Host "    dist\BLPrintCompanion-app.zip  Programm-Update ohne Java" -ForegroundColor Cyan }
if (Test-Path $ManifestPath) { Write-Host "    dist\release.json         Update-Manifest" -ForegroundColor Cyan }
Write-Host "    dist\SHA256SUMS.txt       Pruefsummen" -ForegroundColor Cyan
Write-Host ""
