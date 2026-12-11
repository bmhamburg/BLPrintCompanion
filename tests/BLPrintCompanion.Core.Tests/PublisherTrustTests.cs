using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class PublisherTrustTests
    {
        private static readonly CompanionSettings Settings = new(new[] { "erp.example.com" });

        /// <summary>Erzeugt ein Jar mit Signaturblock wie von jarsigner (Wegwerf-Schluessel, keine echten Daten).</summary>
        internal static byte[] SignedJar(out X509Certificate2 cert, string cn = "Example Publisher")
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest($"CN={cn}, O=Example", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            var sf = System.Text.Encoding.ASCII.GetBytes("Signature-Version: 1.0\r\n\r\n");
            var cms = new SignedCms(new ContentInfo(sf), detached: true);
            cms.ComputeSignature(new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, cert));

            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                Write(zip, "META-INF/MANIFEST.MF", "Manifest-Version: 1.0\r\n\r\n"u8.ToArray());
                Write(zip, "META-INF/EXAMPLE.SF", sf);
                Write(zip, "META-INF/EXAMPLE.RSA", cms.Encode());
                Write(zip, "com/example/Main.class", new byte[] { 0xCA, 0xFE, 0xBA, 0xBE });
            }
            return ms.ToArray();
        }

        private static byte[] UnsignedJar()
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                Write(zip, "com/example/Main.class", new byte[] { 0xCA, 0xFE, 0xBA, 0xBE });
            return ms.ToArray();
        }

        private static void Write(ZipArchive zip, string name, byte[] data)
        {
            using var s = zip.CreateEntry(name).Open();
            s.Write(data, 0, data.Length);
        }

        [Fact]
        public void Signer_certificate_is_read_from_jar()
        {
            var jar = SignedJar(out var cert);
            var p = PublisherTrust.ReadSigner(new MemoryStream(jar))!;
            Assert.Equal("Example Publisher", p.Name);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant(), p.Sha256);
            Assert.Equal(cert.RawData, p.Certificate);
        }

        [Fact]
        public void Unsigned_jar_has_no_publisher_and_garbage_is_rejected()
        {
            Assert.Null(PublisherTrust.ReadSigner(new MemoryStream(UnsignedJar())));
            Assert.Throws<PublisherTrustException>(() => PublisherTrust.ReadSigner(new MemoryStream(new byte[] { 1, 2, 3 })));
        }

        private sealed class Handler : HttpMessageHandler
        {
            public HttpStatusCode Status = HttpStatusCode.OK;
            public byte[] Body = Array.Empty<byte>();
            public int Calls;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            {
                Calls++;
                var resp = new HttpResponseMessage(Status) { Content = new ByteArrayContent(Body), RequestMessage = r };
                if ((int)Status is >= 300 and < 400) resp.Headers.Location = new Uri("https://evil.invalid/x.jar");
                return Task.FromResult(resp);
            }
        }

        [Fact]
        public async Task Fetch_reads_publisher_from_trusted_server()
        {
            var h = new Handler { Body = SignedJar(out _) };
            var p = await PublisherTrust.FetchAsync(new HttpClient(h), new Uri("https://erp.example.com/app/main.jar"), Settings);
            Assert.Equal("Example Publisher", p!.Name);
        }

        [Theory]
        [InlineData("https://evil.invalid/main.jar")]
        [InlineData("https://erp.example.com:8443/main.jar")]
        [InlineData("http://erp.example.com/main.jar")]
        [InlineData("https://user@erp.example.com/main.jar")]
        public async Task Fetch_refuses_anything_outside_the_allowlist_without_a_request(string url)
        {
            var h = new Handler { Body = SignedJar(out _) };
            await Assert.ThrowsAsync<PublisherTrustException>(() =>
                PublisherTrust.FetchAsync(new HttpClient(h), new Uri(url), Settings));
            Assert.Equal(0, h.Calls);
        }

        [Theory]
        [InlineData(HttpStatusCode.Found)]
        [InlineData(HttpStatusCode.MovedPermanently)]
        [InlineData(HttpStatusCode.NotFound)]
        public async Task Fetch_refuses_redirects_and_errors(HttpStatusCode status)
        {
            var h = new Handler { Status = status, Body = SignedJar(out _) };
            await Assert.ThrowsAsync<PublisherTrustException>(() =>
                PublisherTrust.FetchAsync(new HttpClient(h), new Uri("https://erp.example.com/main.jar"), Settings));
        }

        [Fact]
        public void Handler_does_not_follow_redirects()
        {
            using var handler = (HttpClientHandler)PublisherTrust.CreateHandler();
            Assert.False(handler.AllowAutoRedirect);
        }

        [Fact]
        public void Unknown_publisher_is_not_trusted()
        {
            var dir = Directory.CreateTempSubdirectory("blpc-pt-").FullName;
            try
            {
                var rt = new IcedTeaRuntime(Path.Combine(dir, "rt"), Path.Combine(dir, "data"));
                var p = PublisherTrust.ReadSigner(new MemoryStream(SignedJar(out _)))!;
                Assert.False(PublisherTrust.IsTrusted(rt, p));
                // keytool fehlt -> klare Fehlermeldung statt stiller Sandbox
                Assert.Throws<PublisherTrustException>(() =>
                    PublisherTrust.Trust(rt, p, new System.Collections.Generic.Dictionary<string, string?>()));
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
