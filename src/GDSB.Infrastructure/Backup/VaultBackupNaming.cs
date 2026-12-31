using System.Globalization;
using System.Text;

namespace GDSB.Infrastructure.Backup
{
    // Nome de exibição do arquivo de backup. O prefixo resolve a truncagem em tela pequena (o que
    // se perde é o fim do nome, não o começo); o sufixo continua existindo pra nunca confundir um
    // backup com um cofre de verdade. IsBackupName aceita o prefixo OU qualquer um dos sufixos
    // porque também precisa reconhecer backups antigos, gravados do lado do cofre no formato velho
    // (só sufixo, sem o prefixo "BKP - ").
    public static class VaultBackupNaming
    {
        public const string Prefix = "BKP - ";
        public const string RollingSuffix = ".bak";
        public const string LegacySuffix = ".v1.bak";

        // Vem antes do sufixo no nome de um backup que é de outro cofre: a marca sobrevive à perda do
        // meta.json.
        public const string ForeignMark = ".ext";

        // Vem antes de ForeignMark, se houver, no nome de uma versão substituída (BackupStoreMode.Replaced).
        // Sem ela, a perda do meta.json as poria para disputar vaga com os backups comuns.
        public const string ReplacedMark = ".sub";

        // Cópia de segurança de uma gravação em andamento, ainda fora da lista de backups.
        public const string PendingSuffix = ".pending";

        private const string VaultExtension = ".GDSBX";
        private const string NeutralName = "GDSBX";
        private const string TimestampSeparator = " - ";
        private const string TimestampFormat = "yyyy-MM-dd HH-mm-ss";

        // Lista fixa, e não Path.GetInvalidFileNameChars, que muda de uma plataforma para outra.
        private const string ForbiddenCharacters = "/\\:*?\"<>|";

        // Um nome de arquivo cabe em 255 bytes UTF-8, e ao nome do cofre ainda se somam o prefixo, a
        // extensão, a data, " (9999)", o maior sufixo, ".pending" e o ".tmp" da gravação.
        private const int MaxVaultNameBytes = 255 - 60;

        public static string BuildName(string vaultFileName, string suffix) => $"{Prefix}{ToSafe(vaultFileName)}{suffix}";

        // Usado só para Rolling, que agora acumula versões em vez de sobrescrever - o timestamp
        // é o que distingue uma versão da outra. Sem ":" no horário porque é ilegal em nome de
        // arquivo no Windows. CultureInfo.InvariantCulture explícito (rodada multilíngue): o
        // idioma do app não pode mudar o nome gravado em disco, senão um backup criado em
        // português deixaria de ser reconhecido depois de trocar para inglês.
        public static string BuildName(string vaultFileName, string suffix, DateTime createdAtUtc) =>
            $"{Prefix}{ToSafe(vaultFileName)}{TimestampSeparator}{createdAtUtc.ToString(TimestampFormat, CultureInfo.InvariantCulture)}{suffix}";

        // O nome do cofre é texto livre. Só muda o que não pode ir para o disco; o nome verdadeiro
        // continua no meta.json.
        private static string ToSafe(string vaultFileName)
        {
            var nameLength = vaultFileName.EndsWith(VaultExtension, StringComparison.OrdinalIgnoreCase)
                ? vaultFileName.Length - VaultExtension.Length
                : vaultFileName.Length;

            var safe = new StringBuilder();
            var bytes = 0;
            for (var i = 0; i < nameLength;)
            {
                // Um par substituto é um caractere só: entra inteiro ou não entra.
                var length = char.IsSurrogatePair(vaultFileName, i) ? 2 : 1;
                bytes += Encoding.UTF8.GetByteCount(vaultFileName.AsSpan(i, length));
                if (bytes > MaxVaultNameBytes)
                    break;

                var first = vaultFileName[i];
                if (first < ' ' || ForbiddenCharacters.Contains(first))
                    safe.Append('_');
                else
                    safe.Append(vaultFileName, i, length);

                i += length;
            }

            return safe.Append(vaultFileName.AsSpan(nameLength)).ToString();
        }

        public static bool IsBackupName(string fileName) =>
            fileName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(LegacySuffix, StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(RollingSuffix, StringComparison.OrdinalIgnoreCase);

        public static bool IsForeignName(string fileName) =>
            fileName.EndsWith(ForeignMark + RollingSuffix, StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(ForeignMark + LegacySuffix, StringComparison.OrdinalIgnoreCase);

        public static bool IsReplacedName(string fileName) =>
            fileName.EndsWith(ReplacedMark + RollingSuffix, StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(ReplacedMark + ForeignMark + RollingSuffix, StringComparison.OrdinalIgnoreCase);

        // O nome de um backup próprio com a marca de outro cofre, e a parte dele que um número de
        // desempate não pode separar.
        public static (string FileName, string Suffix) ToForeignName(string fileName)
        {
            var suffix = fileName.EndsWith(LegacySuffix, StringComparison.OrdinalIgnoreCase) ? LegacySuffix : RollingSuffix;
            var foreignSuffix = ForeignMark + suffix;
            var stem = fileName[..^suffix.Length];
            return (stem + foreignSuffix, IsReplacedName(fileName) ? ReplacedMark + foreignSuffix : foreignSuffix);
        }

        // Como chamar o que está em location quando não dá para abri-lo: o nome do arquivo. Num
        // content:// o fim decodificado é o que há sem perguntar à plataforma, e pode ser só um código.
        public static string NameFromLocation(string location)
        {
            var name = Path.GetFileName(location);
            if (location.Contains("://", StringComparison.Ordinal))
            {
                // Documento do Android, já decodificado: "primary:Download/cofre.gdsbx".
                var document = Uri.UnescapeDataString(location[(location.LastIndexOf('/') + 1)..]);
                name = document[(document.LastIndexOfAny(['/', ':']) + 1)..];
            }

            if (name.EndsWith(VaultExtension, StringComparison.OrdinalIgnoreCase))
                name = name[..^VaultExtension.Length];

            return string.IsNullOrWhiteSpace(name) ? NeutralName : name;
        }

        // O caminho inverso de BuildName, para refazer a lista quando o meta.json se perde. A data é
        // nula nos nomes que não a carregam (original v1) ou que não a têm legível.
        public static (string VaultName, DateTime? CreatedAtUtc) Parse(string fileName)
        {
            var stem = fileName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? fileName[Prefix.Length..] : fileName;
            var extensionAt = stem.LastIndexOf(VaultExtension, StringComparison.OrdinalIgnoreCase);
            if (extensionAt < 0)
                return (stem, null);

            var vaultName = stem[..extensionAt];
            var rest = stem[(extensionAt + VaultExtension.Length)..];
            var length = TimestampSeparator.Length + TimestampFormat.Length;

            if (rest.Length >= length
                && rest.StartsWith(TimestampSeparator, StringComparison.Ordinal)
                && DateTime.TryParseExact(
                    rest[TimestampSeparator.Length..length],
                    TimestampFormat,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var createdAtUtc))
            {
                return (vaultName, createdAtUtc);
            }

            return (vaultName, null);
        }
    }
}
