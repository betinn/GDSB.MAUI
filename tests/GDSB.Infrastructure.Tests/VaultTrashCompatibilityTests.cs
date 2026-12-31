using GDSB.Domain.Entities;
using GDSB.Infrastructure.Encryption.V2;
using System.Text.Json;
using Xunit;
using Published = GDSB.Infrastructure.Tests.Published110;

namespace GDSB.Infrastructure.Tests
{
    // A versão 1.1.0 (Published110, congelada) e a atual abrindo e gravando o mesmo arquivo.
    public sealed class VaultTrashCompatibilityTests : IDisposable
    {
        private const string Code = VaultHarness.VaultUnlockCode;

        private static readonly DateTime DeletedAt = new(2027, 3, 1, 8, 30, 15, 123, DateTimeKind.Utc);

        private readonly VaultHarness _app = new();
        private readonly Published.ProfileFileService _published =
            new(new Published.AesGcmFileCryptoService(), new LocalFileSystem());

        public void Dispose() => _app.Dispose();

        private string JsonIn(string path) =>
            new AesGcmFileCryptoService().Decrypt(File.ReadAllBytes(path), Code);

        private static VaultSettings CustomSettings() => new()
        {
            ClipboardClearEnabled = false,
            ClipboardClearSeconds = 60,
            AutoLockEnabled = false,
            AutoLockMinutes = 10,
            BackupRetentionMode = BackupRetentionMode.Days,
            BackupRetentionCount = 7,
            BackupRetentionDays = 45,
        };

        private static Profile WithTrash() => new()
        {
            Nome = "Cofre",
            Boxes = new List<SecretBox>
            {
                new() { BoxName = "Netflix", Url = "netflix.com", User = "ana", Pass = "um", Obs = "linha 1\nlinha 2", Favorito = true },
                new() { BoxName = "Spotify", User = "ana", Pass = "dois", ExcluidoEm = DeletedAt },
                new() { BoxName = "Banco", Url = "banco.com", User = "bia", Pass = "áéí+<>&", Obs = "nota" },
            },
            Settings = CustomSettings(),
        };

        // Cada campo de cada item, sem a marca da Lixeira.
        private static string[] Items(IEnumerable<SecretBox> boxes) =>
            boxes.Select(b => JsonSerializer.Serialize(new object[] { b.Favorito, b.BoxName, b.Url, b.User, b.Pass, b.Obs })).ToArray();

        private static string SettingsOf(object settings) => JsonSerializer.Serialize(settings);

        [Fact]
        public void AVaultWithNothingDeleted_HoldsTheSameTextThe110Writes()
        {
            var profile = WithTrash();
            profile.Boxes[1].ExcluidoEm = null;
            var current = _app.PathOf("atual.gdsbx");
            var published = _app.PathOf("110.gdsbx");

            _app.Vaults.Save(current, profile, Code, SaveOptions.NewFile);
            _published.Save(published, JsonSerializer.Deserialize<Published.Profile>(JsonSerializer.Serialize(profile))!, Code);

            Assert.Equal(JsonIn(published), JsonIn(current));
            Assert.DoesNotContain("ExcluidoEm", JsonIn(current));
        }

        [Fact]
        public void The110OpensAndSavesAVaultWithTrash_AndNothingLiveIsLost()
        {
            var path = _app.PathOf();
            var written = WithTrash();
            _app.Vaults.Save(path, written, Code, SaveOptions.NewFile);
            Assert.Contains("\"ExcluidoEm\":\"2027-03-01T08:30:15.123Z\"", JsonIn(path));

            _published.Save(path, _published.Open(path, Code), Code);
            var reopened = _app.Vaults.Open(path, Code).Profile;

            Assert.Equal("Cofre", reopened.Nome);
            Assert.Equal(Items(written.Boxes), Items(reopened.Boxes));
            Assert.All(reopened.Boxes, box => Assert.Null(box.ExcluidoEm));
            Assert.Equal(SettingsOf(written.Settings), SettingsOf(reopened.Settings));
        }

        [Fact]
        public void The110EditsAndDeletesAnItem_AndTheNewVersionOpensTheResult()
        {
            var path = _app.PathOf();
            _app.Vaults.Save(path, WithTrash(), Code, SaveOptions.NewFile);

            var old = _published.Open(path, Code);
            old.Boxes[0].Pass = "trocada na 1.1.0";
            old.Boxes.RemoveAt(2);
            _published.Save(path, old, Code);
            var reopened = _app.Vaults.Open(path, Code).Profile;

            Assert.Equal(new[] { "Netflix", "Spotify" }, reopened.Boxes.Select(b => b.BoxName));
            Assert.Equal(new[] { "trocada na 1.1.0", "dois" }, reopened.Boxes.Select(b => b.Pass));
            Assert.Equal(SettingsOf(CustomSettings()), SettingsOf(reopened.Settings));
        }

