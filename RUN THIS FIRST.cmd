@echo off
chcp 65001 >nul 2>&1
setlocal EnableDelayedExpansion

:: --- Change to script directory ---
cd /d "%~dp0"

:: Fingerabdruck (SHA-1) des Zertifikats, mit dem dieses Paket signiert wurde.
:: Wird von build.ps1 beim Signieren eingetragen; nur GENAU dieses Zertifikat wird installiert.
set "EXPECTED_SHA1=__CERT_SHA1__"

:: --- Language strings ---
:: English
set "EN_TITLE=BL Print Companion - First Time Setup"
set "EN_CHECKING=Checking certificate..."
set "EN_CERT_INSTALL=Installing security certificate..."
set "EN_CERT_OK=Certificate installed successfully."
set "EN_CERT_ALREADY=Certificate is already installed."
set "EN_CERT_FAIL=Installation failed. Please contact IT support."
set "EN_UNBLOCK=Preparing application..."
set "EN_UNBLOCK_OK=Application ready."
set "EN_LAUNCH=Starting BL Print Companion..."
set "EN_DONE=Setup complete! You can now start BLPrintCompanion.exe directly."
set "EN_CERT_MISMATCH=ERROR: The certificate does not match this package. Nothing was installed. Please download the program again."
set "EN_CERT_MISSING=ERROR: engine_room\BLPrintCompanion.cer not found in this folder."
set "EN_EXE_MISSING=ERROR: BLPrintCompanion.exe not found in this folder."
set "EN_PRESS_KEY=Press any key to close..."

:: Deutsch
set "DE_TITLE=BL Print Companion - Ersteinrichtung"
set "DE_CHECKING=Pruefe Zertifikat..."
set "DE_CERT_INSTALL=Installiere Sicherheitszertifikat..."
set "DE_CERT_OK=Zertifikat erfolgreich installiert."
set "DE_CERT_ALREADY=Zertifikat ist bereits installiert."
set "DE_CERT_FAIL=Installation fehlgeschlagen. Bitte an den IT-Support wenden."
set "DE_UNBLOCK=Bereite Anwendung vor..."
set "DE_UNBLOCK_OK=Anwendung bereit."
set "DE_LAUNCH=Starte BL Print Companion..."
set "DE_DONE=Einrichtung abgeschlossen! BLPrintCompanion.exe kann jetzt direkt gestartet werden."
set "DE_CERT_MISMATCH=FEHLER: Das Zertifikat passt nicht zu diesem Paket. Es wurde nichts installiert. Bitte das Programm neu herunterladen."
set "DE_CERT_MISSING=FEHLER: engine_room\BLPrintCompanion.cer nicht in diesem Ordner gefunden."
set "DE_EXE_MISSING=FEHLER: BLPrintCompanion.exe nicht in diesem Ordner gefunden."
set "DE_PRESS_KEY=Beliebige Taste zum Schliessen..."

:: Francais
set "FR_TITLE=BL Print Companion - Premiere configuration"
set "FR_CHECKING=Verification du certificat..."
set "FR_CERT_INSTALL=Installation du certificat de securite..."
set "FR_CERT_OK=Certificat installe avec succes."
set "FR_CERT_ALREADY=Le certificat est deja installe."
set "FR_CERT_FAIL=Echec de l installation. Veuillez contacter le support informatique."
set "FR_UNBLOCK=Preparation de l'application..."
set "FR_UNBLOCK_OK=Application prete."
set "FR_LAUNCH=Demarrage de BL Print Companion..."
set "FR_DONE=Configuration terminee! Vous pouvez maintenant lancer BLPrintCompanion.exe."
set "FR_CERT_MISMATCH=ERREUR: Le certificat ne correspond pas a ce paquet. Rien n a ete installe. Veuillez retelecharger le programme."
set "FR_CERT_MISSING=ERREUR: engine_room\BLPrintCompanion.cer introuvable dans ce dossier."
set "FR_EXE_MISSING=ERREUR: BLPrintCompanion.exe introuvable dans ce dossier."
set "FR_PRESS_KEY=Appuyez sur une touche pour fermer..."

