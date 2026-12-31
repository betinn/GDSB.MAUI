using System.Text.Json;
using System.Text.Json.Nodes;
using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Infrastructure.Backup;
using Xunit;
using static GDSB.Infrastructure.Tests.VaultHarness;

namespace GDSB.Infrastructure.Tests
{
    // De quem são os backups de um endereço: o que serve de prova, e o que acontece sem ela.
    public sealed class VaultHistoryOwnershipTests : IDisposable
    {
        private const string NewVaultUnlockCode = "senha-trocada-789012";

        private readonly VaultHarness _app = new();
        private readonly string _path;
        private readonly string _destination;
        private readonly string _elsewhere;

        public VaultHistoryOwnershipTests()
        {
            _path = _app.PathOf();
            _destination = _app.PathOf("copia.gdsbx");
            _elsewhere = _app.PathOf("de-fora.gdsbx");
        }

        public void Dispose() => _app.Dispose();

        private static Profile VaultOf(string owner, int retention = 100) => new()
        {
            Nome = "Meu Cofre",
            Boxes = [new() { BoxName = "Banco", User = owner, Pass = $"banco-{owner}", Obs = "criado" }],
            Settings = new VaultSettings { BackupRetentionCount = retention },
        };

        private void EditEveryTwoHours(
            ProfileFileService vaults, Profile profile, int times, string label = "edição", string code = VaultUnlockCode)
        {
            for (var i = 1; i <= times; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                profile.Boxes[0].Obs = $"{label} {i}";
                vaults.Save(_path, profile, code);
            }
        }

        private Profile CreateWithHistory(int retention, int edits)
        {
            var profile = _app.CreateVault(_path, VaultOf("ana", retention));
            EditEveryTwoHours(_app.Vaults, profile, edits);
            return profile;
        }

        // Grava em outro lugar, sem este aparelho saber, e põe o resultado por cima do arquivo.
        private void ReplaceFromOutside(string location, Profile profile, string code = VaultUnlockCode)
        {
            _app.NewProfileService(new FileSystemVaultBackupStore(_app.PathOf("backups-de-fora")))
                .Save(_elsewhere, profile, code, SaveOptions.NewFile);
            File.WriteAllBytes(location, File.ReadAllBytes(_elsewhere));
        }

