using System.Text;
using GDSB.Domain.Entities;
using GDSB.Infrastructure.Backup;
using Xunit;

namespace GDSB.Infrastructure.Tests.Backup
{
    public class FileSystemVaultBackupStoreTests : IDisposable
    {
        private const string Origin = "content://fake-vault";
        private const string VaultName = "Cofre de teste";

        private static readonly BackupRetentionPolicy DefaultRetention = new(BackupRetentionMode.Count, 10, 5);

        private readonly string _root = Path.Combine(Path.GetTempPath(), $"gdsb-backups-{Guid.NewGuid():N}");
        private readonly FileSystemVaultBackupStore _sut;

        // Relógio falso, avançado manualmente entre saves - é o que torna determinístico tanto o
        // "timestamps distintos" (poda por quantidade) quanto a poda por dias.
        private DateTime _now = new(2026, 9, 2, 12, 0, 0, DateTimeKind.Utc);

        public FileSystemVaultBackupStoreTests()
        {
            _sut = new FileSystemVaultBackupStore(_root, () => _now);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }

        private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

        // O que esta versão guarda já nasce com prova.
        private static bool NeverAsked(byte[] content) => throw new InvalidOperationException("não há o que conferir");

        private void Tick(int seconds = 1) => _now = _now.AddSeconds(seconds);

        // Como o app faz quando a gravação do cofre dá certo. Keep tira a rajada da conta.
        private VaultBackupInfo Save(string content, BackupRetentionPolicy retention, BackupStoreMode mode = BackupStoreMode.Keep)
        {
            var stored = _sut.Store(Origin, VaultName, Bytes(content), VaultBackupKind.Rolling, mode);
            _sut.Commit(stored, retention, NeverAsked);
            return stored;
        }

        [Fact]
        public void Store_Rolling_AccumulatesVersionsInsteadOfOverwriting()
        {
            var first = _sut.Store(Origin, VaultName, Bytes("versão 1"), VaultBackupKind.Rolling);
            Tick();
            var second = _sut.Store(Origin, VaultName, Bytes("versão 2"), VaultBackupKind.Rolling);

            var backups = _sut.List();

            Assert.Equal(2, backups.Count);
            Assert.NotEqual(first.Id, second.Id);
            Assert.Equal("versão 1", Encoding.UTF8.GetString(_sut.Read(first)));
            Assert.Equal("versão 2", Encoding.UTF8.GetString(_sut.Read(second)));
        }

        [Fact]
        public void Store_Rolling_SameSecondCollision_SuffixesTheFileName()
        {
            var first = _sut.Store(Origin, VaultName, Bytes("versão 1"), VaultBackupKind.Rolling);
            var second = _sut.Store(Origin, VaultName, Bytes("versão 2"), VaultBackupKind.Rolling);

            Assert.NotEqual(first.Id, second.Id);
            Assert.Equal(2, _sut.List().Count);
        }

        [Fact]
        public void Store_Rolling_CountMode_KeepsExactlyTheConfiguredNumberOfVersions()
        {
            var retention = new BackupRetentionPolicy(BackupRetentionMode.Count, 3, 5);

            for (var i = 1; i <= 5; i++)
            {
                Save($"versão {i}", retention);
                Tick();
            }

            var backups = _sut.List();

            Assert.Equal(3, backups.Count);
            Assert.Equal(3, backups.Select(b => b.CreatedAtUtc).Distinct().Count());
            Assert.DoesNotContain(backups, b => Encoding.UTF8.GetString(_sut.Read(b)) == "versão 1");
            Assert.DoesNotContain(backups, b => Encoding.UTF8.GetString(_sut.Read(b)) == "versão 2");
            Assert.Contains(backups, b => Encoding.UTF8.GetString(_sut.Read(b)) == "versão 5");
        }

        [Fact]
        public void Store_Rolling_DaysMode_PrunesVersionsOlderThanTheLimit()
        {
            var retention = new BackupRetentionPolicy(BackupRetentionMode.Days, 10, 5);

            Save("antigo", retention);
            _now = _now.AddDays(6);
            var recent = Save("recente", retention);

            var backup = Assert.Single(_sut.List());
            Assert.Equal(recent.Id, backup.Id);
        }

