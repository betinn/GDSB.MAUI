using GDSB.Domain.Entities;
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
        IVaultBackupStore backupStore) : IProfileFileService
    {
        // O que se tentou gravar em cada destino desde a última gravação bem-sucedida nele.
        private readonly ConcurrentDictionary<string, byte[][]> _unfinishedWrites = new();

        private readonly VaultHistoryOwnership _history = new(
            backupStore,
            (content, password) =>
                VaultContentReader.TryOpen(content, password, legacyFileDecryptionService, fileCryptoServiceV2)?.Profile);

        // Hash da primeira leitura, ou da última gravação, em cada destino: conteúdo diferente disso foi
        // posto ali por outro (outro aparelho, pela sincronização).
        private readonly ConcurrentDictionary<string, byte[]> _knownContent = new();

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

        // A ordem importa: o backup só acrescenta antes da gravação; o que apaga backup (rajada e
        // retenção) só roda depois de o cofre estar gravado.
        public void Save(string location, Profile profile, string password, SaveOptions? options = null)
        {
            var json = JsonSerializer.Serialize(profile);
            var fileBytes = fileCryptoServiceV2.Encrypt(json, password);
            options ??= SaveOptions.Default;
            var (backup, ownsHistory) = PrepareBackups(location, profile, password, options);

            try
            {
                fileSystem.WriteAllBytes(location, fileBytes);
            }
            catch
            {
                _unfinishedWrites.AddOrUpdate(location, _ => [fileBytes], (_, attempts) => [.. attempts, fileBytes]);
                if (backup is not null)
                    IgnoringFailure(() => backupStore.Abandon(backup));

                throw;
            }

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

        // Se não der para saber se há um cofre no destino, ou para lê-lo, ou para guardar a cópia, lança, e
        // o Save para antes de escrever um byte. OwnsHistory diz se os backups próprios do endereço são
        // comprovadamente deste cofre.
        private (VaultBackupInfo? Backup, bool OwnsHistory) PrepareBackups(
            string location, Profile profile, string password, SaveOptions options)
        {
            var content = ContentToKeep(location, options);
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

        private byte[]? ContentToKeep(string location, SaveOptions options)
        {
            var content = VaultContentReader.ReadIfPresent(fileSystem, location, options, fileSystem.ReadAllBytes);

            if (content is null || IsLeftoverOfUnfinishedWrite(location, content))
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
            _unfinishedWrites.TryGetValue(location, out var attempts)
            && attempts.Any(attempt => currentBytes.Length < attempt.Length && attempt.AsSpan().StartsWith(currentBytes));

        // Depois de o cofre estar gravado (ou de a gravação ter falhado), um problema na pasta de
        // backups não muda o resultado do Save. O que fica para trás é só backup a mais.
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
    }
}
