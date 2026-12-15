using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using BLPrintCompanion.Core;
using BLPrintCompanion.Core.Updates;
using Microsoft.Win32;

namespace JnlpLauncher
{
    public partial class MainWindow : Window
    {
        private const string ProductName = "BL Print Companion";

        // Version = JJJJ.M.T.Build (gesetzt von build.ps1 bzw. dem Release-Workflow)
        private static readonly Version CurrentVersion = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 0);
        private static readonly string AppVersion = FormatVersion(CurrentVersion);

        // Erst NACH AppVersion initialisieren: statische Felder werden in Deklarationsreihenfolge belegt
        private static readonly HttpClient Http = CreateHttpClient(new HttpClientHandler(), TimeSpan.FromSeconds(15));
        private static readonly HttpClient DownloadHttp = CreateHttpClient(new HttpClientHandler(), TimeSpan.FromMinutes(30));
        private static readonly ServerCaTrust ServerCas = new();
        private static readonly HttpClient JarHttp = CreateHttpClient(PublisherTrust.CreateHandler(ServerCas), TimeSpan.FromMinutes(3));

        /// <summary>So lange wird nach dem Start auf eine sofortige Fehlermeldung gewartet.</summary>
        private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(8);
        /// <summary>So lange nach dem Start wird das Protokoll der Druckanwendung auf eine abgelehnte Anmeldung geprueft.</summary>
        private static readonly TimeSpan SessionWatchTime = TimeSpan.FromMinutes(3);
        private const int MaxCapturedOutput = 64 * 1024;
        private const int MaxLoggedLines = 400;

        private static readonly string[] ServerFileExtensions = { ".txt", ".json", ".blserver" };
        private static string UserServerFile => System.IO.Path.Combine(App.DataDir, CompanionSettings.LocalFileName);
        private static string PreferencesFile => System.IO.Path.Combine(App.DataDir, UserPreferences.FileName);

        private readonly FileLogger _log = App.Log;
        private readonly IcedTeaRuntime _runtime;
        private readonly string? _initialFile;

        private string _lang;
        private CompanionSettings? _settings;
        private JnlpCheckResult? _checked;
        private string? _selectedPath;
        private bool _runtimeReady;
        private bool _busy;               // Start wird vorbereitet oder Update laeuft
        private int _runningApps;         // laufende Druckanwendungen
        private string? _fileAwaitingSetup;
        private string? _launchOnOpenPath;  // per Doppelklick geoeffnete Datei: einmal direkt starten
        /// <summary>Von weiteren Starts weitergereichte Dateien, die noch nicht an der Reihe waren.</summary>
        private readonly Queue<string> _handedOver = new();
        private bool _closing;
        private IReadOnlyList<DiagnosticResult>? _diagResults;
        private bool _diagRunning;
        private UpdateCheckResult? _update;
        private bool _versionsLoaded;

        // Statuszeile (fuer Sprachwechsel neu aufbauen)
        private Func<string>? _statusText;
        private StatusKind _statusKind;

        // Meldungsfenster
        private Action? _msgPrimaryAction, _msgSecondaryAction;
        private TrayNotifier? _notifier;

        /// <summary>Im Hintergrund geladenes und gepruefes Update, wird beim Schliessen installiert.</summary>
        private sealed record PreparedUpdate(UpdateManifest Manifest, UpdatePackage Package, string Zip);
        private PreparedUpdate? _prepared;
        private Task? _preparing;
        private bool _sessionEnding, _installingOnClose;

        private enum StatusKind { Neutral, Busy, Success, Warning, Error }
        private enum MessageKind { Info, Warning, Error }

        public MainWindow(string? initialFile = null)
        {
            if (Application.Current != null) Application.Current.SessionEnding += (_, _) => _sessionEnding = true;
            InitializeComponent();
            _initialFile = initialFile;
            _launchOnOpenPath = string.IsNullOrWhiteSpace(initialFile) ? null : initialFile;
            _runtime = new IcedTeaRuntime(System.IO.Path.Combine(App.AppDir, "engine_room", "runtime"), App.DataDir);

            _log.Info($"=== {ProductName} v{AppVersion} started ===");
            _log.Info($"AppDir: {App.AppDir} | DataDir: {App.DataDir}");

            Title = ProductName;
            TxtAppName.Text = ProductName;
            TxtVersion.Text = "v" + AppVersion;
            // Sprachnamen stehen immer in der eigenen Sprache (wie in Windows)
            SetAccessibleName(LangDe, "Deutsch");
            SetAccessibleName(LangEn, "English");
            SetAccessibleName(LangFr, "Français");

            _lang = UserPreferences.Load(PreferencesFile).Language ?? UiText.DefaultLanguage(System.Globalization.CultureInfo.CurrentUICulture);
            App.Language = _lang;
            (_lang switch { "de" => LangDe, "fr" => LangFr, _ => LangEn }).IsChecked = true;

            SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
            ApplyLanguage();
            SetStatus(() => T("StatusInit"), StatusKind.Busy);
            Loaded += async (_, _) => await InitializeAsync();
        }

        private string T(string key) => UiText.Get(_lang, key);
        private string TF(string key, params object[] args) => UiText.Format(_lang, key, args);

        private static string FormatVersion(Version v) =>
            v.Major == 0 ? "0.0.0-dev"
            : v.Revision > 0 ? $"{v.Major}.{v.Minor:D2}.{v.Build:D2}.{v.Revision}" : $"{v.Major}.{v.Minor:D2}.{v.Build:D2}";

        // ==================================================================
        // Initialisierung
        // ==================================================================

