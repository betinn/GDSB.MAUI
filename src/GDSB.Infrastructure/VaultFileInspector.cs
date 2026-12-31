using GDSB.Domain.Entities;
using GDSB.Infrastructure.Encryption.Legacy;
using GDSB.Infrastructure.Encryption.V2;
using System.Text;
using System.Text.Json;

namespace GDSB.Infrastructure
{
    // Diz o que um arquivo é olhando só os bytes: nome, extensão e MIME não entram na conta, porque
    // quem guarda o arquivo (Google Drive, OneDrive, o seletor do Android) pode trocar qualquer um
    // deles. Não usa senha e não grava nada.
    //
    // A régua é não recusar nada que o app abre: cada ramo que devolve um tipo recusado precisa ser
    // um conteúdo que o leitor v2 ou o leitor v1 também não conseguiriam abrir.
    public static class VaultFileInspector
    {
        // Quanto se lê antes de decidir se vale a pena ler o resto.
        public const int PrefixSizeBytes = 64 * 1024;

        // Um cofre é texto de senhas: nada perto disso. Acima daqui não se carrega o arquivo.
        public const int MaxVaultSizeBytes = 64 * 1024 * 1024;

        // Falso só quando o começo do arquivo já basta para descartar v2 e v1. Um começo só de espaços
        // não descarta nada: o '{' do envelope v1 pode estar mais adiante.
        public static bool MayBeAVault(ReadOnlySpan<byte> prefix)
        {
            if (GdsbFileHeader.HasMagic(prefix) || GdsbFileHeader.IsPartialMagic(prefix))
                return true;

            var content = prefix.TrimStart(" \t\r\n"u8);
            return content.IsEmpty || content[0] == (byte)'{';
        }

        public static VaultFileKind Classify(byte[] fileBytes)
        {
            ArgumentNullException.ThrowIfNull(fileBytes);

            if (fileBytes.Length == 0)
                return VaultFileKind.Empty;

            if (GdsbFileHeader.HasMagic(fileBytes))
                return ClassifyGdsb(fileBytes);

            if (GdsbFileHeader.IsPartialMagic(fileBytes))
                return VaultFileKind.Truncated;

            return ClassifyText(fileBytes);
        }

        private static VaultFileKind ClassifyGdsb(byte[] fileBytes)
        {
            // Versão e KDF vêm antes do tamanho: uma versão futura pode ter um cabeçalho menor que o
            // atual, e a resposta certa continua sendo "atualize o app", não "arquivo pela metade".
            if (fileBytes.Length > GdsbFileHeader.VersionOffset)
            {
                var version = fileBytes[GdsbFileHeader.VersionOffset];
                if (version > GdsbFileHeader.CurrentVersion)
                    return VaultFileKind.NewerVersion;

                // Nunca existiu GDSB anterior ao 0x02.
                if (version < GdsbFileHeader.CurrentVersion)
                    return VaultFileKind.NotAVault;
            }

            if (fileBytes.Length > GdsbFileHeader.KdfIdOffset
                && fileBytes[GdsbFileHeader.KdfIdOffset] != GdsbFileHeader.Pbkdf2Sha256KdfId)
                return VaultFileKind.NewerVersion;

            // Sem um byte de ciphertext não há Profile possível. Com cabeçalho completo e ciphertext
            // cortado não dá pra saber sem a senha: quem acusa é a tag do AES-GCM.
            return fileBytes.Length <= GdsbFileHeader.SizeBytes
                ? VaultFileKind.Truncated
                : VaultFileKind.CurrentV2;
        }

        private static VaultFileKind ClassifyText(byte[] fileBytes)
        {
            // Um envelope v1 é um objeto JSON: se o primeiro byte que não é espaço não for '{', não há
            // o que decodificar (poupa transformar um vídeo inteiro em texto).
            var content = fileBytes.AsSpan().TrimStart(" \t\r\n"u8);
            if (content.IsEmpty || content[0] != (byte)'{')
                return VaultFileKind.NotAVault;

#pragma warning disable CS0618 // só a checagem de envelope do leitor legado, a mesma que ele faz ao abrir
            if (LegacyV1FileDecryptionService.IsEnvelope(Encoding.UTF8.GetString(fileBytes)))
                return VaultFileKind.LegacyV1;
#pragma warning restore CS0618

            return IsCutShortEnvelope(content) ? VaultFileKind.Truncated : VaultFileKind.NotAVault;
        }

        // Verdadeiro só para o que começa como envelope v1 e acaba antes de o objeto fechar. JSON que
        // fecha sem servir, ou que está malformado no meio, não é "pela metade".
        private static bool IsCutShortEnvelope(ReadOnlySpan<byte> content)
        {
            if (!content[1..].TrimStart(" \t\r\n"u8).StartsWith("\"profileEncrypted\""u8))
                return false;

            // isFinalBlock: false faz o leitor parar em silêncio onde os bytes acabam, em vez de
            // acusar o corte como erro de sintaxe - é o que separa um caso do outro.
            var reader = new Utf8JsonReader(content, isFinalBlock: false, state: default);
            try
            {
                while (reader.Read())
                {
                    if (reader.CurrentDepth == 0 && reader.TokenType == JsonTokenType.EndObject)
                        return false;
                }
            }
            catch (JsonException)
            {
                return false;
            }

            return true;
        }
    }
}