        private string ListPathOf(string location) => Path.Combine(
            _app.BackupRoot,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(location))),
            "meta.json");

        private sealed record PublishedList(string OriginLocation, Dictionary<string, PublishedEntry> Entries);

        private sealed record PublishedEntry(string VaultName, VaultBackupKind Kind, DateTime CreatedAtUtc);

        // A versão 1.1.0 lê a lista, ignora o que não conhece e a grava sem isso.
        private void RewriteTheListAsThePublishedVersionDoes()
        {
            var list = JsonSerializer.Deserialize<PublishedList>(File.ReadAllText(ListPathOf(_path)))!;
            Assert.Equal(_path, list.OriginLocation);
            File.WriteAllText(ListPathOf(_path), JsonSerializer.Serialize(list));
        }

        private List<bool> ForeignMarks(string location) => _app.BackupsOf(location).Select(b => b.IsForeign).ToList();

        [Fact]
        public void AfterUpdatingTheApp_TheSameVaultKeepsItsHistoryAndRetention_EvenWithItsOnlyItemChanged()
        {
            CreateWithHistory(retention: 3, edits: 5);
            RewriteTheListAsThePublishedVersionDoes();
            var vaults = _app.NewProfileService(_app.NewStore());

            var profile = vaults.Open(_path, VaultUnlockCode).Profile;
            vaults.Open(_path, VaultUnlockCode);
            Assert.Equal(new[] { "edição 2", "edição 3", "edição 4" }, _app.NotesBackedUpFor(_path));

            // Nada em comum com os backups: quem prova é o que o cofre tinha ao ser aberto.
            profile.Boxes[0].Pass = "trocada";
            EditEveryTwoHours(vaults, profile, 2, "nova");

            Assert.Equal(new[] { "edição 4", "edição 5", "nova 1" }, _app.NotesBackedUpFor(_path));
            Assert.DoesNotContain(true, ForeignMarks(_path));
        }

        [Fact]
        public void AfterUpdatingTheApp_AnotherVaultOnThatAddressDoesNotTakeTheBackupsAway()
        {
            CreateWithHistory(retention: 100, edits: 3);
            RewriteTheListAsThePublishedVersionDoes();
            ReplaceFromOutside(_path, VaultOf("bia", retention: 1));
            var vaults = _app.NewProfileService(_app.NewStore());

            EditEveryTwoHours(vaults, vaults.Open(_path, VaultUnlockCode).Profile, 3);

            Assert.Equal(new[] { "criado", "edição 1", "edição 2" }, _app.NotesBackedUpFor(_path).Take(3));
        }

        [Fact]
        public void ChangingTheMasterPasswordRightAfterUpdating_StillDeletesTheOldBackupsWhenAsked()
        {
            CreateWithHistory(retention: 100, edits: 3);
            RewriteTheListAsThePublishedVersionDoes();
            var store = _app.NewStore();
            var vaults = _app.NewProfileService(store);
            var profile = vaults.Open(_path, VaultUnlockCode).Profile;

            vaults.ProveBackups(_path, profile, VaultUnlockCode);
            vaults.Save(_path, profile, NewVaultUnlockCode, SaveOptions.Keep);
            Assert.DoesNotContain(true, ForeignMarks(_path));
            store.DeleteAllFor(_path);

            Assert.Empty(store.List());
        }

        // Os backups não abrem com a senha nova: a prova é o que ficou registrado da última gravação.
        [Fact]
        public void AfterChangingTheMasterPasswordAndRestarting_TheHistoryIsStillOfTheSameVault()
        {
            var profile = CreateWithHistory(retention: 3, edits: 4);
            _app.Vaults.Save(_path, profile, NewVaultUnlockCode, SaveOptions.Keep);
            var vaults = _app.NewProfileService(_app.NewStore());

            EditEveryTwoHours(vaults, vaults.Open(_path, NewVaultUnlockCode).Profile, 1, code: NewVaultUnlockCode);

            Assert.Equal(new[] { false, false, false }, ForeignMarks(_path));
        }

        [Fact]
        public void AFileReplacedWhileTheMasterPasswordIsChanged_StaysInTheBackupsEvenWhenDeletingTheOldOnes()
        {
            var profile = CreateWithHistory(retention: 1, edits: 2);
            _app.Vaults.Open(_path, VaultUnlockCode);
            var theirs = VaultOf("ana");
            theirs.Boxes[0].Obs = "do outro aparelho";
            ReplaceFromOutside(_path, theirs);

            _app.Vaults.Save(_path, profile, NewVaultUnlockCode, SaveOptions.Keep);
            _app.Store.DeleteAllFor(_path);

            Assert.Equal(new[] { "do outro aparelho" }, _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void AVersionFromAnotherDevice_IsSparedWhenDeletingTheBackupsButNotByTheRetention()
        {
            var profile = CreateWithHistory(retention: 2, edits: 2);
            var theirs = VaultOf("ana");
            theirs.Boxes[0].Obs = "do outro aparelho";
            ReplaceFromOutside(_path, theirs);
            EditEveryTwoHours(_app.Vaults, profile, 1, "minha");

            _app.Store.DeleteAllFor(_path);
            Assert.Equal(new[] { "do outro aparelho" }, _app.NotesBackedUpFor(_path));
            Assert.Equal(new[] { false }, ForeignMarks(_path));

            EditEveryTwoHours(_app.Vaults, profile, 2, "depois");

            Assert.Equal(new[] { "minha 1", "depois 1" }, _app.NotesBackedUpFor(_path));
        }

        [Theory]
        [InlineData(VaultUnlockCode)]
        [InlineData(OtherVaultUnlockCode)]
        public void AnotherVaultThatReplacedTheOpenOne_IsKeptWhenTheOpenOneIsSaved(string code)
        {
            var profile = CreateWithHistory(retention: 1, edits: 2);
            ReplaceFromOutside(_path, VaultOf("bia"), code);
            var other = File.ReadAllBytes(_path);

            EditEveryTwoHours(_app.Vaults, profile, 4, "minha");

            var backups = _app.BackupsOf(_path);
            Assert.Equal(new[] { true, false }, backups.Select(b => b.IsForeign));
            Assert.Equal(other, _app.Store.Read(backups[0]));
            Assert.Equal("minha 3", _app.NoteIn(backups[1].Id));
        }

        // A sincronização troca o arquivo e depois o devolve: o conteúdo conhecido volta, mas não é dele que
        // saiu o cofre que está na tela.
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void AFileThatComesBackWhileAnotherVaultIsOpen_StaysWithItsHistory(bool restarts, bool checksThePassword)
        {
            CreateWithHistory(retention: 100, edits: 2);
            var original = File.ReadAllBytes(_path);
            ReplaceFromOutside(_path, VaultOf("bia", retention: 1));
            var vaults = restarts ? _app.NewProfileService(_app.NewStore()) : _app.Vaults;
            var open = vaults.Open(_path, VaultUnlockCode).Profile;
            File.WriteAllBytes(_path, original);
            if (checksThePassword)
                vaults.Open(_path, VaultUnlockCode);

            EditEveryTwoHours(vaults, open, 4, "bia");
            _app.Store.DeleteAllFor(_path);

            Assert.Equal(new[] { "criado", "edição 1", "edição 2" }, _app.NotesBackedUpFor(_path));
        }

        // O único item mudou e o arquivo também: nada em comum, mas foi este o cofre aberto dali.
        [Fact]
        public void TheOpenVaultWithItsOnlyItemChanged_IsStillTheOwnerWhenTheFileChangesOutside()
        {
            CreateWithHistory(retention: 2, edits: 2);
            var vaults = _app.NewProfileService(_app.NewStore());
            var open = vaults.Open(_path, VaultUnlockCode).Profile;
            open.Boxes[0].Pass = "trocada aqui";
            ReplaceFromOutside(_path, VaultOf("ana"));

            EditEveryTwoHours(vaults, open, 3);

            Assert.Equal(new[] { "edição 1", "edição 2" }, _app.BackupsOf(_path).Where(b => !b.IsForeign).Select(b => _app.NoteIn(b.Id)));
        }

        [Fact]
        public void RestoringAVaultOverAnotherThatTookItsFile_KeepsTheOtherOneAndTheHistory()
        {
            CreateWithHistory(retention: 1, edits: 2);
            var backup = Assert.Single(_app.BackupsOf(_path));
            ReplaceFromOutside(_path, VaultOf("bia"));
            var other = File.ReadAllBytes(_path);
            var restored = _app.Vaults.Open(backup.Id, VaultUnlockCode).Profile;

            _app.Vaults.Save(_path, restored, VaultUnlockCode, SaveOptions.RestoreOverItself);
            Assert.Equal(new[] { false, true }, ForeignMarks(_path));
            EditEveryTwoHours(_app.Vaults, restored, 3);

            Assert.Contains(_app.BackupsOf(_path), b => _app.Store.Read(b).SequenceEqual(other));
        }

        // Versões anteriores do app misturavam os dois cofres na mesma lista.
        [Fact]
        public void RestoringFromAListWhoseLatestBackupsAreOfAnotherVault_ProtectsThoseOfTheOther()
        {
            CreateWithHistory(retention: 100, edits: 2);
            var ofTheFirst = _app.BackupsOf(_path)[^1];
            var newcomer = VaultOf("bia");
            ReplaceFromOutside(_path, newcomer);
            _app.Advance(TimeSpan.FromHours(2));
            _app.Store.Store(_path, "Meu Cofre", File.ReadAllBytes(_path), VaultBackupKind.Rolling, BackupStoreMode.Keep);
            RewriteTheListAsThePublishedVersionDoes();
            var ofTheOther = File.ReadAllBytes(_path);
            var vaults = _app.NewProfileService(_app.NewStore());
            var restored = vaults.Open(ofTheFirst.Id, VaultUnlockCode).Profile;
            restored.Settings.BackupRetentionCount = 1;

            vaults.Save(_path, restored, VaultUnlockCode, SaveOptions.RestoreOverItself);
            EditEveryTwoHours(vaults, restored, 3);

            var backups = _app.BackupsOf(_path);
            Assert.Single(backups, b => !b.IsForeign);
            Assert.All(backups.Where(b => b.IsForeign), b => Assert.Equal(ofTheOther, _app.Store.Read(b)));
            Assert.Contains(backups, b => b.IsForeign);
        }

        [Theory]
        [InlineData(3)]
        [InlineData(40)]
        public void RestoringOverACutFileWhoseSizeIsUnknown_KeepsThePieceAndWrites(int length)
        {
            CreateWithHistory(retention: 10, edits: 1);
            var piece = File.ReadAllBytes(_path)[..length];
            File.WriteAllBytes(_path, piece);
            _app.Files.HidesSizes = true;
            var restored = _app.Vaults.Open(Assert.Single(_app.BackupsOf(_path)).Id, VaultUnlockCode).Profile;

            _app.Vaults.Save(_path, restored, VaultUnlockCode, SaveOptions.RestoreOverItself);

            Assert.Equal("criado", _app.NoteIn(_path));
            var backups = _app.BackupsOf(_path);
            Assert.Equal(new[] { false, true }, backups.Select(b => b.IsForeign));
            Assert.Equal(piece, _app.Store.Read(backups[1]));
        }

        [Fact]
        public void WhenTheLostHistoryCannotBeProtected_NothingIsWrittenOnTheChosenPlace()
        {
            CreateWithHistory(retention: 10, edits: 1);
            File.Delete(_path);
            _app.CreateVault(_destination, VaultOf("bia"));
            var broken = new SabotagedBackupStore(_app.NewStore()) { FailProtect = true };

            Assert.Throws<IOException>(
                () => _app.NewProfileService(broken).Save(_path, VaultOf("bia"), VaultUnlockCode, SaveOptions.NewFile));
            var copied = _app.Copy(_destination, _path, copies: _app.NewCopyService(broken));

            Assert.Equal(new VaultCopyResult(VaultCopyStatus.BackupFailed, VaultCopyDestinationState.Untouched), copied);
            Assert.False(File.Exists(_path));
        }

        // A memória é a única versão do cofre aberto: ele é gravado, e a dúvida fica para a próxima vez.
        [Fact]
        public void WhenTheOpenVaultLostItsFileAndTheBackupsCannotBeProtected_ItIsSavedAndNothingIsPruned()
        {
            CreateWithHistory(retention: 100, edits: 2);
            var before = _app.BackupsOf(_path).Select(_app.Store.Read).ToList();
            var open = VaultOf("bia", retention: 1);
            ReplaceFromOutside(_path, open);
            var store = new SabotagedBackupStore(_app.NewStore()) { FailProtect = true };
            var vaults = _app.NewProfileService(store);
            open = vaults.Open(_path, VaultUnlockCode).Profile;
            File.Delete(_path);

            EditEveryTwoHours(vaults, open, 1, "sem arquivo");
            Assert.Equal("sem arquivo 1", _app.NoteIn(_path));
            store.FailProtect = false;
            EditEveryTwoHours(vaults, open, 3);

            var after = _app.BackupsOf(_path).Select(_app.Store.Read).ToList();
            Assert.All(before, content => Assert.Contains(after, content.SequenceEqual));
        }

        [Fact]
        public void WhenTheLastContentCannotBeRecorded_TheVaultIsSavedAndStaysTheOwnerOfItsHistory()
        {
            var profile = CreateWithHistory(retention: 2, edits: 1);
            var vaults = _app.NewProfileService(new SabotagedBackupStore(_app.NewStore()) { FailRecordContent = true });
            profile = vaults.Open(_path, VaultUnlockCode).Profile;

            EditEveryTwoHours(vaults, profile, 4, "sem espaço");

            Assert.Equal("sem espaço 4", _app.NoteIn(_path));
            Assert.Equal(new[] { "sem espaço 2", "sem espaço 3" }, _app.NotesBackedUpFor(_path));
            Assert.DoesNotContain(true, ForeignMarks(_path));
        }

        // O registro de quem saiu não pode valer como prova contra os backups de quem entrou.
        [Fact]
        public void WhenTheReplacedVaultComesBackAndTheNewOneWasNeverRecorded_TheBackupsOfTheNewOneStay()
        {
            CreateWithHistory(retention: 1, edits: 1);
            var original = File.ReadAllBytes(_path);
            var noRecord = _app.NewProfileService(new SabotagedBackupStore(_app.NewStore()) { FailRecordContent = true });
            var newcomer = VaultOf("bia");
            noRecord.Save(_path, newcomer, VaultUnlockCode, SaveOptions.NewFile);
            EditEveryTwoHours(noRecord, newcomer, 3, "bia");
            File.WriteAllBytes(_path, original);
            var vaults = _app.NewProfileService(_app.NewStore());

            EditEveryTwoHours(vaults, vaults.Open(_path, VaultUnlockCode).Profile, 3);

            var notes = _app.NotesBackedUpFor(_path);
            Assert.All(new[] { "bia 1", "bia 2" }, note => Assert.Contains(note, notes));
        }

        [Fact]
        public void ASaveThatFailsAndIsRepeated_DoesNotTurnTheVaultIntoAnother()
        {
            CreateWithHistory(retention: 10, edits: 1);
            var theirs = VaultOf("ana");
            theirs.Boxes[0].Obs = "do outro aparelho";
            ReplaceFromOutside(_path, theirs);
            var vaults = _app.NewProfileService(_app.NewStore());
            var profile = vaults.Open(_path, VaultUnlockCode).Profile;
            _app.Files.FailWritesAfterBytes = 40;
            _app.Files.FailingWrites = 2;

            Assert.Throws<IOException>(() => EditEveryTwoHours(vaults, profile, 1));
            Assert.Throws<IOException>(() => EditEveryTwoHours(vaults, profile, 1));
            EditEveryTwoHours(vaults, profile, 1);

            Assert.Equal(new[] { "criado", "do outro aparelho" }, _app.NotesBackedUpFor(_path));
            Assert.DoesNotContain(true, ForeignMarks(_path));
        }

        [Fact]
        public void AListRewrittenByThePublishedVersion_DoesNotMakeAnotherVaultDisposable()
        {
            CreateWithHistory(retention: 100, edits: 2);
            var profile = _app.CreateVault(_path, VaultOf("bia", retention: 1));
            EditEveryTwoHours(_app.Vaults, profile, 1);
            RewriteTheListAsThePublishedVersionDoes();
            var store = _app.NewStore();
            var vaults = _app.NewProfileService(store);

            EditEveryTwoHours(vaults, vaults.Open(_path, VaultUnlockCode).Profile, 2, "nova");
            store.DeleteAllFor(_path);

            Assert.Equal(new[] { "criado", "edição 1", "edição 2" }, _app.NotesBackedUpFor(_path));
        }

        private static readonly VaultCopyResult Copied = new(VaultCopyStatus.Copied, VaultCopyDestinationState.Written);

        // O arquivo da origem foi trocado por fora, ou sumiu e outro cofre nasceu no lugar dele.
        [Theory]
        [InlineData(false, VaultUnlockCode)]
        [InlineData(false, OtherVaultUnlockCode)]
        [InlineData(true, VaultUnlockCode)]
        public void TheCopyOfAVaultWhoseAddressChangedHands_IsNotAnOldVersionOfTheNewOne(bool created, string code)
        {
            _app.CreateVault(_path, VaultOf("ana"));
            Assert.Equal(Copied, _app.Copy(_path, _destination));
            var copyOfTheFirst = File.ReadAllBytes(_destination);
            var newcomer = VaultOf("bia", retention: 1);
            File.Delete(_path);
            if (created)
                _app.CreateVault(_path, newcomer, code);
            else
                ReplaceFromOutside(_path, newcomer, code);

            newcomer = _app.Vaults.Open(_path, code).Profile;
            Assert.Equal(Copied, _app.Copy(_path, _destination, code));
            for (var i = 1; i <= 3; i++)
            {
                EditEveryTwoHours(_app.Vaults, newcomer, 1, $"rodada {i}", code);
                Assert.Equal(Copied, _app.Copy(_path, _destination, code));
            }

            _app.Store.DeleteAllFor(_path);

            Assert.Contains(_app.BackupsOf(_destination), b => _app.Store.Read(b).SequenceEqual(copyOfTheFirst));
        }

        // Quem chegou só é copiado, nunca gravado por este aparelho: a cópia é o único momento em que se
        // percebe que a origem mudou de cofre.
        [Fact]
        public void CopyingAVaultThatIsOnlyEditedElsewhere_KeepsTheCopyOfTheOneThatWasThereBefore()
        {
            _app.CreateVault(_path, VaultOf("ana"), OtherVaultUnlockCode);
            Assert.Equal(Copied, _app.Copy(_path, _destination, OtherVaultUnlockCode));
            var copyOfTheFirst = File.ReadAllBytes(_destination);

            for (var i = 1; i <= 3; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                ReplaceFromOutside(_path, VaultOf("bia", retention: 1));
                Assert.Equal(Copied, _app.Copy(_path, _destination));
            }

            Assert.Contains(_app.BackupsOf(_destination), b => _app.Store.Read(b).SequenceEqual(copyOfTheFirst));
            Assert.Equal(2, _app.BackupsOf(_destination).Count);
        }

        [Fact]
        public void TheCopyOfAVaultThatPassedThroughTheAddress_IsNotOfTheOneThatCameBack()
        {
            var first = _app.CreateVault(_path, VaultOf("ana"));
            var original = File.ReadAllBytes(_path);
            ReplaceFromOutside(_path, VaultOf("bia"));
            _app.Vaults.Open(_path, VaultUnlockCode);
            Assert.Equal(Copied, _app.Copy(_path, _destination));
            var copyOfTheOther = File.ReadAllBytes(_destination);
            File.WriteAllBytes(_path, original);

            first = _app.Vaults.Open(_path, VaultUnlockCode).Profile;
            EditEveryTwoHours(_app.Vaults, first, 1);
            Assert.Equal(Copied, _app.Copy(_path, _destination));
            _app.Store.DeleteAllFor(_path);

            Assert.Equal(copyOfTheOther, _app.Store.Read(Assert.Single(_app.BackupsOf(_destination))));
        }

        [Fact]
        public void ACopyWithTheNewPasswordThatIsOpenedAndEdited_KeepsItsOldVersionsAsItsOwn()
        {
            var profile = _app.CreateVault(_path, VaultOf("ana"));
            Assert.Equal(Copied, _app.Copy(_path, _destination));
            _app.Vaults.Save(_path, profile, NewVaultUnlockCode, SaveOptions.Keep);
            Assert.Equal(Copied, _app.Copy(_path, _destination, NewVaultUnlockCode));
            var vaults = _app.NewProfileService(_app.NewStore());

            vaults.Save(_destination, vaults.Open(_destination, NewVaultUnlockCode).Profile, NewVaultUnlockCode);

            Assert.Equal(new[] { false, false }, ForeignMarks(_destination));
        }

        // A nuvem devolveu uma versão antiga do arquivo, ainda com a senha antiga.
        [Fact]
        public void AFileRolledBackToAVersionThatIsInTheBackups_IsStillTheSameVault()
        {
            var profile = CreateWithHistory(retention: 100, edits: 2);
            var oldVersion = File.ReadAllBytes(_path);
            _app.Vaults.Save(_path, profile, NewVaultUnlockCode, SaveOptions.Keep);
            EditEveryTwoHours(_app.Vaults, profile, 1, code: NewVaultUnlockCode);
            File.WriteAllBytes(_path, oldVersion);
            var vaults = _app.NewProfileService(_app.NewStore());

            EditEveryTwoHours(vaults, vaults.Open(_path, VaultUnlockCode).Profile, 1);

            Assert.DoesNotContain(true, ForeignMarks(_path));
        }

        [Fact]
        public void DeletingTheOldBackupsAfterAPasswordChange_StillRecognizesTheOldCopyAsOfThisVault()
        {
            var profile = CreateWithHistory(retention: 10, edits: 1);
            Assert.Equal(Copied, _app.Copy(_path, _destination));
            EditEveryTwoHours(_app.Vaults, profile, 1, "depois da cópia");
            _app.Vaults.Save(_path, profile, NewVaultUnlockCode, SaveOptions.Keep);
            _app.Store.DeleteAllFor(_path);

            var store = _app.NewStore();
            Assert.Equal(Copied, _app.Copy(_path, _destination, NewVaultUnlockCode, _app.NewCopyService(store)));

            Assert.Equal(new[] { false }, ForeignMarks(_destination));
            store.DeleteAllFor(_path);
            Assert.Empty(store.List());
        }

        public enum Difference
        {
            ItemChanged,
            ItemAdded,
            ItemRemoved,
            Renamed,
        }

        [Theory]
        [InlineData(Difference.ItemChanged)]
        [InlineData(Difference.ItemAdded)]
        [InlineData(Difference.ItemRemoved)]
        [InlineData(Difference.Renamed)]
        public void ASourceThatIsNoLongerWhatIsOpen_IsNotCopied(Difference difference)
        {
            _app.CreateVault(_path);
            var opened = _app.Vaults.Open(_path, VaultUnlockCode).Profile;
            var onDisk = Sample();
            if (difference == Difference.ItemChanged)
                onDisk.Boxes[1].Obs = "outra";
            else if (difference == Difference.ItemAdded)
                onDisk.Boxes.Add(onDisk.Boxes[0]);
            else if (difference == Difference.ItemRemoved)
                onDisk.Boxes.RemoveAt(1);
            else
                onDisk.Nome = "Outro nome";
            ReplaceFromOutside(_path, onDisk);

            var result = _app.Copies.Copy(_path, _destination, VaultUnlockCode, opened);

            Assert.Equal(new VaultCopyResult(VaultCopyStatus.SourceChanged, VaultCopyDestinationState.Untouched), result);
            Assert.False(result.Succeeded);
            Assert.False(File.Exists(_destination));
            Assert.False(File.Exists(ListPathOf(_destination)));
            Assert.Empty(_app.Store.List());
        }

        [Fact]
        public void ASourceThatOnlyDiffersInEmptyFieldsOrderOrSettings_IsCopied()
        {
            _app.CreateVault(_path);
            var opened = _app.Vaults.Open(_path, VaultUnlockCode).Profile;
            opened.Boxes[1].Url = null!;
            opened.Boxes.Reverse();
            opened.Settings.AutoLockMinutes = 9;

            Assert.Equal(Copied, _app.Copies.Copy(_path, _destination, VaultUnlockCode, opened));
        }

        [Fact]
        public void TwoVaultsWithoutItems_AreTheSameOnlyWithTheSameName()
        {
            static Profile Empty(string name, int retention) =>
                new() { Nome = name, Settings = new VaultSettings { BackupRetentionCount = retention } };

            foreach (var (name, isSame) in new[] { ("Vazio", true), ("Outro", false) })
            {
                var path = _app.PathOf($"{name}.gdsbx");
                _app.CreateVault(path, Empty("Vazio", 10));
                _app.Vaults.Save(path, Empty("Vazio", 10), VaultUnlockCode);
                ReplaceFromOutside(path, Empty(name, 10));
                var vaults = _app.NewProfileService(_app.NewStore());

                vaults.Save(path, vaults.Open(path, VaultUnlockCode).Profile, VaultUnlockCode);

                Assert.Equal(isSame ? 0 : 1, ForeignMarks(path).Count(isForeign => isForeign));
            }
        }

        // As duas linhas com o mesmo resultado: olhar o arquivo é como não ter olhado.
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void PeekingAtAnotherVaultWithTheSamePassword_ChangesNothingInTheNextSave(bool peeks, bool restores)
        {
            CreateWithHistory(retention: 3, edits: 3);
            var vaults = _app.NewProfileService(_app.NewStore());
            var profile = vaults.Open(_path, VaultUnlockCode).Profile;
            ReplaceFromOutside(_path, VaultOf("bia"));
            var ofTheOther = File.ReadAllBytes(_path);
            var list = File.ReadAllText(ListPathOf(_path));

            if (peeks)
                Assert.Equal("banco-bia", vaults.Peek(_path, VaultUnlockCode).Profile.Boxes[0].Pass);

            Assert.Equal(list, File.ReadAllText(ListPathOf(_path)));
            Assert.Equal(ofTheOther, File.ReadAllBytes(_path));

            _app.Advance(TimeSpan.FromHours(2));
            vaults.Save(_path, profile, VaultUnlockCode, restores ? SaveOptions.RestoreOverItself : SaveOptions.Default);
            EditEveryTwoHours(vaults, profile, 1, "nova");

            var backups = _app.BackupsOf(_path);
            Assert.Equal(ofTheOther, _app.Store.Read(Assert.Single(backups, b => b.IsForeign)));
            Assert.Equal(
                new[] { "edição 1", "edição 2", "edição 3" },
                backups.Where(b => !b.IsForeign).Select(b => _app.NoteIn(b.Id)));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void PeekingBeforeTheVaultIsOpened_DoesNotMakeItsFileLookChangedByOthers(bool peeks)
        {
            CreateWithHistory(retention: 100, edits: 1);
            var own = File.ReadAllBytes(_path);
            var store = _app.NewStore();
            var vaults = _app.NewProfileService(store);
            ReplaceFromOutside(_path, VaultOf("bia"));
            if (peeks)
                vaults.Peek(_path, VaultUnlockCode);

            File.WriteAllBytes(_path, own);
            EditEveryTwoHours(vaults, vaults.Open(_path, VaultUnlockCode).Profile, 1, "nova");

            Assert.Equal(new[] { "criado", "edição 1" }, _app.NotesBackedUpFor(_path));
            store.DeleteAllFor(_path);
            Assert.Empty(store.List());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Peek_ReadsAndRefusesTheSameAsOpen(bool oldFormat)
        {
            var profile = VaultOf("ana");
            if (oldFormat)
                _app.CreateOldVault(_path, profile);
            else
                _app.CreateVault(_path, profile);

            var vaults = _app.NewProfileService(_app.NewStore());
            var result = vaults.Peek(_path, VaultUnlockCode);
            Assert.Equal(oldFormat, result.WasLegacyFormat);
            Assert.Equal("banco-ana", result.Profile.Boxes[0].Pass);

            var refused = Record.Exception(() => vaults.Open(_path, OtherVaultUnlockCode));
            Assert.NotNull(refused);
            Assert.IsType(refused.GetType(), Record.Exception(() => vaults.Peek(_path, OtherVaultUnlockCode)));

            File.WriteAllText(_path, "isto não é um cofre");
            Assert.Throws<IncompatibleVaultFileException>(() => vaults.Peek(_path, VaultUnlockCode));
        }

        private void EditInAnotherDevice(Profile profile)
        {
            profile.Boxes[0].Obs = "de outro aparelho";
            ReplaceFromOutside(_path, profile);
        }

        // Abrir também não prova que a pessoa viu: a tela pode ter apagado antes de o cofre aparecer.
        [Fact]
        public void OpeningAVaultChangedInAnotherDevice_DoesNotMakeThatVersionDisposable()
        {
            var profile = CreateWithHistory(retention: 10, edits: 1);
            EditInAnotherDevice(_app.NewProfileService(_app.NewStore()).Peek(_path, VaultUnlockCode).Profile);
            var content = File.ReadAllBytes(_path);
            var store = _app.NewStore();
            var vaults = _app.NewProfileService(store);
            vaults.Open(_path, VaultUnlockCode);

            vaults.Save(_path, profile, VaultUnlockCode, SaveOptions.RestoreOverItself);
            store.DeleteAllFor(_path);

            var kept = Assert.Single(store.List());
            Assert.Equal(content, store.Read(kept));
            Assert.True(kept.IsFromElsewhere);
        }

        // Reabrir para conferir a senha não é a pessoa ver o que o outro aparelho pôs ali: aquela versão
        // continua fora do alcance de "apagar os antigos".
        [Fact]
        public void ReopeningAVaultChangedMeanwhileInAnotherDevice_DoesNotMakeThatVersionDisposable()
        {
            CreateWithHistory(retention: 10, edits: 1);
            var store = _app.NewStore();
            var vaults = _app.NewProfileService(store);
            var profile = vaults.Open(_path, VaultUnlockCode).Profile;
            EditInAnotherDevice(_app.NewProfileService(_app.NewStore()).Peek(_path, VaultUnlockCode).Profile);
            var content = File.ReadAllBytes(_path);
            vaults.Open(_path, VaultUnlockCode);

            vaults.Save(_path, profile, VaultUnlockCode, SaveOptions.RestoreOverItself);
            store.DeleteAllFor(_path);

            Assert.Equal(content, store.Read(Assert.Single(store.List())));
        }
    }
}
