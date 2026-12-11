using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using BLPrintCompanion.Core;
using BLPrintCompanion.Core.Updates;
using Microsoft.Win32;

namespace JnlpLauncher
{
    public partial class App : Application
    {
        /// <summary>Ordner der EXE (portabel, ggf. schreibgeschuetzt z.B. auf ISO).</summary>
        public static readonly string AppDir = AppContext.BaseDirectory;

        /// <summary>Beschreibbares, privates Benutzerverzeichnis fuer Konfiguration, Cache und Logs.</summary>
        public static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BLPrintCompanion");

        public static FileLogger Log { get; private set; } = null!;

        /// <summary>Aktuelle Sprache der Oberflaeche (auch fuer Fehlermeldungen ausserhalb des Fensters).</summary>
        public static string Language { get; set; } = "en";

        protected override void OnStartup(StartupEventArgs e)
        {
            // Logs nur im privaten Benutzerverzeichnis: sie koennen Servernamen enthalten
            // und gehoeren nicht in einen evtl. gemeinsam genutzten Programmordner.
            Log = new FileLogger(Path.Combine(DataDir, "logs"));

            DispatcherUnhandledException += (_, args) =>
            {
                Log.Error($"Unhandled UI exception: {args.Exception}");
                MessageBox.Show(UiText.Format(Language, "ErrorUnexpected", args.Exception.Message),
                    UiText.Get(Language, "ErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                Log.Error($"Unhandled exception: {args.ExceptionObject}");
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log.Error($"Unobserved task exception: {args.Exception}");
                args.SetObserved();
            };

            // Farbschema nach Windows-Einstellung, Wechsel wird live uebernommen
            Theme.Apply(Resources);
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

            base.OnStartup(e);

            // Reste eines vorherigen Updates entfernen bzw. nach Abbruch wiederherstellen
            try { UpdateInstaller.CleanupLeftovers(AppDir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Update cleanup: {ex.Message}"); }
            SyncInstalledVersion();

            // Eine Datei, die auf die EXE (oder deren Verknuepfung) gezogen wurde, kommt als Argument an
            var initialFile = e.Args.Length > 0 ? e.Args[0] : null;
            var window = new MainWindow(initialFile);
            MainWindow = window;
            window.Show();
        }

        /// <summary>
        /// Nach einem In-App-Update die Versionsnummer in "Apps &amp; Features" nachziehen
        /// (nur wenn die App per Setup installiert wurde und genau aus diesem Ordner laeuft).
        /// </summary>
        private static void SyncInstalledVersion()
        {
            var version = typeof(App).Assembly.GetName().Version;
            if (version == null || version.Major == 0) return; // Entwickler-Build
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(InstallInfo.UninstallSubKey, writable: true);
                if (key == null || !InstallInfo.IsSameInstallation(key.GetValue("InstallLocation") as string, AppDir)) return;
                var current = version.ToString();
                if (key.GetValue("DisplayVersion") as string == current) return;
                key.SetValue("DisplayVersion", current);
                Log.Info($"Installed version updated to {current}");
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                Log.Warn($"Could not update installed version: {ex.Message}");
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            base.OnExit(e);
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility))
                return;
            Dispatcher.BeginInvoke(() =>
            {
                Theme.Apply(Resources);
                if (MainWindow != null) Theme.ApplyTitleBar(MainWindow);
            });
        }
    }
}