        [Fact]
        public void Store_Rolling_DaysMode_StillRespectsHardCeiling()
        {
            var retention = new BackupRetentionPolicy(BackupRetentionMode.Days, 10, 36500);

            for (var i = 0; i < BackupRetentionPolicy.HardCeiling + 5; i++)
            {
                Save($"versão {i}", retention);
                Tick();
            }

            Assert.Equal(BackupRetentionPolicy.HardCeiling, _sut.List().Count);
        }

        [Fact]
        public void Store_Rolling_NeverPrunesTheMostRecentVersion_EvenWhenPolicyWouldDeleteEverything()
        {
            var retention = new BackupRetentionPolicy(BackupRetentionMode.Count, 0, 5);

            Save("v1", retention);
            Tick();
            var latest = Save("v2", retention);

            var backup = Assert.Single(_sut.List());
            Assert.Equal(latest.Id, backup.Id);
        }

        [Fact]
        public void Store_LegacyV1_WithDifferentContent_KeepsBothAndNeverOverwrites()
        {
            var first = _sut.Store(Origin, VaultName, Bytes("original v1"), VaultBackupKind.LegacyV1);
            var second = _sut.Store(Origin, VaultName, Bytes("outro original v1"), VaultBackupKind.LegacyV1);

            Assert.NotEqual(first.Id, second.Id);
            Assert.Equal(2, _sut.List().Count);
            Assert.Equal("original v1", Encoding.UTF8.GetString(_sut.Read(first)));
            Assert.Equal("outro original v1", Encoding.UTF8.GetString(_sut.Read(second)));
        }

        [Fact]
        public void Store_LegacyV1_WithTheSameContent_DoesNotDuplicate()
        {
            var first = _sut.Store(Origin, VaultName, Bytes("original v1"), VaultBackupKind.LegacyV1);
            var again = _sut.Store(Origin, VaultName, Bytes("original v1"), VaultBackupKind.LegacyV1);

            Assert.Equal(first.Id, again.Id);
            Assert.Single(_sut.List());
        }

        [Fact]
        public void Store_WithoutCommit_DeletesNothing()
        {
            var retention = new BackupRetentionPolicy(BackupRetentionMode.Count, 1, 5);
            Save("boa", retention, BackupStoreMode.Coalesce);
            Tick();

            _sut.Store(Origin, VaultName, Bytes("versão 2"), VaultBackupKind.Rolling);
            Tick();
            _sut.Store(Origin, VaultName, Bytes("versão 3"), VaultBackupKind.Rolling);

            Assert.Equal(3, _sut.List().Count);
        }

        [Fact]
        public void Commit_OfAKeptBackup_LeavesItOutOfTheBurst()
        {
            var retention = new BackupRetentionPolicy(BackupRetentionMode.Count, 10, 5);
            Save("1", retention, BackupStoreMode.Coalesce);
            Tick();
            Save("2", retention, BackupStoreMode.Coalesce);
            Tick();
            Save("guardada", retention, BackupStoreMode.Keep);
            Tick();

            Save("4", retention, BackupStoreMode.Coalesce);

            Assert.Contains(_sut.List(), b => Encoding.UTF8.GetString(_sut.Read(b)) == "guardada");
        }

        [Fact]
        public void Store_LegacyV1_IsNeverPrunedAndDoesNotCountTowardRollingRetention()
        {
            var retention = new BackupRetentionPolicy(BackupRetentionMode.Count, 1, 5);

            var legacy = _sut.Store(Origin, VaultName, Bytes("original v1"), VaultBackupKind.LegacyV1);
            Save("rolling 1", retention);
            Tick();
            Save("rolling 2", retention);

            var backups = _sut.List();

            Assert.Equal(2, backups.Count);
            Assert.Contains(backups, b => b.Id == legacy.Id);
            Assert.Contains(backups, b => b.Kind == VaultBackupKind.Rolling
                && Encoding.UTF8.GetString(_sut.Read(b)) == "rolling 2");
        }

