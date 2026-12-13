using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class JvmHardeningTests
    {
        [Fact]
        public void Serial_filter_only_blocks_and_never_allows_or_limits()
        {
            // Eine Erlaubnisliste oder Grenzen (maxdepth=...) koennten legitime Druckdaten abweisen
            var parts = JvmHardening.SerialFilter.Split(';');
            Assert.All(parts, p => Assert.StartsWith("!", p));
            Assert.DoesNotContain(parts, p => p.Contains('='));
            Assert.Equal(JvmHardening.BlockedClasses.Count, parts.Length);
        }

        [Theory]
        [InlineData("!org.apache.commons.collections.functors.*")]   // im eDoc-Client vorhanden
        [InlineData("!com.sun.org.apache.xalan.internal.xsltc.trax.*")]
        [InlineData("!org.mozilla.javascript.**")]                   // js.jar von IcedTea-Web
        [InlineData("!sun.reflect.annotation.AnnotationInvocationHandler")]
        public void Known_gadget_classes_are_blocked(string pattern)
            => Assert.Contains(pattern, JvmHardening.SerialFilter.Split(';'));

        [Fact]
        public void Hardening_arguments_come_before_the_main_class()
        {
            var root = Path.Combine(Path.GetTempPath(), "blpc-hardening-" + Guid.NewGuid().ToString("N"));
            var rt = new IcedTeaRuntime(Path.Combine(root, "runtime"), Path.Combine(root, "data"));
            var args = rt.CreateStartInfo(Path.Combine(root, "a.jnlp"), new Dictionary<string, string?>()).ArgumentList.ToList();
            var main = args.IndexOf("net.sourceforge.jnlp.runtime.Boot");
            Assert.True(main > 0);
            foreach (var a in JvmHardening.JvmArguments())
            {
                var i = args.IndexOf(a);
                Assert.InRange(i, 0, main - 1);
            }
            Assert.Contains(args, a => a.StartsWith("-Djdk.serialFilter=!", StringComparison.Ordinal));
            Assert.Contains("-Dcom.sun.jndi.ldap.object.trustURLCodebase=false", args);
        }

        [Fact]
        public void Rejections_are_recognized()
        {
            Assert.True(JvmHardening.IsRejection(
                "INFORMATION: ObjectInputFilter REJECTED: class org.apache.commons.collections.functors.InvokerTransformer, array length: -1"));
            Assert.False(JvmHardening.IsRejection("INFORMATION: Creating serialization filter from !org.apache..."));
        }

        [Fact]
        public void Filter_notices_are_not_reported_as_the_launch_error()
        {
            var output = string.Join("\n",
                "Dez 13, 2026 3:44:17 PM sun.misc.ObjectInputFilter$Config lambda$static$0",
                "INFORMATION: Creating serialization filter from " + JvmHardening.SerialFilter,
                "netx: Launch Error: Could not launch JNLP file.");
            Assert.False(LaunchErrorTranslator.IndicatesFailure(string.Join("\n", output.Split('\n').Take(2)), 0));
            var (_, first) = LaunchErrorTranslator.Translate(output);
            Assert.StartsWith("netx:", first);
        }
    }
}
