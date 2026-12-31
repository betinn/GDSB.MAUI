using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;
using GDSB.Infrastructure.Backup;
using GDSB.Infrastructure.Encryption.Legacy;
using GDSB.Infrastructure.Encryption.V2;
using GDSB.Infrastructure.Tests.Legacy;

namespace GDSB.Infrastructure.Tests
{
#pragma warning disable CS0618 // o app depende do leitor legado obsoleto de propósito
    // O app montado como no aparelho, em pastas temporárias, com relógio controlado e um sistema de
    // arquivos que falha como um provedor de nuvem pode falhar.
    internal sealed class VaultHarness : IDisposable
    {
        public const string VaultUnlockCode = "senha-do-cofre-123";
        public const string OtherVaultUnlockCode = "outra-senha-456789";

        private readonly string _base = Path.Combine(Path.GetTempPath(), $"gdsb-harness-{Guid.NewGuid():N}");

        public VaultHarness()
        {
            Directory.CreateDirectory(_base);
            BackupRoot = Path.Combine(_base, "vault-backups");
            Store = NewStore();
            Vaults = NewProfileService(Store);
            Copies = NewCopyService(Store);
        }

        public DateTime Now { get; set; } = new(2026, 9, 2, 8, 0, 0, DateTimeKind.Utc);

        public string BackupRoot { get; }

        public UnreliableFileSystem Files { get; } = new();

        public FileSystemVaultBackupStore Store { get; }

        public ProfileFileService Vaults { get; }

        public VaultCopyService Copies { get; }

        public FileSystemVaultBackupStore NewStore() => new(BackupRoot, () => Now);

        public CountingCrypto Crypto { get; } = new();

        // Outro aparelho com o app: mesmo arquivo (sincronizado), pasta de backups própria.
        public ProfileFileService NewOtherDevice() =>
            NewProfileService(new FileSystemVaultBackupStore(Path.Combine(_base, "outro-aparelho"), () => Now));

        public ProfileFileService NewProfileService(IVaultBackupStore store) =>
            new(new LegacyV1FileDecryptionService(), Crypto, Files, store, NewLatestReader());

        public VaultCopyService NewCopyService(IVaultBackupStore store) =>
            new(new LegacyV1FileDecryptionService(), new AesGcmFileCryptoService(), Files, store, NewLatestReader());

        public string PathOf(string name = "cofre.gdsbx") => Path.Combine(_base, name);

        public void Advance(TimeSpan elapsed) => Now = Now.Add(elapsed);

        // Quanto o app esperou por uma versão nova, no relógio falso.
        public TimeSpan Waited { get; private set; }

        public Action? DuringWait { get; set; }

        private LatestContentReader NewLatestReader() => new(Files, new HarnessClock(this), elapsed =>
        {
            Waited += elapsed;
            Advance(elapsed);
            DuringWait?.Invoke();
        });

        private sealed class HarnessClock(VaultHarness app) : TimeProvider
        {
            public override long TimestampFrequency => TimeSpan.TicksPerSecond;

            public override DateTimeOffset GetUtcNow() => app.Now;

            public override long GetTimestamp() => app.Now.Ticks;
        }

        public void Dispose()
        {
            if (Directory.Exists(_base))
                Directory.Delete(_base, recursive: true);
        }

        public static Profile Sample(string note = "antes", string name = "Cofre de teste") => new()
        {
            Nome = name,
            Boxes = new List<SecretBox>
            {
                new() { BoxName = "Netflix", Url = "netflix.com", User = "ana", Pass = "um", Obs = note },
                new() { BoxName = "Banco", User = "bia", Pass = "áéí+<>&", Obs = "linha 1\nlinha 2", Favorito = true },
            },
            Settings = new VaultSettings { BackupRetentionCount = 100 },
        };

        // Grava como o app grava um cofre novo e devolve o perfil aberto.
        public Profile CreateVault(string path, Profile? profile = null, string code = VaultUnlockCode)
        {
            profile ??= Sample();
            Vaults.Save(path, profile, code, SaveOptions.NewFile);
            return profile;
        }

        public Profile CreateOldVault(string path, Profile? profile = null)
        {
            profile ??= Sample();
            LegacyV1FixtureBuilder.WriteV1File(path, profile, VaultUnlockCode);
            return profile;
        }

        public void Edit(string path, Profile profile, string note, SaveOptions? options = null)
        {
            profile.Boxes[0].Obs = note;
            Vaults.Save(path, profile, VaultUnlockCode, options);
        }

        // Como a tela de configurações: copia o cofre que está aberto, com o que havia no arquivo.
        public VaultCopyResult Copy(string source, string destination, string code = VaultUnlockCode, VaultCopyService? copies = null) =>
            (copies ?? Copies).Copy(source, destination, code, WhatIsIn(source, code));

