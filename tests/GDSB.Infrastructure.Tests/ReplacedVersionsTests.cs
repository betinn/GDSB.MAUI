using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using GDSB.Domain.Entities;
using GDSB.Infrastructure.Backup;
using Xunit;
using static GDSB.Infrastructure.Tests.VaultHarness;

namespace GDSB.Infrastructure.Tests
{
    // As versões que saíram da tela porque o arquivo mudou por fora têm vagas próprias: não disputam com
    // os backups que a pessoa escolheu manter.
    public sealed class ReplacedVersionsTests : IDisposable
    {
        private const string NewVaultUnlockCode = "senha-trocada-789012";

        private readonly VaultHarness _app = new();
        private readonly string _path;
        private FileSystemVaultBackupStore _store;
        private ProfileFileService _vaults;

        public ReplacedVersionsTests()
        {
            _path = _app.PathOf();
            _store = _app.Store;
            _vaults = _app.Vaults;
        }

        public void Dispose() => _app.Dispose();

        private void RestartTheApp()
        {
            _store = _app.NewStore();
            _vaults = _app.NewProfileService(_store);
        }

        private string Folder =>
            Path.Combine(_app.BackupRoot, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_path))));

        private string ListPath => Path.Combine(Folder, "meta.json");

        private static Profile VaultOf(string owner, string note, int retention = 100) => new()
        {
            Nome = "Meu Cofre",
            Boxes =
            [
                new() { BoxName = "Banco", User = owner, Pass = $"banco-{owner}", Obs = note },
                new() { BoxName = "E-mail", User = owner, Pass = $"email-{owner}" },
            ],
            Settings = new VaultSettings { BackupRetentionCount = retention },
        };

        private void Save(Profile profile, string note, string code = VaultUnlockCode)
        {
            _app.Advance(TimeSpan.FromHours(2));
            profile.Boxes[0].Obs = note;
            _vaults.Save(_path, profile, code);
        }

        // A versão `note` do cofre sai da tela; a assinatura é a do arquivo em que ela estava. Ela pede
        // retenção de um só: nem assim guardá-la apaga um backup comum.
        private void Replace(string owner, string note, string code = VaultUnlockCode)
        {
            _app.Advance(TimeSpan.FromMinutes(1));
            _vaults.KeepVersion(_path, VaultOf(owner, note, retention: 1), code, $"arquivo de {note}");
        }

        private void ReplaceMany(string owner, int first, int last, string code = VaultUnlockCode)
        {
            for (var i = first; i <= last; i++)
                Replace(owner, $"trocada {i}", code);
        }

        private static List<string> Versions(int first, int last) =>
            Enumerable.Range(first, last - first + 1).Select(i => $"trocada {i}").ToList();

        private List<VaultBackupInfo> Listed(Func<VaultBackupInfo, bool> isWanted) =>
            _store.List().Where(b => b.OriginLocation == _path && isWanted(b)).OrderBy(b => b.CreatedAtUtc).ToList();

        private List<string> ReplacedNotes(string code = VaultUnlockCode) =>
            Listed(b => b.IsReplaced && !b.IsForeign).Select(b => _app.NoteIn(b.Id, code)).ToList();

        private List<byte[]> ContentsOf(Func<VaultBackupInfo, bool> isWanted) => Listed(isWanted).Select(_store.Read).ToList();

        private void AssertStillThere(IEnumerable<byte[]> contents)
        {
            var now = ContentsOf(_ => true);
            Assert.All(contents, content => Assert.Contains(now, content.SequenceEqual));
        }

        // Deixa a retenção cheia e com algo já apagado por ela.
        private Profile FillTheRetention(BackupRetentionMode mode, int limit)
        {
            var profile = VaultOf("ana", "criado");
            profile.Settings.BackupRetentionMode = mode;
            profile.Settings.BackupRetentionCount = limit;
            profile.Settings.BackupRetentionDays = limit;
            _vaults.Save(_path, profile, VaultUnlockCode, SaveOptions.NewFile);
            for (var i = 1; i <= 5; i++)
            {
                if (mode == BackupRetentionMode.Days)
                    _app.Advance(TimeSpan.FromDays(1));
                Save(profile, $"comum {i}");
            }

            return profile;
        }

        [Theory]
        [InlineData(BackupRetentionMode.Count, 1)]
        [InlineData(BackupRetentionMode.Count, 3)]
        [InlineData(BackupRetentionMode.Days, 2)]
        public void WithTheRetentionFull_ManyReplacedVersions_TakeNoOrdinaryBackup(BackupRetentionMode mode, int limit)
        {
            FillTheRetention(mode, limit);
            var ordinary = Listed(_ => true).Select(b => b.Id).ToList();
            Assert.InRange(ordinary.Count, 1, 4);
            _app.Advance(TimeSpan.FromDays(30));

            ReplaceMany("ana", 1, 25);

            Assert.Equal(ordinary, Listed(b => !b.IsReplaced).Select(b => b.Id));
            Assert.Equal(Versions(16, 25), ReplacedNotes());
            RestartTheApp();
            Assert.Equal(ordinary, Listed(b => !b.IsReplaced).Select(b => b.Id));
            Assert.Equal(Versions(16, 25), ReplacedNotes());
        }

        [Theory]
        [InlineData(BackupRetentionMode.Count, 3, 120)]
        [InlineData(BackupRetentionMode.Count, 3, 7)]
        [InlineData(BackupRetentionMode.Days, 1, 120)]
        [InlineData(BackupRetentionMode.Days, 1, 7)]
        public void SavingWithReplacedVersionsInTheList_KeepsTheSameBackupsAsWithoutThem(
            BackupRetentionMode mode, int limit, int minutesBetweenSaves)
        {
            using var plain = new VaultHarness();
            var plainPath = plain.PathOf();
            var here = Sample("criado");
            here.Settings = new VaultSettings { BackupRetentionMode = mode, BackupRetentionCount = limit, BackupRetentionDays = limit };
            var there = Sample("criado");
            there.Settings = here.Settings;
            _app.CreateVault(_path, here);
            plain.CreateVault(plainPath, there);

            for (var i = 1; i <= 25; i++)
            {
                _app.Advance(TimeSpan.FromMinutes(minutesBetweenSaves));
                plain.Advance(TimeSpan.FromMinutes(minutesBetweenSaves));
                _app.Vaults.KeepVersion(_path, Sample($"trocada {i}"), VaultUnlockCode, $"arquivo {i}");
                _app.Edit(_path, here, $"comum {i}");
                plain.Edit(plainPath, there, $"comum {i}");

                Assert.Equal(
                    plain.BackupsOf(plainPath).Select(b => b.CreatedAtUtc),
                    Listed(b => !b.IsReplaced).Select(b => b.CreatedAtUtc));
            }

            Assert.Equal(plain.NotesBackedUpFor(plainPath), Listed(b => !b.IsReplaced).Select(b => _app.NoteIn(b.Id)));
            Assert.Equal(Versions(16, 25), ReplacedNotes());
        }

        // Dentro do prazo só o teto de 100 apaga.
        [Fact]
        public void TheCeilingOfAHundred_CountsOnlyTheOrdinaryOnes()
        {
            var inTime = new BackupRetentionPolicy(BackupRetentionMode.Days, 1, 365);
            void Add(string content, BackupStoreMode mode)
            {
                _app.Advance(TimeSpan.FromMinutes(1));
                var signature = mode == BackupStoreMode.Replaced ? content : null;
                var stored = _store.Store(
                    _path, "Cofre", Encoding.UTF8.GetBytes(content), VaultBackupKind.Rolling, mode, replacedSignature: signature);
                _store.Commit(stored, inTime, _ => true);
            }

            for (var i = 1; i <= 99; i++)
                Add($"comum {i}", BackupStoreMode.Keep);
            for (var i = 1; i <= 12; i++)
                Add($"trocada {i}", BackupStoreMode.Replaced);
            Add("comum 100", BackupStoreMode.Keep);

            Assert.Equal(100, Listed(b => !b.IsReplaced).Count);
            Assert.Equal(10, Listed(b => b.IsReplaced).Count);

            Add("comum 101", BackupStoreMode.Keep);

            Assert.Equal(100, Listed(b => !b.IsReplaced).Count);
            Assert.Equal("comum 2", Encoding.UTF8.GetString(_store.Read(Listed(b => !b.IsReplaced)[0])));
            Assert.Equal(10, Listed(b => b.IsReplaced).Count);
        }

        // A lista como a 1.1.0 a grava, só com os três campos que ela conhece.
        private void RewriteTheListAsThePublishedVersion()
        {
            var list = JsonNode.Parse(File.ReadAllText(ListPath))!;
            var entries = new JsonObject();
            foreach (var (name, entry) in list["Entries"]!.AsObject())
            {
                entries[name] = new JsonObject
                {
                    ["VaultName"] = entry!["VaultName"]!.DeepClone(),
                    ["Kind"] = entry["Kind"]!.DeepClone(),
                    ["CreatedAtUtc"] = entry["CreatedAtUtc"]!.DeepClone(),
                };
            }

            File.WriteAllText(ListPath, new JsonObject { ["OriginLocation"] = _path, ["Entries"] = entries }.ToJsonString());
        }

        [Theory]
        [InlineData(VaultUnlockCode, false, false, false)]
        [InlineData(VaultUnlockCode, true, false, true)]
        [InlineData(VaultUnlockCode, false, true, true)]
        [InlineData(VaultUnlockCode, true, true, false)]
        [InlineData(OtherVaultUnlockCode, false, false, true)]
        [InlineData(OtherVaultUnlockCode, true, false, false)]
        [InlineData(OtherVaultUnlockCode, false, true, false)]
        [InlineData(OtherVaultUnlockCode, true, true, true)]
        public void WhenAnotherVaultTakesTheAddress_TheOnesOfTheFirstNeverLeaveNorCount(
            string firstCode, bool restarts, bool startsInThePublishedVersion, bool arrivesFromOutside)
        {
            var first = VaultOf("ana", "criado");
            _vaults.Save(_path, first, firstCode, SaveOptions.NewFile);
            for (var i = 1; i <= 3; i++)
                Save(first, $"comum {i}", firstCode);
            if (startsInThePublishedVersion)
            {
                RewriteTheListAsThePublishedVersion();
                RestartTheApp();
            }

            ReplaceMany("ana", 1, 10, firstCode);
            var ofTheFirst = ContentsOf(_ => true);
            Assert.Equal(13, ofTheFirst.Count);

            var newcomer = VaultOf("bia", "criado", retention: 1);
            if (arrivesFromOutside)
            {
                _app.NewOtherDevice().Save(_path, newcomer, VaultUnlockCode, SaveOptions.NewFile);
                newcomer = _vaults.Open(_path, VaultUnlockCode).Profile;
            }
            else
            {
                File.Delete(_path);
                _vaults.Save(_path, newcomer, VaultUnlockCode, SaveOptions.NewFile);
            }

            for (var i = 1; i <= 12; i++)
            {
                if (restarts && i % 4 == 0)
                {
                    RestartTheApp();
                    newcomer = _vaults.Open(_path, VaultUnlockCode).Profile;
                }

                Replace("bia", $"trocada {i}");
                AssertStillThere(ofTheFirst);
            }

            Assert.Equal(Versions(3, 12), ReplacedNotes());
            for (var i = 1; i <= 3; i++)
                Save(newcomer, $"dela {i}");
            AssertStillThere(ofTheFirst);
            Assert.Equal(10, Listed(b => b.IsReplaced && b.IsForeign).Count);
            Assert.Equal(Versions(3, 12), ReplacedNotes());

            _vaults.ProveBackups(_path, newcomer, VaultUnlockCode);
            _store.DeleteAllFor(_path);
            AssertStillThere(ofTheFirst);
            Assert.Empty(ReplacedNotes());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheSameVersionAgain_TakesNoOtherPlaceAndBecomesTheNewest(bool restarts)
        {
            _app.CreateVault(_path, VaultOf("ana", "criado"));
            ReplaceMany("ana", 1, 10);
            var kept = Listed(b => b.IsReplaced);
            if (restarts)
                RestartTheApp();

            Replace("ana", "trocada 1");

            var now = Listed(b => b.IsReplaced);
            Assert.Equal(kept.Select(b => b.Id).Order(), now.Select(b => b.Id).Order());
            Assert.Equal(kept[0].Id, now[^1].Id);
            Assert.Equal(_app.Now, now[^1].CreatedAtUtc);

            Replace("ana", "trocada 11");
            Assert.Equal([.. Versions(3, 10), "trocada 1", "trocada 11"], ReplacedNotes());
        }

        [Fact]
        public void TwoVersionsTakingTurns_UseTwoPlaces()
        {
            _app.CreateVault(_path, VaultOf("ana", "criado"));
            Replace("ana", "terceira");

            for (var i = 0; i < 6; i++)
            {
                Replace("ana", "daqui");
                Replace("ana", "de lá");
            }

            Assert.Equal(new[] { "terceira", "daqui", "de lá" }, ReplacedNotes());
        }

        // A assinatura é a do arquivo; o que se guarda é o que estava na tela.
        [Fact]
        public void WhatChangedSinceItLeftTheFile_IsNotTakenForTheVersionAlreadyKept()
        {
            _app.CreateVault(_path, VaultOf("ana", "criado"));

            _vaults.KeepVersion(_path, VaultOf("ana", "como no arquivo"), VaultUnlockCode, "arquivo");
            _app.Advance(TimeSpan.FromMinutes(1));
            _vaults.KeepVersion(_path, VaultOf("ana", "mexida na tela"), VaultUnlockCode, "arquivo");

            Assert.Equal(new[] { "como no arquivo", "mexida na tela" }, ReplacedNotes());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WhenTheFileOfTheKeptVersionIsGoneOrDamaged_ItIsKeptAgain(bool isGone)
        {
            _app.CreateVault(_path, VaultOf("ana", "criado"));
            Replace("ana", "única");
            var lost = Assert.Single(Listed(b => b.IsReplaced)).Id;
            if (isGone)
                File.Delete(lost);
            else
                File.WriteAllBytes(lost, File.ReadAllBytes(lost)[..^1]);

            Replace("ana", "única");

            Assert.Equal("única", _app.NoteIn(Assert.Single(Listed(b => b.IsReplaced && b.Id != lost || isGone && b.IsReplaced)).Id));
        }

        // Sem conseguir separar os backups de outro cofre, nada sai, nem agora nem quando a dúvida acaba.
        [Theory]
        [InlineData(VaultUnlockCode)]
        [InlineData(OtherVaultUnlockCode)]
        public void InDoubtAboutTheOwner_TheVersionIsKeptAndNothingLeavesThenOrLater(string firstCode)
        {
            var first = VaultOf("ana", "criado");
            _vaults.Save(_path, first, firstCode, SaveOptions.NewFile);
            Save(first, "comum 1", firstCode);
            Save(first, "comum 2", firstCode);
            ReplaceMany("ana", 1, 10, firstCode);
            var ofTheFirst = ContentsOf(_ => true);
            Assert.Equal(12, ofTheFirst.Count);
            _app.NewOtherDevice().Save(_path, VaultOf("bia", "criado", retention: 1), VaultUnlockCode, SaveOptions.NewFile);

            _store = _app.NewStore();
            _vaults = _app.NewProfileService(new SabotagedBackupStore(_store) { FailProtect = true });
            _vaults.Open(_path, VaultUnlockCode);
            Replace("bia", "na dúvida");

            Assert.Equal(13, ContentsOf(_ => true).Count);
            AssertStillThere(ofTheFirst);

            RestartTheApp();
            var newcomer = _vaults.Open(_path, VaultUnlockCode).Profile;
            ReplaceMany("bia", 1, 10);
            Save(newcomer, "dela 1");
            Save(newcomer, "dela 2");

            AssertStillThere(ofTheFirst);
            Assert.Equal(Versions(1, 10), ReplacedNotes().Except(["na dúvida"]));
        }

        [Fact]
        public void WithAnUnfinishedWriteInTheFile_NothingLeavesUntilTheNextOneThatWorks()
        {
            var profile = VaultOf("ana", "criado");
            _app.CreateVault(_path, profile);
            ReplaceMany("ana", 1, 10);
            _app.Files.FailWritesAfterBytes = 20;
            _app.Files.FailingWrites = 1;
            Assert.Throws<IOException>(() => _vaults.Save(_path, profile, VaultUnlockCode));

            ReplaceMany("ana", 11, 12);
            Assert.Equal(Versions(1, 12), ReplacedNotes());

            _vaults.Save(_path, profile, VaultUnlockCode);
            Assert.Equal(Versions(1, 12), ReplacedNotes());
            Replace("ana", "trocada 13");
            Assert.Equal(Versions(4, 13), ReplacedNotes());
        }

        // Uma pasta no lugar do arquivo temporário impede a gravação, como o disco cheio.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WithoutSpaceToKeepTheVersion_ItThrowsAndNothingLeaves(bool fitsTheVersionButNotTheList)
        {
            var profile = FillTheRetention(BackupRetentionMode.Count, 1);
            ReplaceMany("ana", 1, 10);
            var before = ContentsOf(_ => true);
            _app.Advance(TimeSpan.FromMinutes(1));
            var name = VaultBackupNaming.BuildName(
                "Meu Cofre.GDSBX", VaultBackupNaming.ReplacedMark + VaultBackupNaming.RollingSuffix, _app.Now);
            var blocked = (fitsTheVersionButNotTheList ? ListPath : Path.Combine(Folder, name)) + ".tmp";
            Directory.CreateDirectory(blocked);

            var failure = Record.Exception(
                () => _vaults.KeepVersion(_path, VaultOf("ana", "sem espaço"), VaultUnlockCode, "arquivo sem espaço"));

            Assert.True(failure is IOException or UnauthorizedAccessException);
            AssertStillThere(before);
            Directory.Delete(blocked);
            RestartTheApp();
            AssertStillThere(before);
            Assert.Single(Listed(b => !b.IsReplaced));

            // O que chegou a entrar na pasta continua sem disputar vaga com os comuns.
            Save(profile, "comum 6");
            Assert.Equal("comum 5", _app.NoteIn(Assert.Single(Listed(b => !b.IsReplaced)).Id));
            Assert.Equal(fitsTheVersionButNotTheList ? 11 : 10, Listed(b => b.IsReplaced).Count);
        }

        [Fact]
        public void AListFromThePublishedVersion_IsReadAsOrdinaryBackups()
        {
            var profile = FillTheRetention(BackupRetentionMode.Count, 3);
            RewriteTheListAsThePublishedVersion();
            RestartTheApp();
            Assert.Equal(3, Listed(b => !b.IsReplaced && !b.IsForeign).Count);

            Replace("ana", "trocada 1");
            Save(profile, "comum 6");

            Assert.Equal(new[] { "comum 3", "comum 4", "comum 5" }, Listed(b => !b.IsReplaced).Select(b => _app.NoteIn(b.Id)));
            Assert.Equal(Versions(1, 1), ReplacedNotes());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WhenTheListIsLostOrRewrittenByAnOlderApp_TheyStillDoNotCompeteWithTheOrdinaryOnes(bool isRewritten)
        {
            var profile = FillTheRetention(BackupRetentionMode.Count, 3);
            ReplaceMany("ana", 1, 10);
            if (isRewritten)
                RewriteTheListAsThePublishedVersion();
            else
                File.WriteAllText(ListPath, "{ cortado");
            RestartTheApp();

            _vaults.Save(_path, profile, VaultUnlockCode);
            Save(profile, "comum 6");

            Assert.Equal(new[] { "comum 4", "comum 5", "comum 5" }, Listed(b => !b.IsReplaced).Select(b => _app.NoteIn(b.Id)));
            Assert.Equal(Versions(1, 10), ReplacedNotes());
        }

        // Sem a lista não há prova de dono: cada uma é conferida antes de sair.
        [Theory]
        [InlineData(VaultUnlockCode)]
        [InlineData(OtherVaultUnlockCode)]
        public void WhenTheListIsLostAndAnotherVaultArrives_TheOnesOfTheFirstNeverLeave(string firstCode)
        {
            _vaults.Save(_path, VaultOf("ana", "criado"), firstCode, SaveOptions.NewFile);
            ReplaceMany("ana", 1, 5, firstCode);
            var ofTheFirst = ContentsOf(_ => true);
            File.WriteAllText(ListPath, "{ cortado");
            RestartTheApp();
            _app.NewOtherDevice().Save(_path, VaultOf("bia", "criado"), VaultUnlockCode, SaveOptions.NewFile);
            _vaults.Open(_path, VaultUnlockCode);

            ReplaceMany("bia", 1, 12);

            Assert.Equal(5, ofTheFirst.Count);
            AssertStillThere(ofTheFirst);
            Assert.All(Versions(3, 12), note => Assert.Contains(
                Listed(b => b.IsReplaced), b => _store.Read(b) is { } content && !ofTheFirst.Exists(content.SequenceEqual) && _app.NoteIn(b.Id) == note));
        }

        [Fact]
        public void WhenTheListIsLostAfterTheAddressChangedHands_BothMarksRemain()
        {
            for (var i = 1; i <= 2; i++)
            {
                _store.Store(
                    _path, "Cofre", Encoding.UTF8.GetBytes($"conteúdo {i}"), VaultBackupKind.Rolling, BackupStoreMode.Replaced,
                    replacedSignature: $"arquivo {i}");
                _store.ProtectHistory(_path);
            }

            File.Delete(ListPath);
            RestartTheApp();

            Assert.Equal(2, _store.List().Count(b => b.IsReplaced && b.IsForeign));
        }

        [Fact]
        public void DeletingTheOldBackupsWhenThePasswordChanges_TakesTheReplacedOnesToo()
        {
            var profile = FillTheRetention(BackupRetentionMode.Count, 3);
            ReplaceMany("ana", 1, 3);
            RestartTheApp();
            _vaults.Open(_path, VaultUnlockCode);

            _vaults.ProveBackups(_path, profile, VaultUnlockCode);
            _vaults.Save(_path, profile, NewVaultUnlockCode, SaveOptions.Keep);
            _store.DeleteAllFor(_path);

            Assert.Empty(Listed(_ => true));
        }

        [Fact]
        public void AReplacedVersion_CanBeRestoredAndDeletedByHand()
        {
            var profile = VaultOf("ana", "atual", retention: 1);
            _app.CreateVault(_path, profile);
            ReplaceMany("ana", 1, 3);
            var chosen = Listed(b => b.IsReplaced)[1];

            _vaults.Save(_path, _vaults.Open(chosen.Id, VaultUnlockCode).Profile, VaultUnlockCode, SaveOptions.RestoreOverItself);

            Assert.Equal("trocada 2", _app.NoteIn(_path));
            Assert.Equal("atual", _app.NoteIn(Assert.Single(Listed(b => !b.IsReplaced)).Id));
            Assert.Equal(Versions(1, 3), ReplacedNotes());

            _store.Delete(chosen);
            Assert.False(File.Exists(chosen.Id));
            Assert.Equal(new[] { "trocada 1", "trocada 3" }, ReplacedNotes());
        }
    }
}
