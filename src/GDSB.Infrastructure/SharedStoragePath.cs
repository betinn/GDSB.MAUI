using System.Text;

namespace GDSB.Infrastructure
{
    // O Android monta o armazenamento compartilhado em vários lugares, e cada provedor abre o arquivo por
    // um deles. Aqui os caminhos que o sistema informa para um arquivo aberto viram uma forma única.
    public static class SharedStoragePath
    {
        private const string DeletedMark = " (deleted)";

        private const int CardIdLength = 9;

        // descriptorPath é o que "readlink /proc/self/fd/N" devolve. Null quando não é, com certeza, um
        // arquivo do armazenamento compartilhado.
        public static string? Normalize(string? descriptorPath)
        {
            if (string.IsNullOrEmpty(descriptorPath)
                || descriptorPath[0] != '/'
                || descriptorPath.EndsWith(DeletedMark, StringComparison.Ordinal))
            {
                return null;
            }

            var segments = descriptorPath[1..].Split('/');
            if (Array.Exists(segments, segment => segment is "" or "." or ".."))
                return null;

            return segments switch
            {
                ["storage", .. var rest] => FromVolume(rest),
                ["mnt", "user" or "pass_through" or "installer" or "androidwritable", var user, .. var rest]
                    when IsUserId(user) => FromVolume(rest),
                ["mnt", "media_rw", var card, ..] when IsCardId(card) => FromVolume(segments[2..]),
                ["data", "media", var user, .. var rest] when IsUserId(user) => FromVolume(["emulated", user, .. rest]),
                _ => null,
            };
        }

        // Null quando algum dos dois não é reconhecido. Esse armazenamento não distingue maiúsculas.
        public static bool? AreSame(string? first, string? second)
        {
            if (Normalize(first) is not { } one || Normalize(second) is not { } other)
                return null;

            try
            {
                if (!EqualIgnoringCase(one.Normalize(NormalizationForm.FormC), other.Normalize(NormalizationForm.FormC)))
                    return false;

                // Só a forma de escrever o acento difere: há volume que as distingue e volume que não.
                return EqualIgnoringCase(one, other) ? true : null;
            }
            catch (ArgumentException)
            {
                // Texto Unicode inválido: o nome não é confiável para provar nada.
                return null;
            }
        }

        // Um provedor de nuvem pode abrir uma cópia em cache, e dois caches do mesmo documento têm caminhos
        // diferentes: só entre arquivos locais isso prova que são outros. Caminho igual prova sempre.
        public static bool? AreSame(string? first, string? second, bool areBothLocal)
        {
            var areSame = AreSame(first, second);
            return areSame == false && !areBothLocal ? null : areSame;
        }

        private static bool EqualIgnoringCase(string one, string other) =>
            string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

        // Cada usuário do aparelho tem o seu "emulated". Sem nome depois da raiz não há arquivo.
        private static string? FromVolume(string[] segments) =>
            segments switch
            {
                ["emulated", var user, var top, ..] when IsUserId(user) && !IsSystemFolder(top) => Join(segments),
                [var card, var top, ..] when IsCardId(card) && !IsSystemFolder(top) => Join(segments),
                _ => null,
            };

        // Em "Android" ficam os caches dos apps, e ".transforms" é sintético: um provedor pode entregar o
        // mesmo documento por dois arquivos dali, e caminhos diferentes não provariam nada.
        private static bool IsSystemFolder(string top) =>
            EqualIgnoringCase(top, "Android") || EqualIgnoringCase(top, ".transforms");

        private static string Join(string[] segments) => $"/storage/{string.Join('/', segments)}";

        private static bool IsUserId(string segment) => segment.All(char.IsAsciiDigit);

        // Um cartão ou pendrive aparece pelo número de série do volume, como 1234-ABCD.
        private static bool IsCardId(string segment) =>
            segment.Length == CardIdLength
            && segment[4] == '-'
            && segment.Where((_, index) => index != 4).All(char.IsAsciiHexDigit);
    }
}
