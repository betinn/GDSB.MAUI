using GDSB.Domain.Entities;
using Xunit;
using static GDSB.Infrastructure.Tests.VaultHarness;

namespace GDSB.Infrastructure.Tests
{
    // "Salvar cópia do cofre em..." e "Testar cópia", com arquivos v1 e v2 de verdade.
    public sealed class VaultCopyServiceTests : IDisposable
    {
        private readonly VaultHarness _app = new();
        private readonly string _source;
        private readonly string _destination;

        public VaultCopyServiceTests()
        {
            _source = _app.PathOf();
            _destination = _app.PathOf("copia.gdsbx");
        }

        public void Dispose() => _app.Dispose();

        private VaultCopyResult Copy() => _app.Copy(_source, _destination, VaultUnlockCode);

        private static void AssertResult(VaultCopyStatus status, VaultCopyDestinationState state, VaultCopyResult result)
        {
            Assert.Equal(new VaultCopyResult(status, state), result);
            Assert.Equal(status is VaultCopyStatus.Copied or VaultCopyStatus.AlreadyUpToDate, result.Succeeded);
        }

        [Fact]
        public void ACopy_IsWrittenReadBackAndOpensWithTheSamePassword()
        {
            _app.CreateVault(_source);
            var vault = File.ReadAllBytes(_source);

            var result = Copy();

            AssertResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written, result);
            Assert.Equal(vault, File.ReadAllBytes(_destination));
            Assert.Equal(vault, File.ReadAllBytes(_source));
            Assert.Equal("antes", _app.NoteIn(_destination));
            Assert.Empty(_app.Store.List());
        }

