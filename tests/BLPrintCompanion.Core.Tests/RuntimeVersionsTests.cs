using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class RuntimeVersionsTests
    {
        [Theory]
        [InlineData("1.8.0_422", 422)]
        [InlineData("1.8.0_482-b08", 482)]
        [InlineData("jdk8u482-b08", 482)]
        [InlineData("garbage", null)]
        [InlineData(null, null)]
        public void Parses_java8_update(string? v, int? expected)
            => Assert.Equal(expected, RuntimeVersions.ParseJava8Update(v));

        [Fact]
        public void Compares_numerically_not_as_text()
        {
            // Textvergleich wuerde "1.8.0_99" > "1.8.0_482" ergeben
            Assert.Equal(VersionStatus.UpdateAvailable, RuntimeVersions.CompareJava8("1.8.0_99", "1.8.0_482-b08"));
            Assert.Equal(VersionStatus.UpToDate, RuntimeVersions.CompareJava8("1.8.0_482", "jdk8u482-b08"));
            Assert.Equal(VersionStatus.Unknown, RuntimeVersions.CompareJava8(null, "1.8.0_482"));
            Assert.Equal(VersionStatus.UpdateAvailable, RuntimeVersions.CompareSemantic("1.8.8", "1.8.10"));
            Assert.Equal(VersionStatus.UpToDate, RuntimeVersions.CompareSemantic("1.8.8", "1.8.8"));
        }

        [Fact]
        public void Parses_api_responses()
        {
            Assert.Equal("1.8.0_482-b08", RuntimeVersions.ParseTemurinLatest(
                @"[{""release_name"":""jdk8u482-b08"",""version"":{""openjdk_version"":""1.8.0_482-b08""}}]"));
            Assert.Null(RuntimeVersions.ParseTemurinLatest("[]"));
            Assert.Equal("1.8.8", RuntimeVersions.ParseIcedTeaLatest(@"{""tag_name"":""icedtea-web-1.8.8""}"));
        }

        [Fact]
        public void Translates_launch_errors()
        {
            Assert.Equal(LaunchErrorKind.Network,
                LaunchErrorTranslator.Translate("java.net.UnknownHostException: erp.example.com").Kind);
            Assert.Equal(LaunchErrorKind.Certificate,
                LaunchErrorTranslator.Translate("sun.security.validator.ValidatorException: PKIX path building failed").Kind);
            Assert.Equal(LaunchErrorKind.None, LaunchErrorTranslator.Translate("").Kind);
        }
    }
}
