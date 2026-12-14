using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BLPrintCompanion.Core.Updates
{
    public enum UpdateCheckStatus
    {
        /// <summary>Installierte Version ist aktuell (oder neuer).</summary>
        UpToDate,
        /// <summary>Neuere, gepruefte Version verfuegbar (kann direkt installiert werden).</summary>
        Available,
        /// <summary>
        /// Neuere Version verfuegbar, laufende EXE ist unsigniert: keine Signaturpruefung moeglich.
        /// Wird trotzdem direkt installiert, geprueft ueber HTTPS und den SHA-256 aus release.json.
        /// </summary>
        AvailableUnverified,
        /// <summary>Neuere Version gefunden, aber Signatur fehlt oder ist ungueltig -> wird NICHT angeboten.</summary>
        Rejected,
    }

    public sealed record UpdateCheckResult(UpdateCheckStatus Status, UpdateManifest? Manifest, string Detail);

    /// <summary>
    /// Fragt Updates aus GitHub-Releases ab und laedt sie herunter.
    ///
    /// Verwendet die Download-URLs ("releases/latest/download/...") statt der GitHub-API:
    /// keine Rate-Limits, auch wenn viele Benutzer hinter derselben Firmen-IP sitzen.
    ///
    /// Vertrauenskette:
    ///  1. release.json ist mit dem eigenen Update-Schluessel signiert (release.json.keysig); der
    ///     oeffentliche Schluessel ist in die App eingebettet (<see cref="UpdateSigning"/>).
    ///     Braucht kein Code-Signing-Zertifikat und gilt damit auch fuer unsignierte Installationen.
    ///  2. Ist die laufende EXE signiert, muss release.json ZUSAETZLICH mit dem Code-Signing-Schluessel
    ///     signiert sein (release.json.sig), geprueft gegen das Zertifikat der laufenden EXE.
    ///  3. release.json enthaelt den SHA-256 des ZIP-Pakets -> deckt alle Dateien ab.
    /// Ist kein Schluessel eingebettet UND die laufende EXE unsigniert, schuetzen nur HTTPS + Hash
    /// (dieselbe Vertrauensbasis wie beim ersten Download der unsignierten App).
    /// </summary>
    public sealed class UpdateClient
    {
        public const long MaxPackageSize = 600L * 1024 * 1024;

        private readonly HttpClient _http;
        public string Repository { get; }

        private readonly IReadOnlyList<byte[]> _trustedKeys;

        /// <param name="trustedKeys">
        /// Oeffentliche Schluessel, mit denen release.json signiert sein muss.
        /// null = die in die App eingebetteten (<see cref="UpdateSigning.EmbeddedKeys"/>).
        /// </param>
        public UpdateClient(HttpClient http, string repository, IReadOnlyList<byte[]>? trustedKeys = null)
        {
            _http = http;
            Repository = repository;
            _trustedKeys = trustedKeys ?? UpdateSigning.EmbeddedKeys;
        }

        public Uri ManifestUrl => new($"https://github.com/{Repository}/releases/latest/download/{UpdateManifest.FileName}");
        public Uri SignatureUrl => new($"https://github.com/{Repository}/releases/latest/download/{UpdateManifest.SignatureFileName}");
        public Uri KeySignatureUrl => new($"https://github.com/{Repository}/releases/latest/download/{UpdateSigning.SignatureFileName}");
        public Uri ReleasesPage => new($"https://github.com/{Repository}/releases/latest");

        public Uri PackageUrl(UpdateManifest m) => PackageUrl(m, m.FullPackage);

        public Uri PackageUrl(UpdateManifest m, UpdatePackage package) =>
            new($"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(m.Tag)}/{Uri.EscapeDataString(package.Asset)}");

        /// <param name="current">Version der laufenden App.</param>
        /// <param name="trustedSigner">Signaturzertifikat der laufenden EXE, oder null wenn unsigniert.</param>
        public async Task<UpdateCheckResult> CheckAsync(Version current, X509Certificate2? trustedSigner, CancellationToken ct = default)
        {
            var manifestBytes = await GetSmallAsync(ManifestUrl, ct).ConfigureAwait(false)
                ?? throw new UpdateException("No release published yet.");
            var manifest = UpdateManifest.Parse(manifestBytes);

            if (manifest.Version <= current)
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, manifest, string.Empty);

            // Eigener Update-Schluessel: gilt fuer jede Installation, ob signiert oder nicht
            var keyVerified = false;
            if (_trustedKeys.Count > 0)
            {
                var keySigBytes = await GetSmallAsync(KeySignatureUrl, ct).ConfigureAwait(false);
                if (keySigBytes == null)
                    return new UpdateCheckResult(UpdateCheckStatus.Rejected, manifest, UpdateSigning.SignatureFileName + " missing");
                if (!UpdateSigning.Verify(manifestBytes, Encoding.ASCII.GetString(keySigBytes), _trustedKeys))
                    return new UpdateCheckResult(UpdateCheckStatus.Rejected, manifest, "invalid update key signature");
                keyVerified = true;
            }

            if (trustedSigner != null)
            {
                var sigBytes = await GetSmallAsync(SignatureUrl, ct).ConfigureAwait(false);
                if (sigBytes == null)
                    return new UpdateCheckResult(UpdateCheckStatus.Rejected, manifest, "release.json.sig missing");
                if (!UpdateManifest.VerifySignature(manifestBytes, Encoding.ASCII.GetString(sigBytes), trustedSigner))
                    return new UpdateCheckResult(UpdateCheckStatus.Rejected, manifest, "invalid signature");
            }

            // Weder Update-Schluessel noch eigene Signatur: Es gibt nichts, wogegen geprueft werden kann.
            // Integritaet dann nur ueber HTTPS und den SHA-256 aus release.json (prueft DownloadAsync).
            if (!keyVerified && trustedSigner == null)
                return new UpdateCheckResult(UpdateCheckStatus.AvailableUnverified, manifest, "no update key embedded, unsigned installation: verified by HTTPS and SHA-256 only");
            return new UpdateCheckResult(UpdateCheckStatus.Available, manifest,
                keyVerified && trustedSigner != null ? "update key and code signing signature verified"
                : keyVerified ? "update key signature verified" : "signature verified");
        }

        /// <summary>Laedt das volle Paket herunter und prueft den SHA-256 aus dem Manifest.</summary>
        public Task<string> DownloadAsync(UpdateManifest manifest, string targetDir,
            IProgress<double>? progress = null, CancellationToken ct = default)
            => DownloadAsync(manifest, manifest.FullPackage, targetDir, progress, ct);

        /// <summary>
        /// Prueft ein bereits geladenes Paket erneut gegen den SHA-256 aus dem Manifest - vor dem
        /// Einspielen, falls es zwischen Download und Installation (z.B. beim Schliessen) liegt.
        /// </summary>
        public static bool IsIntact(string path, UpdatePackage package)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length > MaxPackageSize) return false;
                var actual = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
                return actual == package.Sha256;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>Laedt ein Paket des Releases herunter und prueft dessen SHA-256 aus dem Manifest.</summary>
        public async Task<string> DownloadAsync(UpdateManifest manifest, UpdatePackage package, string targetDir,
            IProgress<double>? progress = null, CancellationToken ct = default)
        {
            Directory.CreateDirectory(targetDir);
            var target = Path.Combine(targetDir, package.Asset);
            var tmp = target + ".part";
            try
            {
            using (var resp = await _http.GetAsync(PackageUrl(manifest, package), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                EnsureHttps(resp);
                var total = resp.Content.Headers.ContentLength;
                if (total > MaxPackageSize) throw new UpdateException("Update package is too large.");

                using var sha = SHA256.Create();
                await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[81920];
                    long read = 0;
                    int n;
                    while ((n = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                    {
                        read += n;
                        if (read > MaxPackageSize) throw new UpdateException("Update package is too large.");
                        sha.TransformBlock(buffer, 0, n, null, 0);
                        await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                        if (total > 0) progress?.Report((double)read / total.Value);
                    }
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                var actual = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
                if (actual != package.Sha256)
                {
                    File.Delete(tmp);
                    throw new UpdateException($"SHA-256 mismatch (expected {package.Sha256}, got {actual}).");
                }
            }

            File.Move(tmp, target, overwrite: true);
            return target;
            }
            catch
            {
                // Abbruch, Netzwerkfehler oder falscher Hash: keine halben Dateien liegen lassen
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        private async Task<byte[]?> GetSmallAsync(Uri url, CancellationToken ct)
        {
            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound) return null;
            resp.EnsureSuccessStatusCode();
            EnsureHttps(resp);
            if (resp.Content.Headers.ContentLength > UpdateManifest.MaxSize)
                throw new UpdateException($"{url} is too large.");

            await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[8192];
            int n;
            while ((n = await s.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                ms.Write(buffer, 0, n);
                if (ms.Length > UpdateManifest.MaxSize) throw new UpdateException($"{url} is too large.");
            }
            return ms.ToArray();
        }

        private static void EnsureHttps(HttpResponseMessage resp)
        {
            // HttpClient folgt keinen https->http-Weiterleitungen; zur Sicherheit trotzdem pruefen
            if (resp.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                throw new UpdateException("Update download was redirected to a non-HTTPS address.");
        }
    }
}