        [Fact]
        public void ACopyOfAnOldVault_LeavesInTheCurrentFormatAndTheOriginalUntouched()
        {
            _app.CreateOldVault(_source);
            var original = File.ReadAllBytes(_source);

            var result = Copy();

            AssertResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written, result);
            Assert.Equal(original, File.ReadAllBytes(_source));
            Assert.False(_app.Vaults.Open(_destination, VaultUnlockCode).WasLegacyFormat);
            Assert.Equal("antes", _app.NoteIn(_destination));
        }

        [Fact]
        public void CopyingOverAnotherVault_KeepsThatVaultInTheBackupsFirst()
        {
            _app.CreateVault(_source);
            _app.CreateVault(_destination, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            var other = File.ReadAllBytes(_destination);

            var result = Copy();

            AssertResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written, result);
            var backup = Assert.Single(_app.BackupsOf(_destination));
            Assert.Equal(other, _app.Store.Read(backup));
            Assert.Equal("outro cofre", _app.NoteIn(backup.Id, OtherVaultUnlockCode));
        }

        private Profile CreateSourceKeeping(BackupRetentionMode mode, int amount)
        {
            var profile = Sample();
            profile.Settings.BackupRetentionMode = mode;
            profile.Settings.BackupRetentionCount = amount;
            profile.Settings.BackupRetentionDays = amount;
            _app.CreateVault(_source, profile);
            return profile;
        }

        private void EditAndCopyDaily(Profile profile, int times)
        {
            for (var i = 1; i <= times; i++)
            {
                _app.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
                _app.Edit(_source, profile, $"edição {i}");
                AssertResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written, Copy());
            }
        }

        private VaultBackupInfo BackupWith(byte[] content) =>
            Assert.Single(_app.BackupsOf(_destination), b => _app.Store.Read(b).SequenceEqual(content));

        [Theory]
        [InlineData(BackupRetentionMode.Count)]
        [InlineData(BackupRetentionMode.Days)]
        public void RepeatedCopiesOverAnotherVault_NeverPruneItAway(BackupRetentionMode mode)
        {
            var profile = CreateSourceKeeping(mode, 1);
            _app.CreateVault(_destination, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            var other = File.ReadAllBytes(_destination);
            Copy();

            EditAndCopyDaily(profile, 4);

            var backups = _app.BackupsOf(_destination);
            Assert.Equal(2, backups.Count);
            Assert.Equal("outro cofre", _app.NoteIn(BackupWith(other).Id, OtherVaultUnlockCode));
            Assert.Equal("edição 3", _app.NoteIn(backups[^1].Id));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnotherVaultThatWasCopiedOver_OnlyLeavesWhenThePersonDeletesIt(bool oldFormat)
        {
            CreateSourceKeeping(BackupRetentionMode.Count, 1);
            if (oldFormat)
                Legacy.LegacyV1FixtureBuilder.WriteV1File(_destination, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            else
                _app.CreateVault(_destination, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            var other = File.ReadAllBytes(_destination);
            Copy();

            _app.Store.DeleteAllFor(_destination);
            _app.Store.DeleteAllFor(_source);

            var backup = Assert.Single(_app.Store.List());
            Assert.Equal(other, _app.Store.Read(backup));
            Assert.Equal(oldFormat ? VaultBackupKind.LegacyV1 : VaultBackupKind.Rolling, backup.Kind);
            Assert.True(backup.IsForeign);

            _app.Store.Delete(backup);

            Assert.Empty(_app.Store.List());
        }

        [Fact]
        public void TheBackupOfAnotherVault_IsNamedAfterTheFileAndNotAfterTheVaultThatReplacedIt()
        {
            _app.CreateVault(_source);
            _app.CreateVault(_destination, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);

            Copy();

            Assert.Equal("copia", Assert.Single(_app.BackupsOf(_destination)).VaultName);
        }

        [Theory]
        [InlineData("lixo")]
        [InlineData(null)]
        public void ADamagedBackupList_DoesNotMakeAnotherVaultDisposable(string? damage)
        {
            var profile = CreateSourceKeeping(BackupRetentionMode.Count, 1);
            _app.CreateVault(_destination, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            var other = File.ReadAllBytes(_destination);
            Copy();
            var list = Path.Combine(Path.GetDirectoryName(BackupWith(other).Id)!, "meta.json");
            if (damage is null)
                File.Delete(list);
            else
                File.WriteAllText(list, damage);

            EditAndCopyDaily(profile, 3);
            _app.Store.DeleteAllFor(_destination);

            Assert.Equal(other, _app.Store.Read(BackupWith(other)));
        }

        // O histórico do outro cofre, feito neste mesmo aparelho, também é dele.
        [Fact]
        public void CopyingOverAVaultWithAnotherPassword_NeverPrunesNorDeletesItsHistory()
        {
            var profile = CreateSourceKeeping(BackupRetentionMode.Count, 1);
            var other = Sample("outro 1", "Outro");
            _app.CreateVault(_destination, other, OtherVaultUnlockCode);
            _app.Advance(TimeSpan.FromHours(2));
            other.Boxes[0].Obs = "outro 2";
            _app.Vaults.Save(_destination, other, OtherVaultUnlockCode);
            Copy();
            var theirs = _app.BackupsOf(_destination);

            EditAndCopyDaily(profile, 3);
            _app.Store.DeleteAllFor(_destination);

            Assert.Equal(
                new[] { "outro 1", "outro 2" },
                _app.BackupsOf(_destination).Select(b => _app.NoteIn(b.Id, OtherVaultUnlockCode)));
            Assert.Equal(theirs.Select(b => b.Id), _app.BackupsOf(_destination).Select(b => b.Id));
        }

        private string CopyOverAVaultWithHistory(Func<string, IDisposable?>? duringCopy = null)
        {
            var other = Sample("outro 1", "Outro");
            _app.CreateVault(_destination, other, OtherVaultUnlockCode);
            _app.Advance(TimeSpan.FromHours(2));
            other.Boxes[0].Obs = "outro 2";
            _app.Vaults.Save(_destination, other, OtherVaultUnlockCode);
            var history = Assert.Single(_app.BackupsOf(_destination)).Id;
            using (duringCopy?.Invoke(history))
                AssertResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written, Copy());

            return Path.GetDirectoryName(history)!;
        }

        [Fact]
        public void TheHistoryOfAnotherVault_StaysProtectedWhenTheBackupListIsLost()
        {
            var profile = CreateSourceKeeping(BackupRetentionMode.Count, 1);
            var folder = CopyOverAVaultWithHistory();
            File.Delete(Path.Combine(folder, "meta.json"));

            // A cópia passa a ser usada como cofre: as gravações podam pela retenção dela.
            for (var i = 1; i <= 3; i++)
            {
                _app.Advance(TimeSpan.FromDays(1));
                _app.Edit(_destination, profile, $"edição {i}");
            }

            _app.Store.DeleteAllFor(_destination);

            var left = _app.BackupsOf(_destination).Where(b => !Opens(b)).Select(b => _app.NoteIn(b.Id, OtherVaultUnlockCode));
            Assert.Equal(new[] { "outro 1", "outro 2" }, left.Order());
        }

        // No Windows um arquivo em uso não pode ser renomeado: a marca fica só no meta.json.
        [Fact]
        public void TheHistoryOfAnotherVault_IsProtectedEvenWhenItsFileIsInUse()
        {
            var profile = CreateSourceKeeping(BackupRetentionMode.Count, 1);
            CopyOverAVaultWithHistory(path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));

            EditAndCopyDaily(profile, 3);
            _app.Store.DeleteAllFor(_destination);

            Assert.Equal(
                new[] { "outro 1", "outro 2" },
                _app.BackupsOf(_destination).Select(b => _app.NoteIn(b.Id, OtherVaultUnlockCode)));
        }

        private bool Opens(VaultBackupInfo backup) =>
            _app.Copies.Test(backup.Id, VaultUnlockCode).Status == VaultCopyTestStatus.Opened;

        [Fact]
        public void ACopyThatFailsOverAnotherVault_LeavesItsHistoryProtected()
        {
            _app.CreateVault(_source);
            var other = Sample("outro 1", "Outro");
            _app.CreateVault(_destination, other, OtherVaultUnlockCode);
            _app.Advance(TimeSpan.FromHours(2));
            other.Boxes[0].Obs = "outro 2";
            _app.Vaults.Save(_destination, other, OtherVaultUnlockCode);
            _app.Files.CorruptingWrites = 1;
            Copy();

            _app.Store.DeleteAllFor(_destination);

            Assert.Equal(
                new[] { "outro 1", "outro 2" },
                _app.BackupsOf(_destination).Select(b => _app.NoteIn(b.Id, OtherVaultUnlockCode)));
        }

        // Com a senha nova a última cópia não abre mais, mas continua sendo deste cofre.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheLastCopyOfThisVaultWithTheOldPassword_IsNotTakenForAnotherVault(bool secondCopyWroteNothing)
        {
            var profile = CreateSourceKeeping(BackupRetentionMode.Count, 1);
            Copy();
            if (secondCopyWroteNothing)
                AssertResult(VaultCopyStatus.AlreadyUpToDate, VaultCopyDestinationState.Untouched, Copy());
            _app.Advance(TimeSpan.FromHours(2));
            _app.Vaults.Save(_source, profile, OtherVaultUnlockCode);

            var result = _app.Copy(_source, _destination, OtherVaultUnlockCode);

            AssertResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written, result);
            var backup = Assert.Single(_app.BackupsOf(_destination));
            Assert.Equal("antes", _app.NoteIn(backup.Id));
            Assert.Equal(profile.Nome, backup.VaultName);

            _app.Store.DeleteAllFor(_source);
            Assert.Empty(_app.Store.List());
        }

        [Fact]
        public void TheLastCopyOfAnotherVault_IsStillAnotherVault()
        {
            var profile = CreateSourceKeeping(BackupRetentionMode.Count, 1);
            var otherSource = _app.PathOf("outro.gdsbx");
            _app.CreateVault(otherSource, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            _app.Copy(otherSource, _destination, OtherVaultUnlockCode);
            var other = File.ReadAllBytes(_destination);
            Copy();

            EditAndCopyDaily(profile, 3);
            _app.Store.DeleteAllFor(_destination);
            _app.Store.DeleteAllFor(otherSource);

            Assert.Equal(other, _app.Store.Read(BackupWith(other)));
        }

        [Fact]
        public void DeletingTheOldBackupsOfAVault_ReachesTheOldVersionsOfItsCopiesOnly()
        {
            var profile = _app.CreateVault(_source);
            _app.CreateVault(_destination, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            Copy();
            EditAndCopyDaily(profile, 2);

            // Cópia que outro aparelho editou: abre com a senha, mas não foi este app que a gravou.
            var elsewhere = _app.PathOf("nuvem.gdsbx");
            _app.CreateVault(elsewhere, Sample("editada fora"));
            File.Copy(elsewhere, _destination, overwrite: true);
            EditAndCopyDaily(profile, 1);

            var independent = _app.PathOf("independente.gdsbx");
            _app.Edit(independent, _app.CreateVault(independent), "segunda");
            var current = File.ReadAllBytes(_destination);

            _app.Store.DeleteAllFor(_source);

            Assert.Empty(_app.BackupsOf(_source));
            Assert.Single(_app.BackupsOf(independent));
            var left = _app.BackupsOf(_destination);
            Assert.Equal(2, left.Count);
            Assert.Equal("outro cofre", _app.NoteIn(left[0].Id, OtherVaultUnlockCode));
            Assert.Equal("editada fora", _app.NoteIn(left[1].Id));
            Assert.Equal(current, File.ReadAllBytes(_destination));
        }

        // Duas pessoas copiando para o mesmo arquivo: as versões da primeira deixam de sair sozinhas.
        [Fact]
        public void OldVersionsOfACopyThatAnotherVaultReplaced_AreNoLongerDeletedOrPruned()
        {
            var otherSource = _app.PathOf("outro.gdsbx");
            var other = _app.CreateVault(otherSource, Sample("outro 1", "Outro"), OtherVaultUnlockCode);
            _app.Copy(otherSource, _destination, OtherVaultUnlockCode);
            _app.Advance(TimeSpan.FromHours(2));
            other.Boxes[0].Obs = "outro 2";
            _app.Vaults.Save(otherSource, other, OtherVaultUnlockCode);
            _app.Copy(otherSource, _destination, OtherVaultUnlockCode);
            var profile = CreateSourceKeeping(BackupRetentionMode.Count, 1);
            Copy();
            EditAndCopyDaily(profile, 3);

            _app.Store.DeleteAllFor(otherSource);
            _app.Store.DeleteAllFor(_source);

            Assert.Equal(
                new[] { "outro 1", "outro 2" },
                _app.BackupsOf(_destination).Select(b => _app.NoteIn(b.Id, OtherVaultUnlockCode)));
        }

        // Quem ocupa o lugar do cofre de outra pessoa não herda as cópias que ela tinha feito.
        [Fact]
        public void TheOldVersionsOfACopy_AreNotDeletedByWhoTookThePlaceOfTheOriginal()
        {
            var profile = _app.CreateVault(_source);
            Copy();
            EditAndCopyDaily(profile, 1);
            _app.CreateVault(_source, Sample("de quem chegou", "Outro"), OtherVaultUnlockCode);

            _app.Store.DeleteAllFor(_source);

            Assert.Equal(new[] { "antes" }, _app.NotesBackedUpFor(_destination));
            Assert.Equal(new[] { "antes", "edição 1" }, _app.NotesBackedUpFor(_source));
        }

        [Fact]
        public void ADestinationThatArrivesEmptyButIsNot_IsLeftAlone()
        {
            _app.CreateVault(_source);
            _app.CreateVault(_destination, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            var other = File.ReadAllBytes(_destination);
            _app.Files.ShownAsEmpty = _destination;

            AssertResult(VaultCopyStatus.DestinationUnreadable, VaultCopyDestinationState.Untouched, Copy());
            Assert.Equal(other, File.ReadAllBytes(_destination));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheEmptyFileThePickerCreates_ReceivesTheCopy(bool hidesSizes)
        {
            _app.CreateVault(_source);
            File.WriteAllBytes(_destination, Array.Empty<byte>());
            _app.Files.HidesSizes = hidesSizes;

            AssertResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written, Copy());
            Assert.Empty(_app.Store.List());
        }

        public enum LeftByThePicker
        {
            Empty,
            EmptyAndUnreadable,
            EmptyWithUnknownSize,
            ShownAsEmpty,
            WithContent,
        }

        [Theory]
        [InlineData(LeftByThePicker.Empty, VaultCopyDestinationState.Incomplete)]
        [InlineData(LeftByThePicker.EmptyAndUnreadable, VaultCopyDestinationState.Incomplete)]
        [InlineData(LeftByThePicker.EmptyWithUnknownSize, VaultCopyDestinationState.Untouched)]
        [InlineData(LeftByThePicker.ShownAsEmpty, VaultCopyDestinationState.Untouched)]
        [InlineData(LeftByThePicker.WithContent, VaultCopyDestinationState.Untouched)]
        public void WhenThereIsNothingToCopy_ItSaysWhetherAnEmptyFileWasLeftBehind(
            LeftByThePicker left, VaultCopyDestinationState expected)
        {
            _app.CreateVault(_source);
            var hasContent = left is LeftByThePicker.WithContent or LeftByThePicker.ShownAsEmpty;
            File.WriteAllText(_destination, hasContent ? "o que havia" : string.Empty);
            var onDisk = File.ReadAllBytes(_destination);
            _app.Files.HidesSizes = left == LeftByThePicker.EmptyWithUnknownSize;
            _app.Files.ShownAsEmpty = left == LeftByThePicker.ShownAsEmpty ? _destination : null;
            _app.Files.UnreadableNewDocument = left == LeftByThePicker.EmptyAndUnreadable ? _destination : null;

            var notOpened = _app.Copy(_source, _destination, OtherVaultUnlockCode);
            _app.Files.Unreadable = _source;
            var unreadable = Copy();

            AssertResult(VaultCopyStatus.SourceNotOpened, expected, notOpened);
            AssertResult(VaultCopyStatus.SourceUnreadable, expected, unreadable);
            Assert.Equal(onDisk, File.ReadAllBytes(_destination));
        }

        [Fact]
        public void CopyingAgainWithoutAnyChange_WritesNothing()
        {
            _app.CreateVault(_source);
            Copy();
            var writes = _app.Files.Writes;

            var result = Copy();

            AssertResult(VaultCopyStatus.AlreadyUpToDate, VaultCopyDestinationState.Untouched, result);
            Assert.Equal(writes, _app.Files.Writes);
            Assert.Empty(_app.Store.List());
        }

        // O seletor pode devolver o próprio cofre por outro endereço: não existe cópia nenhuma.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheVaultItselfUnderAnotherAddress_IsNeitherWrittenNorTakenForACopy(bool oldFormat)
        {
            if (oldFormat)
                _app.CreateOldVault(_source);
            else
                _app.CreateVault(_source);
            var vault = File.ReadAllBytes(_source);
            var writes = _app.Files.Writes;
            _app.Files.Alias = (_destination, _source);

            for (var attempt = 1; attempt <= 2; attempt++)
                AssertResult(VaultCopyStatus.MayBeTheVaultItself, VaultCopyDestinationState.Untouched, Copy());

            Assert.Equal(writes, _app.Files.Writes);
            Assert.Equal(vault, File.ReadAllBytes(_source));
            Assert.False(_app.Store.IsLastCopy(_destination, _source, vault));
            Assert.Empty(_app.Store.List());
        }

        [Theory]
        [InlineData(40, false)]
        [InlineData(200, false)]
        [InlineData(3, true)]
        [InlineData(40, true)]
        public void AnotherVaultDeliveredOnlyInPart_IsNotTouchedAndThePieceIsNotTakenForABackup(int delivered, bool hidesSizes)
        {
            _app.CreateVault(_source);
            _app.CreateVault(_destination, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            var other = File.ReadAllBytes(_destination);
            _app.Files.CutShort = (_destination, delivered);
            _app.Files.HidesSizes = hidesSizes;

            AssertResult(VaultCopyStatus.DestinationUnreadable, VaultCopyDestinationState.Untouched, Copy());

            Assert.Equal(other, File.ReadAllBytes(_destination));
            Assert.Empty(_app.Store.List());
        }

        [Fact]
        public void ADestinationThatReallyIsCutShort_IsKeptInTheBackupsAndReceivesTheCopy()
        {
            _app.CreateVault(_source);
            _app.CreateVault(_destination, Sample("outro cofre", "Outro"), OtherVaultUnlockCode);
            var piece = File.ReadAllBytes(_destination)[..40];
            File.WriteAllBytes(_destination, piece);

            AssertResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written, Copy());

            Assert.True(BackupWith(piece).IsForeign);
        }

        // Muita gente usa a mesma senha em dois cofres.
        [Theory]
        [InlineData(BackupRetentionMode.Count)]
        [InlineData(BackupRetentionMode.Days)]
        public void RepeatedCopiesOverAnotherVaultWithTheSamePassword_NeverTakeItAway(BackupRetentionMode mode)
        {
            var profile = CreateSourceKeeping(mode, 1);
            var theirs = Sample("outro 1", "Outro");
            theirs.Settings.BackupRetentionCount = 1;
            _app.CreateVault(_destination, theirs);
            _app.Advance(TimeSpan.FromHours(2));
            _app.Edit(_destination, theirs, "outro 2");
            var other = File.ReadAllBytes(_destination);
            Copy();

            EditAndCopyDaily(profile, 4);
            _app.Store.DeleteAllFor(_destination);
            _app.Store.DeleteAllFor(_source);

            Assert.Equal(new[] { "outro 1", "outro 2" }, _app.NotesBackedUpFor(_destination));
            var backup = BackupWith(other);
            Assert.True(backup.IsForeign);
            Assert.Equal("Outro", backup.VaultName);
        }

        [Theory]
        [InlineData("cofre.gdsbx")]
        [InlineData("COFRE.GDSBX")]
        [InlineData("./cofre.gdsbx")]
        public void CopyingTheVaultOntoItself_IsRefused(string destination)
        {
            _app.CreateOldVault(_source);
            var original = File.ReadAllBytes(_source);

            var result = _app.Copy(_source, Path.Combine(Path.GetDirectoryName(_source)!, destination), VaultUnlockCode);

            AssertResult(VaultCopyStatus.SameAsSource, VaultCopyDestinationState.Untouched, result);
            Assert.Equal(original, File.ReadAllBytes(_source));
            Assert.Equal(0, _app.Files.Writes);
        }

        [Fact]
        public void ACopyThatStoresTheWrongBytes_IsReportedAndTheOldContentComesBack()
        {
            _app.CreateVault(_source);
            File.WriteAllText(_destination, "o que havia");
            _app.Files.CorruptingWrites = 1;

            var result = Copy();

            AssertResult(VaultCopyStatus.VerificationFailed, VaultCopyDestinationState.PreviousContentKept, result);
            Assert.Equal("o que havia", File.ReadAllText(_destination));
            Assert.Equal("antes", _app.NoteIn(_source));
        }

        [Fact]
        public void ACopyCutInTheMiddle_PutsTheOldContentBack()
        {
            _app.CreateVault(_source);
            _app.CreateVault(_destination, Sample("cópia velha"));
            var previous = File.ReadAllBytes(_destination);
            _app.Files.FailWritesAfterBytes = 40;
            _app.Files.FailingWrites = 1;

            var result = Copy();

            AssertResult(VaultCopyStatus.WriteFailed, VaultCopyDestinationState.PreviousContentKept, result);
            Assert.Equal(previous, File.ReadAllBytes(_destination));
        }

        [Fact]
        public void WhenTheOldContentCannotBePutBack_ItSaysSoAndTheBackupHasIt()
        {
            _app.CreateVault(_source);
            var vault = File.ReadAllBytes(_source);
            _app.CreateVault(_destination, Sample("cópia velha"));
            _app.Files.FailWritesAfterBytes = 40;

            var result = Copy();

            AssertResult(VaultCopyStatus.WriteFailed, VaultCopyDestinationState.Incomplete, result);
            var backup = Assert.Single(_app.BackupsOf(_destination));
            Assert.Equal("cópia velha", _app.NoteIn(backup.Id));
            Assert.Equal(vault, File.ReadAllBytes(_source));
        }

        [Fact]
        public void ABrandNewDestinationThatStoresTheWrongBytes_IsReportedAsIncomplete()
        {
            _app.CreateVault(_source);
            _app.Files.CorruptingWrites = 1;

            AssertResult(VaultCopyStatus.VerificationFailed, VaultCopyDestinationState.Incomplete, Copy());
        }

        [Fact]
        public void ANewDocumentTheProviderCannotReadYet_ReceivesTheCopy()
        {
            _app.CreateVault(_source);
            File.WriteAllBytes(_destination, Array.Empty<byte>());
            _app.Files.UnreadableNewDocument = _destination;

            AssertResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written, Copy());
            Assert.Equal("antes", _app.NoteIn(_destination));
        }

        [Fact]
        public void ADestinationThatCannotBeRead_IsLeftAlone()
        {
            _app.CreateVault(_source);
            File.WriteAllText(_destination, "o que havia");
            _app.Files.Unreadable = _destination;
            var writes = _app.Files.Writes;

            AssertResult(VaultCopyStatus.DestinationUnreadable, VaultCopyDestinationState.Untouched, Copy());
            Assert.Equal(writes, _app.Files.Writes);
        }

        [Fact]
        public void WhenTheDestinationContentCannotBeBackedUp_NothingIsWritten()
        {
            _app.CreateVault(_source);
            File.WriteAllText(_destination, "o que havia");
            var copies = _app.NewCopyService(new SabotagedBackupStore(_app.Store) { FailStore = true });

            var result = _app.Copy(_source, _destination, copies: copies);

            AssertResult(VaultCopyStatus.BackupFailed, VaultCopyDestinationState.Untouched, result);
            Assert.Equal("o que havia", File.ReadAllText(_destination));
        }

        [Fact]
        public void AVaultThatDoesNotOpenOrCannotBeRead_IsNotCopied()
        {
            _app.CreateVault(_source);

            var wrongPassword = _app.Copy(_source, _destination, OtherVaultUnlockCode);
            _app.Files.Unreadable = _source;
            var unreadable = Copy();

            AssertResult(VaultCopyStatus.SourceNotOpened, VaultCopyDestinationState.Untouched, wrongPassword);
            AssertResult(VaultCopyStatus.SourceUnreadable, VaultCopyDestinationState.Untouched, unreadable);
            Assert.False(File.Exists(_destination));
        }

        [Fact]
        public void AnItemSentToTheTrashByAnotherDeviceAfterOpening_IsNotCopiedAsIfNothingChanged()
        {
            _app.CreateVault(_source);
            var opened = _app.Vaults.Open(_source, VaultUnlockCode).Profile;
            var otherDevice = _app.NewOtherDevice();
            var there = otherDevice.Open(_source, VaultUnlockCode);
            there.Profile.Boxes[0].ExcluidoEm = _app.Now;
            otherDevice.Save(
                _source, there.Profile, VaultUnlockCode, new SaveOptions { ExpectedSignature = there.Signature });

            var result = _app.Copies.Copy(_source, _destination, VaultUnlockCode, opened);

            AssertResult(VaultCopyStatus.SourceChanged, VaultCopyDestinationState.Untouched, result);
            Assert.False(File.Exists(_destination));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TestingACopy_SaysItOpensWithTheNameAndItemCount_WithoutWriting(bool oldFormat)
        {
            if (oldFormat)
                _app.CreateOldVault(_source);
            else
                _app.CreateVault(_source);
            var onDisk = File.ReadAllBytes(_source);
            var writes = _app.Files.Writes;

            var result = _app.Copies.Test(_source, VaultUnlockCode);

            var kind = oldFormat ? VaultFileKind.LegacyV1 : VaultFileKind.CurrentV2;
            Assert.Equal(new VaultCopyTestResult(VaultCopyTestStatus.Opened, kind, "Cofre de teste", 2), result);
            Assert.Equal(onDisk, File.ReadAllBytes(_source));
            Assert.Equal(writes, _app.Files.Writes);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TestingACopyWithTheWrongPassword_SaysItDidNotOpen(bool oldFormat)
        {
            if (oldFormat)
                _app.CreateOldVault(_source);
            else
                _app.CreateVault(_source);

            var result = _app.Copies.Test(_source, OtherVaultUnlockCode);

            Assert.Equal(VaultCopyTestStatus.WrongPasswordOrCorrupt, result.Status);
            Assert.Null(result.VaultName);
        }

        [Theory]
        [InlineData(3, VaultCopyTestStatus.IncompatibleFile, VaultFileKind.Truncated)]
        [InlineData(40, VaultCopyTestStatus.IncompatibleFile, VaultFileKind.Truncated)]
        [InlineData(0, VaultCopyTestStatus.IncompatibleFile, VaultFileKind.Empty)]
        [InlineData(120, VaultCopyTestStatus.WrongPasswordOrCorrupt, VaultFileKind.CurrentV2)]
        public void TestingATruncatedCopy_SaysItDoesNotOpen(int length, VaultCopyTestStatus status, VaultFileKind kind)
        {
            _app.CreateVault(_source);
            File.WriteAllBytes(_source, File.ReadAllBytes(_source)[..length]);

            var result = _app.Copies.Test(_source, VaultUnlockCode);

            Assert.Equal(new VaultCopyTestResult(status, kind), result);
        }

        [Fact]
        public void TestingSomethingThatIsNotAVaultOrIsNotThere_SaysWhich()
        {
            File.WriteAllText(_source, "lista de compras");

            Assert.Equal(
                new VaultCopyTestResult(VaultCopyTestStatus.IncompatibleFile, VaultFileKind.NotAVault),
                _app.Copies.Test(_source, VaultUnlockCode));
            Assert.Equal(
                new VaultCopyTestResult(VaultCopyTestStatus.Unreadable),
                _app.Copies.Test(_destination, VaultUnlockCode));
        }

        public enum TestedFile
        {
            CopyMadeByTheApp,
            DuplicateFromOutside,
            VaultItself,
            OtherContent,
        }

        [Theory]
        [InlineData(TestedFile.CopyMadeByTheApp, false)]
        [InlineData(TestedFile.DuplicateFromOutside, true)]
        [InlineData(TestedFile.VaultItself, true)]
        [InlineData(TestedFile.OtherContent, false)]
        public void TestingACopyAgainstTheOpenVault_WarnsWhenItMayBeTheVaultItself(TestedFile tested, bool expected)
        {
            _app.CreateVault(_source);
            if (tested == TestedFile.CopyMadeByTheApp)
                Assert.Equal(VaultCopyStatus.Copied, _app.Copy(_source, _destination).Status);
            else if (tested == TestedFile.DuplicateFromOutside)
                File.Copy(_source, _destination);
            else if (tested == TestedFile.OtherContent)
                _app.CreateVault(_destination);

            var location = tested == TestedFile.VaultItself ? _source : _destination;
            var result = _app.Copies.Test(location, VaultUnlockCode, _source);

            Assert.Equal(VaultCopyTestStatus.Opened, result.Status);
            Assert.Equal(expected, result.MayBeTheVaultItself);
            Assert.False(_app.Copies.Test(location, VaultUnlockCode).MayBeTheVaultItself);
            Assert.False(_app.Copies.Test(location, OtherVaultUnlockCode, _source).MayBeTheVaultItself);
        }

        [Fact]
        public void TestingACopyWhenTheOpenVaultCannotBeRead_DoesNotWarn()
        {
            _app.CreateVault(_source);
            File.Copy(_source, _destination);
            _app.Files.Unreadable = _source;

            var result = _app.Copies.Test(_destination, VaultUnlockCode, _source);

            Assert.Equal(VaultCopyTestStatus.Opened, result.Status);
            Assert.False(result.MayBeTheVaultItself);
        }

        public enum SystemAnswer
        {
            SameFile,
            DifferentFiles,
            Unknown,
            Fails,
        }

        private void SystemAnswers(SystemAnswer answer) =>
            _app.Files.SameFileAnswer = (_, _) => answer switch
            {
                SystemAnswer.SameFile => true,
                SystemAnswer.DifferentFiles => false,
                SystemAnswer.Unknown => null,
                _ => throw new InvalidOperationException("o sistema não respondeu"),
            };

        // O Android dá um endereço ao criar a cópia e outro ao escolhê-la: o registro não a reconhece.
        [Theory]
        [InlineData(SystemAnswer.SameFile, true)]
        [InlineData(SystemAnswer.DifferentFiles, false)]
        [InlineData(SystemAnswer.Unknown, true)]
        [InlineData(SystemAnswer.Fails, true)]
        public void TestingACopyUnderAnotherAddress_FollowsWhatTheSystemSays(SystemAnswer answer, bool expected)
        {
            const string PickedAddress = "content://downloads/document/msf:1000284429";
            _app.CreateVault(_source);
            Assert.Equal(VaultCopyStatus.Copied, Copy().Status);
            _app.Files.Alias = (PickedAddress, _destination);
            SystemAnswers(answer);

            var result = _app.Copies.Test(PickedAddress, VaultUnlockCode, _source);

            Assert.Equal(VaultCopyTestStatus.Opened, result.Status);
            Assert.Equal(expected, result.MayBeTheVaultItself);
        }

        [Theory]
        [InlineData(SystemAnswer.SameFile, true)]
        [InlineData(SystemAnswer.DifferentFiles, false)]
        [InlineData(SystemAnswer.Unknown, false)]
        [InlineData(SystemAnswer.Fails, false)]
        public void TestingAKnownCopy_OnlyWarnsWhenTheSystemProvesItIsTheVault(SystemAnswer answer, bool expected)
        {
            _app.CreateVault(_source);
            Assert.Equal(VaultCopyStatus.Copied, Copy().Status);
            SystemAnswers(answer);

            var result = _app.Copies.Test(_destination, VaultUnlockCode, _source);

            Assert.Equal(VaultCopyTestStatus.Opened, result.Status);
            Assert.Equal(expected, result.MayBeTheVaultItself);
        }

        [Theory]
        [InlineData(SystemAnswer.DifferentFiles)]
        [InlineData(SystemAnswer.Unknown)]
        public void TestingOtherContent_DoesNotWarnWithoutProofThatItIsTheVault(SystemAnswer answer)
        {
            _app.CreateVault(_source);
            _app.CreateVault(_destination);
            SystemAnswers(answer);

            var result = _app.Copies.Test(_destination, VaultUnlockCode, _source);

            Assert.Equal(VaultCopyTestStatus.Opened, result.Status);
            Assert.False(result.MayBeTheVaultItself);
        }

        // Um sincronizador pode regravar o cofre, ou tirá-lo do alcance, entre as duas leituras.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TestingTheVaultItself_WarnsEvenWhenItsContentCannotBeCompared(bool openVaultIsUnreadable)
        {
            _app.CreateVault(_source);
            _app.CreateVault(_destination);
            _app.Files.Unreadable = openVaultIsUnreadable ? _source : null;
            SystemAnswers(SystemAnswer.SameFile);

            var result = _app.Copies.Test(_destination, VaultUnlockCode, _source);

            Assert.Equal(VaultCopyTestStatus.Opened, result.Status);
            Assert.True(result.MayBeTheVaultItself);
        }

        // Um provedor que entrega o destino vazio engana a comparação de conteúdo: aí só saber que é o
        // mesmo arquivo impede a gravação sobre o cofre.
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void CopyingOntoTheVaultUnderAnotherAddress_IsRefusedBeforeAnythingIsWritten(bool oldFormat, bool shownAsEmpty)
        {
            if (oldFormat)
                _app.CreateOldVault(_source);
            else
                _app.CreateVault(_source);
            var vault = File.ReadAllBytes(_source);
            var writes = _app.Files.Writes;
            _app.Files.Alias = (_destination, _source);
            _app.Files.HidesSizes = shownAsEmpty;
            _app.Files.ShownAsEmpty = shownAsEmpty ? _destination : null;
            SystemAnswers(SystemAnswer.SameFile);

            AssertResult(VaultCopyStatus.SameAsSource, VaultCopyDestinationState.Untouched, Copy());

            Assert.Equal(writes, _app.Files.Writes);
            Assert.Equal(vault, File.ReadAllBytes(_source));
            Assert.Empty(_app.Store.List());
        }

        [Theory]
        [InlineData(SystemAnswer.SameFile, VaultCopyStatus.SameAsSource)]
        [InlineData(SystemAnswer.DifferentFiles, VaultCopyStatus.AlreadyUpToDate)]
        [InlineData(SystemAnswer.Unknown, VaultCopyStatus.MayBeTheVaultItself)]
        [InlineData(SystemAnswer.Fails, VaultCopyStatus.MayBeTheVaultItself)]
        public void CopyingOverAnIdenticalUnknownFile_FollowsWhatTheSystemSays(SystemAnswer answer, VaultCopyStatus expected)
        {
            _app.CreateVault(_source);
            File.Copy(_source, _destination);
            var vault = File.ReadAllBytes(_source);
            var writes = _app.Files.Writes;
            SystemAnswers(answer);

            AssertResult(expected, VaultCopyDestinationState.Untouched, Copy());

            Assert.Equal(writes, _app.Files.Writes);
            Assert.Equal(vault, File.ReadAllBytes(_source));
            Assert.Equal(vault, File.ReadAllBytes(_destination));
        }

        [Theory]
        [InlineData(SystemAnswer.DifferentFiles)]
        [InlineData(SystemAnswer.Unknown)]
        [InlineData(SystemAnswer.Fails)]
        public void WithoutProofThatItIsTheVault_TheCopyIsMade(SystemAnswer answer)
        {
            _app.CreateVault(_source);
            var vault = File.ReadAllBytes(_source);
            SystemAnswers(answer);

            AssertResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written, Copy());
            AssertResult(VaultCopyStatus.AlreadyUpToDate, VaultCopyDestinationState.Untouched, Copy());

            Assert.Equal(vault, File.ReadAllBytes(_source));
            Assert.Equal(vault, File.ReadAllBytes(_destination));
        }

        [Theory]
        [InlineData("cofre.gdsbx", true)]
        [InlineData("COFRE.GDSBX", true)]
        [InlineData("./cofre.gdsbx", true)]
        [InlineData("copia.gdsbx", null)]
        public void LocalFileSystem_OnlyProvesThatEqualPathsAreTheSameFile(string name, bool? expected)
        {
            var disk = new LocalFileSystem();
            var other = $"{Path.GetDirectoryName(_source)}/{name}";

            Assert.Equal(expected, disk.IsSameFile(_source, other));
            Assert.Equal(expected, disk.IsSameFile(other, _source));
            Assert.Null(disk.IsSameFile(_source, string.Empty));
            Assert.Null(disk.IsSameFile(null!, _source));
            Assert.Null(disk.IsSameFile(_source, "cofre\0.gdsbx"));
        }
    }
}