        // Lê por fora do app, sem que ele tome conhecimento da leitura.
        private Profile WhatIsIn(string location, string code)
        {
            try
            {
                return NewProfileService(new FileSystemVaultBackupStore(PathOf("sem-backups"))).Open(location, code).Profile;
            }
            catch (Exception)
            {
                return new Profile();
            }
        }

        public List<VaultBackupInfo> BackupsOf(string path) =>
            Store.List().Where(b => b.OriginLocation == path).OrderBy(b => b.CreatedAtUtc).ToList();

        // Abre o arquivo de verdade, com a senha, e devolve a anotação que distingue as versões.
        public string NoteIn(string location, string code = VaultUnlockCode) =>
            Vaults.Open(location, code).Profile.Boxes[0].Obs;

        public List<string> NotesBackedUpFor(string path) => BackupsOf(path).Select(b => NoteIn(b.Id)).ToList();
    }

    // Cada uso é uma derivação de chave, o passo caro.
    internal sealed class CountingCrypto : IFileCryptoServiceV2
    {
        private readonly AesGcmFileCryptoService _inner = new();

        public int Derivations { get; private set; }

        public byte[] Encrypt(string plainText, string password)
        {
            Derivations++;
            return _inner.Encrypt(plainText, password);
        }

        public string Decrypt(byte[] fileBytes, string password)
        {
            Derivations++;
            return _inner.Decrypt(fileBytes, password);
        }
    }

    internal sealed class UnreliableFileSystem : IVaultFileSystem
    {
        private readonly LocalFileSystem _disk = new();

        public int Writes { get; private set; }

        // Falha na gravação depois de o destino já ter sido truncado; nulo grava normalmente.
        public int? FailWritesAfterBytes { get; set; }

        // A gravação é recusada antes de o destino ser tocado (arquivo só de leitura).
        public bool RejectWrites { get; set; }

        // Só as próximas N gravações falham.
        public int FailingWrites { get; set; } = int.MaxValue;

        // Grava sem erro um conteúdo diferente do pedido, só nas próximas N gravações.
        public int CorruptingWrites { get; set; }

        public Action? DuringWrite { get; set; }

        // Grava tudo e só então acusa erro, como um provedor que falha ao fechar o arquivo.
        public bool FailAfterWriting { get; set; }

        // O provedor entrega vazio um arquivo que não está.
        public string? ShownAsEmpty { get; set; }

        // O provedor entrega só o começo do arquivo, sem erro; o tamanho informado continua o verdadeiro.
        public (string Location, int Bytes)? CutShort { get; set; }

        // Um segundo endereço para o mesmo arquivo, como o que cada provedor do Android dá.
        public (string Address, string Path)? Alias { get; set; }

        // Documento recém-criado que o provedor não deixa ler, mas informa tamanho zero.
        public string? UnreadableNewDocument { get; set; }

        public string? Unreadable { get; set; }

        // Um lugar de nuvem, que pode entregar a última versão baixada em vez da atual.
        public string? StalePlace { get; set; }

        // O que as próximas leituras de StalePlace entregam, em ordem. Depois delas, o que está no disco.
        public Queue<Func<byte[]>> NextReads { get; } = new();

        // Cada leitura de conteúdo, na ordem.
        public List<string> Reads { get; } = [];

        // Avisa que alguém vai decidir se precisa esperar: é o sinal para sincronizar duas threads.
        public Action? DuringStaleCheck { get; set; }

        public bool MayServeStaleContent(string location)
        {
            DuringStaleCheck?.Invoke();
            return location == StalePlace;
        }

        // O que o sistema responde sobre dois endereços; nulo responde como o disco.
        public Func<string, string, bool?>? SameFileAnswer { get; set; }

        public bool? IsSameFile(string first, string second) =>
            SameFileAnswer is { } answer ? answer(first, second) : _disk.IsSameFile(first, second);

        public bool Exists(string location)
        {
            ThrowIfUnreadable(location);
            return _disk.Exists(PathFor(location));
        }

        // Nulo é o provedor que não informa tamanho.
        public bool HidesSizes { get; set; }

        public long? ReportedSize(string location) => HidesSizes ? null : _disk.ReportedSize(PathFor(location));

        // Só a leitura do conteúdo falha; o arquivo continua sendo visto.
        public Exception? ReadError { get; set; }

        public DateTime? GetLastModifiedUtc(string location) => _disk.GetLastModifiedUtc(location);

