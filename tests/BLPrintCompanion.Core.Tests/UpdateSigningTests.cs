using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BLPrintCompanion.Core.Updates;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    /// <summary>Signatur von release.json mit dem eigenen, in die App eingebetteten Update-Schluessel.</summary>
    public sealed class UpdateSigningTests
    {
        private static readonly (string Private, string Public) KeyA = UpdateSigning.GenerateKeyPair();
        private static readonly (string Private, string Public) KeyB = UpdateSigning.GenerateKeyPair();

        private static byte[] Manifest(string version = "2026.12.18.7")
            => Encoding.UTF8.GetBytes($@"{{""version"":""{version}"",""tag"":""v{version}"",""asset"":""BLPrintCompanion.zip"",""sha256"":""{new string('a', 64)}""}}");

        private static IReadOnlyList<byte[]> Keys(params string[] publicPems)
            => UpdateSigning.ParsePublicKeys(string.Join("\n", publicPems));

        // ---------------- Schluesseldatei ----------------

        [Fact]
        public void Embedded_key_file_is_readable()
        {
            // Wirft, wenn update-signing-keys.pem fehlt oder einen kaputten Eintrag enthaelt
            Assert.NotNull(UpdateSigning.EmbeddedKeys);
        }

        [Fact]
        public void Key_file_with_comments_only_contains_no_keys()
            => Assert.Empty(UpdateSigning.ParsePublicKeys("# nur Kommentare\n\n#   -----BEGIN PUBLIC KEY-----\n"));

        [Fact]
        public void Key_file_may_contain_several_keys()
        {
            var keys = UpdateSigning.ParsePublicKeys("# alt\n" + KeyA.Public + "\n# neu\r\n" + KeyB.Public.Replace("\n", "\r\n") + "\r\n");
            Assert.Equal(2, keys.Count);
        }

        [Fact]
        public void Key_file_rejects_anything_but_p256_public_keys()
        {
            using var rsa = RSA.Create(2048);
            Assert.Throws<FormatException>(() => UpdateSigning.ParsePublicKeys(rsa.ExportSubjectPublicKeyInfoPem()));

            using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            Assert.Throws<FormatException>(() => UpdateSigning.ParsePublicKeys(p384.ExportSubjectPublicKeyInfoPem()));

            Assert.Throws<FormatException>(() => UpdateSigning.ParsePublicKeys("-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----"));
            // Abgeschnittener Block: nicht stillschweigend als "kein Schluessel" werten
            Assert.Throws<FormatException>(() => UpdateSigning.ParsePublicKeys(KeyA.Public.Replace("-----END PUBLIC KEY-----", "")));
            // Ein privater Schluessel hat in dieser Datei nichts verloren
            Assert.Throws<FormatException>(() => UpdateSigning.ParsePublicKeys(KeyA.Private));
        }

        // ---------------- Signieren und Pruefen ----------------

        [Fact]
        public void Signature_matches_only_the_signed_bytes_and_a_trusted_key()
        {
            var data = Manifest();
            var sig = UpdateSigning.Sign(data, KeyA.Private);

            Assert.True(UpdateSigning.Verify(data, sig, Keys(KeyA.Public)));
            Assert.True(UpdateSigning.Verify(data, " " + sig + "\r\n", Keys(KeyA.Public)));
            Assert.False(UpdateSigning.Verify(Manifest("2099.1.1.1"), sig, Keys(KeyA.Public)));
            Assert.False(UpdateSigning.Verify(data, sig, Keys(KeyB.Public)));
            Assert.False(UpdateSigning.Verify(data, sig, Keys()));
            Assert.False(UpdateSigning.Verify(data, "not base64!!", Keys(KeyA.Public)));
            Assert.False(UpdateSigning.Verify(data, string.Empty, Keys(KeyA.Public)));
            Assert.False(UpdateSigning.Verify(data, Convert.ToBase64String(new byte[64]), Keys(KeyA.Public)));
        }

        [Fact]
        public void Any_of_several_trusted_keys_is_accepted_for_key_rotation()
        {
            var data = Manifest();
            var both = Keys(KeyA.Public, KeyB.Public);
            Assert.True(UpdateSigning.Verify(data, UpdateSigning.Sign(data, KeyA.Private), both));
            Assert.True(UpdateSigning.Verify(data, UpdateSigning.Sign(data, KeyB.Private), both));
        }

        [Fact]
        public void Private_key_is_accepted_as_pem_or_base64_and_yields_its_public_key()
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(KeyA.Private);
            var base64 = Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey());
            var data = Manifest();

            Assert.True(UpdateSigning.Verify(data, UpdateSigning.Sign(data, base64), Keys(KeyA.Public)));
            Assert.Equal(KeyA.Public, UpdateSigning.PublicKeyPem(KeyA.Private));
        }

        [Fact]
        public void Unusable_private_key_is_reported()
        {
            using var rsa = RSA.Create(2048);
            Assert.Throws<UpdateException>(() => UpdateSigning.Sign(Manifest(), rsa.ExportPkcs8PrivateKeyPem()));
            Assert.Throws<UpdateException>(() => UpdateSigning.Sign(Manifest(), "garbage"));
            Assert.Throws<UpdateException>(() => UpdateSigning.Sign(Manifest(), KeyA.Public));
        }

        // ---------------- Client ----------------

        private sealed class FakeHandler : HttpMessageHandler
        {
            public readonly Dictionary<string, byte[]> Files = new();
            public readonly List<string> Requested = new();
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var key = request.RequestUri!.AbsolutePath.Substring(request.RequestUri.AbsolutePath.LastIndexOf('/') + 1);
                Requested.Add(key);
                var resp = Files.TryGetValue(key, out var body)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
                resp.RequestMessage = request;
                return Task.FromResult(resp);
            }
        }

        private static (UpdateClient Client, FakeHandler Handler) NewClient(params string[] trustedPublicPems)
        {
            var h = new FakeHandler();
            return (new UpdateClient(new HttpClient(h), "owner/repo", Keys(trustedPublicPems)), h);
        }

        private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

        [Fact]
        public async Task Unsigned_installation_accepts_release_signed_with_embedded_key()
        {
            var (c, h) = NewClient(KeyA.Public);
            var m = Manifest();
            h.Files["release.json"] = m;
            h.Files["release.json.keysig"] = Ascii(UpdateSigning.Sign(m, KeyA.Private));

            var r = await c.CheckAsync(new Version(1, 0), trustedSigner: null);
            Assert.Equal(UpdateCheckStatus.Available, r.Status);
            Assert.DoesNotContain("release.json.sig", h.Requested);
        }

        [Fact]
        public async Task Release_without_key_signature_is_rejected_once_a_key_is_embedded()
        {
            var (c, h) = NewClient(KeyA.Public);
            h.Files["release.json"] = Manifest();

            var r = await c.CheckAsync(new Version(1, 0), trustedSigner: null);
            Assert.Equal(UpdateCheckStatus.Rejected, r.Status);
            Assert.Contains("release.json.keysig", r.Detail);
        }

        [Fact]
        public async Task Release_signed_with_foreign_key_or_altered_afterwards_is_rejected()
        {
            var (c, h) = NewClient(KeyA.Public);
            var m = Manifest();
            h.Files["release.json"] = m;
            h.Files["release.json.keysig"] = Ascii(UpdateSigning.Sign(m, KeyB.Private));
            Assert.Equal(UpdateCheckStatus.Rejected, (await c.CheckAsync(new Version(1, 0), null)).Status);

            // Gueltige Signatur eines aelteren Manifests, release.json danach ausgetauscht
            h.Files["release.json.keysig"] = Ascii(UpdateSigning.Sign(m, KeyA.Private));
            h.Files["release.json"] = Manifest("2099.1.1.1");
            Assert.Equal(UpdateCheckStatus.Rejected, (await c.CheckAsync(new Version(1, 0), null)).Status);
        }

        [Fact]
        public async Task Up_to_date_installation_does_not_need_a_signature()
        {
            var (c, h) = NewClient(KeyA.Public);
            h.Files["release.json"] = Manifest("2026.12.18.7");
            Assert.Equal(UpdateCheckStatus.UpToDate, (await c.CheckAsync(new Version(2026, 12, 18, 7), null)).Status);
        }

        [Fact]
        public async Task Without_embedded_key_the_key_signature_is_not_requested()
        {
            var (c, h) = NewClient();
            h.Files["release.json"] = Manifest();

            var r = await c.CheckAsync(new Version(1, 0), trustedSigner: null);
            Assert.Equal(UpdateCheckStatus.AvailableUnverified, r.Status);
            Assert.DoesNotContain("release.json.keysig", h.Requested);
        }

        [Fact]
        public async Task Signed_installation_needs_both_signatures()
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=Test Signer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

            var (c, h) = NewClient(KeyA.Public);
            var m = Manifest();
            h.Files["release.json"] = m;
            h.Files["release.json.keysig"] = Ascii(UpdateSigning.Sign(m, KeyA.Private));
            Assert.Equal(UpdateCheckStatus.Rejected, (await c.CheckAsync(new Version(1, 0), cert)).Status);

            h.Files["release.json.sig"] = Ascii(Convert.ToBase64String(rsa.SignData(m, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
            Assert.Equal(UpdateCheckStatus.Available, (await c.CheckAsync(new Version(1, 0), cert)).Status);

            h.Files.Remove("release.json.keysig");
            Assert.Equal(UpdateCheckStatus.Rejected, (await c.CheckAsync(new Version(1, 0), cert)).Status);
        }

        [Fact]
        public async Task Oversized_signature_file_is_refused()
        {
            var (c, h) = NewClient(KeyA.Public);
            h.Files["release.json"] = Manifest();
            h.Files["release.json.keysig"] = new byte[UpdateManifest.MaxSize + 1];
            await Assert.ThrowsAsync<UpdateException>(() => c.CheckAsync(new Version(1, 0), null));
        }
    }
}
