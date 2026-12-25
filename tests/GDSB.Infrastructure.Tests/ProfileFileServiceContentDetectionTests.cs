using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Infrastructure.Backup;
using GDSB.Infrastructure.Encryption.Legacy;
using GDSB.Infrastructure.Encryption.V2;
using GDSB.Infrastructure.Tests.Legacy;
using System.Text;
using Xunit;

namespace GDSB.Infrastructure.Tests
{
#pragma warning disable CS0618 // ProfileFileService depende do leitor legado obsoleto de propósito
    // O que a pessoa vive ao escolher um arquivo: o app decide pelo conteúdo, nunca pelo nome, e
    // recusar um arquivo não mexe nele.
    public sealed class ProfileFileServiceContentDetectionTests : IDisposable
    {
        private const string VaultUnlockCode = "senha-do-cofre-123";

        private readonly string _vaultRoot = Path.Combine(Path.GetTempPath(), $"gdsb-vaults-{Guid.NewGuid():N}");
        private readonly string _backupRoot = Path.Combine(Path.GetTempPath(), $"gdsb-backups-{Guid.NewGuid():N}");
        private readonly IVaultBackupStore _backupStore;
        private readonly ProfileFileService _sut;

        public ProfileFileServiceContentDetectionTests()
        {
            Directory.CreateDirectory(_vaultRoot);
            _backupStore = new FileSystemVaultBackupStore(_backupRoot);
            _sut = new(new LegacyV1FileDecryptionService(), new AesGcmFileCryptoService(), new LocalFileSystem(), _backupStore);
        }

        public void Dispose()
        {
            foreach (var directory in new[] { _vaultRoot, _backupRoot })
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
        }

        private static Profile CreateSampleProfile() => new()
        {
            Nome = "Cofre de teste",
            Boxes = new List<SecretBox>
            {
                new() { Favorito = true, BoxName = "Netflix", Url = "netflix.com", User = "ana", Pass = "um", Obs = "" },
                new() { Favorito = false, BoxName = "Banco", Url = "banco.example", User = "bia", Pass = "áéí+<>&", Obs = "conta" },
                new() { Favorito = false, BoxName = "E-mail", Url = "mail.example", User = "caio", Pass = "três", Obs = "linha 1\nlinha 2" },
            },
        };

        private string VaultPath(string name = "cofre.gdsbx") => Path.Combine(_vaultRoot, name);

        private string WriteFile(byte[] content, string name = "cofre.gdsbx")
        {
            var path = VaultPath(name);
            File.WriteAllBytes(path, content);
            return path;
        }

        private byte[] RealV2Bytes()
        {
            var path = VaultPath($"origem-{Guid.NewGuid():N}");
            _sut.Save(path, CreateSampleProfile(), VaultUnlockCode);
            var bytes = File.ReadAllBytes(path);
            File.Delete(path);
            return bytes;
        }

        private byte[] RealV1Bytes()
        {
            var path = VaultPath($"origem-{Guid.NewGuid():N}");
            LegacyV1FixtureBuilder.WriteV1File(path, CreateSampleProfile(), VaultUnlockCode);
            var bytes = File.ReadAllBytes(path);
            File.Delete(path);
            return bytes;
        }

        private static void AssertSameItems(Profile expected, Profile actual)
        {
            Assert.Equal(expected.Nome, actual.Nome);
            Assert.Equal(
                expected.Boxes.Select(b => (b.Favorito, b.BoxName, b.Url, b.User, b.Pass, b.Obs)),
                actual.Boxes.Select(b => (b.Favorito, b.BoxName, b.Url, b.User, b.Pass, b.Obs)));
        }

        private void AssertNothingWasTouched(string path, byte[] original)
        {
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal(new[] { path }, Directory.GetFiles(_vaultRoot));
            Assert.Empty(_backupStore.List());
        }

        private void AssertRefusedAs(VaultFileKind expected, byte[] content)
        {
            var path = WriteFile(content);

            Assert.Equal(expected, _sut.Inspect(path));
            var error = Assert.Throws<IncompatibleVaultFileException>(() => _sut.Open(path, VaultUnlockCode));

            Assert.Equal(expected, error.Kind);
            AssertNothingWasTouched(path, content);
        }

        private void AssertLooksLikeWrongCodeOrDamaged(byte[] content, string unlockCode)
        {
            var path = WriteFile(content);

            Assert.Equal(VaultFileKind.CurrentV2, _sut.Inspect(path));
            Assert.Throws<InvalidPasswordOrCorruptFileException>(() => _sut.Open(path, unlockCode));

            AssertNothingWasTouched(path, content);
        }

