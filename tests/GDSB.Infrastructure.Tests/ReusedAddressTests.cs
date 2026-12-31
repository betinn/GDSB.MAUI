using GDSB.Domain.Entities;
using GDSB.Infrastructure.Backup;
using Xunit;
using static GDSB.Infrastructure.Tests.VaultHarness;

namespace GDSB.Infrastructure.Tests
{
    // O arquivo de um cofre some e outro passa a morar no mesmo endereço: os backups do primeiro podem
    // ser tudo o que resta dele.
    public sealed class ReusedAddressTests : IDisposable
    {
        private const string UsualName = "Meu Cofre";
        private const string NewVaultUnlockCode = "senha-trocada-789012";

        private readonly VaultHarness _app = new();
        private readonly string _path;
        private FileSystemVaultBackupStore _store;
        private ProfileFileService _vaults;
        private VaultCopyService _copies;

        public ReusedAddressTests()
        {
            _path = _app.PathOf("Meu Cofre.gdsbx");
            _store = _app.Store;
            _vaults = _app.Vaults;
            _copies = _app.Copies;
        }

        public void Dispose() => _app.Dispose();

        private void RestartTheApp()
        {
            _store = _app.NewStore();
            _vaults = _app.NewProfileService(_store);
            _copies = _app.NewCopyService(_store);
        }

        // Dois cofres diferentes não têm nenhum item em comum.
        private static Profile VaultOf(string owner, int retention = 100) => new()
        {
            Nome = UsualName,
            Boxes =
            [
                new() { BoxName = $"Banco de {owner}", User = owner, Pass = $"banco-{owner}", Obs = "criado" },
                new() { BoxName = $"E-mail de {owner}", User = owner, Pass = $"email-{owner}" },
            ],
            Settings = new VaultSettings { BackupRetentionCount = retention },
        };

        private void Edit(string path, Profile profile, string note, string code = VaultUnlockCode, SaveOptions? options = null)
        {
            profile.Boxes[0].Obs = note;
            _vaults.Save(path, profile, code, options);
        }

        private void EditEveryTwoHours(string path, Profile profile, int times, string code = VaultUnlockCode)
        {
            for (var i = 1; i <= times; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                Edit(path, profile, $"espaçada {i}", code);
            }
        }

        private void EditWithinTheHour(string path, Profile profile, int times)
        {
            for (var i = 1; i <= times; i++)
            {
                _app.Advance(TimeSpan.FromMinutes(3));
                Edit(path, profile, $"seguida {i}");
            }
        }

        private Profile LiveInTheAddress(int retention = 100, string code = OtherVaultUnlockCode)
        {
            var first = VaultOf("ana", retention);
            _vaults.Save(_path, first, code, SaveOptions.NewFile);
            foreach (var minutes in new[] { 10, 15, 15 })
            {
                _app.Advance(TimeSpan.FromMinutes(minutes));
                Edit(_path, first, $"edição aos {minutes}", code);
            }

            return first;
        }

        private List<VaultBackupInfo> BackupsOf(string path) =>
            _store.List().Where(b => b.OriginLocation == path).OrderBy(b => b.CreatedAtUtc).ToList();

        private List<byte[]> ContentsOf(string path) => BackupsOf(path).Select(_store.Read).ToList();

        // O cofre de quem chegou primeiro, já sem o arquivo; sobram os backups.
        private List<byte[]> LoseTheFirstVault(bool leavesAnEmptyFile = false)
        {
            LiveInTheAddress();
            File.Delete(_path);
            if (leavesAnEmptyFile)
                File.WriteAllBytes(_path, []);

            _app.Advance(TimeSpan.FromMinutes(1));
            var left = ContentsOf(_path);
            Assert.True(left.Count >= 2);
            return left;
        }

        private void AssertAllStillThere(List<byte[]> backups, string code = OtherVaultUnlockCode)
        {
            var now = BackupsOf(_path);
            Assert.All(backups, content =>
            {
                var backup = Assert.Single(now, b => _store.Read(b).SequenceEqual(content));
                Assert.Equal("Banco de ana", _vaults.Open(backup.Id, code).Profile.Boxes[0].BoxName);
            });
        }

        // Por reflexão porque o mesmo arquivo também é compilado contra a versão em que Copy ainda não
        // recebia o cofre aberto.
        private VaultCopyStatus Copy(string source, Profile opened)
        {
            var copy = typeof(VaultCopyService).GetMethod(nameof(VaultCopyService.Copy))!;
            object[] arguments = [source, _path, VaultUnlockCode, opened];
            var result = (VaultCopyResult)copy.Invoke(_copies, arguments[..copy.GetParameters().Length])!;
            return result.Status;
        }

