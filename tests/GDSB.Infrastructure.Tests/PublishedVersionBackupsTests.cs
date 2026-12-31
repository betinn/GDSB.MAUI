using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GDSB.Domain.Entities;
using GDSB.Infrastructure.Backup;
using GDSB.Infrastructure.Encryption.V2;
using GDSB.Infrastructure.Tests.Legacy;
using Xunit;
using static GDSB.Infrastructure.Tests.VaultHarness;

namespace GDSB.Infrastructure.Tests
{
    // Quem atualiza da 1.1.0, que guardava por endereço e podia misturar os backups de dois cofres na
    // mesma lista.
    public sealed class PublishedVersionBackupsTests : IDisposable
    {
        private const string NewVaultUnlockCode = "senha-trocada-789012";

        private readonly VaultHarness _app = new();
        private readonly string _path;
        private readonly Dictionary<string, string> _notes = [];
        private FileSystemVaultBackupStore _store;
        private ProfileFileService _vaults;

        public PublishedVersionBackupsTests()
        {
            _path = _app.PathOf("Meu Cofre.gdsbx");
            _store = _app.Store;
            _vaults = _app.Vaults;
        }

        public void Dispose() => _app.Dispose();

        private sealed record PublishedList(string OriginLocation, Dictionary<string, PublishedEntry> Entries);

        private sealed record PublishedEntry(string VaultName, VaultBackupKind Kind, DateTime CreatedAtUtc);

