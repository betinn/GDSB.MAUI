using GDSB.Domain.Entities;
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
    // O que a pessoa vive quando o app não consegue ler o cofre antes de gravar, ou quando ela aponta
    // para um arquivo enorme que não é um cofre.
    public sealed class ProfileFileServiceUnreadableAndHugeFileTests : IDisposable
    {
        private const string VaultUnlockCode = "senha-do-cofre-123";
        private const long TwoGigabytes = 2L * 1024 * 1024 * 1024;

        private readonly string _vaultRoot = Path.Combine(Path.GetTempPath(), $"gdsb-vaults-{Guid.NewGuid():N}");
        private readonly string _backupRoot = Path.Combine(Path.GetTempPath(), $"gdsb-backups-{Guid.NewGuid():N}");
        private readonly IVaultBackupStore _backupStore;
        private readonly FaultyFileSystem _fileSystem = new();
        private readonly ProfileFileService _sut;

        public ProfileFileServiceUnreadableAndHugeFileTests()
        {
            Directory.CreateDirectory(_vaultRoot);
            _backupStore = new FileSystemVaultBackupStore(_backupRoot);
            _sut = CreateService(_fileSystem);
        }

        public void Dispose()
        {
            foreach (var directory in new[] { _vaultRoot, _backupRoot })
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
        }

        private ProfileFileService CreateService(IVaultFileSystem fileSystem) =>
            new(new LegacyV1FileDecryptionService(), new AesGcmFileCryptoService(), fileSystem, _backupStore);

        private static Profile CreateSampleProfile(string notes = "") => new()
        {
            Nome = "Cofre de teste",
            Boxes = new List<SecretBox>
            {
                new() { Favorito = false, BoxName = "Netflix", Url = "netflix.com", User = "ana", Pass = "um", Obs = notes },
            },
        };

        private string VaultPath(string name = "cofre.gdsbx") => Path.Combine(_vaultRoot, name);

        public static TheoryData<Exception> ReadFailures => new()
        {
            new IOException("nuvem fora do ar"),
            new UnauthorizedAccessException("permissão revogada"),
            new InvalidOperationException("provedor indisponível"),
        };

        private void AssertSaveFailsWithoutTouchingAnything(Exception failure, Action<Exception> breakFileSystem)
        {
            var path = VaultPath();
            _sut.Save(path, CreateSampleProfile(), VaultUnlockCode);
            _sut.Save(path, CreateSampleProfile("segunda versão"), VaultUnlockCode);
            var vaultBefore = File.ReadAllBytes(path);
            var backupsBefore = _backupStore.List().Select(b => b.Id).ToList();
            var writesBefore = _fileSystem.Writes;
            breakFileSystem(failure);

            var thrown = Assert.ThrowsAny<Exception>(
                () => _sut.Save(path, CreateSampleProfile("terceira versão"), VaultUnlockCode));

            Assert.Same(failure, thrown);
            Assert.Equal(writesBefore, _fileSystem.Writes);
            Assert.Equal(vaultBefore, File.ReadAllBytes(path));
            Assert.Equal(backupsBefore, _backupStore.List().Select(b => b.Id).ToList());
        }

        [Theory]
        [MemberData(nameof(ReadFailures))]
        public void Save_WhenItCannotTellWhetherTheVaultExists_FailsAndKeepsTheVaultAsItWas(Exception failure)
        {
            AssertSaveFailsWithoutTouchingAnything(failure, error => _fileSystem.ExistsError = error);
        }

        [Theory]
        [MemberData(nameof(ReadFailures))]
        public void Save_WhenTheCurrentVaultCannotBeRead_FailsAndKeepsTheVaultAsItWas(Exception failure)
        {
            AssertSaveFailsWithoutTouchingAnything(failure, error => _fileSystem.ReadError = error);
        }

        // Disco cheio ou provedor que cai no meio: o destino já foi truncado quando a gravação falha.
        [Theory]
        [InlineData(false, 0)]
        [InlineData(false, 20)]
        [InlineData(true, 0)]
        [InlineData(true, 20)]
        public void Save_WhenWritingFailsAfterWipingTheVault_TheBackupStillOpensWithEveryItem(bool startsAsOldVault, int bytesWritten)
        {
            var path = VaultPath();
            var profile = CreateSampleProfile("anotação");
            profile.Boxes.Add(new() { Favorito = true, BoxName = "Banco", Url = "banco.example", User = "bia", Pass = "áéí+<>&", Obs = "linha 1\nlinha 2" });
            if (startsAsOldVault)
                LegacyV1FixtureBuilder.WriteV1File(path, profile, VaultUnlockCode);
            else
                _sut.Save(path, profile, VaultUnlockCode);
            var original = File.ReadAllBytes(path);
            var edited = _sut.Open(path, VaultUnlockCode).Profile;
            edited.Boxes[0].Pass = "trocada";
            var failure = new IOException("disco cheio");
            _fileSystem.WriteError = failure;
            _fileSystem.BytesWrittenBeforeFailing = bytesWritten;

            var thrown = Assert.Throws<IOException>(() => _sut.Save(path, edited, VaultUnlockCode));

            Assert.Same(failure, thrown);
            Assert.Equal(bytesWritten, new FileInfo(path).Length);

            var backup = Assert.Single(_backupStore.List());
            Assert.Equal(startsAsOldVault ? VaultBackupKind.LegacyV1 : VaultBackupKind.Rolling, backup.Kind);
            Assert.Equal(original, _backupStore.Read(backup));

            var recovered = _sut.Open(backup.Id, VaultUnlockCode).Profile;
            Assert.Equal(profile.Nome, recovered.Nome);
            Assert.Equal(
                profile.Boxes.Select(b => (b.Favorito, b.BoxName, b.Url, b.User, b.Pass, b.Obs)),
                recovered.Boxes.Select(b => (b.Favorito, b.BoxName, b.Url, b.User, b.Pass, b.Obs)));
        }

        [Fact]
        public void Save_ToALocationThatCannotBeChecked_FailsWithAReadWriteError()
        {
            var sut = CreateService(new LocalFileSystem());

            Assert.Throws<IOException>(
                () => sut.Save(VaultPath("cofre\0.gdsbx"), CreateSampleProfile(), VaultUnlockCode));

            Assert.Empty(Directory.GetFiles(_vaultRoot));
            Assert.Empty(_backupStore.List());
        }

        [Fact]
        public void Exists_OnlyAnswersNoForWhatIsReallyMissing()
        {
            var fileSystem = new LocalFileSystem();
            var path = VaultPath();

            Assert.False(fileSystem.Exists(path));
            Assert.False(fileSystem.Exists(Path.Combine(_vaultRoot, "pasta-que-nao-ha", "cofre.gdsbx")));

            File.WriteAllBytes(path, new byte[] { 1 });
            Assert.True(fileSystem.Exists(path));
        }

        [Theory]
        [InlineData("video")]
        [InlineData("\0\0\0\u0018ftypmp42")]
        [InlineData("   \r\n%PDF-1.7")]
        public void Inspect_AHugeFileThatIsNotAVault_RefusesItReadingOnlyTheStart(string start)
        {
            var huge = new HugeFileSystem(Encoding.UTF8.GetBytes(start), TwoGigabytes);

            var kind = CreateService(huge).Inspect("video.mp4");

            Assert.Equal(VaultFileKind.NotAVault, kind);
            Assert.Equal(VaultFileInspector.PrefixSizeBytes, huge.BytesRead);
        }

        [Theory]
        [InlineData("GDSB\u0002\u0001")]
        [InlineData("{\"profileEncrypted\":\"")]
        [InlineData("")]
        public void Inspect_AHugeFileThatStartsLikeAVault_RefusesItWithoutReadingItAll(string start)
        {
            // O começo vazio vira um arquivo só de espaços, que o prefixo não tem como descartar.
            var huge = new HugeFileSystem(Encoding.UTF8.GetBytes(start), TwoGigabytes, filler: (byte)' ');

            var kind = CreateService(huge).Inspect("enorme.gdsbx");

            Assert.Equal(VaultFileKind.NotAVault, kind);
            Assert.Equal(VaultFileInspector.PrefixSizeBytes + VaultFileInspector.MaxVaultSizeBytes + 1L, huge.BytesRead);
        }

        [Fact]
        public void Open_AnOldVaultAfter200KilobytesOfBlankSpace_StillOpens()
        {
            var path = VaultPath();
            LegacyV1FixtureBuilder.WriteV1File(path, CreateSampleProfile(), VaultUnlockCode);
            var padded = Enumerable.Repeat((byte)' ', 200 * 1024).Concat(File.ReadAllBytes(path)).ToArray();
            File.WriteAllBytes(path, padded);

            Assert.Equal(VaultFileKind.LegacyV1, _sut.Inspect(path));
            var result = _sut.Open(path, VaultUnlockCode);

            Assert.True(result.WasLegacyFormat);
            Assert.Equal("Netflix", Assert.Single(result.Profile.Boxes).BoxName);
        }

        [Fact]
        public void Inspect_ALongBlankFileFollowedBySomethingElse_SaysItIsNotAVault()
        {
            var path = VaultPath();
            File.WriteAllText(path, new string(' ', 200 * 1024) + "lista de compras");

            Assert.Equal(VaultFileKind.NotAVault, _sut.Inspect(path));
        }

        [Fact]
        public void Open_AVaultBiggerThanTheStartThatIsInspected_Opens()
        {
            var path = VaultPath();
            var notes = new string('a', 3 * VaultFileInspector.PrefixSizeBytes);
            _sut.Save(path, CreateSampleProfile(notes), VaultUnlockCode);

            Assert.Equal(VaultFileKind.CurrentV2, _sut.Inspect(path));
            Assert.Equal(notes, _sut.Open(path, VaultUnlockCode).Profile.Boxes[0].Obs);
        }

        [Fact]
        public void Inspect_AVaultSmallerThanTheStartThatIsInspected_ReadsItOnce()
        {
            var path = VaultPath();
            _sut.Save(path, CreateSampleProfile(), VaultUnlockCode);
            var bytesReadBefore = _fileSystem.BytesRead;

            Assert.Equal(VaultFileKind.CurrentV2, _sut.Inspect(path));

            Assert.Equal(new FileInfo(path).Length, _fileSystem.BytesRead - bytesReadBefore);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(9)]
        [InlineData(10)]
        [InlineData(11)]
        public void ReadPrefix_GivesTheStartOfTheFileUpToWhatItHas(int maxBytes)
        {
            var path = VaultPath();
            var content = Enumerable.Range(1, 10).Select(i => (byte)i).ToArray();
            File.WriteAllBytes(path, content);

            var prefix = new LocalFileSystem().ReadPrefix(path, maxBytes);

            Assert.Equal(content.Take(maxBytes).ToArray(), prefix);
        }

        [Theory]
        [InlineData(5)]
        [InlineData(100)]
        public void ReadPrefix_KeepsReadingWhenTheSourceDeliversInPieces(int maxBytes)
        {
            var content = Enumerable.Range(1, 20).Select(i => (byte)i).ToArray();
            using var trickle = new TrickleStream(content);

            var prefix = LocalFileSystem.ReadUpTo(trickle, maxBytes);

            Assert.Equal(content.Take(maxBytes).ToArray(), prefix);
        }

        // Disco de verdade, com falha de leitura ou de gravação sob demanda e contagem do que foi lido e gravado.
        private sealed class FaultyFileSystem : IVaultFileSystem
        {
            private readonly LocalFileSystem _disk = new();

            public Exception? ExistsError { get; set; }

            public Exception? ReadError { get; set; }

            public Exception? WriteError { get; set; }

            public int BytesWrittenBeforeFailing { get; set; }

            public int Writes { get; private set; }

            public long BytesRead { get; private set; }

            public bool Exists(string location) =>
                ExistsError is null ? _disk.Exists(location) : throw ExistsError;

            public long? ReportedSize(string location) => _disk.ReportedSize(location);

            public DateTime? GetLastModifiedUtc(string location) => null;

            public byte[] ReadAllBytes(string location) =>
                Count(ReadError is null ? _disk.ReadAllBytes(location) : throw ReadError);

            public byte[] ReadPrefix(string location, int maxBytes) =>
                Count(ReadError is null ? _disk.ReadPrefix(location, maxBytes) : throw ReadError);

            public void WriteAllBytes(string location, byte[] data)
            {
                Writes++;
                if (WriteError is null)
                {
                    _disk.WriteAllBytes(location, data);
                    return;
                }

                _disk.WriteAllBytes(location, data[..BytesWrittenBeforeFailing]);
                throw WriteError;
            }

            private byte[] Count(byte[] bytes)
            {
                BytesRead += bytes.Length;
                return bytes;
            }
        }

        // Um arquivo de gigabytes que não existe no disco: só o que é pedido chega a ser criado.
        private sealed class HugeFileSystem(byte[] start, long length, byte filler = 0x11) : IVaultFileSystem
        {
            public long BytesRead { get; private set; }

            public bool Exists(string location) => true;

            public long? ReportedSize(string location) => length;

            public DateTime? GetLastModifiedUtc(string location) => null;

            public byte[] ReadAllBytes(string location) =>
                throw new InvalidOperationException("O arquivo inteiro não cabe na memória.");

            public byte[] ReadPrefix(string location, int maxBytes)
            {
                var prefix = new byte[(int)Math.Min(maxBytes, length)];
                Array.Fill(prefix, filler);
                start.AsSpan(0, Math.Min(start.Length, prefix.Length)).CopyTo(prefix);
                BytesRead += prefix.Length;
                return prefix;
            }

            public void WriteAllBytes(string location, byte[] data) =>
                throw new InvalidOperationException("Inspecionar não grava.");
        }

        // Entrega poucos bytes por leitura, como um provedor de nuvem pode fazer.
        private sealed class TrickleStream(byte[] content) : MemoryStream(content)
        {
            public override int Read(byte[] buffer, int offset, int count) =>
                base.Read(buffer, offset, Math.Min(count, 3));
        }
    }
#pragma warning restore CS0618
}
