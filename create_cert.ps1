<#
.SYNOPSIS
    Erstellt ein selbstsigniertes Code-Signing-Zertifikat (codesign.pfx) fuer BL Print Companion.

.DESCRIPTION
    Das Zertifikat ist bewusst eingeschraenkt:
      - Basic Constraints: CA=false  -> kann KEINE weiteren Zertifikate ausstellen.
        Selbst wenn die PFX-Datei jemals in falsche Haende geraet, laesst sich damit
        keine gefaelschte Zertifizierungsstelle (z.B. fuer HTTPS) bauen.
      - Extended Key Usage: nur Code Signing.
      - RSA 3072 / SHA-256, 3 Jahre Laufzeit.

    Das PFX-Passwort wird verdeckt abgefragt und nicht gespeichert.

    Wozu: Mit diesem Schluessel werden die EXE und das Update-Manifest (release.json) signiert.
    Installierte Apps nehmen nur Updates an, die mit demselben Schluessel signiert sind.
    Auf den PCs muss das Zertifikat NICHT installiert werden. Gegen die Windows-Warnung
    "Unbekannter Herausgeber" und gegen Smart App Control hilft nur eine oeffentlich anerkannte
    Signatur; fuer Open-Source-Projekte bietet die SignPath Foundation das kostenlos an (siehe README).

.NOTES
    Windows 10/11, PowerShell als normaler Benutzer (kein Admin noetig).
#>

param(
    # Name des Herausgebers, wie Windows ihn anzeigt, z.B. -Subject "CN=Meine Firma IT, O=Meine Firma"
    [string]$Subject = "CN=BL Print Companion Publisher"
)

$ErrorActionPreference = "Stop"
$Root    = Split-Path -Parent $MyInvocation.MyCommand.Path
$PfxFile = Join-Path $Root "codesign.pfx"

Write-Host ""
Write-Host "  ==========================================" -ForegroundColor Cyan
Write-Host "    BL Print Companion - Zertifikat erstellen" -ForegroundColor Cyan
Write-Host "  ==========================================" -ForegroundColor Cyan
Write-Host ""

if (Test-Path $PfxFile) {
    Write-Host "  HINWEIS: codesign.pfx existiert bereits." -ForegroundColor Yellow
    if ((Read-Host "  Ueberschreiben? (j/n)") -ne "j") { Write-Host "  Abgebrochen."; exit 0 }
}

$pwd1 = Read-Host "  PFX-Passwort setzen (min. 12 Zeichen)" -AsSecureString
$pwd2 = Read-Host "  Passwort wiederholen" -AsSecureString

# Nur zum Vergleichen kurz entschluesseln, danach sofort wieder freigeben
$b1 = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($pwd1)
$b2 = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($pwd2)
try {
    $p1 = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b1)
    $p2 = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b2)
    if ($p1 -cne $p2)       { Write-Host "  FEHLER: Passwoerter stimmen nicht ueberein." -ForegroundColor Red; exit 1 }
    if ($p1.Length -lt 12)  { Write-Host "  FEHLER: Passwort zu kurz (min. 12 Zeichen)." -ForegroundColor Red; exit 1 }
} finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b1)
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b2)
    $p1 = $null; $p2 = $null
}

Write-Host ""
Write-Host "  Erstelle Zertifikat..." -ForegroundColor Yellow

$cert = New-SelfSignedCertificate `
    -Type CodeSigningCert `
    -Subject $Subject `
    -FriendlyName "BL Print Companion Code Signing" `
    -CertStoreLocation "Cert:\CurrentUser\My" `
    -NotAfter (Get-Date).AddYears(3) `
    -KeyUsage DigitalSignature `
    -KeyAlgorithm RSA `
    -KeyLength 3072 `
    -HashAlgorithm SHA256 `
    -KeyExportPolicy Exportable `
    -TextExtension @("2.5.29.19={critical}{text}ca=0")   # Basic Constraints: keine CA (EKU Code Signing setzt -Type)

try {
    Export-PfxCertificate -Cert $cert -FilePath $PfxFile -Password $pwd1 | Out-Null
    Write-Host "  OK: codesign.pfx gespeichert (Thumbprint $($cert.Thumbprint))" -ForegroundColor Green
} finally {
    # Privaten Schluessel nicht im Zertifikatsspeicher liegen lassen
    Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -Force -DeleteKey -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "  WICHTIG:" -ForegroundColor White
Write-Host "  1. codesign.pfx + Passwort sicher aufbewahren (z.B. Passwort-Manager)." -ForegroundColor Gray
Write-Host "  2. codesign.pfx NIEMALS ins Git einchecken (ist per .gitignore ausgeschlossen)." -ForegroundColor Yellow
Write-Host "  3. Signieren: .\build.ps1 -Sign" -ForegroundColor Gray
Write-Host ""
