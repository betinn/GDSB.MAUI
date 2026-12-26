using System.Text.Json;
using GDSB.Domain.Entities;
using GDSB.Infrastructure.Backup;
using GDSB.Infrastructure.Encryption.V2;
using Xunit;
using static GDSB.Infrastructure.Tests.VaultHarness;

namespace GDSB.Infrastructure.Tests
{
    // O que sobra nos backups de quem usa o app ao longo do tempo, com arquivos v1 e v2 de verdade.
    public sealed class VaultBackupOverTimeTests : IDisposable
    {
        private readonly VaultHarness _app = new();
        private readonly string _path;

        public VaultBackupOverTimeTests() => _path = _app.PathOf();

        public void Dispose() => _app.Dispose();

        private void Burst(Profile profile, int saves = 20, int secondsApart = 30)
        {
            for (var i = 1; i <= saves; i++)
            {
                _app.Edit(_path, profile, $"edição {i}");
                _app.Advance(TimeSpan.FromSeconds(secondsApart));
            }
        }

        [Fact]
        public void TwentySavesInTenMinutes_LeaveTheStateFromBeforeAndTheMostRecentOne_BothOpening()
        {
            var profile = _app.CreateVault(_path);
            _app.Advance(TimeSpan.FromHours(3));

            Burst(profile);

            Assert.Equal(new[] { "antes", "edição 19" }, _app.NotesBackedUpFor(_path));
            Assert.Equal("edição 20", _app.NoteIn(_path));
        }

        [Fact]
        public void ASecondBurstHoursLater_DoesNotEraseWhatTheFirstOneLeft()
        {
            var profile = _app.CreateVault(_path);
            Burst(profile);
            _app.Advance(TimeSpan.FromHours(5));

            _app.Edit(_path, profile, "tarde 1");
            _app.Advance(TimeSpan.FromMinutes(1));
            _app.Edit(_path, profile, "tarde 2");
            _app.Advance(TimeSpan.FromMinutes(1));
            _app.Edit(_path, profile, "tarde 3");

            Assert.Equal(new[] { "antes", "edição 19", "edição 20", "tarde 2" }, _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void AWholeDayOfEditing_KeepsAboutOneVersionPerHourPlusTheMostRecent()
        {
            var profile = _app.CreateVault(_path);

            for (var i = 1; i <= 96; i++)
            {
                _app.Advance(TimeSpan.FromMinutes(5));
                _app.Edit(_path, profile, $"edição {i}");
            }

            var backups = _app.BackupsOf(_path);
            Assert.InRange(backups.Count, 8, 10);
            Assert.Equal("antes", _app.NoteIn(backups[0].Id));
            Assert.Equal("edição 95", _app.NoteIn(backups[^1].Id));
            Assert.All(backups.Zip(backups.Skip(1)), pair =>
                Assert.InRange(pair.Second.CreatedAtUtc - pair.First.CreatedAtUtc, TimeSpan.Zero, TimeSpan.FromMinutes(65)));
        }

        // Os antigos são de minutos antes: a rajada começou neles, e nenhum deles é substituível.
        [Fact]
        public void BackupsMadeByThePreviousVersionOfTheApp_SurviveABurstOfSaves()
        {
            var profile = _app.CreateVault(_path);
            var folder = Path.Combine(
                _app.BackupRoot,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_path))));
            Directory.CreateDirectory(folder);

            var crypto = new AesGcmFileCryptoService();
            var entries = new Dictionary<string, object>();
            var oldNames = new List<string>();
            for (var minute = 4; minute >= 1; minute--)
            {
                var createdAt = _app.Now.AddMinutes(-minute);
                var name = VaultBackupNaming.BuildName("Cofre de teste.GDSBX", VaultBackupNaming.RollingSuffix, createdAt);
                File.WriteAllBytes(
                    Path.Combine(folder, name), crypto.Encrypt(JsonSerializer.Serialize(Sample($"antiga {minute}")), VaultUnlockCode));
                entries[name] = new { VaultName = "Cofre de teste", Kind = 0, CreatedAtUtc = createdAt };
                oldNames.Add(name);
            }

            File.WriteAllText(
                Path.Combine(folder, "meta.json"), JsonSerializer.Serialize(new { OriginLocation = _path, Entries = entries }));

            Burst(profile);

            var backups = _app.BackupsOf(_path);
            Assert.All(oldNames, name => Assert.Contains(backups, b => b.DisplayName == name));
            Assert.Equal(
                new[] { "antiga 4", "antiga 3", "antiga 2", "antiga 1", "edição 19" },
                backups.Select(b => _app.NoteIn(b.Id)));
        }

