# BL Print Companion

**Drag-and-drop launcher for Java Web Start applications (JNLP), no administrator rights required.**

Some ERP systems print bills of lading through a small Java 8 application that is delivered as a `.jnlp` file. Since Oracle discontinued Java Web Start, users have to install and configure OpenWebStart or IcedTea-Web themselves, which often fails in practice.

BL Print Companion ships everything that is needed:

- **Eclipse Temurin JDK 8** (portable)
- **IcedTea-Web** (only the Java library `javaws.jar`; it is started through `javaw.exe`, which is signed by the Eclipse Foundation)
- a simple interface: **drop the file → start**, in **English, German and French**, light or dark to match Windows

Users don't have to install or configure Java or Web Start: one setup by double-click, no admin rights at all.

---

## For users

### Installation (recommended)

1. Download `BLPrintCompanion-Setup.exe` from the [latest release](../../releases/latest) and double-click it.
2. Done. The setup needs **no administrator rights** and installs to `%LOCALAPPDATA%\Programs\BLPrintCompanion`. It creates a Start menu entry and, optionally, a desktop shortcut.
3. From then on, `.jnlp` files open with the Companion on **double-click** (can be turned off in the setup).

The setup appears in English, German or French, matching the Windows display language.

**Uninstall:** Settings → Apps → "BL Print Companion". The configured ERP servers and the language choice are kept in case of a later reinstall (`%LOCALAPPDATA%\BLPrintCompanion\`).

> If someone had previously assigned `.jnlp` to another program themselves (e.g. OpenWebStart), Windows keeps that choice. In that case: right-click the file → "Open with" → "BL Print Companion" → "Always".

### Without installation (portable)

1. Download `BLPrintCompanion.zip` and **extract it completely** (do not start it from inside the ZIP).
2. Start `BLPrintCompanion.exe`.

### Usage

Double-click the bill of lading file from the ERP: if it passes all checks, printing **starts right away**. Files dropped into the window or picked with the button wait for **Start printing**. You can also drop the `.jnlp` file directly onto `BLPrintCompanion.exe`.

The direct start can be switched off in the settings (gear icon → "Print BL files right away when opened"). Blocked files never start; the app shows why.

**Language:** The app starts in the Windows display language (English, German or French; otherwise English). It can be switched at the top right; the choice is remembered.

**Updates:** New versions are downloaded and verified **in the background** and installed **when you close the app**, without a click. Until then an **"Update"** button at the top right installs right away (the app restarts). If the Java runtime has not changed, only the smaller program package is downloaded. If a print application is still running, the update waits for the next close. Automatic installation can be switched off in the settings (gear icon → "Install updates automatically"); the button stays. If the app runs from an ISO or a read-only folder, the download page opens instead.

**Notifications:** If the app is in the background when something goes wrong (for example "Session expired" while the print application is in front), it also shows a Windows notification. Clicking it brings the app to the front.

**Connection problems:** Gear icon → **"Test connection"** checks Java, Web Start and every approved server (name resolution, HTTPS, the certificate as validated by Windows, and the print application of the loaded BL file). **"Copy support report"** copies versions, the results and the last log lines, with session data removed, so you can send them to IT.

> **Windows SmartScreen:** The setup is not signed with a publicly trusted certificate, so Windows may show "Unknown publisher" once. Choose "More info" → "Run anyway". See [Signing](#signing).

---

## Security model

A `.jnlp` file downloads program code from the internet and runs it. Therefore:

| Protection | Implementation |
|---|---|
| **Allowlist instead of warnings** | A file is only started if **every** address in it (`codebase`, `href`, `jar`, `nativelib`, `extension`, `icon`, …) points via `https://` to an approved server (see below). Everything else is **blocked**, without a "continue anyway" option. |
| **Real XML parsing** | The file is parsed as XML, not searched as text. DTDs and external entities are never loaded (no XXE). Local paths (`file:`, `C:\…`, UNC) and addresses with user info (`https://erp@evil…`) are rejected. |
| **No tampering after the check** | What gets started is a private copy of the **checked bytes**, not the original file. |
| **Isolated Java configuration** | IcedTea-Web gets its own configuration and cache folders under `%LOCALAPPDATA%\BLPrintCompanion`. The user's global Java settings and other Java applications are left untouched. |
| **No click traps** | IcedTea-Web security prompts are not shown; they are automatically **denied**. |
| **Publisher check** | Before starting, the app downloads the main JAR from the approved server (`https://` only, no redirects, max. 200 MB), reads its signing certificate and adds **only this publisher** to the isolated IcedTea trust store. Unsigned JARs are never made trusted. If the JNLP sets `jnlp.packEnabled=true`, the check downloads `<jar>.pack.gz` first and unpacks it with the bundled `unpack200`, exactly the file IcedTea-Web itself loads; company web filters (e.g. Zscaler) often block `.jar` downloads but let the packed variant through. |
| **Server certificate chains** | If the ERP server presents a cross-signed chain that IcedTea-Web's older validation cannot build (e.g. SwissSign), the app adds the root that Windows validated for that approved server to IcedTea's isolated CA store. Only for approved servers and only after a successful Windows validation. |
| **Only signed programs are started** | The app starts `javaw.exe` from Temurin (signed) with `javaws.jar`. IcedTea's unsigned `javaws.exe` is not shipped, so Smart App Control cannot block it. |
| **No secrets in logs** | Tokens and parameters in addresses (`?jnlp.token=…`) are redacted in logs, messages and error details. |
| **Clean environment** | Java starts with a minimal environment. `JAVA_TOOL_OPTIONS`, `_JAVA_OPTIONS`, `CLASSPATH` etc. from the user profile are not passed on. |
| **Protection against malicious objects** | Print applications such as the eDoc client read print data as serialized Java objects and ship libraries with known gadget chains (e.g. commons-collections 3.2.1). Java therefore starts with a process-wide deserialization filter (`jdk.serialFilter`) that blocks these classes. It is a pure blocklist: print data (JasperPrint, collections, `byte[]`) stays allowed. Blocked objects are logged as warnings. |
| **JNDI without remote code** | JNDI may not load code from remote locations (`trustURLCodebase=false`, `useCodebaseOnly=true`), set explicitly instead of relying on the Java default. |
| **Don't leave the login ticket lying around** | The ERP's JNLP file contains the user ID and session token. Optionally, after a successful start it is moved from the **Downloads** folder to the **recycle bin** (recoverable). Files elsewhere are left alone. **Off by default**; switch it on in the settings (gear icon → "Move the JNLP file to the recycle bin after starting"; stored as `"recycleJnlpAfterLaunch": true` in `%LOCALAPPDATA%\BLPrintCompanion\preferences.json`). |
| **Verified dependencies** | `build.ps1` downloads Temurin and IcedTea-Web only with SHA-256 verification (Temurin: checksum from the Adoptium API, IcedTea-Web: pinned in the script). |
| **Verified updates** | `release.json` contains the SHA-256 of the update package and is only downloaded via HTTPS from this repository. Once an **update signing key** is embedded (see [Update signing key](#update-signing-key)), every installation only accepts releases whose `release.json` is signed with it; no code signing certificate is needed. **Code-signed** installations additionally require `release.json` to be signed with **the same key** as the running EXE; whoever can only swap release files but does not own `codesign.pfx` cannot ship an update to them (see [Where does the signing key live?](#where-does-the-signing-key-live)). |
| **No admin rights** | The EXE never requests elevation (manifest). |

**Known limits:**
- As long as **no update signing key** is embedded and the installed EXE is **unsigned**, there is no key to check against. Updates are then protected by HTTPS and SHA-256 only.
- The update signature proves that a release comes from the holder of the private key. It does not protect against a stolen private key, and an installation that predates the key accepts its next update unchecked.
- Every publisher whose signed JAR is hosted on an approved server is trusted. The allowlist is therefore the real boundary.
- An approved JNLP file can load another JNLP file from the approved server via `<extension>`. The Companion cannot check that file's content before the start.
- Where the print application connects **after** it has started is not checked. In the eDoc client this address is stored encrypted in the JNLP (`jnlp.ip`/`jnlp.port`).
- The deserialization filter blocks **known** gadget classes. It does not replace the vendor updating its libraries and filtering incoming objects itself.

### Allowlist: setup on first start

The repository and the releases are public and contain **no** server addresses. On first start the app therefore asks for the ERP servers:

1. IT sends the user a **server file** (template: [`config/server-list.example.txt`](config/server-list.example.txt)), e.g. `BL-Print-Server.txt`:
   ```
   erp.example.com
   erp-test.example.com
   ```
2. The user clicks **"Load file…"** or drops the file into the window. Alternatively they type or paste the addresses into the input box.
3. The app shows which servers will be approved and stores them with **"Save"**.

Details:
- Accepted: host names, full links (`https://erp.example.com/app/…`, the host is extracted), `*.example.com`, comments with `#`, and the JSON format of `settings.local.json`. The file is read as text only, max. 64 KB and 50 servers.
- Rejected: IP addresses, `localhost`, top-level domains (`com`), addresses with user info (`https://erp@evil…`) and other protocols. As long as an entry is not recognized, "Save" stays disabled. If a BL file is loaded by mistake, the app says so.
- Stored in `%LOCALAPPDATA%\BLPrintCompanion\settings.local.json`. Updates and reinstalls do not change it. The list can be edited later via the gear icon → **"Change…"**.
- If a BL file is opened on first start, the setup appears first and the file afterwards.

**Alternative for IT:** `.\build.ps1 -Package Zip -LocalSettings` builds a package with a preconfigured allowlist from `config\settings.local.json` (template: `config/settings.local.example.json`, excluded via `.gitignore`). Users then skip the setup. No `release.json` is created for such packages, and `-LocalSettings` is blocked in GitHub Actions.

Loaded and merged in this order: `engine_room\settings.json` (release) → `engine_room\settings.local.json` (internal package) → `%LOCALAPPDATA%\BLPrintCompanion\settings.local.json` (first-start setup).

> The allowlist protects against a **planted** BL file starting code from a foreign server. Talking a user into entering a foreign server during setup bypasses it, which is why the dialog tells users to only use addresses from IT.

---

## Updates and releases

### How it works

```
GitHub Actions (weekly or manually)
  └─ new Temurin JDK 8?  ──no──▶ do nothing
        │ yes
        ▼
  build.ps1: download + SHA-256 check, tests, build, optional signing
        ▼
  GitHub release vYYYY.M.D.N
    ├─ BLPrintCompanion-Setup.exe  installer
    ├─ BLPrintCompanion.zip        complete package
    ├─ BLPrintCompanion-app.zip    program only, without the Java runtime
    ├─ release.json                version, SHA-256 of both ZIPs, components
    ├─ release.json.sig            signature of release.json (signed builds only)
    └─ SHA256SUMS.txt
        ▼
  App at startup: …/releases/latest/download/release.json
    ├─ newer?  (release.json.keysig matches an embedded update key? signed installation:
    │           signature also matches the certificate of its own EXE?)
    ├─ yes ▶ background download ▶ verify SHA-256 ▶ on close: verify again ▶ swap files
    └─ yes ▶ Update button ▶ download ▶ verify SHA-256 ▶ swap files ▶ restart
             (program package if the installed Temurin and IcedTea-Web match the release, else complete package)
```

- The app uses GitHub's download links, not the API, so there are **no rate limits**, even with many PCs behind the same company IP.
- While installing, the old files are renamed to `*.old-update`. If anything fails, **everything is rolled back**. `engine_room\logs` is kept. Read-only files are handled.
- If the print application is still running, the update waits until it is closed. On close, this includes print applications started from another window of the app.
- **Automatic updates** (default on): the package is checked against the SHA-256 from `release.json` after the download and **again right before installing**, because it waits in `%LOCALAPPDATA%\BLPrintCompanion\updates` until the app is closed. Not installed when Windows shuts down. Off: `"autoUpdate": false` in `preferences.json` or the switch in the settings.
- New Java versions reach users automatically with the next program update.
- **Smaller updates:** if the installed Temurin and IcedTea-Web versions are exactly those of the release, only `BLPrintCompanion-app.zip` is downloaded and the installed runtime stays as it is. Otherwise, and if the program package fails, the complete package is used. Older app versions ignore the program package.

### Setup (one time)

1. **Make the repository public.** The app downloads updates without signing in.
2. **Check the default branch.** Scheduled workflows only run on the default branch (e.g. `main`), and releases are only created from there.
3. **Recommended – update signing key:** see [Update signing key](#update-signing-key).
4. **Optional – code signing:** create the environment `release` under *Settings → Environments → New environment* and add these **environment secrets** there (not as repository secrets, so only the release job gets them):
   - `CODESIGN_PFX_BASE64`: content of `codesign.pfx` as Base64:
     `[Convert]::ToBase64String([IO.File]::ReadAllBytes("codesign.pfx")) | Set-Clipboard`
   - `CODESIGN_PFX_PASSWORD`: its password.

   Without these secrets the release is published **unsigned**; unsigned installations accept it (HTTPS + SHA-256). Signed installations reject unsigned releases, so set up the secrets once signed installations exist. Under *Deployment branches* add the default branch; optionally *Required reviewers* if every release should be approved first.
5. Start the **first release** via *Actions → Release → Run workflow*.
6. Update installations that predate the first version with an updater once by hand.

> **Important:** Once you sign, all releases must be signed with **the same** `codesign.pfx` that signed the distributed EXE files. With a new certificate, existing signed installations reject updates and must be updated once by hand.

### Update signing key

`release.json` is signed with your own key pair (ECDSA P-256), independent of any code signing certificate. The **public** key is compiled into the app (`src/BLPrintCompanion.Core/Updates/update-signing-keys.pem`); the **private** key stays with you. Whoever can only swap release files or upload assets, but does not have the private key, can no longer ship an update.

One-time setup:

1. Create the key pair in the repository root:
   ```powershell
   dotnet run --project tools/UpdateSigning -- new-key
   ```
   This writes the private key to `update-signing.key` (excluded via `.gitignore`) and appends the public key to `update-signing-keys.pem`.
2. **Back up `update-signing.key`** somewhere safe (password manager). Without it you cannot publish updates to installations that trust the key; they would have to be reinstalled by hand.
3. Add the content of `update-signing.key` as the secret `UPDATE_SIGNING_KEY` of the environment `release` (*Settings → Environments → release*).
4. Commit `update-signing-keys.pem` and publish a release.

How it behaves:

- **No key in `update-signing-keys.pem`:** nothing changes (HTTPS + SHA-256, plus the certificate check for code-signed installations).
- **Key present:** the release workflow signs `release.json` and uploads `release.json.keysig`. If the secret is missing or does not match the embedded key, the workflow **fails** instead of publishing a release every installation would reject.
- Installations that do not contain the key yet accept the first signed release as before. From that version on they **require** a valid `release.json.keysig`.
- **Signing by hand** (for example if the key should not be stored at GitHub): `dotnet run --project tools/UpdateSigning -- sign dist\release.json --key update-signing.key`, then upload `dist\release.json.keysig` with the other release files. `... -- verify dist\release.json` checks the result.
- **Changing the key:** add the new public key to `update-signing-keys.pem` **in addition**, publish one release signed with the old key, then switch the secret to the new key and remove the old public key in a later release.

### Where does the signing key live?

This is a trade-off between convenience and protection:

| Option | Convenience | Protection if the GitHub account is taken over |
|---|---|---|
| **PFX as a GitHub secret** (fully automatic releases) | high | **limited**: anyone with write access to the repo can write a workflow that signs with the secret. |
| **PFX only locally** (`.\build.ps1 -Package Zip -Sign`, upload the files from `dist\` as a release by hand) | lower | **full**: without the PFX file no valid update can be produced. |

With the secret option, also use:
- **Two-factor authentication** for all accounts with write access.
- **Branch protection** for the default branch.
- Optionally **required reviewers** in the `release` environment.

### Version scheme

`YYYY.M.D.N`, e.g. `2026.12.18.2`. N is the next free number of that day (taken from the existing release tags); local builds have N = 0 unless `-Version` is given.

### Workflows

| Workflow | Trigger | Purpose |
|---|---|---|
| `ci.yml` | every push / pull request | build, unit tests (Linux and Windows), syntax check of the PowerShell scripts, Windows package |
| `release.yml` | Tuesdays if a new Temurin 8 has been released, or manually | tests, build, update signature and release (code-signed if the secrets are set, otherwise unsigned) |
| `dependabot.yml` | monthly | pull requests for new versions of GitHub Actions and NuGet packages |

GitHub Actions are pinned to commit SHAs (protection against tampered tags).

---

## Build

**Requirements:** Windows 10/11, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), internet access for the first build.

```powershell
.\build.ps1                         # interactive (or double-click build.bat)
.\build.ps1 -Package Setup,Zip      # no prompts (like the release workflow)
.\build.ps1 -UpdateRuntime          # fetch the latest Temurin JDK 8
.\build.ps1 -Sign                   # sign EXE, setup and release.json (see below)
.\build.ps1 -Version 2026.12.18.1   # set the version number
```

Steps:

1. Check tools (.NET 10 SDK).
2. Download **Temurin JDK 8** and **IcedTea-Web** to `dependencies\` if missing. Both are verified via SHA-256. If a newer Temurin version is available, the script says so.
3. Run the unit tests and compile the EXE (self-contained, single file).
4. Create the portable folder `dist\BLPrintCompanion\` and slim down the JDK and IcedTea (license files are kept).
5. Optionally sign.
6. Create packages (several at once are possible):
   - **Setup:** `dist\BLPrintCompanion-Setup.exe` with [Inno Setup](https://jrsoftware.org/isinfo.php). If Inno Setup ≥ 6.3 is not installed, the script downloads the pinned version, verifies the SHA-256 and the vendor signature, and installs it without admin rights to `dependencies\innosetup\`. With `-Sign` the setup is signed too. Script: `installer\BLPrintCompanion.iss`.
   - **ZIP:** additionally creates `dist\release.json` (signed with `-Sign`) for in-app updates.
   - **ISO:** only for special cases; in-app updates are not possible from an ISO.

   `dist\SHA256SUMS.txt` is written for all packages.

**Internal setup with your allowlist:** create `config\settings.local.json` (template `config\settings.local.example.json`) and run `.\build.ps1 -Package Setup -LocalSettings`. Users of this setup don't need to configure anything on first start. Never upload this setup publicly.

**App icon:** `src\JnlpLauncher\app.ico` is generated from the XAML sources in `assets\icon\` with `powershell -NoProfile -STA -File assets\icon\build-icon.ps1`.

Development without the build script:

```powershell
dotnet build BLPrintCompanion.slnx
dotnet test  BLPrintCompanion.slnx
```

The core logic (`src/BLPrintCompanion.Core`) is platform-independent and is also tested on Linux. Thanks to `EnableWindowsTargeting`, the WPF UI compiles everywhere but only runs on Windows.

### Project structure

```
├── src/
│   ├── BLPrintCompanion.Core/      JNLP checks, allowlist, IcedTea configuration, JVM hardening, updates, diagnostics
│   └── JnlpLauncher/               WPF UI (BLPrintCompanion.exe), Styles.xaml + Theme.cs (design)
├── tests/
│   └── BLPrintCompanion.Core.Tests/
├── assets/icon/                    app icon sources (XAML) and generator script
├── .github/                        CI, release workflow, Dependabot
├── config/settings.json            public default settings (copied to engine_room\)
├── config/settings.local.example.json  template for an internal package with allowlist (never commit the real file)
├── config/server-list.example.txt  template for the server file users load on first start
├── installer/BLPrintCompanion.iss  Inno Setup script (per-user installation, no admin rights)
├── build.ps1 / build.bat           build pipeline
├── create_cert.ps1                 create a self-signed code signing certificate
├── LICENSE                         MIT
└── THIRD-PARTY-NOTICES.md
```

---

## Signing

Without a signature, Windows shows a SmartScreen warning on first start, and **Smart App Control** (Windows 11) may block the EXE entirely.

### Option A: Self-signed certificate (free, immediate)

1. Run `.\create_cert.ps1` once (optionally `-Subject "CN=My Name"`). This creates `codesign.pfx`.
   The certificate is deliberately restricted: it can only sign code (`CA=false`) and cannot issue other certificates.
2. `.\build.ps1 -Sign` signs the EXE, the setup and `release.json`. Signed installations then only accept updates signed with the same key.

The certificate does **not** need to be installed on the PCs. A self-signed certificate does not remove the SmartScreen "unknown publisher" warning and is not accepted by Smart App Control; only a publicly trusted signature helps there (option B). IT can still deploy the public certificate via group policy if AppLocker or WDAC rules should allow the app by publisher.

> Keep `codesign.pfx` and its password safe and **never** commit them. Whoever owns the PFX file can sign updates that signed installations accept.

### Option B: SignPath Foundation (free for open source)

The [SignPath Foundation](https://signpath.org) signs open-source projects for free with a publicly trusted certificate. This removes the SmartScreen warning and satisfies Smart App Control.

Requirements include a public repository, an OSI-approved license and builds via CI (e.g. GitHub Actions). See the website for the current conditions.

---

## Troubleshooting

| Problem | Solution |
|---|---|
| Not sure where the problem is | Gear icon → "Test connection". Send the result to IT with "Copy support report". |
| "File blocked" | The server named in the message is not approved. If it is a legitimate ERP server: gear icon → "Change…" and add it. |
| Setup appears on every start | Nothing has been saved yet. Load the server file and click "Save". |
| "The configuration is invalid" | Check `engine_room\settings.json` and the `settings.local.json` files (valid JSON, hosts without `https://` and without a path). |
| "Java was not found" | The folder `engine_room\runtime\` is incomplete (the message names the missing file). Redistribute the complete folder or reinstall. |
| "The publisher of the print application could not be checked" | The main JAR was not reachable or not signed. Check network/proxy/VPN; details via "Copy details". |
| "Your company's web filter (…) blocked the download of the print application" | A security proxy such as Zscaler answered with a block page (detected from its `Server` header). IT needs to allow the ERP server in the web filter. "Test connection" shows the same result. |
| "Session expired" (the print application opens but loads no document) | The ERP server rejected the sign-in, usually because the session in the BL file has expired; it is only valid for a short time. Print again in the ERP and open the new file right away. The app recognises this from the print application's output and its own protocol (`Downloads\<environment>\…`) and offers to close the empty window. Whether a token is still valid cannot be checked before starting: only the ERP server knows, and a test sign-in would use the session itself. |
| "The print application ended with an error" on start | Check the log. The dialog shows the actual cause, not IcedTea's harmless proxy notice. If program files could not be downloaded, it is usually a connection or certificate problem. |
| Company proxy | IcedTea-Web uses the browser's proxy settings by default and otherwise falls back to a direct connection. Please report connection problems behind a proxy. |
| Logs | `%LOCALAPPDATA%\BLPrintCompanion\logs\` (gear icon → "Open logs"). Tokens are redacted. Logs are kept for 30 days. A line `Deserialization blocked by the security filter` means the filter stopped a dangerous object. |
| IcedTea configuration | `%LOCALAPPDATA%\BLPrintCompanion\icedtea\` (rewritten on every start) |
| Windows SmartScreen warns about the setup ("Unknown publisher") | The setup is not publicly signed. "More info" → "Run anyway". With SignPath (see [Signing](#signing)) the warning disappears. |
| `.jnlp` does not open with the Companion | Right-click → "Open with" → "BL Print Companion" → "Always". Windows does not let programs override a choice the user made earlier. |
| JNLP file disappeared from Downloads | The option "Move the JNLP file to the recycle bin after starting" is switched on (gear icon), so it was moved there after a successful start. Restore it from the recycle bin, or switch the option off. |
| No update button although there is a release | Check the log. On a **signed** installation, `REJECTED: … signature` means the release is unsigned or signed with a different certificate. |

---

## License

BL Print Companion is licensed under the [MIT License](LICENSE). License notices for the bundled components (Temurin, IcedTea-Web, .NET) are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
