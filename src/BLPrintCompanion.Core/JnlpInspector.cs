using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace BLPrintCompanion.Core
{
    public enum JnlpVerdict
    {
        /// <summary>Alle Server-Adressen der Datei stehen in der Freigabeliste.</summary>
        Trusted,
        FileNotFound,
        FileTooLarge,
        /// <summary>Keine Datei mit Endung .jnlp oder kein gueltiges JNLP-XML.</summary>
        NotJnlp,
        /// <summary>Kein (absoluter) codebase und relative Ressourcen - wuerde lokale Dateien laden.</summary>
        MissingCodebase,
        InvalidUrl,
        /// <summary>http:// (unverschluesselt) oder anderes Schema (file:, ftp:, ...).</summary>
        InsecureScheme,
        /// <summary>Server steht nicht in settings.json -> trustedHosts.</summary>
        UntrustedHost,
    }

    /// <param name="MainJar">Jar mit main="true" (sonst das erste Jar); fuer die Herausgeber-Pruefung.</param>
    /// <param name="InitialHeap">initial-heap-size aus &lt;j2se&gt;, nur wenn gueltig (z.B. "300M").</param>
    /// <param name="MaxHeap">max-heap-size aus &lt;j2se&gt;, nur wenn gueltig.</param>
    /// <param name="PackEnabled">&lt;property name="jnlp.packEnabled" value="true"/&gt;: IcedTea-Web laedt die Jars als .pack.gz.</param>
    /// <param name="Environment">&lt;property name="jnlp.environment"/&gt; (z.B. "Tailwind UAT"): Ordnername des eDoc-Protokolls.</param>
    public sealed record JnlpInfo(string Title, string Vendor, string Codebase, IReadOnlyList<Uri> Urls,
        Uri? MainJar = null, string? InitialHeap = null, string? MaxHeap = null, bool PackEnabled = false,
        string? Environment = null);

    /// <summary>
    /// Ergebnis der Pruefung. <see cref="Content"/> ist eine aus dem geprueften Dokument NEU
    /// geschriebene Fassung (UTF-8, ohne Kommentare, DTD und Verarbeitungsanweisungen).
    /// Gestartet wird spaeter genau diese Fassung: IcedTea-Web liest damit exakt das, was
    /// geprueft wurde, auch wenn sein eigener XML-Parser Sonderfaelle anders behandeln wuerde.
    /// Die Datei auf dem Datentraeger wird nach der Pruefung nicht mehr gelesen.
    /// </summary>
    public sealed record JnlpCheckResult(JnlpVerdict Verdict, string Detail, JnlpInfo? Info, byte[]? Content)
    {
        public bool IsTrusted => Verdict == JnlpVerdict.Trusted;
    }

    /// <summary>
    /// Prueft JNLP-Dateien, bevor sie an IcedTea-Web uebergeben werden.
    ///
    /// Regeln:
    ///  - Nur .jnlp, max. <see cref="MaxFileSize"/> Bytes, gueltiges XML mit Wurzel &lt;jnlp&gt;
    ///  - XML wird ohne DTD-Verarbeitung und ohne externe Aufloesung gelesen (kein XXE)
    ///  - JEDE Adresse, von der IcedTea etwas laedt (codebase, href, jar, nativelib,
    ///    extension, icon, ...) muss https:// sein und auf einem freigegebenen Host liegen
    ///  - Relative Adressen ohne absoluten codebase werden abgelehnt (wuerden lokal aufgeloest)
    /// </summary>
    public static class JnlpInspector
    {
        public const long MaxFileSize = 1024 * 1024; // JNLP-Dateien sind wenige KB gross

        // href-Attribute dieser Elemente sind nur Verweise/Metadaten und werden von
        // IcedTea-Web nicht geladen (j2se/java: JRE-Herstellerkennung, homepage: Link).
        private static readonly HashSet<string> IgnoredHrefElements =
            new(StringComparer.OrdinalIgnoreCase) { "j2se", "java", "homepage" };

        public static JnlpCheckResult InspectFile(string path, CompanionSettings settings)
        {
            string fullPath;
            try { fullPath = Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            { return Fail(JnlpVerdict.NotJnlp, "Invalid path."); }

            if (!fullPath.EndsWith(".jnlp", StringComparison.OrdinalIgnoreCase))
                return Fail(JnlpVerdict.NotJnlp, "File extension is not .jnlp.");

            var fi = new FileInfo(fullPath);
            if (!fi.Exists)
                return Fail(JnlpVerdict.FileNotFound, fullPath);
            if (fi.Length > MaxFileSize)
                return Fail(JnlpVerdict.FileTooLarge, $"{fi.Length} bytes (max. {MaxFileSize}).");

            byte[] content;
            try { content = File.ReadAllBytes(fullPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return Fail(JnlpVerdict.FileNotFound, ex.Message); }

            return Inspect(content, settings);
        }

        public static JnlpCheckResult Inspect(byte[] content, CompanionSettings settings)
        {
            if (content.LongLength > MaxFileSize)
                return Fail(JnlpVerdict.FileTooLarge, $"{content.LongLength} bytes (max. {MaxFileSize}).");

            XDocument doc;
            try
            {
                var xmlSettings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Ignore, // viele JNLPs haben ein DOCTYPE -> ignorieren, nie laden
                    XmlResolver = null,
                    MaxCharactersInDocument = MaxFileSize,
                    MaxCharactersFromEntities = 0,
                    IgnoreComments = true,
                    IgnoreProcessingInstructions = true,
                };
                using var ms = new MemoryStream(content, writable: false);
                using var reader = XmlReader.Create(ms, xmlSettings);
                doc = XDocument.Load(reader, LoadOptions.None);
            }
            catch (XmlException ex)
            {
                return Fail(JnlpVerdict.NotJnlp, "Invalid XML: " + ex.Message);
            }

            var root = doc.Root;
            if (root == null || !string.Equals(root.Name.LocalName, "jnlp", StringComparison.Ordinal))
                return Fail(JnlpVerdict.NotJnlp, "Root element is not <jnlp>.");

            // Nur eindeutige Strukturen zulassen: keine Namensraeume, keine doppelten Attribute.
            // Sonst koennten .NET und IcedTea-Web dasselbe Dokument unterschiedlich lesen.
            foreach (var el in root.DescendantsAndSelf())
            {
                if (el.Name.Namespace != XNamespace.None)
                    return Fail(JnlpVerdict.NotJnlp, $"XML namespaces are not supported (<{el.Name.LocalName}>).");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in el.Attributes())
                {
                    if (a.IsNamespaceDeclaration || a.Name.Namespace != XNamespace.None)
                        return Fail(JnlpVerdict.NotJnlp, $"XML namespaces are not supported (<{el.Name.LocalName}>).");
                    if (!seen.Add(a.Name.LocalName))
                        return Fail(JnlpVerdict.NotJnlp, $"Duplicate attribute '{a.Name.LocalName}' in <{el.Name.LocalName}>.");
                }
            }

            var info = root.Elements().FirstOrDefault(e => e.Name.LocalName == "information");
            var title = Text(info, "title");
            var vendor = Text(info, "vendor");

            // codebase
            Uri? codebase = null;
            var codebaseAttr = Attr(root, "codebase");
            if (codebaseAttr != null)
            {
                if (!HasExplicitScheme(codebaseAttr) || !Uri.TryCreate(codebaseAttr, UriKind.Absolute, out codebase))
                    return Fail(JnlpVerdict.MissingCodebase, $"codebase is not an absolute URL: {Redact(codebaseAttr)}", title, vendor, Redact(codebaseAttr));
                // codebase als Verzeichnis behandeln (wie IcedTea-Web)
                if (!codebase.AbsolutePath.EndsWith("/", StringComparison.Ordinal))
                    codebase = new Uri(codebase.GetLeftPart(UriPartial.Path) + "/" + codebase.Query);
            }

            // Alle zu ladenden Adressen einsammeln
            var raw = new List<(string Element, string Value)>();
            if (codebaseAttr != null) raw.Add(("jnlp@codebase", codebaseAttr));

            foreach (var el in root.DescendantsAndSelf())
            {
                var name = el.Name.LocalName;
                var href = Attr(el, "href");
                if (href != null && !IgnoredHrefElements.Contains(name))
                    raw.Add((name + "@href", href));

                var docBase = Attr(el, "documentbase");
                if (docBase != null)
                    raw.Add((name + "@documentbase", docBase));
            }

            if (raw.Count == 0)
                return Fail(JnlpVerdict.MissingCodebase, "No codebase and no resources.", title, vendor, "?");

            var urls = new List<Uri>();
            foreach (var (element, value) in raw)
            {
                // Backslashes sind in URLs ungueltig (Hinweis auf lokale Windows-Pfade)
                if (value.IndexOf('\\') >= 0)
                    return Fail(JnlpVerdict.InvalidUrl, $"{element}=\"{Redact(value)}\"", title, vendor, CodebaseText(codebase));

                Uri? resolved;
                if (HasExplicitScheme(value))
                {
                    if (!Uri.TryCreate(value, UriKind.Absolute, out resolved))
                        return Fail(JnlpVerdict.InvalidUrl, $"{element}=\"{Redact(value)}\"", title, vendor, CodebaseText(codebase));
                }
                else if (codebase == null)
                {
                    return Fail(JnlpVerdict.MissingCodebase,
                        $"Relative address without codebase ({element}=\"{Redact(value)}\").", title, vendor, "?");
                }
                else if (!Uri.TryCreate(codebase, value, out resolved))
                {
                    return Fail(JnlpVerdict.InvalidUrl, $"{element}=\"{Redact(value)}\"", title, vendor, CodebaseText(codebase));
                }

                var cb = codebase != null ? CodebaseText(codebase) : resolved.GetLeftPart(UriPartial.Authority);

                var schemeOk = resolved.Scheme == Uri.UriSchemeHttps
                               || (settings.AllowHttp && resolved.Scheme == Uri.UriSchemeHttp);
                if (!schemeOk)
                    return Fail(JnlpVerdict.InsecureScheme, $"{resolved.Scheme}:// ({element})", title, vendor, cb);

                if (!string.IsNullOrEmpty(resolved.UserInfo))
                    return Fail(JnlpVerdict.InvalidUrl, $"URL with user info is not allowed ({element}).", title, vendor, cb);

                if (!settings.IsTrustedHost(resolved.IdnHost))
                    return Fail(JnlpVerdict.UntrustedHost, resolved.IdnHost, title, vendor, cb);

                // Nur Standard-Port (443 bzw. 80): eine Freigabe gilt fuer den Webserver, nicht
                // fuer beliebige andere Dienste auf demselben Rechner
                if (!resolved.IsDefaultPort)
                    return Fail(JnlpVerdict.UntrustedHost, $"{resolved.IdnHost}:{resolved.Port}", title, vendor, cb);

                urls.Add(resolved);
            }

            var display = codebase != null ? CodebaseText(codebase) : urls[0].GetLeftPart(UriPartial.Authority);
            var (mainJar, initialHeap, maxHeap, packEnabled, environment) = ReadLaunchHints(root, codebase);
            return new JnlpCheckResult(JnlpVerdict.Trusted, string.Empty,
                new JnlpInfo(title, vendor, display, urls, mainJar, initialHeap, maxHeap, packEnabled, environment), Canonicalize(doc));
        }

        /// <summary>Schreibt das gepruefte Dokument als UTF-8 ohne Kommentare, DTD und PIs.</summary>
        private static byte[] Canonicalize(XDocument doc)
        {
            var clean = new XDocument(new XDeclaration("1.0", "UTF-8", null), new XElement(doc.Root!));
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false),
                Indent = true,
                NewLineChars = "\n",
                OmitXmlDeclaration = false,
            };
            using var ms = new MemoryStream();
            using (var writer = XmlWriter.Create(ms, settings)) clean.Save(writer);
            return ms.ToArray();
        }

        private static readonly Regex HeapRegex = new(@"^[1-9][0-9]{0,5}[kKmMgG]?$", RegexOptions.CultureInvariant);

        private static (Uri? MainJar, string? InitialHeap, string? MaxHeap, bool PackEnabled, string? Environment) ReadLaunchHints(XElement root, Uri? codebase)
        {
            var resources = root.Elements().Where(e => e.Name.LocalName == "resources" && Attr(e, "os") == null).ToList();
            var jars = resources.SelectMany(r => r.Elements()).Where(e => e.Name.LocalName == "jar").ToList();
            var main = jars.FirstOrDefault(j => string.Equals(Attr(j, "main"), "true", StringComparison.OrdinalIgnoreCase))
                       ?? jars.FirstOrDefault();
            Uri? mainJar = null;
            var href = main == null ? null : Attr(main, "href");
            if (href != null)
            {
                if (HasExplicitScheme(href)) Uri.TryCreate(href, UriKind.Absolute, out mainJar);
                else if (codebase != null) Uri.TryCreate(codebase, href, out mainJar);
            }

            var j2se = resources.SelectMany(r => r.Elements())
                .FirstOrDefault(e => e.Name.LocalName is "j2se" or "java");
            string? Heap(string name)
            {
                var v = j2se == null ? null : Attr(j2se, name);
                return v != null && HeapRegex.IsMatch(v) ? v : null;
            }
            string? Property(string name) => resources.SelectMany(r => r.Elements())
                .Where(e => e.Name.LocalName == "property" && Attr(e, "name") == name)
                .Select(e => Attr(e, "value")?.Trim())
                .FirstOrDefault();
            var packEnabled = string.Equals(Property("jnlp.packEnabled"), "true", StringComparison.OrdinalIgnoreCase);
            return (mainJar, Heap("initial-heap-size"), Heap("max-heap-size"), packEnabled, Property("jnlp.environment"));
        }

        private static string CodebaseText(Uri? codebase) => codebase == null ? "?" : Redact(codebase.ToString());

        /// <summary>
        /// Kuerzt Adressen fuer Meldungen und Logs: Query und Fragment koennen Sitzungsdaten
        /// enthalten und werden entfernt.
        /// </summary>
        public static string Redact(string value)
        {
            var v = value;
            var cut = v.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) v = v.Substring(0, cut) + "?…";
            if (v.Length > 120) v = v.Substring(0, 120) + "…";
            return v;
        }

        // "https:", "file:", "jar:" ... - mindestens 2 Zeichen, damit "C:" nicht als Schema zaehlt
        private static bool HasExplicitScheme(string value)
            => SchemeRegex.IsMatch(value);

        private static readonly Regex SchemeRegex =
            new(@"^[A-Za-z][A-Za-z0-9+.\-]+:", RegexOptions.CultureInvariant);

        private static JnlpCheckResult Fail(JnlpVerdict v, string detail,
            string title = "?", string vendor = "?", string codebase = "?")
            => new(v, detail, new JnlpInfo(title, vendor, codebase, Array.Empty<Uri>()), null);

        private static string? Attr(XElement el, string name)
        {
            // Gross-/Kleinschreibung egal: "HREF" wird genauso geprueft wie "href"
            var a = el.Attributes().FirstOrDefault(x => string.Equals(x.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
            var v = a?.Value.Trim();
            return string.IsNullOrEmpty(v) ? null : v;
        }

        private static string Text(XElement? parent, string name)
        {
            var v = parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
            return string.IsNullOrEmpty(v) ? "?" : v;
        }
    }
}
