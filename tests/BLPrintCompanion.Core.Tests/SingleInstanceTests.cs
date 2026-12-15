using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BLPrintCompanion.Core.Updates;
using Xunit;

namespace BLPrintCompanion.Core.Tests
{
    public sealed class SingleInstanceTests : IDisposable
    {
        private readonly string _name = "blpc-test-" + Guid.NewGuid().ToString("N");
        private readonly string _root = Directory.CreateTempSubdirectory("blpc-lock-").FullName;
        private static readonly TimeSpan Short = TimeSpan.FromSeconds(2);

        public void Dispose() => Directory.Delete(_root, true);

        private StartRole SecondStart(string message, TimeSpan patience)
        {
            var (role, instance) = SingleInstance.Start(_name, message, patience);
            instance?.Dispose();
            return role;
        }

        [Fact]
        public void First_start_is_primary_and_did_not_wait()
        {
            var (role, instance) = SingleInstance.Start(_name, string.Empty, Short);
            using (instance)
            {
                Assert.Equal(StartRole.Primary, role);
                Assert.False(instance!.WaitedForPrevious);
            }
        }

        [Fact]
        public void Second_start_hands_its_file_over_and_does_not_become_primary()
        {
            var received = new BlockingCollection<string>();
            var (_, primary) = SingleInstance.Start(_name, string.Empty, Short);
            using (primary)
            {
                primary!.Listen(m => { received.Add(m); return true; });

                const string file = @"C:\Users\Jörg\Downloads\Bill of Lading (2).jnlp";
                Assert.Equal(StartRole.Forwarded, SecondStart(file, TimeSpan.FromSeconds(20)));
                Assert.Equal(StartRole.Forwarded, SecondStart(string.Empty, TimeSpan.FromSeconds(20)));

                Assert.True(received.TryTake(out var first, 5000));
                Assert.Equal(file, first);
                Assert.True(received.TryTake(out var second, 5000));
                Assert.Equal(string.Empty, second);
            }
        }

        [Fact]
        public void Second_start_reports_unavailable_when_the_first_does_not_take_over()
        {
            var (_, primary) = SingleInstance.Start(_name, string.Empty, Short);
            using (primary)
            {
                // Laeuft, lehnt aber ab (Fenster wird z.B. gerade geschlossen)
                primary!.Listen(_ => false);
                Assert.Equal(StartRole.Unavailable, SecondStart("x.jnlp", TimeSpan.FromMilliseconds(600)));
            }
        }

        [Fact]
        public async Task Second_start_takes_over_once_the_closing_instance_is_gone()
        {
            var (_, primary) = SingleInstance.Start(_name, string.Empty, Short);
            primary!.Listen(_ => true);
            primary.StopListening(); // schliesst gerade (installiert z.B. ein Update): nimmt nichts mehr an

            var second = Task.Run(() =>
            {
                var (role, instance) = SingleInstance.Start(_name, "x.jnlp", TimeSpan.FromSeconds(30));
                var waited = instance?.WaitedForPrevious;
                instance?.Dispose();
                return (role, waited);
            });

            await Task.Delay(700);
            Assert.False(second.IsCompleted); // wartet, statt parallel zu starten
            primary.Dispose(); // nach dem await in einem anderen Thread als der Start

            var (secondRole, secondWaited) = await second;
            Assert.Equal(StartRole.Primary, secondRole);
            Assert.True(secondWaited);
        }

        [Fact]
        public void Released_lock_lets_a_restart_become_primary_immediately()
        {
            var (_, primary) = SingleInstance.Start(_name, string.Empty, Short);
            primary!.Listen(_ => true);
            primary.Dispose(); // wie vor dem Neustart nach einem Update

            var (role, instance) = SingleInstance.Start(_name, string.Empty, Short);
            using (instance)
            {
                Assert.Equal(StartRole.Primary, role);
                Assert.False(instance!.WaitedForPrevious);
            }
        }

        [Fact]
        public void Oversized_message_is_not_sent()
            => Assert.False(SingleInstance.TrySend(_name, new string('a', SingleInstance.MaxMessageBytes + 1), Short));

        // ---------------- Sperrdateien im App-Ordner ----------------

        [Fact]
        public void Only_one_process_can_hold_the_update_lock()
        {
            using (var first = InstallationLock.TryEnterUpdate(_root))
            {
                Assert.NotNull(first);
                Assert.Null(InstallationLock.TryEnterUpdate(_root));
            }
            using var again = InstallationLock.TryEnterUpdate(_root);
            Assert.NotNull(again);
        }

        [Fact]
        public void Sole_use_is_only_granted_when_no_other_instance_is_registered()
        {
            var mine = InstallationLock.TryRegisterInstance(_root);
            var other = InstallationLock.TryRegisterInstance(_root);
            Assert.NotNull(mine);
            Assert.NotNull(other);

            mine!.Dispose(); // eigene Anmeldung freigeben, dann exklusiv versuchen
            Assert.Null(InstallationLock.TryClaimSoleUse(_root));

            other!.Dispose();
            using (var sole = InstallationLock.TryClaimSoleUse(_root))
            {
                Assert.NotNull(sole);
                // Waehrend der Installation kann sich keine weitere Instanz anmelden
                Assert.Null(InstallationLock.TryRegisterInstance(_root));
            }
            Assert.False(File.Exists(Path.Combine(_root, InstallationLock.InUseName)));
        }

        [Fact]
        public void Locks_are_not_available_in_a_missing_folder()
        {
            var missing = Path.Combine(_root, "does-not-exist");
            Assert.Null(InstallationLock.TryEnterUpdate(missing));
            Assert.Null(InstallationLock.TryRegisterInstance(missing));
        }
    }
}
