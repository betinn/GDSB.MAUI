using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Infrastructure.Encryption.V2;
using System.Text;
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
        // A pessoa pode apontar para um arquivo de gigabytes: o conteúdo inteiro só é lido se o começo
        // ainda puder ser um cofre, e nunca além do teto.
        public VaultFileKind Inspect(string location)
        {
            var prefix = fileSystem.ReadPrefix(location, VaultFileInspector.PrefixSizeBytes);

            // Prefixo incompleto é o arquivo inteiro.
            if (prefix.Length < VaultFileInspector.PrefixSizeBytes || !VaultFileInspector.MayBeAVault(prefix))
                return VaultFileInspector.Classify(prefix);

            var content = fileSystem.ReadPrefix(location, VaultFileInspector.MaxVaultSizeBytes + 1);
            return content.Length > VaultFileInspector.MaxVaultSizeBytes
                ? VaultFileKind.NotAVault
                : VaultFileInspector.Classify(content);
        }

        public ProfileOpenResult Open(string location, string password)
        {
            var fileBytes = fileSystem.ReadAllBytes(location);

            var kind = VaultFileInspector.Classify(fileBytes);

            if (kind == VaultFileKind.CurrentV2)
            {
                var json = fileCryptoServiceV2.Decrypt(fileBytes, password);
                var profile = JsonSerializer.Deserialize<Profile>(json)
                    ?? throw new InvalidPasswordOrCorruptFileException();

                return new ProfileOpenResult(profile, WasLegacyFormat: false);
            }

            // O que sobra e não é v1 se recusa aqui, antes de qualquer senha: não há segredo a
            // proteger, e "senha incorreta" para um vídeo ou um download pela metade só confunde.
            if (kind != VaultFileKind.LegacyV1)
                throw new IncompatibleVaultFileException(kind);

            // Arquivos v1 sempre foram gravados como texto (File.WriteAllText, UTF-8 sem BOM) -
            // decodificar aqui em vez de repassar bytes mantém o leitor legado sem nenhuma
            // dependência de sistema de arquivos.
            var legacyContent = Encoding.UTF8.GetString(fileBytes);
            var legacyProfile = legacyFileDecryptionService.GetProfileDecrypted(legacyContent, password);
            return new ProfileOpenResult(legacyProfile, WasLegacyFormat: true);
        }

        public void Save(string location, Profile profile, string password)
        {
            BackupBeforeOverwrite(location, profile.Nome, BackupRetentionPolicy.From(profile.Settings));

            var json = JsonSerializer.Serialize(profile);
            var fileBytes = fileCryptoServiceV2.Encrypt(json, password);
            fileSystem.WriteAllBytes(location, fileBytes);
        }

        // Nada aqui captura exceção, de propósito: se não der para saber se há um cofre no destino, ou
        // para lê-lo, ou para guardar a cópia, o Save para antes de escrever um byte.
        private void BackupBeforeOverwrite(string location, string vaultName, BackupRetentionPolicy retention)
        {
            if (!fileSystem.Exists(location))
                return;

            var currentBytes = fileSystem.ReadAllBytes(location);

            // O picker de salvar (FileSavePicker no Windows, ActionCreateDocument/SAF no Android)
            // já cria o arquivo de destino vazio antes do primeiro Save - isso não é um cofre v1
            // a preservar, é só o arquivo novo reservando o nome. Sem esse corte, todo cofre criado
            // do zero ganhava um ".v1.bak" vazio e desnecessário.
            if (currentBytes.Length == 0)
                return;

            // Rolling (acumula uma versão por save, podada pelo retention) ou LegacyV1 (o
            // original importado) - qual das duas, e se ela sobrescreve uma já existente, é regra
            // do próprio IVaultBackupStore.
            var kind = GdsbFileHeader.HasMagic(currentBytes) ? VaultBackupKind.Rolling : VaultBackupKind.LegacyV1;
            backupStore.Store(location, vaultName, currentBytes, kind, retention);
        }
    }
}