        [Fact]
        public void List_ReturnsReadableNameAndOrigin()
        {
            _sut.Store(Origin, VaultName, Bytes("conteúdo"), VaultBackupKind.Rolling);

            var backup = Assert.Single(_sut.List());
            Assert.Equal(Origin, backup.OriginLocation);
            Assert.Equal(VaultName, backup.VaultName);
            Assert.StartsWith(VaultBackupNaming.Prefix, backup.DisplayName);
            Assert.EndsWith(VaultBackupNaming.RollingSuffix, backup.DisplayName);
        }

        [Fact]
        public void List_ReturnsBothKindsForSameOrigin()
        {
            _sut.Store(Origin, VaultName, Bytes("rolling"), VaultBackupKind.Rolling);
            _sut.Store(Origin, VaultName, Bytes("legacy"), VaultBackupKind.LegacyV1);

            var backups = _sut.List();

            Assert.Equal(2, backups.Count);
            Assert.Contains(backups, b => b.Kind == VaultBackupKind.Rolling);
            Assert.Contains(backups, b => b.Kind == VaultBackupKind.LegacyV1);
        }

        [Fact]
        public void Delete_RemovesOnlyThatBackup()
        {
            _sut.Store(Origin, VaultName, Bytes("rolling"), VaultBackupKind.Rolling);
            var legacy = _sut.Store(Origin, VaultName, Bytes("legacy"), VaultBackupKind.LegacyV1);

            _sut.Delete(legacy);

            var remaining = Assert.Single(_sut.List());
            Assert.Equal(VaultBackupKind.Rolling, remaining.Kind);
            Assert.False(File.Exists(legacy.Id));
        }

        [Fact]
        public void Commit_AtTheCeiling_LeavesForeignContentOutOfTheCount()
        {
            var retention = new BackupRetentionPolicy(BackupRetentionMode.Count, 1000, 5);
            var foreign = _sut.Store(Origin, "copia", Bytes("de outro"), VaultBackupKind.Rolling, BackupStoreMode.Foreign);
            _sut.Commit(foreign, retention, NeverAsked);

            for (var i = 0; i < BackupRetentionPolicy.HardCeiling + 5; i++)
            {
                Tick();
                Save($"versão {i}", retention);
            }

            var backups = _sut.List();
            Assert.Equal(BackupRetentionPolicy.HardCeiling + 1, backups.Count);
            Assert.Contains(backups, b => b.Id == foreign.Id);
        }

        [Fact]
        public void Store_Foreign_IsNeitherReplacedNorTheStartOfABurst()
        {
            Save("1", DefaultRetention, BackupStoreMode.Coalesce);
            Tick();
            _sut.Store(Origin, "copia", Bytes("de outro"), VaultBackupKind.Rolling, BackupStoreMode.Foreign);
            for (var i = 2; i <= 4; i++)
            {
                Tick();
                Save($"{i}", DefaultRetention, BackupStoreMode.Coalesce);
            }

            Assert.Equal(
                new[] { "1", "de outro", "4" },
                _sut.List().OrderBy(b => b.CreatedAtUtc).Select(b => Encoding.UTF8.GetString(_sut.Read(b))));
        }

        [Fact]
        public void ProtectHistory_MarksItInTheFileNamesAndKeepsWhatIsStoredNextValid()
        {
            _sut.Store(Origin, VaultName, Bytes("original"), VaultBackupKind.LegacyV1);
            _sut.Store(Origin, VaultName, Bytes("1"), VaultBackupKind.Rolling);
            _sut.Store(Origin, VaultName, Bytes("2"), VaultBackupKind.Rolling);

            _sut.ProtectHistory(Origin);
            var stored = _sut.Store(Origin, "copia", Bytes("3"), VaultBackupKind.Rolling, BackupStoreMode.Foreign);
            _sut.Commit(stored, DefaultRetention, NeverAsked);

            var backups = _sut.List();
            Assert.Equal(4, backups.Count);
            Assert.All(backups, b => Assert.True(b.IsForeign && VaultBackupNaming.IsForeignName(b.DisplayName)));
            Assert.Equal(
                new[] { "1", "2", "3", "original" }, backups.Select(b => Encoding.UTF8.GetString(_sut.Read(b))).Order());
            Assert.Equal("3", Encoding.UTF8.GetString(_sut.Read(stored)));
            Assert.Contains(backups, b => b.Id == stored.Id);
        }