        [Theory]
        [InlineData(false, 0)]
        [InlineData(false, 20)]
        [InlineData(false, 200)]
        [InlineData(true, 0)]
        [InlineData(true, 200)]
        public void TwoSavesThatTruncateTheVaultInARow_WithOneVersionRetention_StillLeaveAGoodCopy(
            bool startsAsOldVault, int bytesWritten)
        {
            var sample = Sample();
            sample.Settings.BackupRetentionCount = 1;
            var profile = startsAsOldVault ? _app.CreateOldVault(_path, sample) : _app.CreateVault(_path, sample);
            var original = File.ReadAllBytes(_path);
            _app.Files.FailWritesAfterBytes = bytesWritten;

            Assert.Throws<IOException>(() => _app.Edit(_path, profile, "tentativa 1"));
            _app.Advance(TimeSpan.FromSeconds(5));
            Assert.Throws<IOException>(() => _app.Edit(_path, profile, "tentativa 2"));

            var good = Assert.Single(_app.BackupsOf(_path));
            Assert.Equal(original, _app.Store.Read(good));
            Assert.Equal("antes", _app.NoteIn(good.Id));

            _app.Files.FailWritesAfterBytes = null;
            _app.Edit(_path, profile, "tentativa 3");

            Assert.Equal("tentativa 3", _app.NoteIn(_path));
            Assert.Contains(_app.BackupsOf(_path), b => _app.Store.Read(b).SequenceEqual(original));
        }

        [Fact]
        public void SavesThatFailWithoutTouchingTheVault_DoNotPileUpIdenticalCopies()
        {
            var profile = _app.CreateVault(_path);
            _app.Advance(TimeSpan.FromHours(2));
            _app.Edit(_path, profile, "segunda");
            _app.Files.RejectWrites = true;

            for (var i = 0; i < 5; i++)
            {
                _app.Advance(TimeSpan.FromSeconds(10));
                Assert.Throws<IOException>(() => _app.Edit(_path, profile, "terceira"));
            }

            Assert.Equal(new[] { "antes", "segunda" }, _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void AnOpenVaultThatTheProviderShowsAsEmpty_IsNotOverwritten()
        {
            var profile = _app.CreateVault(_path);
            var onDisk = File.ReadAllBytes(_path);
            var writes = _app.Files.Writes;
            _app.Files.ShownAsEmpty = _path;

            Assert.Throws<IOException>(() => _app.Edit(_path, profile, "nova"));

            Assert.Equal(writes, _app.Files.Writes);
            Assert.Equal(onDisk, File.ReadAllBytes(_path));
        }

        [Fact]
        public void ANewDocumentTheProviderCannotReadYet_IsAcceptedOnlyWhenItWasJustChosen()
        {
            File.WriteAllBytes(_path, Array.Empty<byte>());
            _app.Files.UnreadableNewDocument = _path;

            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, Sample(), VaultUnlockCode));
            Assert.Equal(0, _app.Files.Writes);

            _app.CreateVault(_path);

            Assert.Equal("antes", _app.NoteIn(_path));
            Assert.Empty(_app.BackupsOf(_path));
        }

        [Fact]
        public void AVaultWhoseFileDisappeared_CanStillBeSaved()
        {
            var profile = _app.CreateVault(_path);
            File.Delete(_path);

            _app.Edit(_path, profile, "de volta");

            Assert.Equal("de volta", _app.NoteIn(_path));
        }

        [Fact]
        public void SavingOverAnotherVault_KeepsThatVaultThroughTheFollowingEdits()
        {
            _app.CreateVault(_path, Sample("outro cofre", "Outro"));
            _app.Advance(TimeSpan.FromMinutes(1));
            var profile = _app.CreateVault(_path);
            _app.Advance(TimeSpan.FromMinutes(1));

            Burst(profile);

            Assert.Equal(new[] { "outro cofre", "antes", "edição 19" }, _app.NotesBackedUpFor(_path));
        }

        [Theory]
        [InlineData(BackupRetentionMode.Count)]
        [InlineData(BackupRetentionMode.Days)]
        public void SavingOverAVaultWithAnotherPassword_KeepsItAndItsHistoryUntilThePersonDeletesThem(BackupRetentionMode mode)
        {
            var other = Sample("outro 1", "Outro");
            _app.CreateVault(_path, other, OtherVaultUnlockCode);
            _app.Advance(TimeSpan.FromHours(2));
            other.Boxes[0].Obs = "outro 2";
            _app.Vaults.Save(_path, other, OtherVaultUnlockCode);
            var newcomer = Sample();
            newcomer.Settings.BackupRetentionMode = mode;
            newcomer.Settings.BackupRetentionCount = 1;
            newcomer.Settings.BackupRetentionDays = 1;
            _app.CreateVault(_path, newcomer);

            for (var i = 1; i <= 4; i++)
            {
                _app.Advance(TimeSpan.FromHours(25));
                _app.Edit(_path, newcomer, $"edição {i}");
            }

            var backups = _app.BackupsOf(_path);
            Assert.Equal(3, backups.Count);
            Assert.Equal("Outro", backups[1].VaultName);
            Assert.Equal("edição 3", _app.NoteIn(backups[^1].Id));

            _app.Store.DeleteAllFor(_path);

            Assert.Equal(
                new[] { "outro 1", "outro 2" },
                _app.BackupsOf(_path).Select(b => _app.NoteIn(b.Id, OtherVaultUnlockCode)));
        }