        private async Task InitializeAsync()
        {
            await Task.Yield();

            try
            {
                LoadSettings();
            }
            catch (SettingsException ex)
            {
                _log.Error($"Settings: {ex.Message}");
                SetStatus(() => T("StatusNotReady"), StatusKind.Error);
                ShowMessage(MessageKind.Error, T("ErrorTitle"), TF("ErrorSettings", ex.Message));
                return;
            }

            if (_runtime.FindMissingFile() is { } missing)
            {
                _log.Error($"Runtime incomplete, missing: {missing}");
                SetStatus(() => T("StatusNotReady"), StatusKind.Error);
                ShowMessage(MessageKind.Error, T("ErrorTitle"), TF("ErrorNoRuntime", missing));
                return;
            }

            try
            {
                await Task.Run(() =>
                {
                    _runtime.PrepareConfiguration(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        m => _log.Info(m));
                    _runtime.CleanupStagedFiles(TimeSpan.FromHours(12));
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Error($"IcedTea configuration failed: {ex}");
                SetStatus(() => T("StatusNotReady"), StatusKind.Error);
                ShowMessage(MessageKind.Error, T("ErrorTitle"), TF("ErrorLaunch", ex.Message));
                return;
            }

            _runtimeReady = true;
            UpdateControls();
            SetStatus(() => T("StatusReady"), StatusKind.Neutral);
            _log.Info("Ready");

            if (_settings!.UserFileError is { } userError)
            {
                ShowMessage(MessageKind.Warning, T("SetupTitle"), TF("ErrorUserServerFile", userError),
                    primary: () => ShowSetup());
            }
            else if (!_settings.HasTrustedHosts)
            {
                _fileAwaitingSetup = string.IsNullOrWhiteSpace(_initialFile) ? null : _initialFile;
                ShowSetup();
            }
            else if (!string.IsNullOrWhiteSpace(_initialFile))
            {
                SelectFile(_initialFile);
            }

            ProcessHandedOverFiles();
            _ = CheckForUpdateAsync();
        }

        /// <summary>
        /// Release-Einstellungen (engine_room\settings.json), Firmenliste (engine_room\settings.local.json)
        /// und die bei der Ersteinrichtung gespeicherte Liste (%LOCALAPPDATA%).
        /// </summary>
        private void LoadSettings()
        {
            var engineRoom = System.IO.Path.Combine(App.AppDir, "engine_room");
            _settings = CompanionSettings.Load(
                System.IO.Path.Combine(engineRoom, CompanionSettings.FileName),
                System.IO.Path.Combine(engineRoom, CompanionSettings.LocalFileName),
                UserServerFile);
            _log.Info($"Trusted hosts: {string.Join(", ", _settings.TrustedHosts)} | managed={_settings.IsManaged} | allowHttp={_settings.AllowHttp}");
            if (_settings.UserFileError != null) _log.Warn($"User server file ignored: {_settings.UserFileError}");
        }

        // ==================================================================
        // Sprache
        // ==================================================================

        private void Lang_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is not RadioButton { Tag: string lang } || lang == _lang || !UiText.Languages.Contains(lang)) return;
            _lang = lang;
            App.Language = lang;
            try
            {
                var prefs = UserPreferences.Load(PreferencesFile);
                prefs.Language = lang;
                prefs.Save(PreferencesFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Warn($"Preferences not saved: {ex.Message}"); }
            ApplyLanguage();
        }

        private void ApplyLanguage()
        {
            Language = System.Windows.Markup.XmlLanguage.GetLanguage(_lang);
            Title = $"{ProductName} – {T("AppSubtitle")}";
            SetAccessibleName(BtnSettings, T("Settings"));
            LangGroup.ToolTip = T("Language");
            AutomationProperties.SetName(LangGroup, T("Language"));
            SetAccessibleName(BtnSettingsClose, T("Close"));

            TxtDropTitle.Text = T("DropTitle");
            TxtDropSubtitle.Text = T("DropSubtitle");
            TxtDropOr.Text = T("DropOr");
            TxtChoose.Text = T("ChooseFile");
            BtnChoose.ToolTip = T("ChooseFile") + "  (Ctrl+O)";
            TxtDragOverlay.Text = T("DropActive");
            LblTitle.Text = T("LblTitle");
            LblVendor.Text = T("LblVendor");
            LblServer.Text = T("LblServer");
            TxtOtherFile.Text = T("OtherFile");
            TxtTrustedBand.Text = T("TrustedBand");
            TxtBlockedFooter.Text = T("BlockedFooter");
            TxtBlockedAddServer.Text = T("BlockedAddServerHint");

            TxtSetupTitle.Text = T("SetupTitle");
            TxtSetupSubtitle.Text = T("SetupSubtitle");
            TxtSetupIntro.Text = T("SetupIntro");
            TxtSetupWarning.Text = T("SetupWarning");
            TxtSetupPlaceholder.Text = T("SetupPlaceholder");
            TxtSetupLoadFile.Text = T("SetupLoadFile");
            TxtSetupCancel.Text = T("SetupCancel");
            TxtSetupSave.Text = T("SetupSave");

            TxtSettingsTitle.Text = T("SettingsTitle");
            TxtSecServers.Text = T("SecServers");
            TxtServersManaged.Text = T("ServersManaged");
            TxtEditServers.Text = T("EditServers");
            TxtSecApp.Text = T("SecApp");
            TxtAppVersion.Text = TF("AppVersion", AppVersion);
            TxtOpenLogs.Text = T("OpenLogs");
            TxtLaunchOnOpen.Text = T("LaunchOnOpen");
            TxtLaunchOnOpenHint.Text = T("LaunchOnOpenHint");
            TxtAutoUpdate.Text = T("AutoUpdate");
            TxtAutoUpdateHint.Text = T("AutoUpdateHint");
            System.Windows.Automation.AutomationProperties.SetName(ChkLaunchOnOpen, T("LaunchOnOpen"));
            TxtSecDiagnostics.Text = T("SecDiagnostics");
            TxtDiagIntro.Text = T("DiagIntro");
            TxtDiagRun.Text = _diagRunning ? T("DiagRunning") : T("DiagRun");
            TxtDiagCopy.Text = T("DiagCopy");
            if (TxtDiagFeedback.Visibility == Visibility.Visible) TxtDiagFeedback.Text = T("DiagCopied");
            RenderDiagnostics();
            TxtRecycleJnlp.Text = T("RecycleJnlp");
            TxtRecycleJnlpHint.Text = T("RecycleJnlpHint");
            System.Windows.Automation.AutomationProperties.SetName(ChkRecycleJnlp, T("RecycleJnlp"));
            TxtSecComponents.Text = T("SecComponents");
            TxtInstalledHdr.Text = T("Installed");
            TxtLatestHdr.Text = T("Latest");
            TxtCompJava.Text = T("CompJava");
            TxtCompIcedTea.Text = T("CompIcedTea");
            TxtComponentsHint.Text = T("ComponentsHint");
            TxtSecLicenses.Text = T("SecLicenses");
            TxtSecDisclaimer.Text = T("SecDisclaimer");
            TxtDisclaimer.Text = T("DisclaimerText");
            TxtMsgCopy.Text = T("CopyDetails");
            BuildLicenseLinks();

            RenderSelection();
            RenderLaunchButton();
            RenderSetupPreview();
            RenderServerList();
            RenderUpdatePill();
            _versionsLoaded = false; // Versions-Texte beim naechsten Oeffnen in der neuen Sprache
            if (_statusText != null) TxtStatus.Text = _statusText();
        }

        private static void SetAccessibleName(FrameworkElement element, string name)
        {
            element.ToolTip = name;
            AutomationProperties.SetName(element, name);
        }

        // ==================================================================
        // Datei-Auswahl: Ziehen & Ablegen, Dialog, Kommandozeile
        // ==================================================================

        private static string[] DroppedFiles(DragEventArgs e)
            => e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] ?? Array.Empty<string>() : Array.Empty<string>();

        private static string? FirstJnlp(string[] files)
            => files.FirstOrDefault(f => f.EndsWith(".jnlp", StringComparison.OrdinalIgnoreCase));

