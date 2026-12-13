using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace BLPrintCompanion.Core
{
    /// <summary>Importiert Zertifikate per keytool (aus dem mitgelieferten JDK) in einen IcedTea-Web-Speicher.</summary>
    internal static class Keytool
    {
        /// <summary>
        /// Importiert ein Zertifikat als vertrauenswuerdigen Eintrag. Liefert null bei Erfolg (auch wenn der
        /// Alias schon existiert), sonst eine Fehlerbeschreibung.
        /// </summary>
        public static string? ImportCert(IcedTeaRuntime runtime, byte[] certificate, string alias, string keystoreFile,
            IDictionary<string, string?> hostEnvironment)
        {
            if (!File.Exists(runtime.KeytoolExe)) return $"keytool not found: {runtime.KeytoolExe}";

            Directory.CreateDirectory(Path.GetDirectoryName(keystoreFile)!);
            var certFile = Path.Combine(runtime.ItwConfigDir, $"import-{Guid.NewGuid():N}.cer");
            File.WriteAllBytes(certFile, certificate);
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = runtime.KeytoolExe,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var a in new[]
                         {
                             "-J-Duser.language=en", "-importcert", "-noprompt",
                             "-alias", alias,
                             "-file", certFile,
                             "-keystore", keystoreFile,
                             "-storetype", "JKS",
                             "-storepass", IcedTeaRuntime.TrustStorePassword,
                         })
                    psi.ArgumentList.Add(a);
                psi.Environment.Clear();
                foreach (var kv in runtime.BuildEnvironment(hostEnvironment)) psi.Environment[kv.Key] = kv.Value;

                using var p = Process.Start(psi);
                if (p == null) return "keytool could not be started.";
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(60_000))
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    return "keytool timed out.";
                }
                var output = stdout.Result + stderr.Result;
                // "already exists" = bereits hinterlegt (z.B. Liste geloescht) -> ok
                if (p.ExitCode != 0 && output.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) < 0)
                    return "keytool failed: " + output.Trim();
                return null;
            }
            finally
            {
                try { File.Delete(certFile); } catch (IOException) { }
            }
        }
    }
}
