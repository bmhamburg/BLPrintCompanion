using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace BLPrintCompanion.Core.Updates
{
    /// <summary>
    /// Spielt ein heruntergeladenes Update in den portablen App-Ordner ein.
    ///
    /// Ablauf (ohne separates Updater-Programm):
    ///  1. ZIP nach &lt;AppDir&gt;\.update-staging entpacken (gleiches Laufwerk -> Verschieben = Umbenennen)
    ///  2. Jedes Element (EXE, engine_room\runtime, settings.json, ...) wird
    ///     umbenannt zu "*.old-update" und das neue Element an seine Stelle verschoben.
    ///     Windows erlaubt das Umbenennen einer laufenden EXE.
    ///  3. Bei einem Fehler wird alles in umgekehrter Reihenfolge zurueckgerollt.
    ///  4. Die App startet sich neu; Reste werden beim naechsten Start entfernt.
    ///
    /// engine_room\logs und engine_room\settings.local.json bleiben unangetastet.
    /// </summary>
    public static class UpdateInstaller
    {
        public const string StagingDirName = ".update-staging";
        public const string OldSuffix = ".old-update";
        public const string ExeName = "BLPrintCompanion.exe";

        private static readonly HashSet<string> PreservedEngineRoomEntries =
            new(StringComparer.OrdinalIgnoreCase) { "logs", CompanionSettings.LocalFileName };

        /// <summary>Kann im App-Ordner geschrieben werden? (Nicht z.B. bei ISO oder Program Files.)</summary>
        public static bool CanUpdateInPlace(string appDir)
        {
            try
            {
                var probe = Path.Combine(appDir, ".update-probe-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, string.Empty);
                File.Delete(probe);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return false;
            }
        }

        /// <summary>
        /// Entpackt das Paket und spielt es ein - als Ganzes unter der Update-Sperre, damit nie zwei
        /// Prozesse gleichzeitig in <see cref="StagingDirName"/> entpacken oder Dateien austauschen.
        /// </summary>
        public static void Install(string zipPath, string appDir, bool appOnly = false, Action<string>? log = null)
        {
            using var updateLock = InstallationLock.TryEnterUpdate(appDir)
                ?? throw new UpdateException("Another BL Print Companion is installing an update in this folder right now.");
            var root = Extract(zipPath, appDir, appOnly);
            Apply(root, appDir, log);
        }

        /// <summary>Entpackt das Paket und gibt den Ordner zurueck, der BLPrintCompanion.exe enthaelt.</summary>
        /// <param name="appOnly">
        /// Programmpaket ohne Java-Laufzeit: engine_room\runtime darf fehlen und bleibt dann wie installiert
        /// (<see cref="Apply"/> ersetzt nur, was im Paket steht). Die installierte Laufzeit muss vorhanden sein.
        /// </param>
        public static string Extract(string zipPath, string appDir, bool appOnly = false)
        {
            var staging = Path.Combine(appDir, StagingDirName);
            if (Directory.Exists(staging)) DeleteEntry(staging);
            Directory.CreateDirectory(staging);

            // ExtractToDirectory verhindert Pfade ausserhalb des Zielordners ("Zip Slip")
            ZipFile.ExtractToDirectory(zipPath, staging);

            var root = File.Exists(Path.Combine(staging, ExeName))
                ? staging
                : Directory.GetDirectories(staging).FirstOrDefault(d => File.Exists(Path.Combine(d, ExeName)));

            if (root == null || !File.Exists(Path.Combine(root, ExeName)))
                throw new UpdateException("Update package is incomplete (BLPrintCompanion.exe missing).");

            var runtimeInPackage = Directory.Exists(Path.Combine(root, "engine_room", "runtime"));
            if (!appOnly && !runtimeInPackage)
                throw new UpdateException("Update package is incomplete (engine_room\\runtime missing).");
            if (appOnly && !runtimeInPackage && !Directory.Exists(Path.Combine(appDir, "engine_room", "runtime")))
                throw new UpdateException("The program package needs the installed Java runtime, which is missing.");
            return root;
        }

        /// <summary>Ersetzt die Dateien im App-Ordner. Rollt bei Fehlern vollstaendig zurueck.</summary>
        public static void Apply(string packageRoot, string appDir, Action<string>? log = null)
        {
            var units = new List<string>();
            foreach (var entry in Directory.EnumerateFileSystemEntries(packageRoot))
            {
                var name = Path.GetFileName(entry);
                if (name.Equals("engine_room", StringComparison.OrdinalIgnoreCase)) continue;
                units.Add(name);
            }
            var engineRoom = Path.Combine(packageRoot, "engine_room");
            if (Directory.Exists(engineRoom))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(engineRoom))
                {
                    var name = Path.GetFileName(entry);
                    if (!PreservedEngineRoomEntries.Contains(name))
                        units.Add(Path.Combine("engine_room", name));
                }
                Directory.CreateDirectory(Path.Combine(appDir, "engine_room"));
            }

            // EXE zuletzt, damit sie bei einem Fehler weiter oben gar nicht erst angefasst wird
            units = units.OrderBy(u => u.Equals(ExeName, StringComparison.OrdinalIgnoreCase)).ToList();

            var done = new Stack<(string Target, string Old, bool HadOld)>();
            try
            {
                foreach (var rel in units)
                {
                    var source = Path.Combine(packageRoot, rel);
                    var target = Path.Combine(appDir, rel);
                    var old = target + OldSuffix;

                    TestHookBeforeUnit?.Invoke(rel);
                    DeleteEntry(old); // Reste eines frueheren Updates
                    var hadOld = Exists(target);
                    if (hadOld) MoveEntry(target, old);
                    try
                    {
                        MoveEntry(source, target);
                    }
                    catch
                    {
                        if (hadOld) MoveEntry(old, target);
                        throw;
                    }
                    done.Push((target, old, hadOld));
                    log?.Invoke($"Updated: {rel}");
                }
            }
            catch (Exception ex)
            {
                log?.Invoke($"Update failed, rolling back: {ex.Message}");
                while (done.Count > 0)
                {
                    var (target, old, hadOld) = done.Pop();
                    try
                    {
                        DeleteEntry(target);
                        if (hadOld) MoveEntry(old, target);
                    }
                    catch (Exception rbEx) when (rbEx is IOException or UnauthorizedAccessException)
                    {
                        log?.Invoke($"Rollback of {target} failed: {rbEx.Message}");
                    }
                }
                throw new UpdateException("The update could not be applied. Please close all BL Print windows and try again. " + ex.Message, ex);
            }

            TryDelete(Path.Combine(appDir, StagingDirName));
        }

        /// <summary>
        /// Entfernt Reste eines Updates (*.old-update, Staging). Gesperrte Dateien bleiben bis zum naechsten Mal.
        /// Installiert ein anderer Prozess gerade ein Update, wird nichts angefasst (false): dessen
        /// Staging-Ordner und halb ausgetauschte Dateien sind keine Reste.
        /// </summary>
        public static bool CleanupLeftovers(string appDir)
        {
            if (!Directory.Exists(appDir)) return true;
            using var updateLock = InstallationLock.TryEnterUpdate(appDir);
            // Ohne Schreibrecht (ISO, Program Files) gibt es keine Sperre, aber auch kein laufendes Update
            if (updateLock == null && File.Exists(Path.Combine(appDir, InstallationLock.UpdateLockName))) return false;

            foreach (var dir in new[] { appDir, Path.Combine(appDir, "engine_room") })
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var old in Directory.EnumerateFileSystemEntries(dir, "*" + OldSuffix).ToList())
                {
                    var current = old.Substring(0, old.Length - OldSuffix.Length);
                    if (Exists(current))
                    {
                        TryDelete(old);
                    }
                    else
                    {
                        // Update wurde mittendrin abgebrochen (Absturz, Strom weg): alte Fassung zurueckholen,
                        // statt die einzige vorhandene Kopie zu loeschen
                        try { MoveEntry(old, current); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
            }
            TryDelete(Path.Combine(appDir, StagingDirName));
            return true;
        }

        /// <summary>Nur fuer Unit-Tests: simuliert Fehler waehrend des Einspielens.</summary>
        internal static Action<string>? TestHookBeforeUnit;

        private static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

        private static void MoveEntry(string from, string to)
        {
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
        }

        private static void DeleteEntry(string p)
        {
            if (Directory.Exists(p))
            {
                // Schreibgeschuetzte Dateien (z.B. aus einem JDK-Archiv) wuerden Directory.Delete scheitern lassen
                foreach (var f in Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories)) ClearReadOnly(f);
                Directory.Delete(p, recursive: true);
            }
            else if (File.Exists(p))
            {
                ClearReadOnly(p);
                File.Delete(p);
            }
        }

        private static void ClearReadOnly(string file)
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }

        private static void TryDelete(string p)
        {
            try { DeleteEntry(p); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
