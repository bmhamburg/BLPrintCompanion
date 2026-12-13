using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class ServerCaTrustTests
    {
        /// <summary>Wegwerf-Wurzel und davon ausgestelltes Serverzertifikat (keine echten Daten).</summary>
        private static (X509Certificate2 Root, X509Certificate2 Leaf) CreateRootAndLeaf()
        {
            using var rootKey = RSA.Create(2048);
            var rootReq = new CertificateRequest("CN=Example Root CA, O=Example", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            var root = rootReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));

            using var leafKey = RSA.Create(2048);
            var leafReq = new CertificateRequest("CN=erp.example.com", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var leaf = leafReq.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), new byte[] { 1, 2, 3, 4 });
            return (root, leaf);
        }

        private static X509Chain BuildChain(X509Certificate2 root, X509Certificate2 leaf)
        {
            var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(root);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            Assert.True(chain.Build(leaf));
            return chain;
        }

        private static HttpRequestMessage Request(string url) => new(HttpMethod.Get, url);

        [Fact]
        public void Valid_connection_remembers_the_root_of_the_chain()
        {
            var (root, leaf) = CreateRootAndLeaf();
            using var chain = BuildChain(root, leaf);
            var cas = new ServerCaTrust();

            Assert.True(cas.Validate(Request("https://erp.example.com/app/lib/Client.jar"), leaf, chain, SslPolicyErrors.None));
            Assert.Equal(root.RawData, cas.RootFor("erp.example.com"));
            Assert.Equal(root.RawData, cas.RootFor("ERP.example.com"));
            Assert.Null(cas.RootFor("other.example.com"));
        }

        [Theory]
        [InlineData(SslPolicyErrors.RemoteCertificateChainErrors)]
        [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch)]
        [InlineData(SslPolicyErrors.RemoteCertificateNotAvailable)]
        public void Invalid_connection_is_rejected_and_nothing_is_remembered(SslPolicyErrors errors)
        {
            var (root, leaf) = CreateRootAndLeaf();
            using var chain = BuildChain(root, leaf);
            var cas = new ServerCaTrust();

            Assert.False(cas.Validate(Request("https://erp.example.com/x.jar"), leaf, chain, errors));
            Assert.Null(cas.RootFor("erp.example.com"));
        }

        [Fact]
        public void Only_self_issued_certificates_are_remembered()
        {
            var (root, leaf) = CreateRootAndLeaf();
            var cas = new ServerCaTrust();

            cas.Remember("erp.example.com", leaf);
            Assert.Null(cas.RootFor("erp.example.com"));
            Assert.True(ServerCaTrust.IsSelfIssued(root));
            Assert.False(ServerCaTrust.IsSelfIssued(leaf));
        }

        [Fact]
        public void Handler_with_recorder_keeps_standard_settings()
        {
            using var handler = (HttpClientHandler)PublisherTrust.CreateHandler(new ServerCaTrust());
            Assert.False(handler.AllowAutoRedirect);
            Assert.NotNull(handler.ServerCertificateCustomValidationCallback);

            using var plain = (HttpClientHandler)PublisherTrust.CreateHandler();
            Assert.Null(plain.ServerCertificateCustomValidationCallback);
        }

        [Fact]
        public void Missing_keytool_is_reported_and_does_not_throw()
        {
            var dir = Directory.CreateTempSubdirectory("blpc-ca-").FullName;
            try
            {
                var rt = new IcedTeaRuntime(Path.Combine(dir, "rt"), Path.Combine(dir, "data"));
                var (root, _) = CreateRootAndLeaf();
                var messages = new List<string>();

                Assert.False(ServerCaTrust.IsTrusted(rt, root.RawData));
                Assert.False(ServerCaTrust.Trust(rt, root.RawData, new Dictionary<string, string?>(), messages.Add));
                Assert.False(ServerCaTrust.IsTrusted(rt, root.RawData));
                Assert.Contains(messages, m => m.Contains("keytool", StringComparison.OrdinalIgnoreCase));
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