        [Fact]
        public void AChosenDestinationThatArrivesEmptyButIsNot_IsNotOverwritten()
        {
            _app.CreateVault(_path, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            var other = File.ReadAllBytes(_path);
            _app.Files.ShownAsEmpty = _path;

            Assert.Throws<IOException>(() => _app.CreateVault(_path));

            Assert.Equal(other, File.ReadAllBytes(_path));
        }

        [Theory]
        [InlineData(40, false)]
        [InlineData(200, false)]
        [InlineData(40, true)]
        public void AChosenDestinationDeliveredOnlyInPart_IsNotOverwrittenAndThePieceIsNotTakenForABackup(
            int delivered, bool hidesSizes)
        {
            _app.CreateVault(_path, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            var other = File.ReadAllBytes(_path);
            _app.Files.CutShort = (_path, delivered);
            _app.Files.HidesSizes = hidesSizes;

            Assert.Throws<IOException>(() => _app.CreateVault(_path));

            Assert.Equal(other, File.ReadAllBytes(_path));
            Assert.Empty(_app.Store.List());
        }

        // O tamanho informado pode estar velho, então a gravação segue; o que se leu fica de fora da rajada.
        [Fact]
        public void AnOpenVaultDeliveredOnlyInPart_IsSavedAndWhatWasReadIsKept()
        {
            var profile = _app.CreateVault(_path);
            Burst(profile, saves: 2);
            var service = _app.NewProfileService(_app.Store);
            var piece = File.ReadAllBytes(_path)[..200];
            _app.Files.CutShort = (_path, piece.Length);
            profile.Boxes[0].Obs = "gravada";
            service.Save(_path, profile, VaultUnlockCode);
            _app.Files.CutShort = null;

            for (var i = 1; i <= 3; i++)
            {
                _app.Advance(TimeSpan.FromSeconds(30));
                profile.Boxes[0].Obs = $"seguinte {i}";
                service.Save(_path, profile, VaultUnlockCode);
            }

            Assert.Contains(_app.BackupsOf(_path), b => _app.Store.Read(b).SequenceEqual(piece));
        }

        [Theory]
        [InlineData(BackupRetentionMode.Count)]
        [InlineData(BackupRetentionMode.Days)]
        public void SavingOverAnotherVaultWithTheSamePassword_KeepsItUntilThePersonDeletesIt(BackupRetentionMode mode)
        {
            _app.CreateVault(_path, Sample("outro cofre", "Outro"));
            var other = File.ReadAllBytes(_path);
            var newcomer = Sample();
            newcomer.Settings.BackupRetentionMode = mode;
            newcomer.Settings.BackupRetentionCount = 1;
            newcomer.Settings.BackupRetentionDays = 1;
            _app.CreateVault(_path, newcomer);

            for (var i = 1; i <= 4; i++)
            {
                _app.Advance(TimeSpan.FromHours(25));
                _app.Edit(_path, newcomer, $"edição {i}");
            }

            _app.Store.DeleteAllFor(_path);

            var backup = Assert.Single(_app.BackupsOf(_path));
            Assert.Equal(other, _app.Store.Read(backup));
            Assert.Equal("outro cofre", _app.NoteIn(backup.Id));
            Assert.Equal("Outro", backup.VaultName);
        }

        public enum Damage
        {
            CutShort,
            WrongBytes,
        }

        private Profile CreateDamagedVaultWithHistory(Damage damage, int retention)
        {
            var profile = Sample();
            profile.Settings.BackupRetentionCount = retention;
            _app.CreateVault(_path, profile);
            _app.Copy(_path, _app.PathOf("copia.gdsbx"), VaultUnlockCode);
            _app.Advance(TimeSpan.FromHours(2));
            _app.Edit(_path, profile, "segunda");
            _app.Copy(_path, _app.PathOf("copia.gdsbx"), VaultUnlockCode);
            _app.Advance(TimeSpan.FromHours(2));

            var bytes = File.ReadAllBytes(_path);
            bytes[^1] ^= 0xFF;
            File.WriteAllBytes(_path, damage == Damage.CutShort ? bytes[..40] : bytes);
            return profile;
        }

        [Theory]
        [InlineData(Damage.CutShort)]
        [InlineData(Damage.WrongBytes)]
        public void RestoringOverADamagedVault_LeavesItsHistoryItsOwnAndSetsTheDamagedFileAside(Damage damage)
        {
            CreateDamagedVaultWithHistory(damage, retention: 10);
            var damaged = File.ReadAllBytes(_path);
            var restored = _app.Vaults.Open(Assert.Single(_app.BackupsOf(_path)).Id, VaultUnlockCode).Profile;

            _app.Vaults.Save(_path, restored, VaultUnlockCode, SaveOptions.RestoreOverItself);

            Assert.Equal("antes", _app.NoteIn(_path));
            var backups = _app.BackupsOf(_path);
            Assert.Equal(2, backups.Count);
            Assert.False(backups[0].IsForeign);
            Assert.Equal("Cofre de teste", backups[0].VaultName);
            Assert.True(backups[1].IsForeign);
            Assert.Equal("cofre", backups[1].VaultName);
            Assert.Equal(damaged, _app.Store.Read(backups[1]));

            _app.Store.DeleteAllFor(_path);

            Assert.Equal(damaged, _app.Store.Read(Assert.Single(_app.Store.List())));
        }

        // O backup guardado agora é o do arquivo danificado: podar antes de conferir apagaria a única cópia boa.
        [Fact]
        public void ARestorationTheProviderStoredWrong_LeavesTheGoodBackupThere()
        {
            CreateDamagedVaultWithHistory(Damage.WrongBytes, retention: 1);
            var good = Assert.Single(_app.BackupsOf(_path));
            var restored = _app.Vaults.Open(good.Id, VaultUnlockCode).Profile;
            _app.Files.CorruptingWrites = 1;

            _app.Vaults.Save(_path, restored, VaultUnlockCode, SaveOptions.RestoreOverItself);

            Assert.ThrowsAny<Exception>(() => _app.NoteIn(_path));
            Assert.Equal("antes", _app.NoteIn(good.Id));
            Assert.Contains(_app.BackupsOf(_path), b => b.Id == good.Id);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheEmptyFileThePickerCreates_ReceivesTheNewVault(bool hidesSizes)
        {
            File.WriteAllBytes(_path, Array.Empty<byte>());
            _app.Files.HidesSizes = hidesSizes;

            _app.CreateVault(_path);

            Assert.Equal("antes", _app.NoteIn(_path));
        }

        [Theory]
        [InlineData(BackupRetentionMode.Count, 3)]
        [InlineData(BackupRetentionMode.Days, 30)]
        public void WhenTheClockGoesBack_TheLatestVersionsStayAndTheRetentionStillHolds(BackupRetentionMode mode, int amount)
        {
            var profile = Sample();
            profile.Settings.BackupRetentionMode = mode;
            profile.Settings.BackupRetentionCount = amount;
            profile.Settings.BackupRetentionDays = amount;
            var rightTime = _app.Now;
            _app.Now = rightTime.AddYears(1);
            _app.CreateVault(_path, profile);
            var limit = mode == BackupRetentionMode.Count ? amount : BackupRetentionPolicy.HardCeiling;
            for (var i = 1; i <= limit; i++)
            {
                _app.Advance(TimeSpan.FromMinutes(1));
                _app.Edit(_path, profile, $"adiantada {i}", SaveOptions.Keep);
            }

            Assert.Equal(limit, _app.BackupsOf(_path).Count);
            _app.Now = rightTime;

            for (var i = 1; i <= 4; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                _app.Edit(_path, profile, $"certa {i}");
                Assert.Equal(limit, _app.BackupsOf(_path).Count);
            }

            var notes = _app.NotesBackedUpFor(_path);
            Assert.All(new[] { "certa 1", "certa 2", "certa 3" }, note => Assert.Contains(note, notes));
        }

        // As datas adiantadas não podem servir de começo de rajada: apagariam cada versão ao chegar a próxima.
        [Fact]
        public void AfterTheClockGoesBack_VersionsHoursApartAreAllKept()
        {
            var profile = _app.CreateVault(_path);
            _app.Advance(TimeSpan.FromDays(365));
            _app.Edit(_path, profile, "adiantada");
            _app.Advance(TimeSpan.FromDays(-365));

            for (var i = 1; i <= 4; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                _app.Edit(_path, profile, $"certa {i}");
            }

            Assert.Equal(
                new[] { "adiantada", "antes", "certa 1", "certa 2", "certa 3" }, _app.NotesBackedUpFor(_path).Order());
        }

        [Fact]
        public void AVersionPutThereByAnotherDevice_SurvivesTheFollowingEdits()
        {
            var profile = _app.CreateVault(_path);
            _app.Edit(_path, profile, "minha 1");
            var otherDevice = _app.NewProfileService(_app.NewStore());
            var theirs = otherDevice.Open(_path, VaultUnlockCode).Profile;
            theirs.Boxes[0].Obs = "do outro aparelho";
            var elsewhere = _app.PathOf("nuvem.gdsbx");
            otherDevice.Save(elsewhere, theirs, VaultUnlockCode, SaveOptions.NewFile);
            File.Copy(elsewhere, _path, overwrite: true);
            _app.Vaults.Open(_path, VaultUnlockCode);

            for (var i = 2; i <= 6; i++)
            {
                _app.Advance(TimeSpan.FromSeconds(30));
                _app.Edit(_path, profile, $"minha {i}");
            }

            Assert.Contains("do outro aparelho", _app.NotesBackedUpFor(_path));
        }

        [Theory]
        [InlineData("lixo que não é JSON")]
        [InlineData("")]
        [InlineData("null")]
        [InlineData("{\"OriginLocation\":\"x\"}")]
        public void ADamagedBackupList_NeitherStopsSavingNorLosesBackups(string damage)
        {
            var profile = _app.CreateOldVault(_path);
            _app.Edit(_path, profile, "migrado");
            _app.Advance(TimeSpan.FromHours(2));
            _app.Edit(_path, profile, "terceira");
            var before = _app.BackupsOf(_path);
            var folder = Path.GetDirectoryName(before[0].Id)!;
            File.WriteAllText(Path.Combine(folder, "meta.json"), damage);

            _app.Advance(TimeSpan.FromMinutes(1));
            _app.Edit(_path, profile, "quarta");

            var after = _app.BackupsOf(_path);
            Assert.All(before, old => Assert.Contains(after, b => b.Id == old.Id && b.Kind == old.Kind));
            Assert.All(before, old => Assert.Equal(old.VaultName, after.Single(b => b.Id == old.Id).VaultName));
            Assert.Equal(before.Count + 1, after.Count);
            var aside = Assert.Single(Directory.GetFiles(folder, "meta.corrompido-*"));
            Assert.Equal(damage, File.ReadAllText(aside));
        }

        [Fact]
        public void ALostBackupList_IsRebuiltForTheRecoveryScreenWithoutRemovingAnything()
        {
            var profile = _app.CreateOldVault(_path);
            _app.Edit(_path, profile, "migrado");
            _app.Advance(TimeSpan.FromHours(2));
            _app.Edit(_path, profile, "terceira");
            var before = _app.BackupsOf(_path);
            File.Delete(Path.Combine(Path.GetDirectoryName(before[0].Id)!, "meta.json"));

            var rebuilt = _app.NewStore().List();

            Assert.Equal(before.Select(b => (b.Id, b.Kind)).OrderBy(b => b.Id), rebuilt.Select(b => (b.Id, b.Kind)).OrderBy(b => b.Id));
            var rolling = before.Single(b => b.Kind == VaultBackupKind.Rolling);
            Assert.Equal(rolling.CreatedAtUtc, rebuilt.Single(b => b.Id == rolling.Id).CreatedAtUtc);

            _app.Advance(TimeSpan.FromMinutes(1));
            _app.Edit(_path, profile, "quarta");
            Assert.Equal(3, _app.BackupsOf(_path).Count);
        }

        [Fact]
        public void TwoDifferentOldVaultsSavedOnTheSamePlace_AreBothPreserved()
        {
            _app.Edit(_path, _app.CreateOldVault(_path, Sample("primeiro original")), "migrado 1");
            _app.Advance(TimeSpan.FromDays(1));
            _app.Edit(_path, _app.CreateOldVault(_path, Sample("segundo original")), "migrado 2");

            var legacy = _app.BackupsOf(_path).Where(b => b.Kind == VaultBackupKind.LegacyV1).ToList();
            Assert.Equal(new[] { "primeiro original", "segundo original" }, legacy.Select(b => _app.NoteIn(b.Id)).Order());
            Assert.All(legacy, b => Assert.EndsWith(VaultBackupNaming.LegacySuffix, b.DisplayName));
        }

        [Fact]
        public void RetryingTheMigrationOfTheSameOldVault_KeepsASingleOriginal()
        {
            var profile = _app.CreateOldVault(_path);
            var original = File.ReadAllBytes(_path);
            _app.Files.FailWritesAfterBytes = 0;
            Assert.Throws<IOException>(() => _app.Edit(_path, profile, "migração 1"));
            File.WriteAllBytes(_path, original);
            _app.Files.FailWritesAfterBytes = null;

            _app.Edit(_path, profile, "migração 2");

            var backup = Assert.Single(_app.BackupsOf(_path));
            Assert.Equal(original, _app.Store.Read(backup));
        }

        [Fact]
        public void Favoriting_LeavesNoBackup()
        {
            var profile = _app.CreateVault(_path);
            _app.Advance(TimeSpan.FromHours(2));
            _app.Edit(_path, profile, "segunda");

            for (var i = 0; i < 5; i++)
                _app.Edit(_path, profile, $"favorito {i}", SaveOptions.Transient);

            Assert.Equal(new[] { "antes" }, _app.NotesBackedUpFor(_path));
            Assert.Empty(Directory.GetFiles(_app.BackupRoot, $"*{VaultBackupNaming.PendingSuffix}", SearchOption.AllDirectories));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(200)]
        public void FavoritingThatFails_LeavesABackupOfTheVault(int bytesWritten)
        {
            var profile = _app.CreateVault(_path);
            _app.Files.FailWritesAfterBytes = bytesWritten;

            Assert.Throws<IOException>(() => _app.Edit(_path, profile, "favorito", SaveOptions.Transient));

            Assert.Equal(new[] { "antes" }, _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void AFavoriteTheProviderStoredWrong_LeavesABackupOfTheVault()
        {
            var profile = _app.CreateVault(_path);
            _app.Files.CorruptingWrites = 1;

            _app.Edit(_path, profile, "favorito", SaveOptions.Transient);

            Assert.ThrowsAny<Exception>(() => _app.NoteIn(_path));
            Assert.Equal(new[] { "antes" }, _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void AFavoriteThatCannotBeReadBack_LeavesABackupOfTheVault()
        {
            var profile = _app.CreateVault(_path);
            _app.Files.DuringWrite = () => _app.Files.Unreadable = _path;

            _app.Edit(_path, profile, "favorito", SaveOptions.Transient);

            _app.Files.Unreadable = null;
            Assert.Equal("favorito", _app.NoteIn(_path));
            Assert.Equal(new[] { "antes" }, _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void TheAppDyingWhileFavoriting_LeavesABackupOnTheNextLaunch()
        {
            var profile = _app.CreateVault(_path);
            var dying = _app.NewProfileService(new SabotagedBackupStore(_app.Store) { DiesBeforeAbandon = true });
            _app.Files.FailWritesAfterBytes = 30;
            Assert.Throws<IOException>(() => dying.Save(_path, profile, VaultUnlockCode, SaveOptions.Transient));

            var afterRestart = _app.NewStore();

            var backup = Assert.Single(afterRestart.List());
            Assert.Equal(_path, backup.OriginLocation);
            Assert.EndsWith(VaultBackupNaming.RollingSuffix, backup.DisplayName);
            Assert.Equal("antes", _app.NoteIn(backup.Id));
        }

        private string BackupListPath =>
            Path.Combine(Assert.Single(Directory.GetDirectories(_app.BackupRoot)), "meta.json");

        [Fact]
        public void AFavoriteCutInTheMiddleWithNoSpaceLeftForTheBackupList_StillShowsTheGoodVersion()
        {
            var profile = _app.CreateVault(_path);
            _app.Advance(TimeSpan.FromHours(2));
            _app.Edit(_path, profile, "segunda");
            _app.Advance(TimeSpan.FromHours(2));
            var blocker = BackupListPath + ".tmp";
            _app.Files.DuringWrite = () => Directory.CreateDirectory(blocker);
            _app.Files.FailWritesAfterBytes = 30;
            Assert.Throws<IOException>(() => _app.Edit(_path, profile, "favorito", SaveOptions.Transient));
            Assert.DoesNotContain("12-00-00", File.ReadAllText(BackupListPath));

            var afterRestart = _app.NewStore().List();

            Assert.Equal(new[] { "antes", "segunda" }, afterRestart.OrderBy(b => b.CreatedAtUtc).Select(b => _app.NoteIn(b.Id)));
            Assert.All(afterRestart, b => Assert.Equal(_path, b.OriginLocation));
        }

        private void ForgetInTheList(VaultBackupInfo backup)
        {
            var list = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(BackupListPath))!;
            Assert.True(list["Entries"]!.AsObject().Remove(backup.DisplayName));
            File.WriteAllText(BackupListPath, list.ToJsonString());
        }

        [Fact]
        public void ABackupMissingFromTheList_IsPrunedInItsTurnAndNotBeforeOlderOnes()
        {
            var profile = Sample();
            profile.Settings.BackupRetentionCount = 3;
            _app.CreateVault(_path, profile);
            for (var i = 1; i <= 3; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                _app.Edit(_path, profile, $"edição {i}");
            }

            ForgetInTheList(_app.BackupsOf(_path)[^1]);
            Assert.Equal(new[] { "antes", "edição 1", "edição 2" }, _app.NotesBackedUpFor(_path));
            _app.Advance(TimeSpan.FromHours(2));
            _app.Edit(_path, profile, "edição 4");
            Assert.Equal(new[] { "edição 1", "edição 2", "edição 3" }, _app.NotesBackedUpFor(_path));

            ForgetInTheList(_app.BackupsOf(_path)[0]);
            _app.Advance(TimeSpan.FromHours(2));
            _app.Edit(_path, profile, "edição 5");
            Assert.Equal(new[] { "edição 2", "edição 3", "edição 4" }, _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void ABackupMissingFromTheList_IsNotReplacedByTheNextSavesOfTheBurst()
        {
            var profile = _app.CreateVault(_path);
            Burst(profile, saves: 3);
            var latest = _app.BackupsOf(_path)[^1];
            ForgetInTheList(latest);

            Burst(profile, saves: 3);

            Assert.Contains(_app.BackupsOf(_path), b => b.Id == latest.Id);
        }

        [Fact]
        public void OpeningTheRecoveryScreenWhileAFavoriteIsBeingSaved_DoesNotTurnItIntoABackup()
        {
            var profile = _app.CreateVault(_path);
            var listedDuringWrite = -1;
            _app.Files.DuringWrite = () => listedDuringWrite = _app.Store.List().Count;

            _app.Edit(_path, profile, "favorito", SaveOptions.Transient);

            Assert.Equal(0, listedDuringWrite);
            Assert.Empty(_app.Store.List());
        }

        [Fact]
        public void DeletingTheBackupsWhileAFavoriteIsBeingSaved_KeepsTheSafetyCopyOfAFailedWrite()
        {
            var profile = _app.CreateVault(_path);
            _app.Files.DuringWrite = () => _app.Store.DeleteAllFor(_path);
            _app.Files.FailWritesAfterBytes = 30;

            Assert.Throws<IOException>(() => _app.Edit(_path, profile, "favorito", SaveOptions.Transient));

            Assert.Equal(new[] { "antes" }, _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void TroubleTidyingUpTheBackups_DoesNotTurnASuccessfulSaveIntoAnError()
        {
            var profile = _app.CreateVault(_path);
            var app = _app.NewProfileService(new SabotagedBackupStore(_app.Store) { FailCommit = true });
            profile.Boxes[0].Obs = "gravada";

            app.Save(_path, profile, VaultUnlockCode);

            Assert.Equal("gravada", _app.NoteIn(_path));
            Assert.Equal(new[] { "antes" }, _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void WhenTheSafetyCopyCannotBeStored_NothingIsWritten()
        {
            var profile = _app.CreateVault(_path);
            var onDisk = File.ReadAllBytes(_path);
            var app = _app.NewProfileService(new SabotagedBackupStore(_app.Store) { FailStore = true });

            Assert.Throws<IOException>(() => app.Save(_path, profile, VaultUnlockCode));

            Assert.Equal(onDisk, File.ReadAllBytes(_path));
        }

        public static TheoryData<string> AwkwardVaultNames => new()
        {
            "Casa/Trabalho: 2026?",
            "a\\b*c\"d<e>f|g\th",
            new string('n', 300),
            string.Concat(Enumerable.Repeat("\U0001F510", 200)),
        };

        [Theory]
        [MemberData(nameof(AwkwardVaultNames))]
        public void AVaultWithANameThatCannotBeAFileName_SavesReopensAndKeepsBackupsThatOpen(string name)
        {
            var profile = _app.CreateVault(_path, Sample(name: name));

            for (var i = 1; i <= 3; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                _app.Edit(_path, profile, $"edição {i}");
            }

            Assert.Equal(name, _app.Vaults.Open(_path, VaultUnlockCode).Profile.Nome);
            Assert.Equal(new[] { "antes", "edição 1", "edição 2" }, _app.NotesBackedUpFor(_path));
            Assert.All(_app.BackupsOf(_path), b => Assert.Equal(name, b.VaultName));
        }

        [Theory]
        [MemberData(nameof(AwkwardVaultNames))]
        public void AnOldVaultOrAnInterruptedFavorite_WithSuchAName_IsBackedUpUnderTheRealName(string name)
        {
            var profile = _app.CreateOldVault(_path, Sample(name: name));
            _app.Edit(_path, profile, "migrado");
            _app.Advance(TimeSpan.FromHours(2));
            _app.Files.FailWritesAfterBytes = 30;
            Assert.Throws<IOException>(() => _app.Edit(_path, profile, "favorito", SaveOptions.Transient));

            var backups = _app.BackupsOf(_path);

            Assert.Equal(new[] { "antes", "migrado" }, backups.Select(b => _app.NoteIn(b.Id)));
            Assert.All(backups, b => Assert.Equal(name, b.VaultName));
        }

        [Theory]
        [InlineData("x")]
        [InlineData("xx")]
        [InlineData("xxx")]
        [InlineData("xxxx")]
        public void AVeryLongBackupName_FitsTheFileSystemWithoutCuttingACharacterInHalf(string start)
        {
            var name = start + string.Concat(Enumerable.Repeat("\U0001F510", 200));

            var fileName = VaultBackupNaming.BuildName($"{name}.GDSBX", VaultBackupNaming.RollingSuffix, _app.Now);

            var longest = $"{fileName} (9999){VaultBackupNaming.PendingSuffix}.tmp";
            Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(longest), 240, 255);
            var (kept, createdAt) = VaultBackupNaming.Parse(fileName);
            Assert.StartsWith(kept, name);
            Assert.False(char.IsHighSurrogate(kept[^1]));
            Assert.Equal(_app.Now, createdAt);
        }

        [Theory]
        [InlineData("Cofre da Ana - 2026 (casa) & [trabalho] 'ç' 100%")]
        [InlineData("fim com ponto. ")]
        public void ANameThatAlreadyWorked_KeepsTheSameBackupFileName(string name)
        {
            Assert.Equal(
                $"BKP - {name}.GDSBX.v1.bak",
                VaultBackupNaming.BuildName($"{name}.GDSBX", VaultBackupNaming.LegacySuffix));
        }

        // No Windows a versão anterior gravava um nome com ":" como fluxo alternativo de outro arquivo.
        [Fact]
        public void BackupsThePreviousVersionMadeWithAColonInTheName_AreStillListedAndOpen()
        {
            var profile = _app.CreateVault(_path, Sample(name: "Casa: 1"));
            _app.Advance(TimeSpan.FromHours(2));
            _app.Edit(_path, profile, "segunda");
            var current = Assert.Single(_app.BackupsOf(_path));
            var folder = Path.GetDirectoryName(current.Id)!;
            var oldName = VaultBackupNaming.Prefix + "Casa: 1.GDSBX - 2026-09-01 10-00-00.bak";
            File.WriteAllBytes(Path.Combine(folder, oldName), File.ReadAllBytes(current.Id));
            File.Delete(current.Id);
            var createdAt = _app.Now.AddDays(-1);
            File.WriteAllText(
                Path.Combine(folder, "meta.json"),
                JsonSerializer.Serialize(new
                {
                    OriginLocation = _path,
                    Entries = new Dictionary<string, object> { [oldName] = new { VaultName = "Casa: 1", Kind = 0, CreatedAtUtc = createdAt } },
                }));

            _app.Edit(_path, profile, "terceira");

            var backups = _app.BackupsOf(_path);
            Assert.Equal(new[] { "antes", "segunda" }, backups.Select(b => _app.NoteIn(b.Id)));
            Assert.Equal(oldName, backups[0].DisplayName);
        }

        [Theory]
        [InlineData("th-TH")]
        [InlineData("ar-SA")]
        [InlineData("en-US")]
        public void BackupNames_AreReadBackTheSameInAnyLanguageOfTheDevice(string culture)
        {
            var previous = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
                var createdAt = new DateTime(2026, 9, 2, 13, 4, 5, DateTimeKind.Utc);
                var name = VaultBackupNaming.BuildName("Meu - cofre.GDSBX", VaultBackupNaming.RollingSuffix, createdAt);

                Assert.Equal("BKP - Meu - cofre.GDSBX - 2026-09-02 13-04-05.bak", name);
                Assert.Equal(("Meu - cofre", (DateTime?)createdAt), VaultBackupNaming.Parse(name));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = previous;
            }
        }

        // Um diretório no lugar do arquivo temporário faz toda gravação da lista falhar, como o disco cheio.
        [Fact]
        public void TheAppDyingWhileFavoriting_WithNoRoomToUpdateTheList_StillShowsTheBackup()
        {
            _app.CreateVault(_path);
            var dying = _app.NewProfileService(new SabotagedBackupStore(_app.Store) { DiesBeforeAbandon = true });
            var profile = dying.Open(_path, VaultUnlockCode).Profile;
            _app.Files.FailWritesAfterBytes = 30;
            Assert.Throws<IOException>(() => dying.Save(_path, profile, VaultUnlockCode, SaveOptions.Transient));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(BackupListPath)!, $"*{VaultBackupNaming.PendingSuffix}"));
            var blocker = $"{BackupListPath}.tmp";
            Directory.CreateDirectory(blocker);
            var afterRestart = _app.NewStore();

            var first = Assert.Single(afterRestart.List());
            Assert.Equal("antes", _app.NoteIn(first.Id));
            Assert.Equal(first.Id, Assert.Single(afterRestart.List()).Id);
            Assert.Equal(first.Id, Assert.Single(_app.NewStore().List()).Id);

            Directory.Delete(blocker);
            var later = Assert.Single(_app.NewStore().List());
            Assert.Equal(first.Id, later.Id);
            Assert.Equal(_path, later.OriginLocation);
            Assert.False(later.IsForeign);
        }
    }
}