        private string Folder =>
            Path.Combine(_app.BackupRoot, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_path))));

        private string ListPath => Path.Combine(Folder, "meta.json");

        // A gravação da 1.1.0: o que havia no arquivo vai para a lista do endereço, com os três campos que
        // ela conhecia. A poda dela fica de fora.
        private void SaveLikeThePublishedVersion(Profile profile, string code)
        {
            if (File.Exists(_path))
            {
                Directory.CreateDirectory(Folder);
                var list = File.Exists(ListPath)
                    ? JsonSerializer.Deserialize<PublishedList>(File.ReadAllText(ListPath))!
                    : new PublishedList(_path, []);
                var previous = File.ReadAllBytes(_path);
                var isOld = !previous.AsSpan().StartsWith("GDSB"u8);
                var name = isOld
                    ? VaultBackupNaming.BuildName($"{profile.Nome}.GDSBX", VaultBackupNaming.LegacySuffix)
                    : VaultBackupNaming.BuildName($"{profile.Nome}.GDSBX", VaultBackupNaming.RollingSuffix, _app.Now);
                File.WriteAllBytes(Path.Combine(Folder, name), previous);
                list.Entries[name] = new PublishedEntry(
                    profile.Nome, isOld ? VaultBackupKind.LegacyV1 : VaultBackupKind.Rolling, _app.Now);
                File.WriteAllText(ListPath, JsonSerializer.Serialize(list));
            }

            File.WriteAllBytes(_path, new AesGcmFileCryptoService().Encrypt(JsonSerializer.Serialize(profile), code));
        }

        private static Profile VaultOf(string owner) => new()
        {
            Nome = "Meu Cofre",
            Boxes =
            [
                new() { BoxName = "Banco", User = owner, Pass = $"banco-{owner}", Obs = $"{owner} 0" },
                new() { BoxName = "E-mail", User = owner, Pass = $"email-{owner}" },
            ],
        };

        // Deixa `edits` backups, de "<dono> 0" em diante, e o arquivo com a última edição.
        private void LiveInThePublishedVersion(string owner, string code, int edits, bool startsAsOldFormat = false)
        {
            var profile = VaultOf(owner);
            if (startsAsOldFormat)
                LegacyV1FixtureBuilder.WriteV1File(_path, profile, code);
            else
                SaveLikeThePublishedVersion(profile, code);

            for (var i = 1; i <= edits; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                profile.Boxes[0].Obs = $"{owner} {i}";
                SaveLikeThePublishedVersion(profile, code);
            }

            _app.Advance(TimeSpan.FromHours(2));
        }

        // Os backups do cofre perdido embaixo, os do que tomou o lugar em cima.
        private List<byte[]> MixTwoVaults(string lostCode, int edits = 3, bool oldFormat = false)
        {
            LiveInThePublishedVersion("ana", lostCode, 3, oldFormat);
            File.Delete(_path);
            var lost = ContentsNow();
            Assert.Equal(3, lost.Count);
            LiveInThePublishedVersion("bia", VaultUnlockCode, edits);
            Assert.Equal(3 + edits, ContentsNow().Count);
            return lost;
        }

        private List<byte[]> ContentsNow() =>
            _app.NewStore().List().Where(b => b.OriginLocation == _path).Select(b => File.ReadAllBytes(b.Id)).ToList();

        private void AssertTheLostOnesAreThere(List<byte[]> lost, string code)
        {
            var now = _app.NewStore().List().Where(b => b.OriginLocation == _path).ToList();
            Assert.All(lost, content =>
            {
                var backup = Assert.Single(now, b => File.ReadAllBytes(b.Id).AsSpan().SequenceEqual(content));
                Assert.Equal("banco-ana", _app.NewProfileService(_app.NewStore()).Open(backup.Id, code).Profile.Boxes[0].Pass);
            });
        }

        // As versões do cofre atual que restam, da mais velha para a mais nova.
        private List<string> VersionsOfTheCurrentVault(string code = VaultUnlockCode) =>
            _app.BackupsOf(_path)
                .Where(b => _app.Copies.Test(b.Id, code).Status == VaultCopyTestStatus.Opened)
                .Select(b => _app.NoteIn(b.Id, code))
                .Where(note => !note.StartsWith("ana", StringComparison.Ordinal))
                .ToList();

        private void UpdateOrRestartTheApp()
        {
            _store = _app.NewStore();
            _vaults = _app.NewProfileService(_store);
        }

        private Profile OpenWithRetention(BackupRetentionMode mode, int amount)
        {
            UpdateOrRestartTheApp();
            var profile = _vaults.Open(_path, VaultUnlockCode).Profile;
            profile.Settings.BackupRetentionMode = mode;
            profile.Settings.BackupRetentionCount = amount;
            profile.Settings.BackupRetentionDays = amount;
            return profile;
        }

        private void Edit(Profile profile, string note, TimeSpan after)
        {
            _app.Advance(after);
            profile.Boxes[0].Obs = note;
            _vaults.Save(_path, profile, VaultUnlockCode);
        }

        // Como a tela: confere a senha atual, grava com a nova e só então apaga.
        private void ChangeThePasswordDeletingOldBackups(string code = VaultUnlockCode)
        {
            var profile = _vaults.Open(_path, code).Profile;
            _vaults.ProveBackups(_path, profile, code);
            _vaults.Save(_path, profile, NewVaultUnlockCode, SaveOptions.Keep);
            _store.DeleteAllFor(_path);
        }

        public static TheoryData<BackupRetentionMode, int, string, bool, bool> MixedLists()
        {
            var cases = new TheoryData<BackupRetentionMode, int, string, bool, bool>();
            foreach (var code in new[] { VaultUnlockCode, OtherVaultUnlockCode })
            {
                foreach (var (mode, amount) in new[] { (BackupRetentionMode.Count, 1), (BackupRetentionMode.Count, 5), (BackupRetentionMode.Days, 1) })
                {
                    cases.Add(mode, amount, code, false, false);
                    cases.Add(mode, amount, code, true, true);
                }
            }

            return cases;
        }

        [Theory]
        [MemberData(nameof(MixedLists))]
        public void AMixedList_AfterManyEdits_StillHasEveryBackupOfTheLostVault(
            BackupRetentionMode mode, int amount, string lostCode, bool restarts, bool oldFormat)
        {
            var lost = MixTwoVaults(lostCode, oldFormat: oldFormat);
            var profile = OpenWithRetention(mode, amount);

            for (var i = 1; i <= 7; i++)
            {
                Edit(profile, $"nova {i}", TimeSpan.FromHours(25));
                if (!restarts)
                    continue;

                UpdateOrRestartTheApp();
                profile = _vaults.Open(_path, VaultUnlockCode).Profile;
            }

            AssertTheLostOnesAreThere(lost, lostCode);
            var expected = mode == BackupRetentionMode.Count ? amount : 1;
            Assert.Equal(Enumerable.Range(7 - expected, expected).Select(i => $"nova {i}"), VersionsOfTheCurrentVault());
        }

        [Theory]
        [InlineData(VaultUnlockCode, false)]
        [InlineData(VaultUnlockCode, true)]
        [InlineData(OtherVaultUnlockCode, false)]
        [InlineData(OtherVaultUnlockCode, true)]
        public void AMixedList_AfterEditsInTheSameHour_StillHasEveryBackupOfTheLostVault(string lostCode, bool restarts)
        {
            var lost = MixTwoVaults(lostCode, edits: 1);
            var profile = OpenWithRetention(BackupRetentionMode.Count, 2);

            for (var i = 1; i <= 5; i++)
            {
                Edit(profile, $"nova {i}", TimeSpan.FromMinutes(3));
                if (!restarts)
                    continue;

                UpdateOrRestartTheApp();
                profile = _vaults.Open(_path, VaultUnlockCode).Profile;
            }

            AssertTheLostOnesAreThere(lost, lostCode);
        }

        [Theory]
        [InlineData(VaultUnlockCode, false, false)]
        [InlineData(VaultUnlockCode, true, true)]
        [InlineData(OtherVaultUnlockCode, false, true)]
        [InlineData(OtherVaultUnlockCode, true, false)]
        public void AMixedList_AfterChangingThePasswordDeletingOldBackups_HasOnlyTheLostVault(
            string lostCode, bool editsBefore, bool oldFormat)
        {
            var lost = MixTwoVaults(lostCode, oldFormat: oldFormat);
            var profile = OpenWithRetention(BackupRetentionMode.Count, 10);
            if (editsBefore)
            {
                Edit(profile, "nova 1", TimeSpan.FromHours(2));
                UpdateOrRestartTheApp();
            }

            ChangeThePasswordDeletingOldBackups();

            AssertTheLostOnesAreThere(lost, lostCode);
            Assert.Equal(lost.Count, ContentsNow().Count);
        }

        // Controle: a lista é de um cofre só, e atualizar não pode congelar a retenção dela.
        [Theory]
        [InlineData(BackupRetentionMode.Count, 1, false)]
        [InlineData(BackupRetentionMode.Count, 5, true)]
        [InlineData(BackupRetentionMode.Days, 1, false)]
        public void AListOfASingleVault_KeepsFollowingTheRetention(BackupRetentionMode mode, int amount, bool restarts)
        {
            LiveInThePublishedVersion("bia", VaultUnlockCode, 8);
            var profile = OpenWithRetention(mode, amount);

            for (var i = 1; i <= 4; i++)
            {
                Edit(profile, $"nova {i}", TimeSpan.FromHours(25));
                if (!restarts)
                    continue;

                UpdateOrRestartTheApp();
                profile = _vaults.Open(_path, VaultUnlockCode).Profile;
            }

            Assert.Equal(mode == BackupRetentionMode.Count ? amount : 1, _app.BackupsOf(_path).Count);
            Assert.Equal("nova 3", VersionsOfTheCurrentVault()[^1]);
            Assert.All(_app.BackupsOf(_path), b => Assert.False(b.IsForeign));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AListOfASingleVault_IsEmptyAfterChangingThePasswordDeletingOldBackups(bool oldFormat)
        {
            LiveInThePublishedVersion("bia", VaultUnlockCode, 4, oldFormat);
            UpdateOrRestartTheApp();

            ChangeThePasswordDeletingOldBackups();

            Assert.Empty(_store.List());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ASave_CostsAtMostThreeKeyDerivationsMore_AndNeverRepeatsACheck(bool mixed)
        {
            if (mixed)
                MixTwoVaults(OtherVaultUnlockCode, edits: 5);
            else
                LiveInThePublishedVersion("bia", VaultUnlockCode, 8);

            var before = _app.Crypto.Derivations;
            var profile = OpenWithRetention(BackupRetentionMode.Count, 5);
            Assert.Equal(1, _app.Crypto.Derivations - before);

            // Oito sem prova: cada um é conferido uma vez, e nenhuma gravação confere mais que três.
            var checks = 0;
            for (var i = 1; i <= 7; i++)
            {
                before = _app.Crypto.Derivations;
                Edit(profile, $"nova {i}", TimeSpan.FromHours(2));
                Assert.InRange(_app.Crypto.Derivations - before, 1, MostDerivationsInASave);
                checks += _app.Crypto.Derivations - before - 1;
            }

            Assert.InRange(checks, 1, 8);
            before = _app.Crypto.Derivations;
            Edit(profile, "nova 8", TimeSpan.FromHours(2));
            Assert.Equal(1, _app.Crypto.Derivations - before);
        }

        // Sem ninguém pedir a conferência com a senha antiga, nada que esteja em dúvida é apagado.
        [Fact]
        public void DeletingTheOldBackupsWithoutCheckingThemFirst_LeavesTheOnesWithoutProof()
        {
            LiveInThePublishedVersion("bia", VaultUnlockCode, 3);
            var before = ContentsNow();
            var profile = OpenWithRetention(BackupRetentionMode.Count, 10);
            _vaults.Save(_path, profile, NewVaultUnlockCode, SaveOptions.Keep);

            _store.DeleteAllFor(_path);

            Assert.Equal(before.Count, ContentsNow().Count);
            Assert.All(before, content => Assert.Contains(ContentsNow(), content.SequenceEqual));
        }

        [Theory]
        [InlineData(VaultUnlockCode)]
        [InlineData(OtherVaultUnlockCode)]
        public void AMixedListThatWasLost_IsCheckedOneByOneToo(string lostCode)
        {
            var lost = MixTwoVaults(lostCode);
            File.Delete(ListPath);
            var profile = OpenWithRetention(BackupRetentionMode.Count, 1);

            Edit(profile, "nova 1", TimeSpan.FromHours(2));
            Edit(profile, "nova 2", TimeSpan.FromHours(2));
            AssertTheLostOnesAreThere(lost, lostCode);
            ChangeThePasswordDeletingOldBackups();

            AssertTheLostOnesAreThere(lost, lostCode);
            Assert.Equal(lost.Count, ContentsNow().Count);
        }

        [Fact]
        public void ABackupThatCannotBeRead_StaysAndIsNeverPrunedAgain()
        {
            LiveInThePublishedVersion("bia", VaultUnlockCode, 3);
            var oldest = _app.BackupsOf(_path)[0];
            var content = File.ReadAllBytes(oldest.Id);
            var profile = OpenWithRetention(BackupRetentionMode.Count, 1);

            using (new FileStream(oldest.Id, FileMode.Open, FileAccess.Read, FileShare.None))
                Edit(profile, "nova 1", TimeSpan.FromHours(2));
            Edit(profile, "nova 2", TimeSpan.FromHours(2));

            var backups = _app.BackupsOf(_path);
            Assert.Equal(2, backups.Count);
            Assert.Equal(content, _store.Read(Assert.Single(backups, b => b.IsForeign)));
        }

        // A 1.1.0 guardava o cofre recém-criado, vazio, antes do primeiro item.
        [Fact]
        public void ABackupWithoutAnyItem_FollowsTheRetention()
        {
            var profile = new Profile { Nome = "Meu Cofre" };
            SaveLikeThePublishedVersion(profile, VaultUnlockCode);
            _app.Advance(TimeSpan.FromHours(2));
            profile.Boxes.AddRange(VaultOf("bia").Boxes);
            SaveLikeThePublishedVersion(profile, VaultUnlockCode);
            profile = OpenWithRetention(BackupRetentionMode.Count, 1);

            Edit(profile, "nova 1", TimeSpan.FromHours(2));

            Assert.Equal(new[] { "bia 0" }, VersionsOfTheCurrentVault());
            Assert.Single(ContentsNow());
        }

        // Os itens mudaram aos poucos: o mais velho só tem algo em comum com os do meio.
        [Fact]
        public void AVaultWhoseItemsAllChangedOverTime_ProvesItsOldBackupsThroughTheNewerOnes()
        {
            var profile = VaultOf("bia");
            SaveLikeThePublishedVersion(profile, VaultUnlockCode);
            for (var i = 1; i <= 4; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                profile.Boxes[i % 2].Pass = $"trocada {i}";
                SaveLikeThePublishedVersion(profile, VaultUnlockCode);
            }

            UpdateOrRestartTheApp();
            ChangeThePasswordDeletingOldBackups();

            Assert.Empty(_store.List());
        }

        [Fact]
        public void ManyExpiredBackupsAtOnce_LeaveInPartsSoThatNoSaveTakesTooLong()
        {
            LiveInThePublishedVersion("bia", VaultUnlockCode, 24);
            _app.Advance(TimeSpan.FromDays(30));
            var profile = OpenWithRetention(BackupRetentionMode.Days, 1);
            var left = new List<int>();

            for (var i = 1; i <= 8; i++)
            {
                var before = _app.Crypto.Derivations;
                Edit(profile, $"nova {i}", TimeSpan.FromHours(25));
                Assert.InRange(_app.Crypto.Derivations - before, 1, MostDerivationsInASave);
                left.Add(_app.BackupsOf(_path).Count);
            }

            Assert.Equal(new[] { 22, 19, 16, 13, 10, 7, 4, 1 }, left);
        }

        // Uma lista desta versão, sem a prova: as marcas da rajada sozinhas não autorizam a apagar.
        [Theory]
        [InlineData(VaultUnlockCode)]
        [InlineData(OtherVaultUnlockCode)]
        public void ABurst_DoesNotReplaceABackupWithoutProof(string lostCode)
        {
            var first = VaultOf("ana");
            _vaults.Save(_path, first, lostCode, SaveOptions.NewFile);
            for (var i = 1; i <= 3; i++)
            {
                _app.Advance(TimeSpan.FromMinutes(5));
                first.Boxes[0].Obs = $"ana {i}";
                _vaults.Save(_path, first, lostCode);
            }

            var lost = ContentsNow();
            var list = File.ReadAllText(ListPath);
            Assert.Contains("\"IsProven\":true", list);
            File.WriteAllText(ListPath, list.Replace("\"IsProven\":true", "\"IsProven\":false"));
            File.WriteAllBytes(_path, new AesGcmFileCryptoService().Encrypt(JsonSerializer.Serialize(VaultOf("bia")), VaultUnlockCode));
            UpdateOrRestartTheApp();
            var profile = _vaults.Open(_path, VaultUnlockCode).Profile;

            for (var i = 1; i <= 4; i++)
                Edit(profile, $"nova {i}", TimeSpan.FromMinutes(3));

            AssertTheLostOnesAreThere(lost, lostCode);
        }

        // Quem escolhe o endereço agora não pode ter nada em comum com o que já estava lá: nem se confere.
        [Fact]
        public void AVaultSavedAsANewFileOverTheAddress_LeavesEveryBackupToThePreviousOwner()
        {
            LiveInThePublishedVersion("bia", VaultUnlockCode, 3);
            UpdateOrRestartTheApp();
            var before = _app.Crypto.Derivations;

            _vaults.Save(_path, VaultOf("bia"), VaultUnlockCode, SaveOptions.NewFile);

            Assert.InRange(_app.Crypto.Derivations - before, 1, 2);
            Assert.Equal(4, _store.List().Count);
            Assert.All(_store.List(), b => Assert.True(b.IsForeign));
        }

        // A 1.1.0 guardou o backup e não conseguiu gravar o cofre: o arquivo é igual ao backup mais novo, e
        // abri-lo já prova os dois.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ABackupEqualToTheOpenedFile_NeedsNoCheckOfItsOwn(bool oldFormat)
        {
            var profile = VaultOf("bia");
            if (oldFormat)
                LegacyV1FixtureBuilder.WriteV1File(_path, profile, VaultUnlockCode);
            else
                SaveLikeThePublishedVersion(profile, VaultUnlockCode);

            var content = File.ReadAllBytes(_path);
            SaveLikeThePublishedVersion(profile, VaultUnlockCode);
            File.WriteAllBytes(_path, content);
            Assert.Equal(content, Assert.Single(ContentsNow()));
            profile = OpenWithRetention(BackupRetentionMode.Count, 10);

            _app.Advance(TimeSpan.FromHours(2));
            _vaults.Save(_path, profile, NewVaultUnlockCode, SaveOptions.Keep);
            Assert.Single(_store.List());
            _store.DeleteAllFor(_path);

            Assert.Empty(_store.List());
        }

        [Fact]
        public void ABackupLeftByTheAppDyingInTheMiddleOfASave_IsAlreadyProven()
        {
            var profile = VaultOf("bia");
            _vaults.Save(_path, profile, VaultUnlockCode, SaveOptions.NewFile);
            var dying = _app.NewProfileService(new SabotagedBackupStore(_store) { DiesBeforeAbandon = true });
            profile = dying.Open(_path, VaultUnlockCode).Profile;
            _app.Files.FailWritesAfterBytes = 30;
            Assert.Throws<IOException>(() => dying.Save(_path, profile, VaultUnlockCode, SaveOptions.Transient));

            UpdateOrRestartTheApp();
            Assert.Single(_store.List());
            _store.DeleteAllFor(_path);

            Assert.Empty(_store.List());
        }

        // Uma derivação para gravar o cofre e, no máximo, três para conferir backups.
        private const int MostDerivationsInASave = 1 + 3;

        // Os da Ana embaixo e os da Bia em cima, com o cofre da Ana de volta ao endereço.
        private List<byte[]> PutTheVaultBackUnderTheBackupsOfAnother(int own, int others, string othersCode)
        {
            LiveInThePublishedVersion("ana", VaultUnlockCode, own);
            var content = File.ReadAllBytes(_path);
            var ownBackups = ContentsNow();
            File.Delete(_path);
            LiveInThePublishedVersion("bia", othersCode, others);
            File.WriteAllBytes(_path, content);
            return ContentsNow().Where(c => !ownBackups.Exists(c.SequenceEqual)).ToList();
        }

        private List<string> VersionsOfAna() =>
            _app.BackupsOf(_path)
                .Select(b => NoteOfAna(File.ReadAllBytes(b.Id)))
                .Where(note => note.Length > 0)
                .ToList();

        // Cada conteúdo se abre uma vez só: são muitas versões, olhadas a cada gravação.
        private string NoteOfAna(byte[] content)
        {
            var key = Convert.ToHexString(SHA256.HashData(content));
            if (_notes.TryGetValue(key, out var known))
                return known;

            var copy = _app.PathOf("versao.gdsbx");
            File.WriteAllBytes(copy, content);
            var isOpened = _app.Copies.Test(copy, VaultUnlockCode).Status == VaultCopyTestStatus.Opened;
            var note = isOpened ? _app.NoteIn(copy) : string.Empty;
            return _notes[key] = note.StartsWith("bia", StringComparison.Ordinal) ? string.Empty : note;
        }

        // Edita `times` vezes conferindo, a cada gravação, o custo e que as `retention` versões mais novas
        // continuam lá. Devolve quantas havia depois de cada uma.
        private List<int> EditCheckingEverySave(Profile profile, List<string> versions, int retention, int times, bool restarts)
        {
            var counts = new List<int>();
            for (var i = 1; i <= times; i++)
            {
                versions.Add(profile.Boxes[0].Obs);
                var before = _app.Crypto.Derivations;
                Edit(profile, $"nova {i}", TimeSpan.FromHours(2));
                Assert.InRange(_app.Crypto.Derivations - before, 1, MostDerivationsInASave);

                var left = VersionsOfAna();
                Assert.Equal(versions.TakeLast(retention), left.TakeLast(retention));
                counts.Add(left.Count);
                if (!restarts)
                    continue;

                UpdateOrRestartTheApp();
                profile = _vaults.Open(_path, VaultUnlockCode).Profile;
            }

            return counts;
        }

        [Theory]
        [InlineData(2, 2, VaultUnlockCode, false)]
        [InlineData(2, 2, OtherVaultUnlockCode, true)]
        [InlineData(2, 7, VaultUnlockCode, true)]
        [InlineData(2, 7, OtherVaultUnlockCode, false)]
        [InlineData(5, 2, VaultUnlockCode, true)]
        [InlineData(5, 2, OtherVaultUnlockCode, false)]
        [InlineData(5, 7, VaultUnlockCode, false)]
        [InlineData(5, 7, OtherVaultUnlockCode, true)]
        public void TheBackupsOfAnotherVaultOnTop_DoNotTakeThePlaceOfTheOwnOnes(
            int retention, int others, string othersCode, bool restarts)
        {
            var ofTheOther = PutTheVaultBackUnderTheBackupsOfAnother(2, others, othersCode);
            Assert.Equal(others, ofTheOther.Count);
            var profile = OpenWithRetention(BackupRetentionMode.Count, retention);

            var counts = EditCheckingEverySave(profile, ["ana 0", "ana 1"], retention, 9, restarts);

            Assert.All(counts.TakeLast(3), count => Assert.Equal(retention, count));
            Assert.All(ofTheOther, content => Assert.Contains(ContentsNow(), content.SequenceEqual));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AListOfASingleVaultAboveTheRetention_ComesDownToItAndStaysThere(bool restarts)
        {
            LiveInThePublishedVersion("ana", VaultUnlockCode, 12);
            var profile = OpenWithRetention(BackupRetentionMode.Count, 10);

            var counts = EditCheckingEverySave(profile, Enumerable.Range(0, 12).Select(i => $"ana {i}").ToList(), 10, 9, restarts);

            Assert.All(counts.TakeLast(3), count => Assert.Equal(10, count));
            Assert.All(_app.BackupsOf(_path), b => Assert.False(b.IsForeign));
        }

        // Guardar a versão que sai da tela não aplica a retenção, nem confere o que a 1.1.0 deixou.
        [Theory]
        [InlineData(VaultUnlockCode)]
        [InlineData(OtherVaultUnlockCode)]
        public void KeepingTheVersionFromHere_NeverTakesWhatThePublishedVersionLeft(string othersCode)
        {
            var ofTheOther = PutTheVaultBackUnderTheBackupsOfAnother(2, 3, othersCode);
            var profile = OpenWithRetention(BackupRetentionMode.Count, 1);
            var before = ContentsNow();

            for (var i = 1; i <= 12; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                profile.Boxes[0].Obs = $"daqui {i}";
                _vaults.KeepVersion(_path, profile, VaultUnlockCode, $"versão {i}");
            }

            Assert.Equal(5, before.Count);
            Assert.All(ofTheOther.Concat(before), content => Assert.Contains(ContentsNow(), content.SequenceEqual));
            Assert.Equal(10, _store.List().Count(b => b.IsReplaced));
            Assert.DoesNotContain(_store.List(), b => b.IsForeign);
        }

        // Sem conseguir separar os backups de outro cofre, a versão daqui é guardada do mesmo jeito.
        [Fact]
        public void KeepingTheVersionFromHere_WhenTheOthersCannotBeSetApart_StillKeepsItAndDeletesNothing()
        {
            _app.CreateVault(_path);
            var profile = _app.Vaults.Open(_path, VaultUnlockCode).Profile;
            _app.Advance(TimeSpan.FromHours(2));
            _app.Vaults.Save(_path, profile, VaultUnlockCode);
            profile.Settings.BackupRetentionMode = BackupRetentionMode.Count;
            profile.Settings.BackupRetentionCount = 1;
            var before = ContentsNow();
            var vaults = _app.NewProfileService(new SabotagedBackupStore(_app.NewStore()) { FailProtect = true });
            vaults.Open(_path, VaultUnlockCode);
            var stranger = VaultOf("bia");

            vaults.KeepVersion(_path, stranger, VaultUnlockCode, "a daqui");

            Assert.Equal(before.Count + 1, ContentsNow().Count);
            Assert.All(before, content => Assert.Contains(ContentsNow(), content.SequenceEqual));
        }

        // Dentro do prazo ninguém empurra ninguém.
        [Fact]
        public void ByDays_BackupsStillInTime_AreNotCheckedAtAll()
        {
            var ofTheOther = PutTheVaultBackUnderTheBackupsOfAnother(2, 3, VaultUnlockCode);
            var profile = OpenWithRetention(BackupRetentionMode.Days, 30);

            var before = _app.Crypto.Derivations;
            Edit(profile, "nova 1", TimeSpan.FromHours(2));

            Assert.Equal(1, _app.Crypto.Derivations - before);
            Assert.Equal(new[] { "ana 0", "ana 1", "ana 2" }, VersionsOfAna());
            Assert.Equal(3 + ofTheOther.Count, ContentsNow().Count);
            Assert.All(_store.List(), b => Assert.False(b.IsForeign));
        }

        // O backup de outro cofre, feito há minutos, não é o começo desta rajada.
        [Theory]
        [InlineData(VaultUnlockCode, false, BackupRetentionMode.Count)]
        [InlineData(OtherVaultUnlockCode, true, BackupRetentionMode.Count)]
        [InlineData(VaultUnlockCode, true, BackupRetentionMode.Days)]
        [InlineData(OtherVaultUnlockCode, false, BackupRetentionMode.Days)]
        public void ABurst_IsNotAnchoredInTheBackupOfAnotherVault(string othersCode, bool restarts, BackupRetentionMode mode)
        {
            SaveLikeThePublishedVersion(VaultOf("ana"), VaultUnlockCode);
            var content = File.ReadAllBytes(_path);
            File.Delete(_path);
            SaveLikeThePublishedVersion(VaultOf("bia"), othersCode);
            SaveLikeThePublishedVersion(VaultOf("bia"), othersCode);
            var ofTheOther = Assert.Single(ContentsNow());
            File.WriteAllBytes(_path, content);
            var profile = OpenWithRetention(mode, 10);

            for (var i = 1; i <= 4; i++)
            {
                Edit(profile, $"nova {i}", TimeSpan.FromMinutes(3));
                Assert.Equal("ana 0", VersionsOfAna()[0]);
                if (!restarts)
                    continue;

                UpdateOrRestartTheApp();
                profile = _vaults.Open(_path, VaultUnlockCode).Profile;
            }

            Assert.Equal(new[] { "ana 0", "nova 3" }, VersionsOfAna());
            Assert.Contains(ContentsNow(), ofTheOther.SequenceEqual);
        }
    }
}