        [Theory]
        [InlineData("cofre.gdsbx")]
        [InlineData("COFRE.GDSBX")]
        [InlineData("Cofre.Gdsbx")]
        [InlineData("1000012345")]
        public void Open_ACurrentVaultUnderAnyName_Opens(string name)
        {
            var content = RealV2Bytes();
            var path = WriteFile(content, name);

            Assert.Equal(VaultFileKind.CurrentV2, _sut.Inspect(path));
            var result = _sut.Open(path, VaultUnlockCode);

            Assert.False(result.WasLegacyFormat);
            AssertSameItems(CreateSampleProfile(), result.Profile);
            AssertNothingWasTouched(path, content);
        }

        [Theory]
        [InlineData("cofre.gdsbx")]
        [InlineData("COFRE.GDSBX")]
        [InlineData("Cofre.Gdsbx")]
        [InlineData("1000012345")]
        public void Open_AnOldVaultUnderAnyName_Opens(string name)
        {
            var content = RealV1Bytes();
            var path = WriteFile(content, name);

            Assert.Equal(VaultFileKind.LegacyV1, _sut.Inspect(path));
            var result = _sut.Open(path, VaultUnlockCode);

            Assert.True(result.WasLegacyFormat);
            AssertSameItems(CreateSampleProfile(), result.Profile);
            AssertNothingWasTouched(path, content);
        }

        [Fact]
        public void Open_AnOldVaultWithBlankLinesBeforeIt_StillOpens()
        {
            var path = WriteFile(Encoding.UTF8.GetBytes(" \r\n\t").Concat(RealV1Bytes()).ToArray());

            Assert.Equal(VaultFileKind.LegacyV1, _sut.Inspect(path));
            AssertSameItems(CreateSampleProfile(), _sut.Open(path, VaultUnlockCode).Profile);
        }

        [Fact]
        public void Open_AnOldVaultResavedWithByteOrderMark_IsRefusedJustAsTheOldReaderAlreadyDid()
        {
            var content = Encoding.UTF8.GetPreamble().Concat(RealV1Bytes()).ToArray();

            // A recusa só é aceitável porque o leitor legado também não abre este conteúdo.
            Assert.Throws<ArgumentException>(() =>
                new LegacyV1FileDecryptionService().GetProfileDecrypted(Encoding.UTF8.GetString(content), VaultUnlockCode));
            AssertRefusedAs(VaultFileKind.NotAVault, content);
        }

        [Fact]
        public void Open_AVideoFile_SaysItIsNotAVault()
        {
            // MPEG-TS: byte de sincronismo 0x47 ("G") a cada 188 bytes, sem o magic "GDSB".
            var content = new byte[188 * 3];
            content[0] = 0x47;
            content[188] = 0x47;
            content[376] = 0x47;

            AssertRefusedAs(VaultFileKind.NotAVault, content);
        }

        [Theory]
        [InlineData("%PDF-1.7\n1 0 obj\n<< /Type /Catalog >>\nendobj\n")]
        [InlineData("lista de compras: leite, café, pão")]
        [InlineData("G")]
        [InlineData("GDSX-outro-formato")]
        [InlineData("   \r\n")]
        [InlineData("{")]
        [InlineData("{}")]
        [InlineData("[{\"profileEncrypted\":\"abcd\"}]")]
        [InlineData("{\"nome\":\"qualquer\",\"itens\":[1,2,3]}")]
        [InlineData("{\"nome\":\"qualquer\",\"itens\":[1,2")]
        [InlineData("{\"profileEncrypted\":\"\"}")]
        [InlineData("{\"profileEncrypted\":null}")]
        [InlineData("{\"profileEncrypted\":42}")]
        [InlineData("{\"ProfileEncrypted\":\"abcd\"}")]
        [InlineData("{\"profileEncrypted\":\"abcd\"}sobra")]
        [InlineData("{\"profileEncrypted\" \"abcd\"}")]
        public void Open_SomeOtherFile_SaysItIsNotAVault(string text)
        {
            var content = Encoding.UTF8.GetBytes(text);
            // "G" sozinho é o começo do magic: conta como cofre pela metade, não como outro arquivo.
            var expected = text == "G" ? VaultFileKind.Truncated : VaultFileKind.NotAVault;

            AssertRefusedAs(expected, content);
        }

        [Fact]
        public void Open_AnEmptyFile_SaysItIsEmpty()
        {
            AssertRefusedAs(VaultFileKind.Empty, Array.Empty<byte>());
        }

