using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GDSB.Infrastructure
{
    // Leitura de cofre compartilhada entre ProfileFileService e VaultCopyService. Só lê.
    internal static class VaultContentReader
    {
        // A pessoa pode apontar para um arquivo de gigabytes: o conteúdo inteiro só é lido se o começo
        // ainda puder ser um cofre, e nunca além do teto.
        public static VaultFileKind Inspect(IVaultFileSystem fileSystem, string location)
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

        public static string SignatureOf(byte[] fileBytes) => Convert.ToHexString(SHA256.HashData(fileBytes));

        public static ProfileOpenResult Open(
            byte[] fileBytes,
            string password,
            IFileDecryptionService legacyFileDecryptionService,
            IFileCryptoServiceV2 fileCryptoServiceV2)
        {
            var kind = VaultFileInspector.Classify(fileBytes);

            if (kind == VaultFileKind.CurrentV2)
            {
                var json = fileCryptoServiceV2.Decrypt(fileBytes, password);
                var profile = JsonSerializer.Deserialize<Profile>(json)
                    ?? throw new InvalidPasswordOrCorruptFileException();

                return new ProfileOpenResult(profile, WasLegacyFormat: false, SignatureOf(fileBytes));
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
            return new ProfileOpenResult(legacyProfile, WasLegacyFormat: true, SignatureOf(fileBytes));
        }

        // Null quando não abre, por qualquer motivo: o leitor v1 acusa senha errada com exceções de
        // padding ou de JSON.
        public static ProfileOpenResult? TryOpen(
            byte[] fileBytes,
            string password,
            IFileDecryptionService legacyFileDecryptionService,
            IFileCryptoServiceV2 fileCryptoServiceV2)
        {
            try
            {
                return Open(fileBytes, password, legacyFileDecryptionService, fileCryptoServiceV2);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Conteúdo atual do destino, ou null quando comprovadamente não há o que perder. Qualquer
        // dúvida lança - só num destino recém-escolhido o tamanho zero informado dispensa a leitura.
        public static byte[]? ReadIfPresent(
            IVaultFileSystem fileSystem,
            string location,
            SaveOptions options,
            Func<string, byte[]> read)
        {
            byte[]? content;
            try
            {
                content = fileSystem.Exists(location) ? read(location) : null;
            }
            catch (Exception) when (options.IsNewFile && fileSystem.ReportedSize(location) == 0)
            {
                return null;
            }

            if (content is not null && IsUnreliable(content, fileSystem.ReportedSize(location), options))
                throw new IOException($"O arquivo em {location} não veio inteiro; nada foi gravado.");

            return content;
        }

        // Num destino escolhido agora pode morar outro cofre, e um pedaço dele não serve de backup. No
        // cofre já aberto o tamanho informado pode estar velho: só o vazio impede a gravação. Quem
        // restaura sobre o próprio cofre costuma fazê-lo porque ele está cortado: sem um tamanho que
        // desminta a leitura, o pedaço é aceito.
        private static bool IsUnreliable(byte[] content, long? reportedSize, SaveOptions options)
        {
            if (!options.IsNewFile)
                return content.Length == 0 && reportedSize > 0;

            return reportedSize is null
                ? !options.IsSameVault && VaultFileInspector.Classify(content) == VaultFileKind.Truncated
                : content.Length < reportedSize;
        }

        // O arquivo vazio que o seletor de salvar cria. Tamanho desconhecido, ou qualquer conteúdo
        // lido, responde false: a resposta serve para sugerir que a pessoa apague o arquivo.
        public static bool IsKnownToBeEmpty(IVaultFileSystem fileSystem, string location)
        {
            if (fileSystem.ReportedSize(location) != 0)
                return false;

            try
            {
                return fileSystem.ReadPrefix(location, 1).Length == 0;
            }
            catch (Exception)
            {
                // Alguns provedores não deixam ler o documento antes da primeira gravação.
                return true;
            }
        }
    }
}