        // Como a tela de recuperação decide entre as duas opções.
        private void RestoreAsTheScreenDoes(VaultBackupInfo info, Profile restored, string code) =>
            _vaults.Save(
                _path,
                restored,
                code,
                info.OriginLocation == _path && !info.IsForeign ? SaveOptions.RestoreOverItself : SaveOptions.NewFile);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ANewVaultOnTheAddressOfALostOne_EditedInTheSameHour_KeepsTheBackupsOfTheLostOne(bool emptyFileThere)
        {
            var lost = LoseTheFirstVault(emptyFileThere);
            var newcomer = VaultOf("bia");

            _vaults.Save(_path, newcomer, VaultUnlockCode, SaveOptions.NewFile);
            EditWithinTheHour(_path, newcomer, 4);

            AssertAllStillThere(lost);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ANewVaultThatKeepsOneVersion_EditedForHours_KeepsTheBackupsOfTheLostOne(bool restarts)
        {
            var lost = LoseTheFirstVault();
            var newcomer = VaultOf("bia", retention: 1);

            _vaults.Save(_path, newcomer, VaultUnlockCode, SaveOptions.NewFile);
            if (restarts)
                RestartTheApp();
            EditEveryTwoHours(_path, newcomer, 4);

            AssertAllStillThere(lost);
            Assert.Equal(lost.Count + 1, BackupsOf(_path).Count);
        }

        [Fact]
        public void ANewVaultWhoseMasterPasswordChangesDeletingOldBackups_KeepsTheBackupsOfTheLostOne()
        {
            var lost = LoseTheFirstVault();
            var newcomer = VaultOf("bia");
            _vaults.Save(_path, newcomer, VaultUnlockCode, SaveOptions.NewFile);
            EditEveryTwoHours(_path, newcomer, 2);

            _vaults.Save(_path, newcomer, NewVaultUnlockCode, SaveOptions.Keep);
            _store.DeleteAllFor(_path);

            AssertAllStillThere(lost);
            Assert.Equal(lost.Count, BackupsOf(_path).Count);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CopyingAVaultRepeatedlyToTheAddressOfALostOne_KeepsTheBackupsOfTheLostOne(bool emptyFileThere)
        {
            var lost = LoseTheFirstVault(emptyFileThere);
            var source = _app.PathOf("fonte.gdsbx");
            var copied = VaultOf("bia", retention: 1);
            _vaults.Save(source, copied, VaultUnlockCode, SaveOptions.NewFile);
            Assert.Equal(VaultCopyStatus.Copied, Copy(source, copied));

            for (var i = 1; i <= 3; i++)
            {
                _app.Advance(TimeSpan.FromHours(2));
                Edit(source, copied, $"para copiar {i}");
                Assert.Equal(VaultCopyStatus.Copied, Copy(source, copied));
            }

            AssertAllStillThere(lost);
            _store.DeleteAllFor(source);
            AssertAllStillThere(lost);
        }

        [Fact]
        public void AThirdVaultRestoredOnTheAddressOfALostOne_KeepsTheBackupsOfTheLostOne()
        {
            var lost = LoseTheFirstVault();
            var elsewhere = _app.PathOf("terceiro.gdsbx");
            var third = VaultOf("caio", retention: 1);
            _vaults.Save(elsewhere, third, VaultUnlockCode, SaveOptions.NewFile);
            EditEveryTwoHours(elsewhere, third, 1);
            var backup = Assert.Single(BackupsOf(elsewhere));
            var restored = _vaults.Open(backup.Id, VaultUnlockCode).Profile;

            RestoreAsTheScreenDoes(backup, restored, VaultUnlockCode);
            EditEveryTwoHours(_path, restored, 4);

            AssertAllStillThere(lost);
        }

        [Fact]
        public void RestoringTheLostVaultOverTheOneThatTookItsPlace_KeepsThatOneAndItsBackups()
        {
            LiveInTheAddress(retention: 1);
            File.Delete(_path);
            var newcomer = VaultOf("bia");
            _vaults.Save(_path, newcomer, VaultUnlockCode, SaveOptions.NewFile);
            EditEveryTwoHours(_path, newcomer, 3);
            var current = File.ReadAllBytes(_path);
            var history = BackupsOf(_path).Select(_store.Read).Where(OpensForTheNewcomer).ToList();
            Assert.Equal(3, history.Count);
            var ofTheLostOne = BackupsOf(_path).Last(b => !OpensForTheNewcomer(_store.Read(b)));
            var restored = _vaults.Open(ofTheLostOne.Id, OtherVaultUnlockCode).Profile;

            RestoreAsTheScreenDoes(ofTheLostOne, restored, OtherVaultUnlockCode);
            EditEveryTwoHours(_path, restored, 4, OtherVaultUnlockCode);

            var left = ContentsOf(_path);
            Assert.All(history.Append(current), content => Assert.Contains(left, content.SequenceEqual));
        }

        private bool OpensForTheNewcomer(byte[] content)
        {
            var file = _app.PathOf("conferir.gdsbx");
            File.WriteAllBytes(file, content);
            return _copies.Test(file, VaultUnlockCode).Status == VaultCopyTestStatus.Opened;
        }

        [Theory]
        [InlineData(OtherVaultUnlockCode, false)]
        [InlineData(OtherVaultUnlockCode, true)]
        [InlineData(VaultUnlockCode, false)]
        [InlineData(VaultUnlockCode, true)]
        public void AFileReplacedOutsideTheAppByAnotherVault_KeepsTheBackupsOfTheReplacedOne(string firstCode, bool restarts)
        {
            LiveInTheAddress(code: firstCode);
            var replaced = ContentsOf(_path);
            var elsewhere = _app.PathOf("de-fora.gdsbx");
            _vaults.Save(elsewhere, VaultOf("bia", retention: 1), VaultUnlockCode, SaveOptions.NewFile);
            File.WriteAllBytes(_path, File.ReadAllBytes(elsewhere));
            if (restarts)
                RestartTheApp();

            var newcomer = _vaults.Open(_path, VaultUnlockCode).Profile;
            EditWithinTheHour(_path, newcomer, 3);
            EditEveryTwoHours(_path, newcomer, 3);
            _store.DeleteAllFor(_path);

            AssertAllStillThere(replaced, firstCode);
        }

        private List<string> NotesOf(string path) =>
            BackupsOf(path).Select(b => _vaults.Open(b.Id, VaultUnlockCode).Profile.Boxes[0].Obs).ToList();

        // Controle: proteger o que é de outro não pode congelar a retenção de quem segue no lugar.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheSameVaultEditedOnAnotherDeviceInBetween_IsStillGroupedAndPruned(bool restarts)
        {
            var mine = VaultOf("ana", retention: 3);
            _vaults.Save(_path, mine, VaultUnlockCode, SaveOptions.NewFile);
            EditEveryTwoHours(_path, mine, 5);
            Assert.Equal(new[] { "espaçada 2", "espaçada 3", "espaçada 4" }, NotesOf(_path));

            var elsewhere = _app.PathOf("outro-aparelho.gdsbx");
            mine.Boxes[0].Obs = "do outro aparelho";
            mine.Boxes.Add(new SecretBox { BoxName = "Novo", User = "ana", Pass = "novo" });
            _app.NewProfileService(new FileSystemVaultBackupStore(_app.PathOf("backups-de-la")))
                .Save(elsewhere, mine, VaultUnlockCode, SaveOptions.NewFile);
            File.WriteAllBytes(_path, File.ReadAllBytes(elsewhere));
            if (restarts)
                RestartTheApp();

            mine = _vaults.Open(_path, VaultUnlockCode).Profile;
            EditEveryTwoHours(_path, mine, 1);
            Assert.Equal(new[] { "espaçada 3", "espaçada 4", "do outro aparelho" }, NotesOf(_path));

            EditEveryTwoHours(_path, mine, 3);
            EditWithinTheHour(_path, mine, 4);

            Assert.Equal(new[] { "espaçada 1", "espaçada 2", "seguida 3" }, NotesOf(_path));
            Assert.All(BackupsOf(_path), b => Assert.False(b.IsForeign));
        }

        // Controle: o arquivo sumiu, mas o cofre aberto ainda é o dono do histórico.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnOpenVaultWhoseFileDisappears_IsStillTheSameVaultWhenSavedAgain(bool restarts)
        {
            var mine = VaultOf("ana", retention: 2);
            _vaults.Save(_path, mine, VaultUnlockCode, SaveOptions.NewFile);
            EditEveryTwoHours(_path, mine, 3);
            if (restarts)
            {
                RestartTheApp();
                mine = _vaults.Open(_path, VaultUnlockCode).Profile;
            }

            File.Delete(_path);
            EditEveryTwoHours(_path, mine, 3);

            Assert.Equal(new[] { "espaçada 1", "espaçada 2" }, NotesOf(_path));
            Assert.All(BackupsOf(_path), b => Assert.False(b.IsForeign));

            _store.DeleteAllFor(_path);
            Assert.Empty(BackupsOf(_path));
        }
    }
}