        public byte[] ReadAllBytes(string location)
        {
            ThrowIfUnreadable(location);
            if (ReadError is not null)
                throw ReadError;

            Reads.Add(location);
            if (location == StalePlace && NextReads.TryDequeue(out var next))
                return next();

            return location == ShownAsEmpty ? Array.Empty<byte>() : Delivered(location, _disk.ReadAllBytes(PathFor(location)));
        }

        public byte[] ReadPrefix(string location, int maxBytes)
        {
            ThrowIfUnreadable(location);
            Reads.Add(location);
            if (location == StalePlace && NextReads.TryDequeue(out var next))
                return next();

            return location == ShownAsEmpty
                ? Array.Empty<byte>()
                : Delivered(location, _disk.ReadPrefix(PathFor(location), maxBytes));
        }

        public void WriteAllBytes(string location, byte[] data)
        {
            Writes++;
            var path = PathFor(location);
            DuringWrite?.Invoke();

            if (RejectWrites)
                throw new IOException("arquivo somente leitura");

            if (FailWritesAfterBytes is { } written && FailingWrites > 0)
            {
                FailingWrites--;
                _disk.WriteAllBytes(path, data[..written]);
                throw new IOException("disco cheio");
            }

            if (CorruptingWrites > 0)
            {
                CorruptingWrites--;
                var damaged = (byte[])data.Clone();
                damaged[^1] ^= 0xFF;
                _disk.WriteAllBytes(path, damaged);
                return;
            }

            _disk.WriteAllBytes(path, data);
            if (location == UnreadableNewDocument)
                UnreadableNewDocument = null;

            if (FailAfterWriting)
                throw new IOException("falha ao fechar o arquivo");
        }

        private string PathFor(string location) => Alias is { } alias && alias.Address == location ? alias.Path : location;

        private byte[] Delivered(string location, byte[] content) =>
            CutShort is { } cut && cut.Location == location && cut.Bytes < content.Length ? content[..cut.Bytes] : content;

        private void ThrowIfUnreadable(string location)
        {
            if (location == Unreadable || location == UnreadableNewDocument)
                throw new IOException("o provedor não entregou o arquivo");
        }
    }

    // Uma pasta de backups com defeito, ou um processo que morre antes de avisar que a gravação falhou.
    internal sealed class SabotagedBackupStore(IVaultBackupStore inner) : IVaultBackupStore
    {
        public bool FailStore { get; set; }

        public bool FailCommit { get; set; }

        public bool DiesBeforeAbandon { get; set; }

        public VaultBackupInfo Store(string originLocation, string vaultName, byte[] previousBytes, VaultBackupKind kind, BackupStoreMode mode = BackupStoreMode.Coalesce, string? copySource = null, string? replacedSignature = null) =>
            FailStore ? throw new IOException("sem espaço") : inner.Store(originLocation, vaultName, previousBytes, kind, mode, copySource, replacedSignature);

        public bool FailProtect { get; set; }

        public bool FailRecordContent { get; set; }

        public void Commit(VaultBackupInfo stored, BackupRetentionPolicy retention, Func<byte[], bool> isSameVault)
        {
            if (FailCommit)
                throw new IOException("pasta de backups indisponível");

            inner.Commit(stored, retention, isSameVault);
        }

        public void Abandon(VaultBackupInfo stored)
        {
            if (!DiesBeforeAbandon)
                inner.Abandon(stored);
        }

        public IReadOnlyList<VaultBackupInfo> List() => inner.List();

        public byte[] Read(VaultBackupInfo info) => inner.Read(info);

        public void Delete(VaultBackupInfo info) => inner.Delete(info);

        public void DeleteAllFor(string originLocation) => inner.DeleteAllFor(originLocation);

        public void ProveHistory(string originLocation, Func<byte[], bool> isSameVault) => inner.ProveHistory(originLocation, isSameVault);

        public void ProtectHistory(string originLocation, string? copySource = null, bool onlyProven = false)
        {
            if (FailProtect)
                throw new IOException("pasta de backups indisponível");

            inner.ProtectHistory(originLocation, copySource, onlyProven);
        }

        public IReadOnlyList<VaultBackupInfo> ProvenHistoryOf(string originLocation) => inner.ProvenHistoryOf(originLocation);

        public void RecordContent(string originLocation, byte[] content)
        {
            if (FailRecordContent)
                throw new IOException("disco cheio");

            inner.RecordContent(originLocation, content);
        }

        public bool IsKnownContent(string originLocation, byte[] content) => inner.IsKnownContent(originLocation, content);

        public void RecordCopy(string destination, string source, byte[] content) => inner.RecordCopy(destination, source, content);

        public bool IsLastCopy(string destination, string source, byte[] content) => inner.IsLastCopy(destination, source, content);
    }
#pragma warning restore CS0618
}