        [Fact]
        public void TheTrashSurvivesSavingAndReopeningInTheNewVersion()
        {
            var path = _app.PathOf();
            _app.Vaults.Save(path, WithTrash(), Code, SaveOptions.NewFile);

            var opened = _app.Vaults.Open(path, Code).Profile;
            _app.Vaults.Save(path, opened, Code);
            var box = _app.Vaults.Open(path, Code).Profile.Boxes[1];

            Assert.Equal(DeletedAt, box.ExcluidoEm);
            Assert.Equal(DateTimeKind.Utc, box.ExcluidoEm!.Value.Kind);
        }

        [Fact]
        public void AnOldV2Vault_OpensWithAnEmptyTrash()
        {
            var path = _app.PathOf();
            _published.Save(path, new Published.Profile { Nome = "Antigo", Boxes = [new() { BoxName = "A", Pass = "um" }] }, Code);

            var box = Assert.Single(_app.Vaults.Open(path, Code).Profile.Boxes);

            Assert.Null(box.ExcluidoEm);
        }

        [Fact]
        public void AnOldV1Vault_OpensWithAnEmptyTrash_AndMigratesWithoutTheMark()
        {
            var path = _app.PathOf();
            _app.CreateOldVault(path);

            var opened = _app.Vaults.Open(path, Code);
            Assert.True(opened.WasLegacyFormat);
            Assert.All(opened.Profile.Boxes, box => Assert.Null(box.ExcluidoEm));

            _app.Vaults.Save(path, opened.Profile, Code);
            Assert.DoesNotContain("ExcluidoEm", JsonIn(path));
        }

        private string VaultWithMark(string rawValue)
        {
            var path = _app.PathOf();
            var json = "{\"Nome\":\"Cofre\",\"Boxes\":[{\"BoxName\":\"A\",\"Pass\":\"um\",\"ExcluidoEm\":"
                + rawValue + ",\"Obs\":\"depois\"}]}";
            File.WriteAllBytes(path, new AesGcmFileCryptoService().Encrypt(json, Code));
            return path;
        }

        [Theory]
        [InlineData("null")]
        [InlineData("\"\"")]
        [InlineData("\"ontem\"")]
        [InlineData("\"9999-99-99T00:00:00Z\"")]
        [InlineData("\"2027-03-01T08:00:00\"")]
        [InlineData("\"2027-03-01\"")]
        [InlineData("\"0001-01-01T00:00:00+14:00\"")]
        [InlineData("\"\\uD800\"")]
        [InlineData("12345")]
        [InlineData("true")]
        [InlineData("{\"a\":[1,{\"b\":2}]}")]
        [InlineData("[1,2]")]
        public void AStrangeMark_NeverStopsTheVaultFromOpening_AndTheItemIsLive(string rawValue)
        {
            var path = VaultWithMark(rawValue);

            var opened = _app.Vaults.Open(path, Code).Profile;
            _app.Vaults.Save(path, opened, Code);
            var box = Assert.Single(_app.Vaults.Open(path, Code).Profile.Boxes);

            Assert.Null(box.ExcluidoEm);
            Assert.Equal(("A", "um", "depois"), (box.BoxName, box.Pass, box.Obs));
        }

        [Fact]
        public void AMarkWithATimeZone_IsReadAsUtc()
        {
            var box = _app.Vaults.Open(VaultWithMark("\"2027-03-01T05:00:00-03:00\""), Code).Profile.Boxes[0];

            Assert.Equal(new DateTime(2027, 3, 1, 8, 0, 0, DateTimeKind.Utc), box.ExcluidoEm);
            Assert.Equal(DateTimeKind.Utc, box.ExcluidoEm!.Value.Kind);
        }

        // Quem atribuir a marca sem fuso não pode vê-la sumir na reabertura.
        [Theory]
        [InlineData(DateTimeKind.Utc)]
        [InlineData(DateTimeKind.Unspecified)]
        [InlineData(DateTimeKind.Local)]
        public void AMarkSetInMemory_IsStillThereAfterReopening(DateTimeKind kind)
        {
            var path = _app.PathOf();
            var date = new DateTime(2027, 3, 1, 8, 0, 0, kind);
            var profile = new Profile { Boxes = [new() { BoxName = "A", ExcluidoEm = date }] };

            _app.Vaults.Save(path, profile, Code, SaveOptions.NewFile);

            var expected = kind == DateTimeKind.Local ? date.ToUniversalTime() : date;
            Assert.Equal(expected, _app.Vaults.Open(path, Code).Profile.Boxes[0].ExcluidoEm);
        }

        [Fact]
        public void TestingACopy_CountsOnlyWhatIsNotInTheTrash()
        {
            var path = _app.PathOf();
            _app.Vaults.Save(path, WithTrash(), Code, SaveOptions.NewFile);

            var result = _app.Copies.Test(path, Code);

            Assert.Equal(2, result.ItemCount);
        }
    }
}
