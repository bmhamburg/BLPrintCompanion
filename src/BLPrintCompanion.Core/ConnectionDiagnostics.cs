using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace BLPrintCompanion.Core
{
    public enum CheckState { Ok, Warning, Failed, Skipped }

    public enum CheckKind { Java, IcedTea, Connection, Certificate, Publisher }

    /// <summary>
    /// Ergebnis einer Pruefung. <see cref="MessageKey"/> ist ein Schluessel aus <see cref="UiText"/>
    /// (mit <see cref="Args"/> als Platzhalter), damit die Oberflaeche in jeder Sprache anzeigen kann.
    /// </summary>
    public sealed record DiagnosticResult(CheckKind Kind, string Subject, CheckState State, string MessageKey, params string[] Args)
    {
        public string Format(string language) => UiText.Format(language, MessageKey, Args.Cast<object>().ToArray());
    }

    /// <summary>
    /// "Verbindung testen" in den Einstellungen: prueft die Java-Komponenten und fuer jeden freigegebenen
    /// Server Namensaufloesung, HTTPS-Erreichbarkeit und das TLS-Zertifikat (Pruefung durch Windows).
    /// Nur lesend: ein HEAD-Aufruf auf die Startseite des Servers, keine Anmeldung, keine Daten.
    /// </summary>
    public static class ConnectionDiagnostics
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

        /// <summary>Zertifikate, die in weniger als so vielen Tagen ablaufen, ergeben eine Warnung.</summary>
        public const int ExpiryWarningDays = 30;

        /// <summary>Konkrete Servernamen der Freigabeliste. Platzhalter wie *.example.com lassen sich nicht testen.</summary>
        public static (IReadOnlyList<string> Testable, IReadOnlyList<string> Wildcards) SplitHosts(IEnumerable<string> trustedHosts)
        {
            var testable = new List<string>();
            var wildcards = new List<string>();
            foreach (var h in trustedHosts.Where(h => !string.IsNullOrWhiteSpace(h)).Distinct(StringComparer.OrdinalIgnoreCase))
                (h.Contains('*') ? wildcards : testable).Add(h);
            return (testable, wildcards);
        }

        /// <summary>Java (Temurin) und IcedTea-Web: vorhanden und welche Version.</summary>
        public static IReadOnlyList<DiagnosticResult> CheckRuntime(IcedTeaRuntime runtime)
        {
            var results = new List<DiagnosticResult>();
            var missing = runtime.FindMissingFile();
            var java = RuntimeVersions.ReadInstalledJreVersion(runtime.JreDir);
            var icedTea = RuntimeVersions.ReadInstalledIcedTeaVersion(runtime.IcedTeaDir);

            results.Add(java != null && System.IO.File.Exists(runtime.JavaExe)
                ? new DiagnosticResult(CheckKind.Java, "Temurin", CheckState.Ok, "DiagVersionOk", java)
                : new DiagnosticResult(CheckKind.Java, "Temurin", CheckState.Failed, "DiagComponentMissing", missing ?? runtime.JavaExe));
            results.Add(icedTea != null
                ? new DiagnosticResult(CheckKind.IcedTea, "IcedTea-Web", CheckState.Ok, "DiagVersionOk", icedTea)
                : new DiagnosticResult(CheckKind.IcedTea, "IcedTea-Web", CheckState.Failed, "DiagComponentMissing", missing ?? runtime.JavawsJar));
            return results;
        }

        /// <summary>Bewertet das von Windows gepruefte Serverzertifikat (ohne Netzwerk, testbar).</summary>
        public static DiagnosticResult EvaluateCertificate(string host, SslPolicyErrors errors, DateTime? notAfter, string? rootName, DateTime now)
        {
            var root = string.IsNullOrWhiteSpace(rootName) ? "?" : rootName!;
            var until = notAfter?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "?";

            if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
                return new(CheckKind.Certificate, host, CheckState.Failed, "DiagCertMissing");
            // Windows meldet ein abgelaufenes Zertifikat als Kettenfehler: die genauere Ursache zuerst
            if (notAfter is { } end && end <= now)
                return new(CheckKind.Certificate, host, CheckState.Failed, "DiagCertExpired", until);
            if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
                return new(CheckKind.Certificate, host, CheckState.Failed, "DiagCertNameMismatch", root);
            if (errors != SslPolicyErrors.None)
                return new(CheckKind.Certificate, host, CheckState.Failed, "DiagCertUntrusted", root);
            // Firmen-Web-Filter (z.B. Zscaler) stellen bewusst kurzlebige Zertifikate aus: kein Ablauf-Hinweis
            if (SecurityProxies.Identify(rootName) is { } proxy)
                return new(CheckKind.Certificate, host, CheckState.Ok, "DiagCertInspected", root, proxy);
            if (notAfter is { } soon && soon - now < TimeSpan.FromDays(ExpiryWarningDays))
                return new(CheckKind.Certificate, host, CheckState.Warning, "DiagCertExpiring", root, until);
            return new(CheckKind.Certificate, host, CheckState.Ok, "DiagCertOk", root, until);
        }

        /// <summary>Gemeinsamer Name (CN) eines Zertifikats, sonst der volle Name.</summary>
        public static string DisplayName(X509Certificate2 cert)
        {
            var cn = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
            return string.IsNullOrWhiteSpace(cn) ? cert.Subject : cn;
        }

        /// <summary>Prueft einen Server: Proxy bzw. Namensaufloesung, HTTPS-Erreichbarkeit, Zertifikat.</summary>
        public static async Task<IReadOnlyList<DiagnosticResult>> CheckHostAsync(string host, TimeSpan timeout, CancellationToken ct = default)
        {
            var results = new List<DiagnosticResult>();
            var uri = new UriBuilder(Uri.UriSchemeHttps, host).Uri;

            // Proxy wie bei Windows/HttpClient: bei Proxy loest der Proxy den Namen auf, nicht dieser PC
            string? proxy = null;
            try
            {
                var p = HttpClient.DefaultProxy.GetProxy(uri);
                if (p != null && p != uri) proxy = p.GetLeftPart(UriPartial.Authority);
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { }

            string? address = null;
            if (proxy == null)
            {
                try
                {
                    using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    dnsCts.CancelAfter(timeout);
                    var addresses = await Dns.GetHostAddressesAsync(host, dnsCts.Token).ConfigureAwait(false);
                    address = addresses.FirstOrDefault()?.ToString();
                    if (address == null)
                    {
                        results.Add(new(CheckKind.Connection, host, CheckState.Failed, "DiagDnsFailed", "no address"));
                        return results;
                    }
                }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException)
                {
                    results.Add(new(CheckKind.Connection, host, CheckState.Failed, "DiagDnsFailed",
                        ex is OperationCanceledException ? "timeout" : ex.Message));
                    return results;
                }
            }

            SslPolicyErrors? tlsErrors = null;
            DateTime? notAfter = null;
            string? rootName = null;
            using var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                CheckCertificateRevocationList = false, // wie beim Start: Sperrlisten sind in Firmennetzen oft blockiert
                ServerCertificateCustomValidationCallback = (_, cert, chain, errors) =>
                {
                    tlsErrors = errors;
                    notAfter = cert?.NotAfter;
                    if (chain is { ChainElements.Count: > 0 })
                        rootName = DisplayName(chain.ChainElements[chain.ChainElements.Count - 1].Certificate);
                    return errors == SslPolicyErrors.None;
                },
            };
            using var http = new HttpClient(handler) { Timeout = timeout };

            var watch = Stopwatch.StartNew();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, uri);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                watch.Stop();
                var status = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
                var ms = watch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture);
                // Jede HTTP-Antwort (auch 403/404/500) heisst: Server erreichbar, TLS in Ordnung
                results.Add(proxy != null
                    ? new(CheckKind.Connection, host, CheckState.Ok, "DiagReachableProxy", status, ms, proxy)
                    : new(CheckKind.Connection, host, CheckState.Ok, "DiagReachableDirect", status, ms, address!));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (tlsErrors is { } e && e != SslPolicyErrors.None)
                {
                    // Verbindung stand, aber Windows lehnt das Zertifikat ab -> Ergebnis beim Zertifikat
                    results.Add(new(CheckKind.Connection, host, CheckState.Ok, "DiagConnectedTls", proxy ?? address!));
                }
                else if (ex is TaskCanceledException && !ct.IsCancellationRequested)
                {
                    results.Add(new(CheckKind.Connection, host, CheckState.Failed, "DiagTimeout",
                        ((int)timeout.TotalSeconds).ToString(CultureInfo.InvariantCulture)));
                }
                else
                {
                    ct.ThrowIfCancellationRequested();
                    results.Add(new(CheckKind.Connection, host, CheckState.Failed, "DiagConnectFailed", Innermost(ex)));
                }
            }

            if (tlsErrors is { } errors)
                results.Add(EvaluateCertificate(host, errors, notAfter?.ToUniversalTime(), rootName, DateTime.UtcNow));
            return results;
        }

        /// <summary>
        /// Laedt das Haupt-Jar der gerade geoeffneten BL-Datei (wie beim Start) und liest den Herausgeber.
        /// Aendert nichts an den Vertrauensspeichern.
        /// </summary>
        public static async Task<DiagnosticResult> CheckPublisherAsync(HttpClient http, Uri mainJar, CompanionSettings settings,
            CancellationToken ct = default, Pack200Unpacker? unpack = null)
        {
            var subject = mainJar.IdnHost;
            try
            {
                var publisher = await PublisherTrust.FetchAsync(http, mainJar, settings, unpack, log: null, ct).ConfigureAwait(false);
                return publisher == null
                    ? new(CheckKind.Publisher, subject, CheckState.Warning, "DiagPublisherUnsigned")
                    : new(CheckKind.Publisher, subject, CheckState.Ok, "DiagPublisherOk", publisher.Name);
            }
            catch (PublisherTrustException ex) when (ex.BlockedBy is { } proxy)
            {
                return new(CheckKind.Publisher, subject, CheckState.Failed, "DiagPublisherBlocked", proxy);
            }
            catch (Exception ex) when (ex is PublisherTrustException or HttpRequestException or TaskCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                return new(CheckKind.Publisher, subject, CheckState.Failed, "DiagPublisherFailed", Innermost(ex));
            }
        }

        private static string Innermost(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return LaunchErrorTranslator.RedactUrls(ex.Message);
        }
    }
}
