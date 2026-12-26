using GDSB.Domain.Entities;
using GDSB.Domain.Merge;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // Quando o conteúdo lido do arquivo pode tomar o lugar do que está em memória.
    public class OpenVaultTests
    {
        private readonly FakeProfileFileService _files = new();
        private readonly Profile _profile = new() { Nome = "Cofre", Boxes = [new() { BoxName = "Banco", Pass = "um" }] };
        private readonly FakeTimeProvider _time = new();
        private readonly OpenVault _vault;
        private int _reloads;

        public OpenVaultTests()
        {
            _vault = new OpenVault("content://cofre", "senha-do-cofre-123", "lida", _time);
            _files.OpenHandler = (_, _) => new ProfileOpenResult(new Profile { Nome = "De lá" }, false, "de-fora");
            _vault.TrackBaseline(_profile);
            _vault.Reloaded += (_, _) => _reloads++;
        }

        [Fact]
        public void AReadingIsAdoptedWhenNothingHappenedMeanwhile()
        {
            Assert.True(_vault.TryAdopt(_profile, _vault.Reopen(_files)));

            Assert.Equal("De lá", _profile.Nome);
            Assert.Equal("de-fora", _vault.Signature);
            Assert.Equal(1, _reloads);
        }

        [Fact]
        public void AVersionMissingFromTheFileIsKeptOnceUnderTheSignatureItCameFrom()
        {
            _vault.Reopen(_files);
            Assert.True(_vault.Reopen(_files).KeptMine);

            var kept = Assert.Single(_files.KeepVersionCalls);
            Assert.Equal("lida", kept.Signature);
            Assert.Equal("Cofre", kept.Profile.Nome);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AReadingOlderThanAChangeIsDiscardedEvenAfterTheChangeEnded(bool wasSaved)
        {
            var read = _vault.Reopen(_files);

            using (_vault.BeginChange())
            {
                if (wasSaved)
                    _vault.Write(_profile, SaveBackup.Default, (_, _) => "gravada");
            }

            AssertRefused(read, own: null);
            Assert.Equal(wasSaved ? "gravada" : "lida", _vault.Signature);
        }

        [Fact]
        public void AReadingMadeDuringAChangeOnlyServesWhoIsMakingIt()
        {
            using var mine = _vault.BeginChange();
            var other = _vault.BeginChange();
            AssertRefused(_vault.Reopen(_files), mine);
            other.Dispose();
            AssertRefused(_vault.Reopen(_files), own: null);

            Assert.True(_vault.TryAdopt(_profile, _vault.Reopen(_files), mine));
        }

        [Fact]
        public void NothingIsAdoptedAfterTheLockStarted()
        {
            var read = _vault.Reopen(_files);
            _vault.Freeze();

            AssertRefused(read, own: null);
        }

        // Alterado enquanto a gravação corria: não foi para o arquivo, e ainda é uma alteração.
        [Fact]
        public void WhatChangesDuringAWriteIsNotTakenAsWritten()
        {
            _vault.Write(_profile, SaveBackup.Default, (_, _) =>
            {
                _profile.Boxes.Add(new SecretBox { BoxName = "Nubank" });
                return "gravada";
            });

            Assert.Equal("Nubank", Assert.Single(VaultMerge.Diff(_vault.Baseline, _profile.Boxes)).After!.BoxName);
        }

        // ---- o backup que a rajada não substitui ------------------------------------------------

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        private SaveBackup Write()
        {
            var asked = SaveBackup.Default;
            _vault.Write(_profile, SaveBackup.Default, (_, options) =>
            {
                asked = options.Backup;
                return "gravada";
            });
            return asked;
        }

        private SaveBackup Trash()
        {
            _profile.Boxes[0].ExcluidoEm = Now;
            return Write();
        }

        private SaveBackup Restore()
        {
            _profile.Boxes[0].ExcluidoEm = null;
            return Write();
        }

        private SaveBackup Erase()
        {
            _profile.Boxes.RemoveAt(0);
            return Write();
        }

        [Fact]
        public void OneOwnBackupServesForAnHourOfDeletingAndUndoing()
        {
            Assert.Equal(SaveBackup.Keep, Trash());
            Assert.Equal(SaveBackup.Default, Restore());
            _time.Jump(TimeSpan.FromMinutes(59));
            Assert.Equal(SaveBackup.Default, Trash());
            Restore();
            _time.Jump(TimeSpan.FromMinutes(1));

            Assert.Equal(SaveBackup.Keep, Trash());
        }

        [Fact]
        public void WithTheClockSetBackAnOldOwnBackupServesForNothing()
        {
            Trash();
            Restore();
            _time.Jump(TimeSpan.FromMinutes(-10));

            Assert.Equal(SaveBackup.Keep, Trash());
        }

        [Theory]
        [InlineData(false, SaveBackup.Default)]
        [InlineData(true, SaveBackup.Keep)]
        public void ErasingWhatTheOwnBackupDoesNotHaveMakesAnother(bool wasEdited, SaveBackup expected)
        {
            Trash();
            if (wasEdited)
            {
                _profile.Boxes[0].Pass = "dois";
                Write();
            }

            Assert.Equal(expected, Erase());
        }

        [Fact]
        public void AWriteThatFailsDoesNotCountAsAnOwnBackup()
        {
            _profile.Boxes[0].ExcluidoEm = Now;
            Assert.Throws<IOException>(() =>
                _vault.Write(_profile, SaveBackup.Default, (_, _) => throw new IOException("disco cheio")));

            Assert.Equal(SaveBackup.Keep, Write());
        }

        // Os de antes só abrem com a senha antiga e podem ter sido apagados na troca.
        [Fact]
        public void AfterThePasswordChangesErasingMakesAnotherOwnBackup()
        {
            Trash();
            _vault.Rekey("outra-senha-456", _profile, (_, _) => "regravada");

            Assert.Equal(SaveBackup.Keep, Erase());
        }

        private void AssertRefused(OutsideVersion read, VaultEdit? own)
        {
            Assert.False(_vault.TryAdopt(_profile, read, own));
            Assert.Equal("Cofre", _profile.Nome);
            Assert.Single(_profile.Boxes);
            Assert.Equal(0, _reloads);
        }
    }
}
