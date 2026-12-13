using System.IO;
using System.Linq;
using System.Text;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class JnlpInspectorTests
    {
        private static readonly CompanionSettings Settings = new(new[] { "erp.example.com", "cdn.example.org" });

        private static JnlpCheckResult Check(string xml, CompanionSettings? s = null)
            => JnlpInspector.Inspect(Encoding.UTF8.GetBytes(xml), s ?? Settings);

        private const string Valid = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<!DOCTYPE jnlp PUBLIC ""-//Sun Microsystems, Inc//DTD JNLP Descriptor 6.0//EN"" ""http://java.sun.com/dtds/JNLP-6.0.dtd"">
<jnlp spec=""1.0+"" codebase=""https://erp.example.com/print/"" href=""bl.jnlp"">
  <information>
    <title>BL Print</title>
    <vendor>Example Shipping</vendor>
    <homepage href=""https://anywhere.invalid/""/>
    <icon href=""icon.png""/>
  </information>
  <security><all-permissions/></security>
  <resources>
    <j2se version=""1.8+"" href=""http://java.sun.com/products/autodl/j2se""/>
    <jar href=""lib/app.jar"" main=""true""/>
    <jar href=""https://cdn.example.org/lib/extra.jar""/>
  </resources>
  <application-desc main-class=""com.example.Main""><argument>4711</argument></application-desc>
</jnlp>";

        [Fact]
        public void Valid_file_is_trusted_and_metadata_is_read()
        {
            var r = Check(Valid);
            Assert.Equal(JnlpVerdict.Trusted, r.Verdict);
            Assert.True(r.IsTrusted);
            Assert.Equal("BL Print", r.Info!.Title);
            Assert.Equal("Example Shipping", r.Info.Vendor);
            Assert.Equal("https://erp.example.com/print/", r.Info.Codebase);
            Assert.Contains(r.Info.Urls, u => u.ToString() == "https://erp.example.com/print/lib/app.jar");
            Assert.Contains(r.Info.Urls, u => u.ToString() == "https://cdn.example.org/lib/extra.jar");
            Assert.NotNull(r.Content);
            Assert.Equal(new System.Uri("https://erp.example.com/print/lib/app.jar"), r.Info.MainJar);
            Assert.False(r.Info.PackEnabled);
        }

        [Theory]
        [InlineData("true", true)]
        [InlineData(" TRUE ", true)]
        [InlineData("false", false)]
        [InlineData("yes", false)]
        public void Pack200_property_is_read(string value, bool expected)
        {
            var xml = Valid.Replace("</resources>",
                $"<property name=\"jnlp.packEnabled\" value=\"{value}\"/></resources>");
            var r = Check(xml);
            Assert.True(r.IsTrusted);
            Assert.Equal(expected, r.Info!.PackEnabled);
        }

        [Fact]
        public void Environment_property_is_read()
        {
            var xml = Valid.Replace("</resources>",
                "<property name=\"jnlp.environment\" value=\" Tailwind UAT \"/></resources>");
            var r = Check(xml);
            Assert.Equal("Tailwind UAT", r.Info!.Environment);
            Assert.Null(Check(Valid).Info!.Environment);
        }

        [Fact]
        public void Homepage_and_j2se_links_are_not_checked()
        {
            // homepage zeigt auf fremden Host, j2se auf http -> trotzdem Trusted
            Assert.True(Check(Valid).IsTrusted);
        }

        [Fact]
        public void Untrusted_codebase_is_rejected()
        {
            var r = Check(Valid.Replace("https://erp.example.com/print/", "https://evil.invalid/print/"));
            Assert.Equal(JnlpVerdict.UntrustedHost, r.Verdict);
            Assert.Equal("evil.invalid", r.Detail);
            Assert.Null(r.Content);
        }

        [Fact]
        public void Jar_from_foreign_host_is_rejected_even_if_codebase_is_trusted()
        {
            var r = Check(Valid.Replace("https://cdn.example.org/lib/extra.jar", "https://evil.invalid/x.jar"));
            Assert.Equal(JnlpVerdict.UntrustedHost, r.Verdict);
        }

        [Theory]
        [InlineData("https://example.org.evil.invalid/x.jar")]
        [InlineData("https://evil-example.org/x.jar")]
        [InlineData("https://erp.example.com@evil.invalid/x.jar")]
        public void Lookalike_hosts_are_rejected(string url)
        {
            var r = Check(Valid.Replace("https://cdn.example.org/lib/extra.jar", url));
            Assert.False(r.IsTrusted);
        }

        [Fact]
        public void Signature_text_somewhere_in_file_does_not_make_it_trusted()
        {
            // Die alte Pruefung suchte nur nach Text wie "erp.example.com" irgendwo in der Datei
            var xml = Valid.Replace("https://erp.example.com/print/", "https://evil.invalid/")
                           .Replace("<title>BL Print</title>", "<title>erp.example.com</title>");
            Assert.False(Check(xml).IsTrusted);
        }

        [Fact]
        public void Http_is_rejected_by_default_and_allowed_when_configured()
        {
            var xml = Valid.Replace("https://erp.example.com/print/", "http://erp.example.com/print/");
            Assert.Equal(JnlpVerdict.InsecureScheme, Check(xml).Verdict);
            Assert.True(Check(xml, new CompanionSettings(new[] { "erp.example.com", "cdn.example.org" }, allowHttp: true)).IsTrusted);
        }

        [Theory]
        [InlineData("file:///C:/Users/Public/evil.jar")]
        [InlineData("ftp://erp.example.com/x.jar")]
        [InlineData("jar:https://erp.example.com/a.jar!/b.jar")]
        public void Non_https_schemes_are_rejected(string url)
        {
            var r = Check(Valid.Replace("lib/app.jar", url));
            Assert.Equal(JnlpVerdict.InsecureScheme, r.Verdict);
        }

        [Theory]
        [InlineData(@"C:\Users\Public\evil.jar")]
        [InlineData(@"\\server\share\evil.jar")]
        public void Windows_paths_are_rejected(string path)
        {
            var r = Check(Valid.Replace("lib/app.jar", path));
            Assert.False(r.IsTrusted);
        }

        [Fact]
        public void Protocol_relative_url_to_foreign_host_is_rejected()
        {
            var r = Check(Valid.Replace("lib/app.jar", "//evil.invalid/app.jar"));
            Assert.Equal(JnlpVerdict.UntrustedHost, r.Verdict);
        }

        [Fact]
        public void Missing_codebase_with_relative_jars_is_rejected()
        {
            var xml = Valid.Replace(@" codebase=""https://erp.example.com/print/""", "");
            Assert.Equal(JnlpVerdict.MissingCodebase, Check(xml).Verdict);
        }

        [Fact]
        public void Missing_codebase_with_only_absolute_trusted_urls_is_allowed()
        {
            var xml = @"<jnlp><information><title>t</title></information>
<resources><jar href=""https://erp.example.com/a.jar""/></resources></jnlp>";
            Assert.True(Check(xml).IsTrusted);
        }

        [Fact]
        public void Relative_codebase_is_rejected()
        {
            var xml = Valid.Replace("https://erp.example.com/print/", "/print/");
            Assert.Equal(JnlpVerdict.MissingCodebase, Check(xml).Verdict);
        }

        [Fact]
        public void Extension_and_nativelib_hrefs_are_checked()
        {
            Assert.False(Check(Valid.Replace("</resources>",
                @"<extension href=""https://evil.invalid/ext.jnlp""/></resources>")).IsTrusted);
            Assert.False(Check(Valid.Replace("</resources>",
                @"<nativelib href=""https://evil.invalid/native.jar""/></resources>")).IsTrusted);
        }

        [Fact]
        public void Applet_documentbase_is_checked()
        {
            var xml = Valid.Replace("<application-desc main-class=\"com.example.Main\"><argument>4711</argument></application-desc>",
                @"<applet-desc main-class=""A"" name=""a"" width=""1"" height=""1"" documentbase=""https://evil.invalid/""/>");
            Assert.Equal(JnlpVerdict.UntrustedHost, Check(xml).Verdict);
        }

        [Fact]
        public void Non_jnlp_xml_is_rejected()
        {
            Assert.Equal(JnlpVerdict.NotJnlp, Check("<html><body/></html>").Verdict);
            Assert.Equal(JnlpVerdict.NotJnlp, Check("this is not xml").Verdict);
        }

        [Fact]
        public void External_entities_are_never_resolved()
        {
            var xml = @"<?xml version=""1.0""?>
<!DOCTYPE jnlp [ <!ENTITY xxe SYSTEM ""file:///etc/passwd""> ]>
<jnlp codebase=""https://erp.example.com/""><information><title>&xxe;</title></information>
<resources><jar href=""a.jar""/></resources></jnlp>";
            var r = Check(xml);
            // Entweder abgelehnt oder Entity leer - niemals Dateiinhalt
            Assert.DoesNotContain("root:", r.Info?.Title ?? string.Empty);
        }

        [Fact]
        public void Oversized_content_is_rejected()
        {
            var big = new byte[JnlpInspector.MaxFileSize + 1];
            Assert.Equal(JnlpVerdict.FileTooLarge, JnlpInspector.Inspect(big, Settings).Verdict);
        }

        [Fact]
        public void InspectFile_handles_missing_file_and_wrong_extension()
        {
            var dir = Directory.CreateTempSubdirectory("blpc-test-").FullName;
            try
            {
                Assert.Equal(JnlpVerdict.FileNotFound,
                    JnlpInspector.InspectFile(Path.Combine(dir, "missing.jnlp"), Settings).Verdict);

                var txt = Path.Combine(dir, "x.txt");
                File.WriteAllText(txt, Valid);
                Assert.Equal(JnlpVerdict.NotJnlp, JnlpInspector.InspectFile(txt, Settings).Verdict);

                var ok = Path.Combine(dir, "ok.JNLP");
                File.WriteAllText(ok, Valid);
                Assert.True(JnlpInspector.InspectFile(ok, Settings).IsTrusted);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void All_checked_urls_are_https_on_trusted_hosts()
        {
            var r = Check(Valid);
            Assert.All(r.Info!.Urls, u =>
            {
                Assert.Equal("https", u.Scheme);
                Assert.True(Settings.IsTrustedHost(u.Host));
            });
            Assert.Equal(5, r.Info.Urls.Count); // codebase, jnlp@href, icon, 2x jar
        }

        [Fact]
        public void Realworld_structure_with_empty_port_in_codebase_is_trusted()
        {
            var path = Path.Combine(System.AppContext.BaseDirectory, "Fixtures", "realworld-structure.jnlp");
            var exact = new CompanionSettings(new[] { "erp.example.com", "erp-test.example.com" });

            var r = JnlpInspector.InspectFile(path, exact);
            Assert.True(r.IsTrusted, r.Detail);
            Assert.Equal("Example Print", r.Info!.Title);
            Assert.Equal("https://erp-test.example.com/app/lib/", r.Info.Codebase);
            Assert.Equal(29, r.Info.Urls.Count);
            Assert.All(r.Info.Urls, u => Assert.Equal("erp-test.example.com", u.Host));

            // Nur der Produktivserver freigegeben -> Testserver-Datei wird blockiert
            var prodOnly = new CompanionSettings(new[] { "erp.example.com" });
            var blocked = JnlpInspector.InspectFile(path, prodOnly);
            Assert.Equal(JnlpVerdict.UntrustedHost, blocked.Verdict);
            Assert.Equal("erp-test.example.com", blocked.Detail);

            // Keine Freigabe konfiguriert -> blockiert
            Assert.Equal(JnlpVerdict.UntrustedHost,
                JnlpInspector.InspectFile(path, new CompanionSettings(new string[0])).Verdict);
        }

        // ---------------- Eindeutigkeit: .NET und IcedTea-Web muessen dasselbe lesen ----------------

        [Fact]
        public void Launched_content_is_the_canonical_checked_document()
        {
            var xml = Valid.Replace("<information>", "<!-- Kommentar --><?pi x?><information>");
            var r = Check(xml);
            Assert.True(r.IsTrusted);
            var text = Encoding.UTF8.GetString(r.Content!);
            Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", text, System.StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("DOCTYPE", text);
            Assert.DoesNotContain("Kommentar", text);
            Assert.DoesNotContain("<?pi", text);
            Assert.Contains("https://erp.example.com/print/", text);
            // Der gestartete Inhalt besteht die Pruefung erneut (Idempotenz)
            Assert.True(JnlpInspector.Inspect(r.Content!, Settings).IsTrusted);
        }

        [Fact]
        public void Encoding_declaration_cannot_change_what_is_launched()
        {
            // Datei behauptet UTF-16, ist aber UTF-8: entweder abgelehnt oder sauber neu geschrieben
            var r = Check(Valid.Replace("encoding=\"UTF-8\"", "encoding=\"UTF-16\""));
            if (r.IsTrusted) Assert.Contains("utf-8", Encoding.UTF8.GetString(r.Content!).Substring(0, 40), System.StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData(@"<jar xmlns:a=""urn:x"" a:href=""https://evil.invalid/x.jar"" href=""lib/b.jar""/>")]
        [InlineData(@"<a:jar xmlns:a=""urn:x"" href=""https://evil.invalid/x.jar""/>")]
        [InlineData(@"<jar href=""lib/b.jar"" HREF=""https://evil.invalid/x.jar""/>")]
        public void Ambiguous_xml_is_rejected(string jar)
        {
            var r = Check(Valid.Replace("</resources>", jar + "</resources>"));
            Assert.Equal(JnlpVerdict.NotJnlp, r.Verdict);
            Assert.Null(r.Content);
        }

        [Fact]
        public void Uppercase_attribute_names_are_checked_too()
        {
            var r = Check(Valid.Replace("</resources>", @"<jar HREF=""https://evil.invalid/x.jar""/></resources>"));
            Assert.Equal(JnlpVerdict.UntrustedHost, r.Verdict);
        }

        [Theory]
        [InlineData("https://erp.example.com:8443/x.jar")]
        [InlineData("https://erp.example.com:22/x.jar")]
        public void Non_default_ports_are_rejected(string url)
        {
            var r = Check(Valid.Replace("lib/app.jar", url));
            Assert.Equal(JnlpVerdict.UntrustedHost, r.Verdict);
            Assert.EndsWith(":" + new System.Uri(url).Port, r.Detail);
        }

        [Fact]
        public void Explicit_default_port_is_accepted()
            => Assert.True(Check(Valid.Replace("lib/app.jar", "https://erp.example.com:443/x.jar")).IsTrusted);

        [Fact]
        public void Heap_sizes_are_read_and_validated()
        {
            var ok = Check(Valid.Replace(@"<j2se version=""1.8+""", @"<j2se version=""1.8+"" initial-heap-size=""64m"" max-heap-size=""512m"""));
            Assert.Equal("64m", ok.Info!.InitialHeap);
            Assert.Equal("512m", ok.Info.MaxHeap);

            var bad = Check(Valid.Replace(@"<j2se version=""1.8+""", @"<j2se version=""1.8+"" max-heap-size=""512m -javaagent:x.jar"""));
            Assert.True(bad.IsTrusted);
            Assert.Null(bad.Info!.MaxHeap);
        }

        [Fact]
        public void Session_data_is_removed_from_details()
        {
            var r = Check(Valid.Replace("https://erp.example.com/print/", "https://evil.invalid/print/?jnlp.token=SECRET"));
            Assert.False(r.IsTrusted);
            Assert.DoesNotContain("SECRET", r.Detail + r.Info!.Codebase);
            Assert.Equal("https://a.example/x?…", JnlpInspector.Redact("https://a.example/x?token=1#f"));
        }
    }
}