        [Theory]
        [InlineData(1)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        [InlineData(6)]
        [InlineData(10)]
        [InlineData(26)]
        [InlineData(38)]
        [InlineData(53)]
        [InlineData(54)]
        public void Open_ACurrentVaultThatStoppedDownloadingInTheHeader_SaysItIsIncomplete(int length)
        {
            AssertRefusedAs(VaultFileKind.Truncated, RealV2Bytes()[..length]);
        }

        [Theory]
        [InlineData(0.3)]
        [InlineData(0.6)]
        [InlineData(0.99)]
        public void Open_AnOldVaultThatStoppedDownloading_SaysItIsIncomplete(double fraction)
        {
            var content = RealV1Bytes();

            AssertRefusedAs(VaultFileKind.Truncated, content[..(int)(content.Length * fraction)]);
        }

        [Fact]
        public void Inspect_AnOldVaultCutAtAnyPointAfterItsFirstKey_SaysItIsIncomplete()
        {
            var content = RealV1Bytes();
            var keyEnd = "{\"profileEncrypted\"".Length;

            for (var length = keyEnd; length < content.Length; length++)
                Assert.Equal(VaultFileKind.Truncated, VaultFileInspector.Classify(content[..length]));
        }

        [Theory]
        [InlineData(GdsbFileHeader.VersionOffset, 0x03)]
        [InlineData(GdsbFileHeader.VersionOffset, 0xFF)]
        [InlineData(GdsbFileHeader.KdfIdOffset, GdsbFileHeader.Argon2idKdfId)]
        [InlineData(GdsbFileHeader.KdfIdOffset, 0x7F)]
        public void Open_AVaultWrittenByANewerApp_SaysSo(int offset, byte value)
        {
            var content = RealV2Bytes();
            content[offset] = value;

            AssertRefusedAs(VaultFileKind.NewerVersion, content);
        }

        [Theory]
        [InlineData(new byte[] { (byte)'G', (byte)'D', (byte)'S', (byte)'B', 0x03 })]
        [InlineData(new byte[] { (byte)'G', (byte)'D', (byte)'S', (byte)'B', 0x02, 0x02 })]
        public void Open_AShortFileAnnouncingANewerFormat_SaysNewerAndNotIncomplete(byte[] content)
        {
            AssertRefusedAs(VaultFileKind.NewerVersion, content);
        }

        [Theory]
        [InlineData(0x00)]
        [InlineData(0x01)]
        public void Open_AGdsbHeaderWithAVersionThatNeverExisted_SaysItIsNotAVault(byte version)
        {
            var content = RealV2Bytes();
            content[GdsbFileHeader.VersionOffset] = version;

            AssertRefusedAs(VaultFileKind.NotAVault, content);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(40)]
        public void Open_AVaultMissingTheEndOfItsCiphertext_CannotBeToldApartFromAWrongCode(int missingBytes)
        {
            var content = RealV2Bytes();

            AssertLooksLikeWrongCodeOrDamaged(content[..^missingBytes], VaultUnlockCode);
        }

        [Fact]
        public void Open_ATamperedVault_CannotBeToldApartFromAWrongCode()
        {
            var content = RealV2Bytes();
            content[^1] ^= 0x01;

            AssertLooksLikeWrongCodeOrDamaged(content, VaultUnlockCode);
        }

        [Fact]
        public void Open_AVaultWithTheWrongCode_ReportsWrongCodeOrDamaged()
        {
            AssertLooksLikeWrongCodeOrDamaged(RealV2Bytes(), "outra-senha");
        }

        [Fact]
        public void Inspect_AFileThatCannotBeRead_LetsTheReadErrorThrough()
        {
            var path = VaultPath("sumiu.gdsbx");

            Assert.Throws<FileNotFoundException>(() => _sut.Inspect(path));
            Assert.Throws<FileNotFoundException>(() => _sut.Open(path, VaultUnlockCode));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EditingOneItem_AndReopening_KeepsTheChangeAndEveryOtherItem(bool startsAsOldVault)
        {
            var original = startsAsOldVault ? RealV1Bytes() : RealV2Bytes();
            var path = WriteFile(original);

            var opened = _sut.Open(path, VaultUnlockCode).Profile;
            opened.Boxes[1].Pass = "trocada";
            _sut.Save(path, opened, VaultUnlockCode);
            var reopened = _sut.Open(path, VaultUnlockCode);

            var expected = CreateSampleProfile();
            expected.Boxes[1].Pass = "trocada";
            Assert.False(reopened.WasLegacyFormat);
            Assert.Equal(VaultFileKind.CurrentV2, _sut.Inspect(path));
            AssertSameItems(expected, reopened.Profile);

            var backup = Assert.Single(_backupStore.List());
            Assert.Equal(startsAsOldVault ? VaultBackupKind.LegacyV1 : VaultBackupKind.Rolling, backup.Kind);
            Assert.Equal(original, _backupStore.Read(backup));
        }
    }
#pragma warning restore CS0618
}
