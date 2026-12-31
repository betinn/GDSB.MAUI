using GDSB.Domain.Entities;

namespace GDSB.Domain.Trash
{
    // Regras da Lixeira. Nada aqui altera item nem grava: quem chama decide quando apagar.
    public static class VaultTrash
    {
        public const int RetentionDays = 30;

        // A Lixeira não existia antes: uma data mais antiga é relógio errado, não um item vencido.
        private static readonly DateTime EarliestPossible = new(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);

        public static bool IsInTrash(SecretBox box)
        {
            ArgumentNullException.ThrowIfNull(box);
            return box.ExcluidoEm is not null;
        }

        public static IReadOnlyList<SecretBox> Live(IEnumerable<SecretBox> boxes)
        {
            ArgumentNullException.ThrowIfNull(boxes);
            return boxes.Where(box => !IsInTrash(box)).ToList();
        }

        public static IReadOnlyList<SecretBox> Trashed(IEnumerable<SecretBox> boxes)
        {
            ArgumentNullException.ThrowIfNull(boxes);
            return boxes.Where(IsInTrash).ToList();
        }

        // Arredonda para cima; 0 só quando já venceu. Data que não permite contar (futura, anterior à
        // Lixeira ou item normal) devolve o prazo inteiro.
        public static int DaysLeft(SecretBox box, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(box);
            if (TimeInTrash(box, nowUtc) is not { } elapsed)
                return RetentionDays;

            var left = TimeSpan.FromDays(RetentionDays) - elapsed;
            return left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalDays);
        }

        public static IReadOnlyList<SecretBox> Expired(IEnumerable<SecretBox> boxes, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(boxes);
            return boxes.Where(box => TimeInTrash(box, nowUtc) >= TimeSpan.FromDays(RetentionDays)).ToList();
        }

        // A gravação precisa de um backup que a rajada não substitua? Sim quando põe a primeira marca no
        // arquivo ou apaga de vez algo da Lixeira, a menos que uma das versões em recentlyKept, que já
        // têm um backup assim, sirva: qualquer uma no primeiro caso, uma com tudo o que sai no segundo.
        // Os itens são comparados pelo texto, porque as listas podem ser cópias.
        public static bool NeedsOwnBackup(
            IEnumerable<SecretBox> before,
            IEnumerable<SecretBox> after,
            IReadOnlyCollection<IReadOnlyList<SecretBox>> recentlyKept)
        {
            ArgumentNullException.ThrowIfNull(before);
            ArgumentNullException.ThrowIfNull(after);
            ArgumentNullException.ThrowIfNull(recentlyKept);

            var previous = before.ToList();
            var next = after.ToList();
            var trashed = previous.Where(IsInTrash).ToList();

            if (trashed.Count == 0)
                return recentlyKept.Count == 0 && next.Exists(IsInTrash);

            var gone = trashed.FindAll(box =>
                next.Count(other => IsSameItem(other, box)) < previous.Count(other => IsSameItem(other, box)));

            return gone.Count > 0
                && !recentlyKept.Any(version => gone.TrueForAll(box => version.Any(kept => IsSameItem(kept, box))));
        }

        private static TimeSpan? TimeInTrash(SecretBox box, DateTime nowUtc)
        {
            if (box.ExcluidoEm is not { } deletedAt || deletedAt < EarliestPossible || deletedAt > nowUtc)
                return null;

            return nowUtc - deletedAt;
        }

        // Favorito e a própria marca ficam de fora: não fazem o item ser outro.
        private static bool IsSameItem(SecretBox first, SecretBox second) =>
            SameText(first.BoxName, second.BoxName)
            && SameText(first.Url, second.Url)
            && SameText(first.User, second.User)
            && SameText(first.Pass, second.Pass)
            && SameText(first.Obs, second.Obs);

        private static bool SameText(string? first, string? second) =>
            string.Equals(first ?? string.Empty, second ?? string.Empty, StringComparison.Ordinal);
    }
}
