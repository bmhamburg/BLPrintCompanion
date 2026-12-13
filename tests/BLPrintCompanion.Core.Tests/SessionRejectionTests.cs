using System;
using System.IO;
using BLPrintCompanion.Core;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public class SessionRejectionTests : IDisposable
    {
        // Zeile, wie eDoc (SVMeDOC) sie bei abgelaufener Sitzung ausgibt
        private const string Rejected =
            "Exception at the swingToSvlt java.io.IOException: Server returned HTTP response code: 403 for URL: https://erp.example.com/Lrpprint/PrintSvlt?type=login";

        private readonly string _root = Path.Combine(Path.GetTempPath(), "blpc-session-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        [Theory]
        [InlineData(Rejected, true)]
        [InlineData("java.io.IOException: Server returned HTTP response code: 401 for URL: https://erp.example.com/Lrpprint/PrintSvlt?x=1&type=login", true)]
        [InlineData("Server returned HTTP response code: 403 for URL: https://erp.example.com/SVMeDOC/lib/images/svm64.png", false)]
        [InlineData("Server returned HTTP response code: 500 for URL: https://erp.example.com/Lrpprint/PrintSvlt?type=login", false)]
        [InlineData("HttpPrintUtils port==>/Lrpprint/PrintSvlt?type=login", false)]
        [InlineData("Server returned HTTP response code: 403 for URL: https://erp.example.com/Lrpprint/PrintSvlt?type=loginx", false)]
        [InlineData(null, false)]
        public void Recognises_only_a_rejected_sign_in(string? line, bool expected)
        {
            Assert.Equal(expected, SessionRejection.IsLoginRejected(line));
        }

        [Theory]
        [InlineData("Tailwind UAT", true)]
        [InlineData("  Tailwind PROD ", true)]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("..", false)]
        [InlineData("../Documents", false)]
        [InlineData("a\\b", false)]
        [InlineData("C:", false)]
        public void Protocol_folder_is_a_plain_subfolder_of_downloads(string? environment, bool valid)
        {
            var folder = SessionRejection.ProtocolFolder(_root, environment);
            if (!valid) { Assert.Null(folder); return; }
            Assert.Equal(Path.Combine(_root, "Downloads", environment!.Trim()), folder);
        }

        [Fact]
        public void Rejections_from_earlier_launches_are_ignored()
        {
            var month = Directory.CreateDirectory(Path.Combine(_root, "Dezember")).FullName;
            var day = Path.Combine(month, "13-12-2026.txt");
            File.WriteAllText(day, "Print Manager loading...\n" + Rejected + "\n");

            var watcher = new SessionProtocolWatcher(_root);
            Assert.False(watcher.Poll());

            File.AppendAllText(day, "Print Manager loading...\nUsername >> someone\n");
            Assert.False(watcher.Poll());

            File.AppendAllText(day, Rejected + "\n");
            Assert.True(watcher.Poll());
        }

        [Fact]
        public void New_protocol_file_is_read_from_the_start()
        {
            var watcher = new SessionProtocolWatcher(_root); // Ordner gibt es noch nicht
            Assert.False(watcher.Poll());

            var month = Directory.CreateDirectory(Path.Combine(_root, "Januar")).FullName;
            File.WriteAllText(Path.Combine(month, "02-01-2027.txt"), "Print Manager loading...\r\n" + Rejected + "\r\n");
            Assert.True(watcher.Poll());
        }

        [Fact]
        public void Incomplete_line_is_read_once_it_is_complete()
        {
            var month = Directory.CreateDirectory(Path.Combine(_root, "Dezember")).FullName;
            var day = Path.Combine(month, "13-12-2026.txt");
            File.WriteAllText(day, "");
            var watcher = new SessionProtocolWatcher(_root);

            File.AppendAllText(day, Rejected.Substring(0, 60));
            Assert.False(watcher.Poll());
            File.AppendAllText(day, Rejected.Substring(60) + "\n");
            Assert.True(watcher.Poll());
        }

        [Fact]
        public void Files_deeper_than_the_month_folder_are_ignored()
        {
            var deep = Directory.CreateDirectory(Path.Combine(_root, "Dezember", "alt")).FullName;
            var watcher = new SessionProtocolWatcher(_root);
            File.WriteAllText(Path.Combine(deep, "x.txt"), Rejected + "\n");
            Assert.False(watcher.Poll());
        }
    }
}
