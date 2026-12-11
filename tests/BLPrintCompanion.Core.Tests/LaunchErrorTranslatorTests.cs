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
    }
}
