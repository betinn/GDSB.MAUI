using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Infrastructure.Backup;
using GDSB.Infrastructure.Encryption.V2;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace GDSB.Infrastructure
{
    // Decide o formato pelo conteúdo (VaultFileInspector), nunca pelo nome ou pelo MIME, e delega
    // pro serviço certo. Save sempre grava em v2. Toda leitura/gravação passa por IVaultFileSystem:
    // esta classe nunca assume que "location" é um caminho de arquivo de verdade (no Android pode
    // ser um content:// URI).
    // Backups vão sempre pro IVaultBackupStore (fora da pasta do cofre nas duas plataformas).
    public class ProfileFileService(
        IFileDecryptionService legacyFileDecryptionService,
        IFileCryptoServiceV2 fileCryptoServiceV2,
        IVaultFileSystem fileSystem,
        IVaultBackupStore backupStore,
        LatestContentReader? latestContent = null) : IProfileFileService
    {
        private readonly LatestContentReader _latest = latestContent ?? new LatestContentReader(fileSystem);

        // O que se tentou gravar em cada destino desde a última gravação bem-sucedida nele.
        private readonly ConcurrentDictionary<string, UnfinishedWrites> _unfinishedWrites = new();

        private readonly VaultHistoryOwnership _history = new(
            backupStore,
            (content, password) =>
                VaultContentReader.TryOpen(content, password, legacyFileDecryptionService, fileCryptoServiceV2)?.Profile);

        // Hash da primeira leitura, ou da última gravação, em cada destino: conteúdo diferente disso foi
        // posto ali por outro (outro aparelho, pela sincronização).
        private readonly ConcurrentDictionary<string, byte[]> _knownContent = new();

        // Duas gravações do próprio app não podem conferir o mesmo conteúdo e gravar uma sobre a outra.
        private readonly Lock _writeLock = new();

        public VaultFileKind Inspect(string location) => VaultContentReader.Inspect(fileSystem, location);

        public ProfileOpenResult Open(string location, string password)
        {
            var fileBytes = fileSystem.ReadAllBytes(location);
            var result = VaultContentReader.Open(fileBytes, password, legacyFileDecryptionService, fileCryptoServiceV2);

            // Só a primeira leitura conta: reabrir para conferir a senha não pode fazer uma mudança de
            // fora passar por conhecida.
            _knownContent.TryAdd(location, SHA256.HashData(fileBytes));
            IgnoringFailure(() => _history.Opened(location, fileBytes, result.Profile, password));
            return result;
        }

        public ProfileOpenResult Peek(string location, string password) =>
            VaultContentReader.Open(
                fileSystem.ReadAllBytes(location), password, legacyFileDecryptionService, fileCryptoServiceV2);

        public string ReadSignature(string location) => VaultContentReader.SignatureOf(ReadAsIO(location));

        // Sem _writeLock: guardar uma versão no bloqueio do cofre não pode ficar esperando a nuvem.
        public string ReadLatestSignature(string location, string knownSignature)
        {
            _latest.WaitForRefresh(location);
            var latest = _latest.Read(
                location,
                () => ReadAsIO(location),
                content => VaultContentReader.SignatureOf(content) != knownSignature);

            var signature = VaultContentReader.SignatureOf(latest.Content!);
            if (signature != knownSignature)
                _latest.MarkBehind(location);

            return signature;
        }

        // Sem _writeLock, e sem tocar no que o app sabe do arquivo: só adianta a espera.
        public void KeepCurrent(string location, string knownSignature) =>
            _latest.Refresh(
                location,
                () => fileSystem.ReadAllBytes(location),
                content => VaultContentReader.SignatureOf(content) == knownSignature);

        public OwnWriteState InspectOwnWrite(string location)
        {
            // Sem gravação que tenha falhado ali, a resposta não depende de o arquivo se deixar ler.
            if (!_unfinishedWrites.ContainsKey(location))
                return OwnWriteState.None;

            var currentBytes = ReadAsIO(location);
            if (currentBytes.Length == 0 && fileSystem.ReportedSize(location) > 0)
                throw new IOException($"O cofre em {location} veio vazio, mas não está.");

            return OwnWriteStateOf(location, currentBytes);
        }

        public void KeepVersion(string location, Profile profile, string password, string signature)
        {
            var json = JsonSerializer.Serialize(profile);

            lock (_writeLock)
            {
                // Sem saber de quem são os backups dali, a versão é guardada sem prova de dono, e nada sai.
                var ownsHistory = TryClaim(location, profile, password);
                var content = ownsHistory ? FindReplaced(location, json, password, signature) : null;
                var kept = backupStore.Store(
                    location,
                    profile.Nome,
                    content ?? fileCryptoServiceV2.Encrypt(json, password),
                    VaultBackupKind.Rolling,
                    BackupStoreMode.Replaced,
                    replacedSignature: ownsHistory ? signature : null);

                // Com uma gravação inacabada no destino, nada sai até a próxima que der certo.
                if (ownsHistory && !_unfinishedWrites.ContainsKey(location))
                    IgnoringFailure(() => backupStore.Commit(
                        kept, BackupRetentionPolicy.From(profile.Settings), _history.ProofFor(location, profile, password)));
            }
        }

        // O backup que já guarda essa mesma versão, ou null. A assinatura só o aponta: quem decide é o que
        // há nele, porque profile pode ter mudado desde que saiu do arquivo, e o backup pode estar
        // danificado.
        private byte[]? FindReplaced(string location, string json, string password, string signature)
        {
            try
            {
                return backupStore.ProvenHistoryOf(location)
                    .Where(backup => backup.IsReplaced && backup.ReplacedSignature == signature)
                    .Select(backupStore.Read)
                    .FirstOrDefault(content =>
                        VaultContentReader.TryOpen(content, password, legacyFileDecryptionService, fileCryptoServiceV2) is { } found
                        && JsonSerializer.Serialize(found.Profile) == json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Uma vaga a mais custa menos do que perder a versão.
                return null;
            }
        }

        public string Save(string location, Profile profile, string password, SaveOptions? options = null)
        {
            options ??= SaveOptions.Default;
            var json = JsonSerializer.Serialize(profile);

            // Cifrar (a parte demorada) vem antes da leitura que confere o destino, para encurtar o
            // intervalo entre ela e a gravação.
            var fileBytes = fileCryptoServiceV2.Encrypt(json, password);

            // A espera pela versão nova fica fora do lock. A leitura que vale, para a conferência e para o
            // backup, é a de dentro dele: outra gravação do app pode ter passado na frente.
            _latest.WaitForRefresh(location);
            var seen = _latest.MayBeBehind(location) ? WaitForLatest(location, options) : null;

            lock (_writeLock)
            {
                Overwrite(location, fileBytes, profile, password, options, seen);
            }

            return VaultContentReader.SignatureOf(fileBytes);
        }

        private LatestContent WaitForLatest(string location, SaveOptions options)
        {
            var seen = _latest.Read(
                location,
                () => ReadDestination(location, options),
                content => IsChangedOutside(location, content, options.ExpectedSignature)
                    || (content.Length == 0 && options.IsNewFile));

            // Já aqui: o provedor pode voltar a entregar a versão velha na leitura seguinte.
            if (seen.Content is not null)
                ThrowIfChangedOutside(location, seen.Content, options);

            return seen;
        }

        private void ThrowIfChangedOutside(string location, byte[] content, SaveOptions options)
        {
            if (!IsChangedOutside(location, content, options.ExpectedSignature))
                return;

            _latest.MarkBehind(location);
            throw new VaultChangedOutsideException(location);
        }

        // A ordem importa: o backup só acrescenta antes da gravação; o que apaga backup (rajada e
        // retenção) só roda depois de o cofre estar gravado.
        private void Overwrite(
            string location, byte[] fileBytes, Profile profile, string password, SaveOptions options, LatestContent? seen)
        {
            var content = ContentToKeep(location, options, seen);
            var (backup, ownsHistory) = PrepareBackups(location, content, profile, password, options);

            try
            {
                fileSystem.WriteAllBytes(location, fileBytes);
            }
            catch
            {
                RememberUnfinishedWrite(location, fileBytes);
                if (backup is not null)
                    IgnoringFailure(() => backupStore.Abandon(backup));

                throw;
            }

            _latest.MarkCurrent(location);

            // Antes de Written: um backup pode ter em comum só o que a pessoa acabou de mudar.
            var isSameVault = _history.ProofFor(location, profile, password);
            _unfinishedWrites.TryRemove(location, out _);
            _knownContent[location] = SHA256.HashData(fileBytes);
            _history.Written(location, fileBytes, profile, ownsHistory);
            if (ownsHistory)
                IgnoringFailure(() => backupStore.RecordContent(location, fileBytes));

            if (backup is null)
                return;

            // Quando o destino estava danificado, ou a cópia é transitória, o que o Commit apaga pode ser
            // a única versão íntegra: só depois de reler o que ficou.
            var needsCheck = options.Backup == SaveBackup.Transient || options.IsSameVault;
            if (needsCheck && !Holds(location, fileBytes))
                IgnoringFailure(() => backupStore.Abandon(backup));
            else
                IgnoringFailure(() => backupStore.Commit(backup, BackupRetentionPolicy.From(profile.Settings), isSameVault));
        }

        private void RememberUnfinishedWrite(string location, byte[] fileBytes)
        {
            byte[]? left;
            try
            {
                left = fileSystem.ReadAllBytes(location);
            }
            catch (Exception)
            {
                left = null;
            }

            var mayBeEmpty = left is null or { Length: 0 };
            _unfinishedWrites.AddOrUpdate(
                location,
                _ => new UnfinishedWrites([fileBytes], mayBeEmpty),
                (_, earlier) => new UnfinishedWrites([.. earlier.Attempts, fileBytes], earlier.MayBeEmpty || mayBeEmpty));
        }

        public void ProveBackups(string location, Profile profile, string password)
        {
            _history.Claim(location, profile, password);
            backupStore.ProveHistory(location, _history.ProofFor(location, profile, password));
        }

        private bool Holds(string location, byte[] expected)
        {
            try
            {
                return fileSystem.ReadAllBytes(location).AsSpan().SequenceEqual(expected);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Se não der para guardar a cópia, lança, e o Save para antes de escrever um byte. OwnsHistory diz se
        // os backups próprios do endereço são comprovadamente deste cofre.
        private (VaultBackupInfo? Backup, bool OwnsHistory) PrepareBackups(
            string location, byte[]? content, Profile profile, string password, SaveOptions options)
        {
            if (content is not null)
            {
                ClaimHistory(location, profile, password, options);
                return (StoreCurrent(location, content, profile, password, options), true);
            }

            try
            {
                ClaimHistory(location, profile, password, options);
                return (null, true);
            }
            catch (Exception) when (!options.IsNewFile)
            {
                // O arquivo do cofre aberto sumiu, e a memória é a única versão: gravar vem primeiro. Sem
                // backup não há poda, e a próxima gravação volta a procurar a prova.
                return (null, false);
            }
        }

        private byte[]? ReadDestination(string location, SaveOptions options)
        {
            Func<string, byte[]> read = options.ExpectedSignature is null ? fileSystem.ReadAllBytes : ReadAsIO;
            return VaultContentReader.ReadIfPresent(fileSystem, location, options, read);
        }

        // Null quando não há o que guardar. Se não der para saber se há um cofre no destino, ou para lê-lo,
        // lança, e nada é gravado.
        private byte[]? ContentToKeep(string location, SaveOptions options, LatestContent? seen)
        {
            var content = ReadDestination(location, options);
            _latest.EnsureNotBehind(location, seen, content);

            // Comprovadamente sem arquivo: não há o que perder, e a pessoa não pode ficar sem salvar.
            if (content is null)
                return null;

            ThrowIfChangedOutside(location, content, options);

            if (IsLeftoverOfUnfinishedWrite(location, content))
                return null;

            // O seletor de salvar já cria o destino vazio: não há cofre a preservar. Num cofre que já
            // existia, vazio pode ser o provedor sem entregar o conteúdo - não se sobrescreve.
            if (content.Length == 0)
                return options.IsNewFile ? null : throw new IOException($"O cofre em {location} veio vazio; nada foi gravado.");

            return content;
        }

        private void ClaimHistory(string location, Profile profile, string password, SaveOptions options)
        {
            if (IsChosenNow(options))
                _history.TakeOver(location, profile);
            else
                _history.Claim(location, profile, password);
        }

        private bool TryClaim(string location, Profile profile, string password)
        {
            try
            {
                _history.Claim(location, profile, password);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsChosenNow(SaveOptions options) => options.IsNewFile && !options.IsSameVault;

        // O que não é comprovadamente deste cofre nunca leva o nome dele: leva o de quem estava ali ou,
        // sem conseguir abrir, o do arquivo.
        private VaultBackupInfo StoreCurrent(
            string location, byte[] content, Profile profile, string password, SaveOptions options)
        {
            // Rolling (uma versão por rajada, podada pelo retention) ou LegacyV1 (o original
            // importado).
            var kind = GdsbFileHeader.HasMagic(content) ? VaultBackupKind.Rolling : VaultBackupKind.LegacyV1;

            if (IsVersionTheAppLeft(location, content, profile, options))
                return backupStore.Store(location, profile.Nome, content, kind, ModeFor(location, content, options));

            // Abrir com a mesma senha não basta: muita gente usa a mesma em dois cofres.
            var found = _history.Identify(location, content, password);
            if (!IsChosenNow(options) && found is not null && found.IsSameVault(profile))
                return backupStore.Store(location, profile.Nome, content, kind, BackupStoreMode.FromElsewhere);

            var name = found?.Name ?? VaultBackupNaming.NameFromLocation(location);
            return backupStore.Store(location, name, content, kind, BackupStoreMode.Foreign);
        }

        private byte[] ReadAsIO(string location)
        {
            try
            {
                return fileSystem.ReadAllBytes(location);
            }
            catch (Exception ex) when (ex is not IOException)
            {
                throw new IOException($"Não foi possível ler o cofre em {location}.", ex);
            }
        }

        // O que o próprio app tentou gravar ali e deu erro, inteiro ou só o começo, não é mudança de
        // fora: salt e nonce são sorteados, então ninguém mais produz esses bytes.
        private bool IsChangedOutside(string location, byte[] currentBytes, string? expectedSignature) =>
            expectedSignature is not null
            && VaultContentReader.SignatureOf(currentBytes) != expectedSignature
            && OwnWriteStateOf(location, currentBytes) == OwnWriteState.None;

        private OwnWriteState OwnWriteStateOf(string location, byte[] currentBytes)
        {
            if (!_unfinishedWrites.TryGetValue(location, out var unfinished))
                return OwnWriteState.None;

            // Qualquer conteúdo começa com o vazio: ele só é daqui se alguma tentativa pode tê-lo deixado.
            if (currentBytes.Length == 0 && !unfinished.MayBeEmpty)
                return OwnWriteState.None;

            var started = unfinished.Attempts.Where(attempt => attempt.AsSpan().StartsWith(currentBytes)).ToList();
            if (started.Count == 0)
                return OwnWriteState.None;

            return started.Exists(attempt => attempt.Length == currentBytes.Length)
                ? OwnWriteState.Complete
                : OwnWriteState.Partial;
        }

        // Na restauração, o que está no arquivo se compara com o registro: os backups do endereço já foram
        // reconhecidos como do cofre restaurado, e o registro é do dono deles. Fora dela, um conteúdo
        // conhecido que voltou depois de outro cofre ser aberto dali não é a versão anterior deste.
        private bool IsVersionTheAppLeft(string location, byte[] content, Profile profile, SaveOptions options)
        {
            if (IsChosenNow(options))
                return false;

            if (options.IsSameVault || !_knownContent.TryGetValue(location, out var known))
                return backupStore.IsKnownContent(location, content);

            return known.AsSpan().SequenceEqual(SHA256.HashData(content))
                && _history.IsLastSeenVersionOf(profile, location, content);
        }

        // O que talvez esteja incompleto não é um passo desta rajada: nenhuma gravação seguinte o
        // substitui.
        private BackupStoreMode ModeFor(string location, byte[] content, SaveOptions options)
        {
            var maybeCutShort = content.Length < fileSystem.ReportedSize(location);

            if (options.IsSameVault || maybeCutShort || options.Backup == SaveBackup.Keep)
                return BackupStoreMode.Keep;

            return options.Backup == SaveBackup.Transient ? BackupStoreMode.Transient : BackupStoreMode.Coalesce;
        }

        // Um começo (ou nada) do que o próprio app tentou gravar ali e não terminou: não há o que
        // guardar, o conteúdo anterior foi para o backup antes da tentativa. Guardar o pedaço como
        // versão mais recente faria a retenção apagar a cópia íntegra.
        private bool IsLeftoverOfUnfinishedWrite(string location, byte[] currentBytes) =>
            OwnWriteStateOf(location, currentBytes) == OwnWriteState.Partial;

        // Depois de o cofre estar gravado (ou de a gravação ter falhado), ou de a versão estar guardada,
        // um problema na pasta de backups não muda o resultado. O que fica para trás é só backup a mais.
        private static void IgnoringFailure(Action backupHousekeeping)
        {
            try
            {
                backupHousekeeping();
            }
            catch (Exception)
            {
                // Intencional, ver o comentário do método.
            }
        }

        // MayBeEmpty: depois de alguma das tentativas o arquivo estava vazio, ou não se deixou conferir.
        private sealed record UnfinishedWrites(byte[][] Attempts, bool MayBeEmpty);
    }
}