        // No Windows o arquivo em uso fica sem a marca no nome, e pode voltar a ser o recém-guardado.
        [Fact]
        public void Commit_NeverRenamesTheBackupThatWasJustStored()
        {
            var history = _sut.Store(Origin, VaultName, Bytes("1"), VaultBackupKind.Rolling);
            using (new FileStream(history.Id, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                _sut.ProtectHistory(Origin);
                _sut.Commit(_sut.Store(Origin, "copia", Bytes("2"), VaultBackupKind.Rolling, BackupStoreMode.Foreign), DefaultRetention, NeverAsked);
            }

            var stored = _sut.Store(Origin, VaultName, Bytes("1"), VaultBackupKind.Rolling, BackupStoreMode.Foreign);
            _sut.Commit(stored, DefaultRetention, NeverAsked);

            Assert.Equal("1", Encoding.UTF8.GetString(_sut.Read(stored)));
            Assert.Equal(2, _sut.List().Count);
        }

        // O meta.json publicado não tinha nenhuma das marcas novas.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void EntriesFromThePreviousVersion_OnlyLeaveWithProofOfTheirOwner(bool isSameVault)
        {
            var first = _sut.Store(Origin, VaultName, Bytes("antiga 1"), VaultBackupKind.Rolling);
            Tick();
            var second = _sut.Store(Origin, VaultName, Bytes("antiga 2"), VaultBackupKind.Rolling);
            File.WriteAllText(
                Path.Combine(Path.GetDirectoryName(first.Id)!, "meta.json"),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    OriginLocation = Origin,
                    Entries = new[] { second, first }.ToDictionary(
                        b => b.DisplayName, b => new { b.VaultName, Kind = 0, b.CreatedAtUtc }),
                }));
            Tick();

            var asked = new List<string>();
            bool Answer(byte[] content)
            {
                asked.Add(Encoding.UTF8.GetString(content));
                return isSameVault;
            }

            var stored = _sut.Store(Origin, VaultName, Bytes("nova"), VaultBackupKind.Rolling, BackupStoreMode.Keep);
            _sut.Commit(stored, new BackupRetentionPolicy(BackupRetentionMode.Count, 2, 5), Answer);
            Assert.Equal(new[] { "antiga 2", "antiga 1" }, asked);
            Assert.Equal(isSameVault ? 2 : 3, _sut.List().Count);

            _sut.ProveHistory(Origin, Answer);
            Assert.Equal(2, asked.Count);
            _sut.DeleteAllFor(Origin);

            Assert.Equal(isSameVault ? 0 : 2, _sut.List().Count);
            Assert.All(_sut.List(), b => Assert.True(b.IsForeign && VaultBackupNaming.IsForeignName(b.DisplayName)));
        }

        // No Windows a 1.1.0 podia gravar um backup dentro de outro arquivo (nome com ":"): sem o meta.json, ele
        // só aparece na pasta como um arquivo que o app não reconhece.
        [Fact]
        public void DeleteAllFor_LeavesTheFolderWhereThereIsSomethingItDoesNotRecognize()
        {
            var stored = _sut.Store(Origin, VaultName, Bytes("1"), VaultBackupKind.Rolling);
            var folder = Path.GetDirectoryName(stored.Id)!;
            var unknown = Path.Combine(folder, "BKP - Casa");
            File.WriteAllText(unknown, "pode ser um cofre");

            _sut.DeleteAllFor(Origin);
            Assert.Empty(_sut.List());
            File.Delete(Path.Combine(folder, "meta.json"));
            _sut.DeleteAllFor(Origin);

            Assert.True(File.Exists(unknown));
        }

        [Theory]
        [InlineData("content://com.android.externalstorage.documents/document/primary%3ADownload%2FCofre%20da%20Bia.gdsbx", "Cofre da Bia")]
        [InlineData("content://com.android.providers.media.documents/document/document%3A1234", "1234")]
        [InlineData("content://provedor/", "GDSBX")]
        [InlineData("/dados/Bia.GDSBX", "Bia")]
        [InlineData("/dados/lista.txt", "lista.txt")]
        public void NameFromLocation_IsTheFileName(string location, string expected) =>
            Assert.Equal(expected, VaultBackupNaming.NameFromLocation(location));