        private static string? FirstServerFile(string[] files)
            => files.FirstOrDefault(f => ServerFileExtensions.Contains(System.IO.Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            var files = DroppedFiles(e);
            e.Effects = DragDropEffects.None;

            if (SetupSheet.Visibility == Visibility.Visible)
            {
                if (FirstServerFile(files) != null || FirstJnlp(files) != null) e.Effects = DragDropEffects.Copy;
            }
            else if (Scrim.Visibility != Visibility.Visible && _runtimeReady && !_busy
                     && (FirstJnlp(files) != null || (FirstServerFile(files) != null && _settings?.IsManaged == false)))
            {
                e.Effects = DragDropEffects.Copy;
                ShowDragHighlight(true);
            }
            e.Handled = true;
        }

        private void Window_DragLeave(object sender, DragEventArgs e) => ShowDragHighlight(false);

        private void Window_Drop(object sender, DragEventArgs e)
        {
            ShowDragHighlight(false);
            e.Handled = true;
            var files = DroppedFiles(e);

            if (SetupSheet.Visibility == Visibility.Visible)
            {
                if (FirstServerFile(files) is { } sf) LoadServerFile(sf);
                else if (FirstJnlp(files) != null) ShowSetupFeedback(T("SetupIsJnlp"), false);
                return;
            }
            if (Scrim.Visibility == Visibility.Visible || !_runtimeReady || _busy) return;

            if (FirstJnlp(files) is { } jnlp) { SelectFile(jnlp); return; }
            if (FirstServerFile(files) is { } serverFile && _settings?.IsManaged == false)
            {
                ShowSetup();
                LoadServerFile(serverFile);
                return;
            }
            SetStatus(() => T("ErrorInvalidFile"), StatusKind.Warning);
        }

        private void ShowDragHighlight(bool on)
        {
            if (FileCard.Visibility == Visibility.Visible)
            {
                DragOverlay.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            DropHighlight.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            DropOutline.SetResourceReference(Shape.StrokeProperty, on ? "AccentFill" : "DropStroke");
            DropOutline.StrokeThickness = on ? 2 : 1.5;
            TxtDropTitle.Text = on ? T("DropActive") : T("DropTitle");
        }

        private void BtnChoose_Click(object sender, RoutedEventArgs e) => ChooseFile();

        private void ChooseFile()
        {
            if (!_runtimeReady || _busy) return;
            var dlg = new OpenFileDialog
            {
                Title = T("SearchTitle"),
                Filter = T("SearchFilter"),
                InitialDirectory = DownloadsFolder(),
                CheckFileExists = true,
            };
            if (dlg.ShowDialog(this) == true) SelectFile(dlg.FileName);
        }

        private static string DownloadsFolder()
        {
            var downloads = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            return Directory.Exists(downloads) ? downloads : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        private void SelectFile(string path)
        {
            if (_settings == null) return;
            if (!_settings.HasTrustedHosts)
            {
                _fileAwaitingSetup = path;
                ShowSetup();
                return;
            }

            var result = JnlpInspector.InspectFile(path, _settings);
            _selectedPath = path;
            _checked = result;

            if (result.IsTrusted)
            {
                _log.Info($"Selected (trusted): {System.IO.Path.GetFileName(path)} | {result.Info?.Title} | {result.Info?.Codebase}");
                SetStatus(() => TF("StatusSelected", System.IO.Path.GetFileName(path)), StatusKind.Success);
            }
            else
            {
                _log.Warn($"BLOCKED: {System.IO.Path.GetFileName(path)} | verdict={result.Verdict} | detail={result.Detail}");
                SetStatus(() => T("StatusBlocked"), StatusKind.Error);
            }

            RenderSelection();
            UpdateControls();
            if (result.IsTrusted) BtnLaunch.Focus();

            // Per Doppelklick geoeffnet (Programmargument) und freigegeben: direkt drucken. Nur einmal,
            // nur fuer genau diese Datei; im Fenster abgelegte oder ausgewaehlte Dateien starten nie von selbst.
            var openedByDoubleClick = _launchOnOpenPath != null && string.Equals(path, _launchOnOpenPath, StringComparison.OrdinalIgnoreCase);
            _launchOnOpenPath = null;
            if (openedByDoubleClick && result.IsTrusted && _runtimeReady && !_busy
                && UserPreferences.Load(PreferencesFile).LaunchOnOpen != false)
            {
                _log.Info("Opened by double-click: starting directly");
                _ = LaunchAsync();
            }
        }

        // ------------------------------------------------------------------
        // Weitere Starts (Einzelinstanz): Datei kommt vom zweiten Prozess hier an
        // ------------------------------------------------------------------

        /// <summary>
        /// Ein weiterer Start hat seinen Aufruf weitergereicht: Fenster nach vorn holen und die Datei so
        /// behandeln, als waere die App mit ihr gestartet worden. false = Fenster wird gerade geschlossen.
        /// </summary>
        public bool AcceptHandOver(string? file)
        {
            if (_closing) return false;
            BringToFront();
            if (string.IsNullOrWhiteSpace(file)) return true;

            _log.Info($"Second start handed over: {System.IO.Path.GetFileName(file)}");
            _handedOver.Enqueue(file);
            ProcessHandedOverFiles();
            return true;
        }

        private void BringToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            // Falls Windows das Aktivieren verweigert: wenigstens sichtbar ueber die anderen Fenster legen
            Topmost = true;
            Topmost = false;
        }

        /// <summary>
        /// Arbeitet weitergereichte Dateien ab, sobald das Fenster frei ist. Waehrend ein Start vorbereitet
        /// wird, ein Update laeuft oder eine Meldung offen ist, bleiben sie in der Warteschlange.
        /// </summary>
        private void ProcessHandedOverFiles()
        {
            while (_handedOver.Count > 0 && !_closing && _runtimeReady && !_busy && _settings != null)
            {
                if (SetupSheet.Visibility == Visibility.Visible)
                {
                    // Einrichtung laeuft: Eingabe nicht stoeren, Datei nach dem Speichern pruefen und starten
                    _launchOnOpenPath = _fileAwaitingSetup = _handedOver.Dequeue();
                    continue;
                }
                if (MessageSheet.Visibility == Visibility.Visible) return; // erst die Meldung lesen lassen
                if (SettingsSheet.Visibility == Visibility.Visible) CloseSheets();

                var file = _handedOver.Dequeue();
                _launchOnOpenPath = file;
                SelectFile(file);
            }
        }

        private void RenderSelection()
        {
            RenderHero();
            if (_checked == null || _selectedPath == null)
            {
                FileCard.Visibility = Visibility.Collapsed;
                BtnOtherFile.Visibility = Visibility.Collapsed;
                DropCard.Visibility = Visibility.Visible;
                return;
            }
            DropCard.Visibility = Visibility.Collapsed;
            FileCard.Visibility = Visibility.Visible;
            BtnOtherFile.Visibility = Visibility.Visible;

            TxtFileName.Text = System.IO.Path.GetFileName(_selectedPath);
            TxtFileFolder.Text = System.IO.Path.GetDirectoryName(_selectedPath) ?? string.Empty;
            var ext = System.IO.Path.GetExtension(_selectedPath).TrimStart('.');
            TxtFileExt.Text = ext.Length is > 0 and <= 5 ? ext.ToUpperInvariant() : "?";
            ValTitle.Text = _checked.Info?.Title ?? "?";
            ValVendor.Text = _checked.Info?.Vendor ?? "?";
            // In der Spalte nur der Servername, die volle Adresse als Tooltip
            var codebase = _checked.Info?.Codebase;
            ValServer.Text = Uri.TryCreate(codebase, UriKind.Absolute, out var cb) ? cb.Host : codebase ?? "?";
            ValServer.ToolTip = codebase;

            var ok = _checked.IsTrusted;
            StatusCircle.SetResourceReference(Border.BackgroundProperty, ok ? "SuccessFill" : "DangerFill");
            StatusIcon.Data = (Geometry)FindResource(ok ? "IconCheck" : "IconClose");
            SetAccessibleName(StatusCircle, ok ? T("BadgeTrusted") : T("BadgeBlocked"));

            TrustedBand.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            BlockedBar.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            if (!ok)
            {
                TxtBlockedMessage.Text = BlockedMessage(_checked);
                BtnBlockedAddServer.Visibility = _checked.Verdict == JnlpVerdict.UntrustedHost && _settings?.IsManaged == false
                    ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        /// <summary>Grosse Ueberschrift: in welchem Schritt ist der Benutzer, was ist zu tun.</summary>
        private void RenderHero()
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(_lang);
            string eyebrow, headline;
            if (_checked == null || _selectedPath == null)
                (eyebrow, headline) = (TF("StepOf", 1), T("HeroEmpty"));
            else if (_checked.IsTrusted)
                (eyebrow, headline) = (TF("StepOf", 2), T("HeroReady"));
            else
                (eyebrow, headline) = (T("BadgeBlocked"), T("HeroBlocked"));
            TxtEyebrow.Text = eyebrow.ToUpper(culture);
            TxtEyebrow.SetResourceReference(TextBlock.ForegroundProperty,
                _checked != null && !_checked.IsTrusted ? "DangerText" : "TextTertiary");
            TxtHeadline.Text = headline;
        }

        private string BlockedMessage(JnlpCheckResult r) => r.Verdict switch
        {
            JnlpVerdict.UntrustedHost => TF("BlockedUntrustedHost", r.Detail),
            JnlpVerdict.InsecureScheme => TF("BlockedInsecure", r.Detail),
            JnlpVerdict.MissingCodebase or JnlpVerdict.InvalidUrl => TF("BlockedInvalidUrl", r.Detail),
            JnlpVerdict.FileTooLarge => T("BlockedTooLarge"),
            JnlpVerdict.FileNotFound => T("BlockedNotFound"),
            _ => TF("BlockedNotJnlp", r.Detail),
        };

        // ==================================================================
        // Start der Druckanwendung
        // ==================================================================

        private async void BtnLaunch_Click(object sender, RoutedEventArgs e) => await LaunchAsync();

        private async Task LaunchAsync()
        {
            var file = _checked;
            var sourcePath = _selectedPath;
            if (file is not { IsTrusted: true, Content: not null, Info: not null } || _busy || !_runtimeReady) return;

            SetBusy(true);
            var preparing = true; // dieser Aufruf haelt _busy (nicht ein spaeterer, waehrend hier noch ueberwacht wird)
            string? staged = null;
            try
            {
                // 1. Herausgeber pruefen und im isolierten Speicher hinterlegen (sonst: Sandbox)
                if (file.Info.MainJar is { } mainJar)
                {
                    SetStatus(() => T("StatusCheckingPublisher"), StatusKind.Busy);
                    var publisher = await PublisherTrust.FetchAsync(JarHttp, mainJar, _settings!,
                        Unpacker(file.Info), m => _log.Info(m));
                    if (publisher == null)
                        _log.Warn("Main jar is not signed.");
                    else if (!PublisherTrust.IsTrusted(_runtime, publisher))
                        await Task.Run(() => PublisherTrust.Trust(_runtime, publisher, HostEnvironment(), m => _log.Info(m)));
                    else
                        _log.Info($"Publisher already trusted: {publisher.Name}");

                    // TLS-Wurzel des Servers fuer IcedTea-Web hinterlegen (Cross-Zertifikate, siehe ServerCaTrust)
                    if (ServerCas.RootFor(mainJar.IdnHost) is { } root && !ServerCaTrust.IsTrusted(_runtime, root))
                        await Task.Run(() => ServerCaTrust.Trust(_runtime, root, HostEnvironment(), m => _log.Info(m)));
                }

                // 2. Gepruefte, bereinigte Fassung starten - nicht erneut die Datei vom Datentraeger
                SetStatus(() => T("StatusLaunching"), StatusKind.Busy);
                staged = _runtime.StageJnlp(file.Content);
                var psi = _runtime.CreateStartInfo(staged, HostEnvironment(), file.Info);
                _log.Info($"Exec: {psi.FileName} {string.Join(" ", psi.ArgumentList)}");

                // Abgelehnte Anmeldung (Sitzung abgelaufen) erkennen: in der Ausgabe und im
                // Protokoll der Druckanwendung - Stand vor dem Start merken
                var protocolFolder = SessionRejection.ProtocolFolder(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), file.Info.Environment);
                var protocol = protocolFolder == null ? null : new SessionProtocolWatcher(protocolFolder);
                var proc = new Process { StartInfo = psi };
                var rejected = 0;
                void LoginRejected(string source)
                {
                    if (Interlocked.Exchange(ref rejected, 1) == 0)
                        Dispatcher.BeginInvoke(() => ShowSessionExpired(proc, source));
                }
                var output = new OutputCapture(_log, () => LoginRejected("output"));
                proc.OutputDataReceived += (_, a) => output.Add(a.Data);
                proc.ErrorDataReceived += (_, a) => output.Add(a.Data);
                if (!proc.Start()) throw new InvalidOperationException("Java could not be started.");
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                _runningApps++;

                var exitTask = proc.WaitForExitAsync();
                var stagedForMonitor = staged;
                staged = null; // ab hier loescht MonitorAsync
                var monitor = MonitorAsync(proc, exitTask, output, stagedForMonitor, () => Volatile.Read(ref rejected) == 1);
                if (protocol != null) _ = WatchProtocolAsync(protocol, exitTask, () => LoginRejected("protocol"));

                // Kurz warten: Ein Fehler beim Start (z.B. Netzwerk) kommt meist sofort
                if (await Task.WhenAny(exitTask, Task.Delay(StartupGrace)) != exitTask)
                {
                    SetStatus(() => T("StatusStarted"), StatusKind.Success);
                    RecycleSourceJnlp(sourcePath);
                }
                preparing = false;
                SetBusy(false);
                await monitor;
            }
            catch (Exception ex) when (ex is PublisherTrustException or HttpRequestException or TaskCanceledException)
            {
                // Herausgeber nicht pruefbar: nicht starten (die Anwendung liefe sonst in der Sandbox und scheitert)
                _log.Error($"Publisher check failed: {ex}");
                SetStatus(() => T("StatusLaunchFailed"), StatusKind.Error);
                var jar = file.Info.MainJar is { } u ? JnlpInspector.Redact(u.AbsoluteUri) : "?";
                var text = ex is PublisherTrustException { BlockedBy: { } proxy }
                    ? TF("PublisherBlocked", jar, proxy)
                    : TF("PublisherFailed", jar);
                ShowMessage(MessageKind.Error, T("LaunchErrorTitle"), text, Detail(ex));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
            {
                _log.Error($"Launch failed: {ex}");
                SetStatus(() => T("StatusLaunchFailed"), StatusKind.Error);
                ShowMessage(MessageKind.Error, T("LaunchErrorTitle"), TF("ErrorLaunch", Shorten(ex.Message)), Detail(ex));
            }
            finally
            {
                if (staged != null) IcedTeaRuntime.DeleteStaged(staged);
                if (preparing) SetBusy(false);
            }
        }

        /// <summary>
        /// Die Original-JNLP enthaelt Sitzungsdaten (wie ein Anmeldeticket). Ist es in den Einstellungen
        /// eingeschaltet (Standard: aus), wandert sie nach erfolgreichem Start aus dem Download-Ordner
        /// in den Papierkorb; der Inhalt bleibt fuer einen erneuten Start im Speicher.
        /// </summary>
        private void RecycleSourceJnlp(string? path)
        {
            if (!UserPreferences.Load(PreferencesFile).RecycleJnlp) return;
            if (!JnlpHygiene.ShouldRecycle(path, RecycleBin.DownloadsFolder())) return;
            var error = RecycleBin.TrySend(path!);
            if (error == null) _log.Info($"JNLP moved to the recycle bin (contains session data): {System.IO.Path.GetFileName(path)}");
            else _log.Warn($"JNLP could not be moved to the recycle bin: {error}");
        }

        /// <summary>
        /// Liest das Protokoll der Druckanwendung in den ersten Minuten mit (eDoc leitet seine Ausgabe
        /// dorthin um, sobald es die Datei anlegen kann).
        /// </summary>
        private async Task WatchProtocolAsync(SessionProtocolWatcher protocol, Task exitTask, Action rejected)
        {
            var until = DateTime.UtcNow + SessionWatchTime;
            try
            {
                while (DateTime.UtcNow < until)
                {
                    var exited = await Task.WhenAny(exitTask, Task.Delay(TimeSpan.FromSeconds(1.5))) == exitTask;
                    if (await Task.Run(protocol.Poll)) { rejected(); return; }
                    if (exited) return;
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"Reading the print application's protocol failed: {ex.Message}");
            }
        }

        /// <summary>Server hat die Anmeldung abgelehnt: eDoc bleibt offen, laedt aber nichts.</summary>
        private void ShowSessionExpired(Process proc, string source)
        {
            _log.Warn($"Print application: the ERP server rejected the sign-in (session expired or already used; seen in {source}).");
            SetStatus(() => T("StatusSessionExpired"), StatusKind.Warning);
            // Lag das Fenster im Hintergrund (meist hinter der Druckanwendung), zusaetzlich eine
            // Windows-Benachrichtigung - ob Windows das Hervorholen zulaesst, ist nicht sicher
            var wasHidden = !IsActive || WindowState == WindowState.Minimized;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            ShowMessage(MessageKind.Warning, T("SessionExpiredTitle"), T("SessionExpired"),
                primaryText: T("SessionExpiredClose"), primary: () => CloseRejectedApp(proc),
                secondaryText: T("Ok"), wasHidden: wasHidden);
        }

        private void CloseRejectedApp(Process proc)
        {
            try
            {
                if (proc.HasExited) return;
                proc.Kill(entireProcessTree: true);
                _log.Info("Print application closed after the rejected sign-in.");
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                _log.Warn($"Print application could not be closed: {ex.Message}");
            }
        }

        /// <summary>Wartet auf das Ende der Druckanwendung und wertet die Ausgabe aus.</summary>
        private async Task MonitorAsync(Process proc, Task exitTask, OutputCapture output, string staged, Func<bool> loginRejected)
        {
            try
            {
                await exitTask;
                int exitCode;
                try { exitCode = proc.ExitCode; } catch (InvalidOperationException) { exitCode = -1; }
                _log.Info($"Java exited (ExitCode={exitCode})");

                var text = output.Text;
                if (loginRejected())
                {
                    // Schon gemeldet ("Sitzung abgelaufen"); kein zweiter, irrefuehrender Fehler
                }
                else if (LaunchErrorTranslator.IndicatesFailure(text, exitCode))
                {
                    var (kind, firstLine) = LaunchErrorTranslator.Translate(text);
                    if (kind == LaunchErrorKind.None) kind = LaunchErrorKind.Other;
                    var message = T("LaunchError" + kind);
                    SetStatus(() => TF("StatusError", T("LaunchError" + kind)), StatusKind.Error);
                    ShowMessage(MessageKind.Error, T("LaunchErrorTitle"), message,
                        string.IsNullOrEmpty(firstLine) ? null : firstLine);
                }
                else if (_runningApps <= 1 && !_busy)
                {
                    SetStatus(() => T("StatusFinished"), StatusKind.Neutral);
                }
            }
            finally
            {
                _runningApps--;
                IcedTeaRuntime.DeleteStaged(staged);
                proc.Dispose();
                UpdateControls();
            }
        }

        /// <summary>Sammelt die Ausgabe von Java begrenzt und schreibt sie bereinigt ins Log.</summary>
        private sealed class OutputCapture
        {
            private readonly StringBuilder _sb = new();
            private readonly FileLogger _log;
            private readonly Action? _loginRejected;
            private int _lines;

            public OutputCapture(FileLogger log, Action? loginRejected = null)
            {
                _log = log;
                _loginRejected = loginRejected;
            }

            public void Add(string? line)
            {
                if (line == null) return;
                lock (_sb)
                {
                    if (_lines++ < MaxLoggedLines) _log.Info("[java] " + LaunchErrorTranslator.RedactUrls(line));
                    if (JvmHardening.IsRejection(line))
                        _log.Warn("Deserialization blocked by the security filter: " + LaunchErrorTranslator.RedactUrls(line));
                    if (_sb.Length < MaxCapturedOutput) _sb.AppendLine(line);
                }
                if (SessionRejection.IsLoginRejected(line)) _loginRejected?.Invoke();
            }

            public string Text { get { lock (_sb) return _sb.ToString(); } }
        }

        private static IDictionary<string, string?> HostEnvironment()
        {
            var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry kv in Environment.GetEnvironmentVariables())
                dict[(string)kv.Key] = kv.Value as string;
            return dict;
        }

        /// <summary>Erste Zeile, gekuerzt: Fuer den Meldungstext; Vollstaendiges steht in den Details.</summary>
        private static string Shorten(string text)
        {
            var line = text.Split('\n')[0].Trim();
            var dot = line.IndexOf(". ", StringComparison.Ordinal);
            if (dot > 20) line = line.Substring(0, dot + 1);
            return line.Length > 140 ? line.Substring(0, 140) + "…" : line;
        }

        private static string Detail(Exception ex) => LaunchErrorTranslator.RedactUrls($"{ex.GetType().Name}: {ex.Message}");

        private void SetBusy(bool busy)
        {
            _busy = busy;
            RenderLaunchButton();
            UpdateControls();
            if (!busy && _handedOver.Count > 0) Dispatcher.BeginInvoke(ProcessHandedOverFiles);
        }

        private void RenderLaunchButton()
        {
            TxtLaunch.Text = _busy ? T("Launching") : T("Launch");
            LaunchIcon.Visibility = _busy ? Visibility.Collapsed : Visibility.Visible;
            LaunchSpinner.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
            SpinnerRotation.BeginAnimation(RotateTransform.AngleProperty, _busy
                ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever }
                : null);
        }

        private void UpdateControls()
        {
            var idle = _runtimeReady && !_busy;
            BtnChoose.IsEnabled = idle;
            BtnOtherFile.IsEnabled = idle;
            BtnLaunch.IsEnabled = idle && _checked?.IsTrusted == true;
            BtnUpdate.IsEnabled = !_busy;
        }

        // ==================================================================
        // Ersteinrichtung: freigegebene ERP-Server
        // ==================================================================

        private void BtnEditServers_Click(object sender, RoutedEventArgs e) => ShowSetup();

        private void ShowSetup()
        {
            if (_settings == null || _busy) return;
            if (_settings.IsManaged) { ShowSettings(); return; } // Liste der IT: nicht aenderbar

            TxtSetupInput.Text = string.Join(Environment.NewLine, ServerSetup.ReadSaved(UserServerFile));
            RenderSetupPreview();
            ShowSheet(SetupSheet);
            SetStatus(() => T("StatusSetup"), StatusKind.Warning);
            TxtSetupInput.Focus();
            TxtSetupInput.CaretIndex = TxtSetupInput.Text.Length;
        }

        private void TxtSetupInput_TextChanged(object sender, TextChangedEventArgs e) => RenderSetupPreview();

        private void RenderSetupPreview()
        {
            TxtSetupPlaceholder.Visibility = TxtSetupInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var r = ServerSetup.Parse(TxtSetupInput.Text);
            BtnSetupSave.IsEnabled = r.IsValid;

            if (r.LooksLikeJnlp) ShowSetupFeedback(T("SetupIsJnlp"), false);
            else if (r.Invalid.Count > 0) ShowSetupFeedback(TF("SetupInvalid", string.Join(", ", r.Invalid.Take(5))), false);
            else if (r.Hosts.Count == 0) ShowSetupFeedback(T("SetupEmpty"), null);
            else ShowSetupFeedback(T("SetupWillAllow") + "  " + string.Join(",  ", r.Hosts), true);
        }

        /// <param name="ok">true = gruen mit Haken, false = rot mit Kreuz, null = neutraler Hinweis.</param>
        private void ShowSetupFeedback(string text, bool? ok)
        {
            TxtSetupPreview.Text = text;
            if (ok == null)
            {
                SetupPreviewIcon.Visibility = Visibility.Collapsed;
                TxtSetupPreview.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                return;
            }
            var brush = ok.Value ? "SuccessText" : "DangerText";
            SetupPreviewIcon.Visibility = Visibility.Visible;
            SetupPreviewIcon.Data = (Geometry)FindResource(ok.Value ? "IconCheck" : "IconClose");
            SetupPreviewIcon.SetResourceReference(Shape.StrokeProperty, brush);
            TxtSetupPreview.SetResourceReference(TextBlock.ForegroundProperty, brush);
        }

        private void BtnSetupLoadFile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = T("SetupFileTitle"),
                Filter = T("SetupFileFilter"),
                InitialDirectory = DownloadsFolder(),
                CheckFileExists = true,
            };
            if (dlg.ShowDialog(this) == true) LoadServerFile(dlg.FileName);
        }

        private void LoadServerFile(string path)
        {
            ServerSetupResult r;
            try { r = ServerSetup.ParseFile(path); }
            catch (SettingsException ex)
            {
                _log.Warn($"Server file rejected: {ex.Message}");
                ShowSetupFeedback(T("SetupFileUnreadable"), false);
                return;
            }
            _log.Info($"Server file loaded: {System.IO.Path.GetFileName(path)} | hosts={string.Join(", ", r.Hosts)} | invalid={r.Invalid.Count}");

            if (r.LooksLikeJnlp) { ShowSetupFeedback(T("SetupIsJnlp"), false); return; }
            if (r.Hosts.Count == 0) { ShowSetupFeedback(T("SetupFileEmpty"), false); return; }
            // Ungueltige Eintraege bleiben sichtbar, Speichern bleibt dann gesperrt
            TxtSetupInput.Text = string.Join(Environment.NewLine, r.Hosts.Concat(r.Invalid));
            BtnSetupSave.Focus();
        }

        private void BtnSetupCancel_Click(object sender, RoutedEventArgs e)
        {
            _fileAwaitingSetup = null;
            CloseSheets();
        }

        private void BtnSetupSave_Click(object sender, RoutedEventArgs e)
        {
            var r = ServerSetup.Parse(TxtSetupInput.Text);
            if (!r.IsValid) { RenderSetupPreview(); return; }

            try
            {
                ServerSetup.Save(UserServerFile, r.Hosts);
                LoadSettings();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SettingsException or ArgumentException)
            {
                _log.Error($"Saving server list failed: {ex}");
                ShowSetupFeedback(TF("SetupSaveFailed", ex.Message), false);
                return;
            }
            _log.Info($"Server list saved by user: {string.Join(", ", r.Hosts)}");

            var pending = _fileAwaitingSetup ?? _selectedPath;
            _fileAwaitingSetup = null;
            CloseSheets();
            SetStatus(() => T("SetupSaved"), StatusKind.Success);
            if (pending != null) SelectFile(pending); // mit der neuen Liste erneut pruefen
        }

        // ==================================================================
        // Einstellungen
        // ==================================================================

        private void BtnSettings_Click(object sender, RoutedEventArgs e) => ShowSettings();

        private void ShowSettings()
        {
            RenderServerList();
            var prefs = UserPreferences.Load(PreferencesFile);
            ChkRecycleJnlp.IsChecked = prefs.RecycleJnlp;
            ChkLaunchOnOpen.IsChecked = prefs.LaunchOnOpen != false;
            ChkAutoUpdate.IsChecked = prefs.AutoUpdateEnabled;
            TxtDiagFeedback.Visibility = Visibility.Collapsed;
            BuildLicenseLinks();
            ShowSheet(SettingsSheet);
            BtnSettingsClose.Focus();
            if (!_versionsLoaded) _ = LoadVersionsAsync();
        }

        /// <summary>Schalter in den Einstellungen: nur Benutzerklicks speichern (kein Checked-Ereignis beim Anzeigen).</summary>
        private void ChkRecycleJnlp_Click(object sender, RoutedEventArgs e)
            => SaveToggle(ChkRecycleJnlp, (p, on) => p.RecycleJnlpAfterLaunch = on, "move JNLP to the recycle bin after start");

        private void ChkAutoUpdate_Click(object sender, RoutedEventArgs e)
        {
            SaveToggle(ChkAutoUpdate, (p, on) => p.AutoUpdate = on, "install updates automatically");
            if (ChkAutoUpdate.IsChecked == true) StartBackgroundDownload();
        }

        private void ChkLaunchOnOpen_Click(object sender, RoutedEventArgs e)
            => SaveToggle(ChkLaunchOnOpen, (p, on) => p.LaunchOnOpen = on, "print right away when opened by double-click");

        /// <summary>Schalter in den Einstellungen: nur Benutzerklicks speichern; bei Fehler zuruecksetzen.</summary>
        private void SaveToggle(CheckBox toggle, Action<UserPreferences, bool> apply, string name)
        {
            var on = toggle.IsChecked == true;
            try
            {
                var prefs = UserPreferences.Load(PreferencesFile);
                apply(prefs, on);
                prefs.Save(PreferencesFile);
                _log.Info($"Setting changed: {name} = {on}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warn($"Preferences not saved: {ex.Message}");
                toggle.IsChecked = !on;
            }
        }

        // ==================================================================
        // Diagnose: Verbindungstest und Support-Bericht
        // ==================================================================

        private async void BtnDiagRun_Click(object sender, RoutedEventArgs e) => await RunDiagnosticsAsync();

        private async Task<IReadOnlyList<DiagnosticResult>> RunDiagnosticsAsync()
        {
            if (_diagRunning) return _diagResults ?? Array.Empty<DiagnosticResult>();
            _diagRunning = true;
            BtnDiagRun.IsEnabled = BtnDiagCopy.IsEnabled = false;
            TxtDiagRun.Text = T("DiagRunning");
            TxtDiagFeedback.Visibility = Visibility.Collapsed;
            _log.Info("Diagnostics started");

            var results = new List<DiagnosticResult>();
            try
            {
                results.AddRange(await Task.Run(() => ConnectionDiagnostics.CheckRuntime(_runtime)));

                var (hosts, wildcards) = ConnectionDiagnostics.SplitHosts(_settings?.TrustedHosts ?? Array.Empty<string>());
                if (hosts.Count == 0 && wildcards.Count == 0)
                    results.Add(new DiagnosticResult(CheckKind.Connection, "-", CheckState.Skipped, "DiagNoServers"));

                // Server parallel pruefen, damit ein nicht erreichbarer Server die anderen nicht aufhaelt
                async Task<IReadOnlyList<DiagnosticResult>> Check(string host)
                {
                    try { return await ConnectionDiagnostics.CheckHostAsync(host, ConnectionDiagnostics.DefaultTimeout); }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        return new[] { new DiagnosticResult(CheckKind.Connection, host, CheckState.Failed, "DiagConnectFailed", ex.Message) };
                    }
                }
                foreach (var hostResults in await Task.WhenAll(hosts.Select(Check)))
                    results.AddRange(hostResults);
                results.AddRange(wildcards.Select(w => new DiagnosticResult(CheckKind.Connection, w, CheckState.Skipped, "DiagWildcard")));

                // Ist eine freigegebene BL-Datei geladen: auch deren Druckanwendung (Haupt-Jar) pruefen
                if (_checked is { IsTrusted: true, Info.MainJar: { } mainJar } && _settings != null)
                    results.Add(await ConnectionDiagnostics.CheckPublisherAsync(JarHttp, mainJar, _settings,
                        unpack: Unpacker(_checked.Info)));
            }
            finally
            {
                _diagRunning = false;
                BtnDiagRun.IsEnabled = BtnDiagCopy.IsEnabled = true;
                TxtDiagRun.Text = T("DiagRun");
            }

            foreach (var r in results)
                _log.Info($"Diagnostics: {SupportReport.StateTag(r.State).Trim()} {r.Kind} {r.Subject}: {r.Format("en")}");
            _diagResults = results;
            RenderDiagnostics();
            return results;
        }

        private void RenderDiagnostics()
        {
            DiagResults.Children.Clear();
            if (_diagResults == null) return;
            foreach (var r in _diagResults)
            {
                var (icon, brush) = r.State switch
                {
                    CheckState.Ok => ("IconCheck", "SuccessText"),
                    CheckState.Warning => ("IconWarning", "WarningText"),
                    CheckState.Failed => ("IconError", "DangerText"),
                    _ => ("IconInfo", "TextTertiary"),
                };
                var mark = new System.Windows.Shapes.Path { Style = (Style)FindResource("Icon"), Data = (Geometry)FindResource(icon), Width = 16, Height = 16,
                                      VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 10, 0) };
                mark.SetResourceReference(Shape.StrokeProperty, brush);

                var title = new TextBlock { Style = (Style)FindResource("BodyText"), FontSize = 13, TextWrapping = TextWrapping.Wrap,
                                            Text = $"{T("DiagKind" + r.Kind)} · {r.Subject}" };
                var message = new TextBlock { Style = (Style)FindResource("CaptionText"), TextWrapping = TextWrapping.Wrap,
                                              LineHeight = 18, Margin = new Thickness(0, 2, 0, 0), Text = r.Format(_lang) };
                var text = new StackPanel();
                text.Children.Add(title);
                text.Children.Add(message);

                var row = new Grid { Margin = new Thickness(0, 12, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(text, 1);
                row.Children.Add(mark);
                row.Children.Add(text);
                AutomationProperties.SetName(row, $"{title.Text}: {message.Text}");
                DiagResults.Children.Add(row);
            }
        }

        private async void BtnDiagCopy_Click(object sender, RoutedEventArgs e)
        {
            var results = _diagResults ?? await RunDiagnosticsAsync();
            var info = new SupportInfo(
                AppVersion,
                _lang,
                $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})",
                App.AppDir,
                RuntimeVersions.ReadInstalledJreVersion(_runtime.JreDir),
                RuntimeVersions.ReadInstalledIcedTeaVersion(_runtime.IcedTeaDir),
                _update == null ? "not checked yet" : $"{_update.Status} {_update.Manifest?.Version} {_update.Detail}".Trim(),
                _settings?.TrustedHosts ?? Array.Empty<string>(),
                _settings?.IsManaged == true);
            var report = SupportReport.Build(info, results, SupportReport.ReadLogTail(_log.FilePath),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), DateTimeOffset.Now);
            try
            {
                Clipboard.SetText(report);
                TxtDiagFeedback.Text = T("DiagCopied");
                TxtDiagFeedback.Visibility = Visibility.Visible;
                _log.Info($"Support report copied ({report.Length} characters)");
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                // Zwischenablage gerade von einem anderen Programm belegt
                _log.Warn($"Clipboard not available: {ex.Message}");
                ShowMessage(MessageKind.Warning, T("SecDiagnostics"), ex.Message);
            }
        }

        private void RenderServerList()
        {
            TxtServersList.Text = _settings is { HasTrustedHosts: true } s
                ? string.Join("\n", s.TrustedHosts)
                : T("ServersNone");
            var managed = _settings?.IsManaged == true;
            TxtServersManaged.Visibility = managed ? Visibility.Visible : Visibility.Collapsed;
            BtnEditServers.Visibility = managed ? Visibility.Collapsed : Visibility.Visible;
        }

        private void BuildLicenseLinks()
        {
            LicensesPanel.Children.Clear();
            var links = new List<(string Label, string Url)>();
            if (_settings?.UpdateRepository is { } repo)
                links.Add(($"{T("LicenseThisApp")} – MIT", $"https://github.com/{repo}/blob/main/LICENSE"));
            links.Add(("Eclipse Temurin 8 – GPLv2 + Classpath Exception", "https://openjdk.org/legal/gplv2+ce.html"));
            links.Add(("IcedTea-Web – GPLv2 + Classpath Exception", "https://github.com/AdoptOpenJDK/IcedTea-Web/blob/master/COPYING"));
            links.Add((".NET / WPF – MIT", "https://github.com/dotnet/runtime/blob/main/LICENSE.TXT"));
            links.Add(("Plus Jakarta Sans – SIL Open Font License 1.1", "https://github.com/tokotype/PlusJakartaSans/blob/master/OFL.txt"));

            foreach (var (label, url) in links)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = (Geometry)FindResource("IconLink"),
                    Style = (Style)FindResource("Icon"),
                    Width = 13, Height = 13,
                    Margin = new Thickness(0, 0, 8, 0),
                });
                content.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
                var button = new Button { Style = (Style)FindResource("LinkButton"), Content = content, Tag = url };
                AutomationProperties.SetName(button, TF("LicenseOpen", label));
                button.Click += (_, _) => OpenUrl(url);
                LicensesPanel.Children.Add(button);
            }
        }

        private void BtnOpenLogs_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_log.LogDir) || !Directory.Exists(_log.LogDir)) return;
            try { Process.Start(new ProcessStartInfo(_log.LogDir) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { _log.Warn($"Log folder could not be opened: {ex.Message}"); }
        }

        /// <summary>Oeffnet nur https-Adressen im Browser.</summary>
        private void OpenUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { _log.Warn($"Link could not be opened: {ex.Message}"); }
        }

        private async Task LoadVersionsAsync()
        {
            _versionsLoaded = true;
            var itwInstalled = RuntimeVersions.ReadInstalledIcedTeaVersion(_runtime.IcedTeaDir);
            var jdkInstalled = RuntimeVersions.ReadInstalledJreVersion(_runtime.JreDir);
            TxtItwInstalled.Text = itwInstalled ?? T("VersionNotFound");
            TxtJdkInstalled.Text = jdkInstalled ?? T("VersionNotFound");
            TxtItwLatest.Text = TxtJdkLatest.Text = "…";
            TxtItwStatus.Text = TxtJdkStatus.Text = T("VersionLoading");
            TxtItwStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            TxtJdkStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

            var itwTask = FetchLatestAsync(RuntimeVersions.IcedTeaLatestUrl, RuntimeVersions.ParseIcedTeaLatest);
            var jdkTask = FetchLatestAsync(RuntimeVersions.TemurinLatestUrl, RuntimeVersions.ParseTemurinLatest);
            var itwLatest = await itwTask;
            var jdkLatest = await jdkTask;

            TxtItwLatest.Text = itwLatest ?? "–";
            TxtJdkLatest.Text = jdkLatest ?? "–";
            Show(TxtItwStatus, itwLatest == null ? null : RuntimeVersions.CompareSemantic(itwInstalled, itwLatest));
            Show(TxtJdkStatus, jdkLatest == null ? null : RuntimeVersions.CompareJava8(jdkInstalled, jdkLatest));

            void Show(TextBlock target, VersionStatus? status)
            {
                var (text, brush) = status switch
                {
                    null => (T("VersionOffline"), "TextSecondary"),
                    VersionStatus.UpToDate => (T("VersionUpToDate"), "SuccessText"),
                    VersionStatus.UpdateAvailable => (T("VersionUpdate"), "WarningText"),
                    _ => (T("VersionCompareFailed"), "TextSecondary"),
                };
                target.Text = text;
                target.SetResourceReference(TextBlock.ForegroundProperty, brush);
            }
        }

        private async Task<string?> FetchLatestAsync(string url, Func<string, string?> parse)
        {
            try { return parse(await Http.GetStringAsync(url)); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                _log.Warn($"Version check {url}: {ex.Message}");
                return null;
            }
        }

        // ==================================================================
        // Programm-Updates (GitHub Releases)
        // ==================================================================

        /// <summary>
        /// Zertifikat, mit dem die laufende EXE signiert ist. Nur Updates, deren release.json
        /// mit DEMSELBEN Schluessel signiert ist, werden installiert. null = EXE unsigniert.
        /// </summary>
        private static X509Certificate2? GetOwnSigner()
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return null;
            try
            {
#pragma warning disable SYSLIB0057 // Liest nur das eingebettete Authenticode-Zertifikat der eigenen EXE
                return new X509Certificate2(X509Certificate.CreateFromSignedFile(exe));
#pragma warning restore SYSLIB0057
            }
            catch (CryptographicException) { return null; }
        }

        private async Task CheckForUpdateAsync()
        {
            if (_settings?.UpdateRepository is not { } repo) return;
            using var signer = GetOwnSigner();
            try
            {
                var result = await new UpdateClient(Http, repo).CheckAsync(CurrentVersion, signer);
                switch (result.Status)
                {
                    case UpdateCheckStatus.Available:
                    case UpdateCheckStatus.AvailableUnverified:
                        _update = result;
                        _log.Info($"Update available: {FormatVersion(result.Manifest!.Version)} ({result.Status}, {result.Detail})");
                        StartBackgroundDownload();
                        break;
                    case UpdateCheckStatus.Rejected:
                        _log.Warn($"Update {result.Manifest?.Version} REJECTED: {result.Detail}");
                        break;
                    default:
                        _log.Info($"Up to date (latest release: {result.Manifest?.Version})");
                        break;
                }
                RenderUpdatePill();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UpdateException)
            {
                _log.Info($"Update check skipped: {ex.Message}");
            }
        }

        private void RenderUpdatePill()
        {
            if (_update?.Manifest is not { } m) { BtnUpdate.Visibility = Visibility.Collapsed; return; }
            BtnUpdate.Visibility = Visibility.Visible;
            TxtUpdate.Text = TF("UpdateAvailable", FormatVersion(m.Version));
            BtnUpdate.ToolTip = _prepared != null ? T("UpdateTooltipReady") : T("UpdateTooltip");
        }

        // ------------------------------------------------------------------
        // Stille Updates: im Hintergrund laden und pruefen, beim Schliessen installieren
        // ------------------------------------------------------------------

        private void StartBackgroundDownload()
        {
            if (_preparing != null || _prepared != null) return;
            if (_update?.Manifest is not { } manifest || _settings?.UpdateRepository is not { } repo) return;
            if (!UserPreferences.Load(PreferencesFile).AutoUpdateEnabled) return;
            if (!UpdateInstaller.CanUpdateInPlace(App.AppDir)) return;
            _preparing = PrepareUpdateAsync(new UpdateClient(DownloadHttp, repo), manifest);
        }

        private async Task PrepareUpdateAsync(UpdateClient client, UpdateManifest manifest)
        {
            try
            {
                _log.Info($"Update {FormatVersion(manifest.Version)}: downloading in the background");
                var (zip, package) = await DownloadPackageAsync(client, manifest, null);
                _prepared = new PreparedUpdate(manifest, package, zip);
                _log.Info($"Update {FormatVersion(manifest.Version)} downloaded and verified - installs when the program is closed");
                RenderUpdatePill();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UpdateException
                                           or IOException or UnauthorizedAccessException)
            {
                _log.Info($"Background update download skipped: {ex.Message}");
            }
            finally
            {
                _preparing = null;
            }
        }

        /// <summary>Gleiche Java-Laufzeit wie im Release: nur das kleinere Programmpaket laden, sonst das volle.</summary>
        private async Task<(string Zip, UpdatePackage Package)> DownloadPackageAsync(UpdateClient client, UpdateManifest manifest,
            IProgress<double>? progress)
        {
            var updatesDir = System.IO.Path.Combine(App.DataDir, "updates");
            var installedJava = RuntimeVersions.ReadInstalledJreVersion(_runtime.JreDir);
            var installedIcedTea = RuntimeVersions.ReadInstalledIcedTeaVersion(_runtime.IcedTeaDir);
            var package = manifest.SelectPackage(installedJava, installedIcedTea);
            _log.Info(package.AppOnly
                ? $"Update: program package {package.Asset} (Java {installedJava} / IcedTea-Web {installedIcedTea} unchanged)"
                : $"Update: full package {package.Asset} (installed Java {installedJava ?? "?"} / IcedTea-Web {installedIcedTea ?? "?"}, release {manifest.Temurin ?? "?"} / {manifest.IcedTea ?? "?"})");
            try
            {
                return (await client.DownloadAsync(manifest, package, updatesDir, progress), package);
            }
            catch (Exception ex) when (package.AppOnly && ex is HttpRequestException or UpdateException)
            {
                _log.Warn($"Program package failed ({ex.Message}) - using the full package");
                package = manifest.FullPackage;
                return (await client.DownloadAsync(manifest, package, updatesDir, progress), package);
            }
        }

        /// <summary>Laeuft noch eine Druckanwendung aus dem eigenen Java (auch aus einem anderen Fenster)?</summary>
        private bool RuntimeInUse()
        {
            var jre = System.IO.Path.GetFullPath(_runtime.JreDir);
            foreach (var p in Process.GetProcessesByName("javaw").Concat(Process.GetProcessesByName("java")))
            {
                using (p)
                {
                    try
                    {
                        if (p.MainModule?.FileName is { } exe && exe.StartsWith(jre, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
                }
            }
            return false;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel) return;
            // Ab hier nimmt das Fenster keine Dateien weiterer Starts mehr an: ein neuer Start wartet,
            // bis diese Instanz beendet (und ein Update installiert) ist, und uebernimmt dann selbst.
            _closing = true;
            App.StopAcceptingHandOvers();
            if (_installingOnClose || _sessionEnding) return;
            if (_prepared is not { } update || _runningApps > 0 || _busy) return;
            if (!UserPreferences.Load(PreferencesFile).AutoUpdateEnabled) return;
            if (RuntimeInUse())
            {
                _log.Info("Update not installed on close: a print application is still running - next time");
                return;
            }
            if (App.TryClaimSoleUse() is not { } soleUse)
            {
                _log.Info("Update not installed on close: another BL Print Companion is using this folder - next time");
                return;
            }
            e.Cancel = true;
            _installingOnClose = true;
            Hide();
            _ = InstallOnCloseAsync(update, soleUse);
        }

        private async Task InstallOnCloseAsync(PreparedUpdate update, InstallationLock soleUse)
        {
            try
            {
                await Task.Run(() =>
                {
                    if (!UpdateClient.IsIntact(update.Zip, update.Package))
                        throw new UpdateException("Downloaded update package changed since it was verified.");
                    UpdateInstaller.Install(update.Zip, App.AppDir, update.Package.AppOnly, m => _log.Info(m));
                });
                try { File.Delete(update.Zip); } catch (IOException) { }
                _log.Info($"Update to {FormatVersion(update.Manifest.Version)} installed on close");
            }
            catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException
                                           or InvalidDataException or Win32Exception)
            {
                _log.Error($"Update on close failed: {ex}");
            }
            finally
            {
                soleUse.Dispose();
                Application.Current.Shutdown();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _notifier?.Dispose();
            base.OnClosed(e);
        }

        private void BtnUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_update?.Manifest is not { } manifest || _settings?.UpdateRepository is not { } repo) return;
            var client = new UpdateClient(DownloadHttp, repo);
            var version = FormatVersion(manifest.Version);

            if (_runningApps > 0)
            {
                ShowMessage(MessageKind.Info, T("UpdateTitle"), T("UpdateCloseFirst"));
                return;
            }
            if (!UpdateInstaller.CanUpdateInPlace(App.AppDir))
            {
                ShowMessage(MessageKind.Info, T("UpdateTitle"), T("UpdateManual"),
                    primaryText: T("OpenDownloadPage"), primary: () => OpenUrl(client.ReleasesPage.AbsoluteUri),
                    secondaryText: T("Later"));
                return;
            }
            // Unsignierte Installation: kein Schluessel fuer die Signaturpruefung. Das Paket wird trotzdem
            // direkt eingespielt, geprueft ueber HTTPS (nur github.com/<Repository>) und den SHA-256 aus
            // release.json - dieselbe Vertrauensbasis wie beim ersten Download der App.
            // Der Signaturhinweis steht hinter "Weitere Informationen", damit die Rueckfrage kurz bleibt.
            var note = _update.Status == UpdateCheckStatus.AvailableUnverified ? T("UpdateUnsignedNote") : null;
            ShowMessage(MessageKind.Info, T("UpdateTitle"), TF("UpdateConfirm", version), note: note,
                primaryText: T("UpdateInstall"), primary: () => _ = InstallUpdateAsync(client, manifest),
                secondaryText: T("Later"));
        }

        private async Task InstallUpdateAsync(UpdateClient client, UpdateManifest manifest)
        {
            if (_runningApps > 0 || _busy) return;
            SetBusy(true);
            try
            {
                var progress = new Progress<double>(p => SetStatus(() => TF("UpdateDownloading", p), StatusKind.Busy));
                SetStatus(() => TF("UpdateDownloading", 0d), StatusKind.Busy);

                // Laeuft der Download im Hintergrund schon: abwarten und dessen Paket nehmen
                if (_preparing is { } running) await running;
                string zip;
                UpdatePackage package;
                if (_prepared is { } ready && ready.Manifest.Version == manifest.Version
                    && await Task.Run(() => UpdateClient.IsIntact(ready.Zip, ready.Package)))
                {
                    (zip, package) = (ready.Zip, ready.Package);
                    _log.Info($"Update: using the package downloaded in the background ({package.Asset})");
                }
                else
                {
                    (zip, package) = await DownloadPackageAsync(client, manifest, progress);
                }
                _log.Info($"Update downloaded and verified: {zip}");

                // Nur installieren, wenn keine weitere Instanz (andere Sitzung, anderer Rechner) den Ordner benutzt
                if (RuntimeInUse() || App.TryClaimSoleUse() is not { } soleUse)
                {
                    _log.Info("Update not installed: a print application or another BL Print Companion is using this folder");
                    _prepared = new PreparedUpdate(manifest, package, zip); // beim Schliessen erneut versuchen
                    RenderUpdatePill();
                    SetStatus(() => T("StatusReady"), StatusKind.Neutral);
                    ShowMessage(MessageKind.Info, T("UpdateTitle"), T("UpdateInUse"));
                    return;
                }

                _prepared = null;
                SetStatus(() => T("UpdateInstalling"), StatusKind.Busy);
                var appOnly = package.AppOnly;
                try
                {
                    await Task.Run(() => UpdateInstaller.Install(zip, App.AppDir, appOnly, m => _log.Info(m)));
                }
                finally
                {
                    App.EndSoleUse(soleUse);
                }
                try { File.Delete(zip); } catch (IOException) { }

                _log.Info($"Update to {FormatVersion(manifest.Version)} installed - restarting");
                var restart = new ProcessStartInfo(System.IO.Path.Combine(App.AppDir, UpdateInstaller.ExeName))
                {
                    UseShellExecute = false,
                    WorkingDirectory = App.AppDir,
                };
                // Eine waehrend des Updates weitergereichte Datei nimmt die neue Version mit
                if (_handedOver.Count > 0) restart.ArgumentList.Add(_handedOver.Dequeue());
                // Sperre vor dem Neustart freigeben, sonst reicht der neue Prozess an diese Instanz weiter
                App.ReleaseInstanceLock();
                Process.Start(restart);
                _closing = true;
                Application.Current.Shutdown();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UpdateException
                                           or IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
            {
                _log.Error($"Update failed: {ex}");
                SetStatus(() => TF("StatusError", T("UpdateTitle")), StatusKind.Error);
                ShowMessage(MessageKind.Error, T("UpdateTitle"), TF("UpdateFailed", ex.Message));
            }
            finally
            {
                SetBusy(false);
            }
        }

        // ==================================================================
        // Ueberlagerungen (Einrichtung, Einstellungen, Meldungen)
        // ==================================================================

        private void ShowSheet(Border sheet)
        {
            foreach (var s in new[] { SetupSheet, SettingsSheet, MessageSheet })
                s.Visibility = s == sheet ? Visibility.Visible : Visibility.Collapsed;
            Scrim.Visibility = Visibility.Visible;
            MainRoot.IsEnabled = false;
        }

        private void CloseSheets()
        {
            SetupSheet.Visibility = SettingsSheet.Visibility = MessageSheet.Visibility = Visibility.Collapsed;
            Scrim.Visibility = Visibility.Collapsed;
            MainRoot.IsEnabled = true;
            _msgPrimaryAction = _msgSecondaryAction = null;

            if (_settings is { HasTrustedHosts: false } && _runtimeReady)
                SetStatus(() => T("StatusSetup"), StatusKind.Warning);
            else if (_checked == null && _runtimeReady && _statusKind == StatusKind.Warning)
                SetStatus(() => T("StatusReady"), StatusKind.Neutral);
            (BtnLaunch.IsEnabled ? (UIElement)BtnLaunch : BtnChoose).Focus();
            // Erst nach der Aktion der gerade geschlossenen Meldung (die selbst etwas oeffnen kann)
            if (_handedOver.Count > 0) Dispatcher.BeginInvoke(ProcessHandedOverFiles);
        }

        private void CloseSheets_Click(object sender, RoutedEventArgs e) => CloseSheets();

        private void ShowMessage(MessageKind kind, string title, string body, string? details = null,
            string? primaryText = null, Action? primary = null, string? secondaryText = null, Action? secondary = null,
            string? note = null, bool wasHidden = false)
        {
            TxtMsgTitle.Text = title;
            TxtMsgBody.Text = body;
            MsgNotePanel.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
            TxtMsgNote.Text = note ?? string.Empty;
            TxtMsgNoteToggle.Text = T("MoreInfo");
            SetNoteExpanded(false);
            MsgDetailsPanel.Visibility = string.IsNullOrEmpty(details) ? Visibility.Collapsed : Visibility.Visible;
            TxtMsgDetails.Text = details ?? string.Empty;
            TxtMsgCopy.Text = T("CopyDetails");

            var (icon, brush) = kind switch
            {
                MessageKind.Error => ("IconError", "DangerText"),
                MessageKind.Warning => ("IconWarning", "WarningText"),
                _ => ("IconInfo", "AccentText"),
            };
            MsgIcon.Data = (Geometry)FindResource(icon);
            MsgIcon.SetResourceReference(Shape.StrokeProperty, brush);

            TxtMsgPrimary.Text = primaryText ?? T("Ok");
            _msgPrimaryAction = primary;
            NotifyIfHidden(kind, title, body, wasHidden);
            BtnMsgSecondary.Visibility = secondaryText == null ? Visibility.Collapsed : Visibility.Visible;
            TxtMsgSecondary.Text = secondaryText ?? string.Empty;
            _msgSecondaryAction = secondary;

            ShowSheet(MessageSheet);
            BtnMsgPrimary.Focus();
        }

        private void BtnMsgPrimary_Click(object sender, RoutedEventArgs e)
        {
            var action = _msgPrimaryAction;
            CloseSheets();
            action?.Invoke();
        }

        private void BtnMsgSecondary_Click(object sender, RoutedEventArgs e)
        {
            var action = _msgSecondaryAction;
            CloseSheets();
            action?.Invoke();
        }

        private void BtnMsgNote_Click(object sender, RoutedEventArgs e) =>
            SetNoteExpanded(TxtMsgNote.Visibility != Visibility.Visible);

        private void SetNoteExpanded(bool expanded)
        {
            TxtMsgNote.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            MsgNoteChevron.Angle = expanded ? 0 : -90;
        }

        private void BtnMsgCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText($"{ProductName} {AppVersion}\n{TxtMsgTitle.Text}\n{TxtMsgBody.Text}\n\n{TxtMsgDetails.Text}");
                TxtMsgCopy.Text = T("Copied");
            }
            catch (System.Runtime.InteropServices.COMException) { }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && Scrim.Visibility == Visibility.Visible)
            {
                if (MessageSheet.Visibility == Visibility.Visible)
                {
                    // Esc = "Spaeter"/Abbrechen bei Rueckfragen, sonst OK ohne Aktion
                    var action = BtnMsgSecondary.Visibility == Visibility.Visible ? _msgSecondaryAction : null;
                    CloseSheets();
                    action?.Invoke();
                }
                else
                {
                    if (SetupSheet.Visibility == Visibility.Visible) _fileAwaitingSetup = null;
                    CloseSheets();
                }
                e.Handled = true;
            }
            else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control && Scrim.Visibility != Visibility.Visible)
            {
                ChooseFile();
                e.Handled = true;
            }
        }

        /// <summary>
        /// Warnungen und Fehler zusaetzlich als Windows-Benachrichtigung, wenn das Fenster nicht im
        /// Vordergrund ist - z.B. weil die Druckanwendung davor liegt und Windows das Hervorholen verhindert.
        /// </summary>
        private void NotifyIfHidden(MessageKind kind, string title, string body, bool wasHidden)
        {
            if (kind == MessageKind.Info) return;
            if (!wasHidden && IsActive && WindowState != WindowState.Minimized) return;
            _notifier ??= new TrayNotifier(this, "BL Print Companion");
            var text = body.Replace("\r", string.Empty).Split("\n\n")[0];
            var shown = _notifier.Show(title, text, kind == MessageKind.Error ? TrayNotifier.Level.Error : TrayNotifier.Level.Warning);
            _log.Info(shown ? $"Windows notification shown: {title}" : $"Windows notification not possible: {title}");
        }

        // ==================================================================
        // Status
        // ==================================================================

        private void SetStatus(Func<string> text, StatusKind kind)
        {
            _statusText = text;
            _statusKind = kind;
            TxtStatus.Text = text();
            StatusDot.SetResourceReference(Shape.FillProperty, kind switch
            {
                StatusKind.Busy => "AccentText",
                StatusKind.Success => "SuccessText",
                StatusKind.Warning => "WarningText",
                StatusKind.Error => "DangerText",
                _ => "TextTertiary",
            });
        }

        /// <summary>
        /// Pack200-Entpacker fuer die Herausgeber-Pruefung, wenn die JNLP Pack200 erlaubt (dann laedt auch
        /// IcedTea-Web die .pack.gz-Fassung). Arbeitsordner im privaten Datenordner.
        /// </summary>
        private Pack200Unpacker? Unpacker(JnlpInfo info)
        {
            if (!info.PackEnabled || !System.IO.File.Exists(_runtime.Unpack200Exe)) return null;
            var exe = _runtime.Unpack200Exe;
            var work = System.IO.Path.Combine(App.DataDir, "temp", "pack200");
            return (packed, ct) => PublisherTrust.Unpack200Async(exe, work, packed, ct);
        }

        private static HttpClient CreateHttpClient(HttpMessageHandler handler, TimeSpan timeout)
        {
            var http = new HttpClient(handler) { Timeout = timeout };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BLPrintCompanion", AppVersion));
            return http;
        }
    }
}
