using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class LaunchErrorTranslatorTests
    {
        [Theory]
        [InlineData("net.sourceforge.jnlp.LaunchException: Fatal: Application Error", 0, true)]
        [InlineData("netx: Launch Error: Could not launch JNLP file.", 0, true)]
        [InlineData("You have chosen the Sandbox run option, which disables JavaScript", 0, true)]
        [InlineData("Starting application [com.example.Main] ...", 0, false)]
        [InlineData("", 0, false)]
        [InlineData("", 1, true)]
        public void Failure_is_detected_even_with_exit_code_zero(string output, int exit, bool failed)
            => Assert.Equal(failed, LaunchErrorTranslator.IndicatesFailure(output, exit));

        [Theory]
        [InlineData("Your application is automatically sandboxed. You have chosen the Sandbox run option", LaunchErrorKind.Sandboxed)]
        [InlineData("LaunchException: Cannot grant permissions to unsigned jars.", LaunchErrorKind.Unsigned)]
        [InlineData("java.net.UnknownHostException: erp.example.com", LaunchErrorKind.Network)]
        [InlineData("javax.net.ssl.SSLHandshakeException: PKIX path building failed", LaunchErrorKind.Certificate)]
        [InlineData("java.lang.ClassNotFoundException: com.example.Main", LaunchErrorKind.MissingClass)]
        [InlineData("Error occurred during initialization of VM\nCould not reserve enough space for object heap", LaunchErrorKind.OutOfMemory)]
        [InlineData("java.security.AccessControlException: access denied", LaunchErrorKind.SecurityDenied)]
        [InlineData("java.io.FileNotFoundException: https://erp.example.com/x.jar", LaunchErrorKind.NotFound)]
        [InlineData("You are trying to get resource https://erp.example.com/lib/a.jar but it is not in cache and could not be downloaded. Attempting to continue, but you may expect failure", LaunchErrorKind.Download)]
        [InlineData("something odd happened here", LaunchErrorKind.Other)]
        [InlineData("", LaunchErrorKind.None)]
        public void Output_is_classified(string output, LaunchErrorKind kind)
            => Assert.Equal(kind, LaunchErrorTranslator.Translate(output).Kind);

        [Fact]
        public void First_line_skips_noise_and_hides_session_data()
        {
            var (_, line) = LaunchErrorTranslator.Translate(
                "The 'Permissions' attribute is missing in the manifest\n" +
                "java.io.FileNotFoundException: https://erp.example.com/app/x.jnlp?jnlp.token=SECRET&userid=42\n" +
                "    at net.sourceforge.jnlp.Foo");
            Assert.StartsWith("java.io.FileNotFoundException", line);
            Assert.DoesNotContain("SECRET", line);
            Assert.DoesNotContain("userid", line);
            Assert.Contains("https://erp.example.com/app/x.jnlp?…", line);
        }

        /// <summary>Echte Ausgabe (gekuerzt) bei gescheitertem Jar-Download mit deutschem IcedTea-Web.</summary>
        private const string FailedDownloadOutput =
            "Es ist nicht möglich Firefoxs Proxyeinstellungen zu verwenden. Nutze „DIRECT“ als Proxytyp.\n" +
            "You are trying to get resource https://erp.example.com:/app/lib/Client.jar but it is not in cache and could not be downloaded. Attempting to continue, but you may expect failure\n" +
            "JAR https://erp.example.com:/app/lib/Client.jar not found. Continuing.\n" +
            "netx: Initialisierungsfehler: Konnte Anwendung nicht initialisieren. (Fatal: Initialisierungsfehler: Unbekannte Hauptklasse. Konnte die Hauptklasse für diese Anwendung nicht bestimmen.)\n" +
            "net.sourceforge.jnlp.LaunchException: Fatal: Initialisierungsfehler: Konnte Anwendung nicht initialisieren.\n" +
            "\tat net.sourceforge.jnlp.Launcher.createApplication(Launcher.java:823)\n";

        [Fact]
        public void Failed_download_shows_the_real_error_not_the_proxy_notice()
        {
            var (kind, line) = LaunchErrorTranslator.Translate(FailedDownloadOutput);
            Assert.Equal(LaunchErrorKind.Download, kind);
            Assert.StartsWith("netx: Initialisierungsfehler", line);
            Assert.DoesNotContain("Firefox", line);
        }

        [Fact]
        public void LaunchException_is_preferred_over_earlier_noise()
        {
            var (_, line) = LaunchErrorTranslator.Translate(
                "Es ist nicht möglich Firefoxs Proxyeinstellungen zu verwenden. Nutze „DIRECT“ als Proxytyp.\n" +
                "Some harmless informational line\n" +
                "net.sourceforge.jnlp.LaunchException: Fatal: Application Error\n");
            Assert.StartsWith("net.sourceforge.jnlp.LaunchException", line);
        }
    }
}