:: --- Language selection (neutral prompt - no single language favored) ---
echo.
echo   ==========================================
echo        BL Print Companion - Setup
echo   ==========================================
echo.
echo     [1] English
echo     [2] Deutsch
echo     [3] Francais
echo.
set "LANG_CHOICE=1"
set /p "LANG_CHOICE=  Select / Waehlen / Choisir [1-3]: "

if "%LANG_CHOICE%"=="2" (set "L=DE") else if "%LANG_CHOICE%"=="3" (set "L=FR") else (set "L=EN")

:: --- Map selected language to active strings ---
for %%V in (TITLE CHECKING CERT_MISMATCH CERT_INSTALL CERT_OK CERT_ALREADY CERT_FAIL UNBLOCK UNBLOCK_OK LAUNCH DONE CERT_MISSING EXE_MISSING PRESS_KEY) do (
    call set "MSG_%%V=%%!L!_%%V%%"
)

:: --- Display header in selected language ---
cls
echo.
echo   ==========================================
echo     !MSG_TITLE!
echo   ==========================================
echo.

:: --- Check required files ---
if not exist "engine_room\BLPrintCompanion.cer" (
    echo   [X] !MSG_CERT_MISSING!
    echo.
    echo   !MSG_PRESS_KEY!
    pause >nul
    exit /b 1
)

if not exist "BLPrintCompanion.exe" (
    echo   [X] !MSG_EXE_MISSING!
    echo.
    echo   !MSG_PRESS_KEY!
    pause >nul
    exit /b 1
)

:: --- Verify certificate: exactly the one this package was signed with, never a CA ---
echo   !MSG_CHECKING!
set "ACTUAL_SHA1="
for /f "usebackq delims=" %%T in (`powershell -NoProfile -NonInteractive -Command "try { $c = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2('%~dp0engine_room\BLPrintCompanion.cer'); $bc = $c.Extensions['2.5.29.19']; if ($bc -and $bc.CertificateAuthority) { 'CA' } else { $c.Thumbprint } } catch { 'ERR' }"`) do set "ACTUAL_SHA1=%%T"
if /i not "!ACTUAL_SHA1!"=="!EXPECTED_SHA1!" (
    echo   [X] !MSG_CERT_MISMATCH!
    echo.
    echo   !MSG_PRESS_KEY!
    pause >nul
    exit /b 1
)
echo.

:: --- Install certificate for the current user only (no admin rights, no machine-wide trust) ---
echo   !MSG_CERT_INSTALL!
certutil -user -verifystore Root !EXPECTED_SHA1! >nul 2>&1
if !errorlevel! equ 0 (
    echo   [OK] !MSG_CERT_ALREADY!
) else (
    :: Windows zeigt dabei einmal eine Sicherheitsabfrage mit dem Fingerabdruck an
    certutil -user -addstore Root "engine_room\BLPrintCompanion.cer" >nul 2>&1
    if !errorlevel! equ 0 (
        echo   [OK] !MSG_CERT_OK!
    ) else (
        echo   [!]  !MSG_CERT_FAIL!
    )
)
certutil -user -addstore TrustedPublisher "engine_room\BLPrintCompanion.cer" >nul 2>&1
echo.

:: --- Unblock EXE (remove Mark-of-the-Web) ---
echo   !MSG_UNBLOCK!
powershell -Command "Unblock-File -Path '%~dp0BLPrintCompanion.exe'" >nul 2>&1
echo   [OK] !MSG_UNBLOCK_OK!
echo.

:: --- Launch application ---
echo   !MSG_LAUNCH!
echo.
start "" "%~dp0BLPrintCompanion.exe"

echo   ==========================================
echo     !MSG_DONE!
echo   ==========================================
echo.
echo   !MSG_PRESS_KEY!
pause >nul