        [Fact]
        public void DeleteAllFor_RemovesEveryBackupOfThatOrigin()
        {
            _sut.Store(Origin, VaultName, Bytes("rolling"), VaultBackupKind.Rolling);
            _sut.Store(Origin, VaultName, Bytes("legacy"), VaultBackupKind.LegacyV1);
            _sut.Store("content://other-vault", "Outro cofre", Bytes("outro"), VaultBackupKind.Rolling);

            _sut.DeleteAllFor(Origin);

            var remaining = Assert.Single(_sut.List());
            Assert.Equal("content://other-vault", remaining.OriginLocation);
        }

        // Um arquivo na pasta, sem registro: entra na lista sem prova de dono.
        private void PutUnlisted(string folder, string content)
        {
            Directory.CreateDirectory(folder);
            var name = VaultBackupNaming.BuildName($"{VaultName}.GDSBX", VaultBackupNaming.RollingSuffix, _now);
            File.WriteAllBytes(Path.Combine(folder, name), Bytes(content));
        }

        private string FolderOfOrigin =>
            Path.Combine(_root, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Origin))));

        // O teto de 100 também só conta os provados, nos dois modos.
        [Theory]
        [InlineData(BackupRetentionMode.Count)]
        [InlineData(BackupRetentionMode.Days)]
        public void AtTheCeiling_OnlyProvenBackupsTakeAPlace_AndEachSaveChecksThreeAtMost(BackupRetentionMode mode)
        {
            var retention = new BackupRetentionPolicy(mode, 1000, 30);
            for (var i = 0; i < BackupRetentionPolicy.HardCeiling; i++)
            {
                PutUnlisted(FolderOfOrigin, $"meu {i:000}");
                Tick();
            }

            for (var i = 0; i < 5; i++)
            {
                PutUnlisted(FolderOfOrigin, $"alheio {i}");
                Tick();
            }

            var versions = Enumerable.Range(0, BackupRetentionPolicy.HardCeiling).Select(i => $"meu {i:000}").ToList();
            List<string> Own() => _sut.List().Where(b => !b.IsForeign).OrderBy(b => b.CreatedAtUtc)
                .Select(b => Encoding.UTF8.GetString(_sut.Read(b))).Where(c => !c.StartsWith("alheio", StringComparison.Ordinal)).ToList();

            for (var i = 0; i < 60; i++)
            {
                Tick();
                var asked = 0;
                versions.Add($"meu novo {i}");
                var stored = _sut.Store(Origin, VaultName, Bytes(versions[^1]), VaultBackupKind.Rolling, BackupStoreMode.Keep);
                _sut.Commit(stored, retention, content =>
                {
                    asked++;
                    return Encoding.UTF8.GetString(content).StartsWith("meu", StringComparison.Ordinal);
                });

                Assert.InRange(asked, 0, 3);
                Assert.Equal(versions.TakeLast(BackupRetentionPolicy.HardCeiling), Own().TakeLast(BackupRetentionPolicy.HardCeiling));
            }

            Assert.Equal(BackupRetentionPolicy.HardCeiling, Own().Count);
            Assert.Equal(5, _sut.List().Count(b => Encoding.UTF8.GetString(_sut.Read(b)).StartsWith("alheio", StringComparison.Ordinal)));
        }

        // A versão mais nova nunca sai, e um backup de dono desconhecido não vale por ela.
        [Theory]
        [InlineData(BackupRetentionMode.Count)]
        [InlineData(BackupRetentionMode.Days)]
        public void TheNewestProvenBackup_StaysEvenBelowOneOfAnotherVault(BackupRetentionMode mode)
        {
            Save("minha única versão", DefaultRetention);
            Tick();
            PutUnlisted(FolderOfOrigin, "alheio");
            _now = _now.AddDays(10);

            var stored = _sut.Store(Origin, "outro", Bytes("de outro cofre"), VaultBackupKind.Rolling, BackupStoreMode.Foreign);
            _sut.Commit(stored, new BackupRetentionPolicy(mode, 1, 1), _ => false);

            Assert.Equal(
                new[] { "alheio", "de outro cofre", "minha única versão" },
                _sut.List().Select(b => Encoding.UTF8.GetString(_sut.Read(b))).Order(StringComparer.Ordinal));
        }

        // Um backup vencido que não se deixa apagar não faz a conferência dos outros se repetir.
        [Fact]
        public void ABackupThatCannotBeDeleted_DoesNotDiscardWhatWasAlreadyChecked()
        {
            Save("travada", DefaultRetention);
            var locked = Assert.Single(_sut.List());
            Tick();
            PutUnlisted(FolderOfOrigin, "minha");
            Tick();
            var asked = 0;
            void SaveAsking(string content, Action whileAsking)
            {
                Tick();
                var stored = _sut.Store(Origin, VaultName, Bytes(content), VaultBackupKind.Rolling, BackupStoreMode.Keep);
                _sut.Commit(stored, new BackupRetentionPolicy(BackupRetentionMode.Count, 2, 5), _ =>
                {
                    whileAsking();
                    return ++asked > 0;
                });
            }

            // Um arquivo aberto só resiste a ser apagado no Windows; uma pasta no lugar dele resiste em qualquer sistema.
            Assert.Throws<UnauthorizedAccessException>(() => SaveAsking("nova 1", () =>
            {
                File.Delete(locked.Id);
                Directory.CreateDirectory(locked.Id);
            }));
            Directory.Delete(locked.Id);
            File.WriteAllText(locked.Id, "travada");
            SaveAsking("nova 2", () => { });

            Assert.Equal(1, asked);
            Assert.Equal(2, _sut.List().Count);
        }

        // O número de dias nem conta quando a retenção é por quantidade.
        [Fact]
        public void ByCount_AnAbsurdNumberOfDays_ChangesNothing()
        {
            for (var i = 1; i <= 4; i++)
            {
                Tick();
                Save($"versão {i}", new BackupRetentionPolicy(BackupRetentionMode.Count, 2, int.MaxValue));
            }

            Assert.Equal(2, _sut.List().Count);
        }

        private List<string> SaveWithRetentionOf(int count, string content, Func<string, bool> isSameVault)
        {
            Tick();
            var stored = _sut.Store(Origin, VaultName, Bytes(content), VaultBackupKind.Rolling, BackupStoreMode.Keep);
            _sut.Commit(
                stored,
                new BackupRetentionPolicy(BackupRetentionMode.Count, count, 5),
                bytes => isSameVault(Encoding.UTF8.GetString(bytes)));
            return _sut.List().Select(b => Encoding.UTF8.GetString(_sut.Read(b))).Order(StringComparer.Ordinal).ToList();
        }

        [Fact]
        public void WhenTheChecksRunOutBeforeThePlacesAreFull_NothingOlderLeavesYet()
        {
            for (var i = 1; i <= 3; i++)
            {
                Save($"minha {i}", DefaultRetention);
                Tick();
            }

            for (var i = 1; i <= 4; i++)
            {
                PutUnlisted(FolderOfOrigin, $"alheio {i}");
                Tick();
            }

            string[] others = ["alheio 1", "alheio 2", "alheio 3", "alheio 4"];
            bool IsMine(string content) => content.StartsWith("minha", StringComparison.Ordinal);

            Assert.Equal([.. others, "minha 1", "minha 2", "minha 3", "minha 4"], SaveWithRetentionOf(2, "minha 4", IsMine));
            Assert.Equal([.. others, "minha 4", "minha 5"], SaveWithRetentionOf(2, "minha 5", IsMine));
        }

        [Fact]
        public void WhenTheChecksRunOutWithThePlacesFull_WhatIsAlreadyProvenStillLeaves()
        {
            Save("provada", DefaultRetention);
            Tick();
            for (var i = 1; i <= 4; i++)
            {
                PutUnlisted(FolderOfOrigin, $"sem prova {i}");
                Tick();
            }

            Assert.Equal(["nova 1", "sem prova 1"], SaveWithRetentionOf(1, "nova 1", _ => true));
            Assert.Equal(["nova 2"], SaveWithRetentionOf(1, "nova 2", _ => true));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void ABurst_NeedsProofOfBothTheReplacedBackupAndTheOneBeforeIt(int withoutProof)
        {
            VaultBackupInfo[] before =
            [
                Save("antes da rajada", DefaultRetention, BackupStoreMode.Coalesce),
                Save("no meio", DefaultRetention, BackupStoreMode.Coalesce),
            ];
            Tick();
            var listPath = Path.Combine(FolderOfOrigin, "meta.json");
            var list = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(listPath))!;
            list["Entries"]![before[withoutProof].DisplayName]!["IsProven"] = false;
            File.WriteAllText(listPath, list.ToJsonString());

            var stored = _sut.Store(Origin, VaultName, Bytes("agora"), VaultBackupKind.Rolling, BackupStoreMode.Coalesce);
            _sut.Commit(stored, DefaultRetention, _ => false);

            Assert.Equal(3, _sut.List().Count);
            Assert.Equal(before[withoutProof].CreatedAtUtc, Assert.Single(_sut.List(), b => b.IsForeign).CreatedAtUtc);
        }

        [Theory]
        [InlineData(99, 0)]
        [InlineData(100, 3)]
        public void ByDays_BackupsInTimeAreOnlyCheckedPastTheCeiling(int withoutProof, int expectedChecks)
        {
            for (var i = 0; i < withoutProof; i++)
            {
                PutUnlisted(FolderOfOrigin, $"sem prova {i}");
                Tick();
            }

            var asked = 0;
            var stored = _sut.Store(Origin, VaultName, Bytes("nova"), VaultBackupKind.Rolling, BackupStoreMode.Keep);
            _sut.Commit(stored, new BackupRetentionPolicy(BackupRetentionMode.Days, 10, 30), _ => ++asked > 0);

            Assert.Equal(expectedChecks, asked);
        }

        // O relógio andou para trás, e apareceu na pasta um arquivo com data futura.
        [Fact]
        public void TheBackupJustStored_KeepsItsPlaceAheadOfAnUnlistedOneFromTheFuture()
        {
            var stored = _sut.Store(Origin, VaultName, Bytes("nova"), VaultBackupKind.Rolling, BackupStoreMode.Keep);
            _now = _now.AddDays(3);
            PutUnlisted(FolderOfOrigin, "do futuro");
            _now = _now.AddDays(-3);

            _sut.Commit(stored, new BackupRetentionPolicy(BackupRetentionMode.Count, 1, 5), _ => true);

            Assert.Equal(stored.Id, Assert.Single(_sut.List()).Id);
        }

        // A cópia da pasta no meio da conferência é o que o app encontraria se tivesse sido fechado ali.
        [Theory]
        [InlineData(4, 12)]
        [InlineData(8, 7)]
        [InlineData(11, 2)]
        public void ProvingTheHistory_InterruptedInTheMiddle_GoesOnFromWhereItWasSaved(int interruptedAt, int leftToAsk)
        {
            for (var i = 0; i < 12; i++)
            {
                PutUnlisted(FolderOfOrigin, $"minha {i:00}");
                Tick();
            }

            var interrupted = $"{_root}-interrompida";
            try
            {
                var asked = 0;
                _sut.ProveHistory(Origin, _ =>
                {
                    if (++asked == interruptedAt)
                        CopyBackupsTo(interrupted);

                    return true;
                });
                Assert.Equal(12, asked);

                asked = 0;
                var resumed = new FileSystemVaultBackupStore(interrupted, () => _now);
                resumed.ProveHistory(Origin, _ => ++asked > 0);

                Assert.Equal(leftToAsk, asked);
                resumed.DeleteAllFor(Origin);
                Assert.Empty(resumed.List());
            }
            finally
            {
                Directory.Delete(interrupted, recursive: true);
            }
        }

        private void CopyBackupsTo(string root)
        {
            var folder = Path.Combine(root, Path.GetFileName(FolderOfOrigin));
            Directory.CreateDirectory(folder);
            foreach (var file in Directory.GetFiles(FolderOfOrigin))
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        }
    }
}
