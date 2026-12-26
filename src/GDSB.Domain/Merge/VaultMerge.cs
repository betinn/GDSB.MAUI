using GDSB.Domain.Entities;
using GDSB.Domain.Trash;

namespace GDSB.Domain.Merge
{
    // Reaplica as alterações deste aparelho sobre o conteúdo que veio de fora. Na dúvida ficam os
    // dois itens e uma nota diz por quê. Nada do que se recebe é alterado: entra e sai cópia.
    public static class VaultMerge
    {
        public static IReadOnlyList<BaseEntry> Snapshot(IEnumerable<SecretBox> boxes)
        {
            ArgumentNullException.ThrowIfNull(boxes);
            return boxes.Select(box => new BaseEntry(box, Copy(box))).ToList();
        }

        // Edições e itens novos na ordem da lista local; exclusões depois.
        public static IReadOnlyList<VaultChange> Diff(IReadOnlyList<BaseEntry> baseline, IReadOnlyList<SecretBox> local)
        {
            ArgumentNullException.ThrowIfNull(baseline);
            ArgumentNullException.ThrowIfNull(local);

            var unseen = new Dictionary<SecretBox, BaseEntry>(ReferenceEqualityComparer.Instance);
            foreach (var entry in baseline)
                unseen[entry.Reference] = entry;

            var untouched = new List<SecretBox>();
            var changed = new List<(SecretBox? Before, SecretBox? After)>();
            foreach (var box in local)
            {
                if (!unseen.Remove(box, out var entry))
                    changed.Add((null, box));
                else if (AreIdentical(entry.Snapshot, box))
                    untouched.Add(box);
                else
                    changed.Add((entry.Snapshot, box));
            }

            changed.AddRange(baseline
                .Where(entry => unseen.ContainsKey(entry.Reference))
                .Select(entry => ((SecretBox?)entry.Snapshot, (SecretBox?)null)));

            var everyone = changed.Concat(untouched.Select(box => ((SecretBox?)box, (SecretBox?)box))).ToList();

            return changed
                .Select(change => new VaultChange(CopyOrNull(change.Before), CopyOrNull(change.After))
                {
                    UntouchedLikeBefore = CountIdentical(untouched, change.Before),
                    UntouchedLikeAfter = CountIdentical(untouched, change.After),
                    OthersNamedLikeBefore = CountOthersNamedLike(everyone, change.Before),
                    UntouchedTrashedTwins = CountTrashedTwins(untouched, change.After),
                })
                .ToList();
        }

        // A ordem do arquivo de fora é preservada; o que se acrescenta vai para o fim. Cada item de
        // fora atende no máximo uma alteração.
        public static MergeResult Apply(IReadOnlyList<SecretBox> remote, IReadOnlyList<VaultChange> changes, string suffix)
        {
            ArgumentNullException.ThrowIfNull(remote);
            ArgumentNullException.ThrowIfNull(changes);
            ArgumentNullException.ThrowIfNull(suffix);

            var slots = remote.Select(box => new Slot(Copy(box))).ToList();

            // Primeiro todos os pares certos: assim um item novo nunca "ocupa" o item que uma edição ou
            // exclusão ainda vai procurar.
            var unmatched = changes.Where(change => !TryReplace(slots, change)).ToList();

            var added = new List<SecretBox>();
            var notes = new List<MergeNote>();
            foreach (var change in unmatched)
            {
                if (change.After is not null && TryClaim(slots, change.After, change.UntouchedLikeAfter))
                    continue;

                if (change.After is null)
                    notes.Add(RemovalNote(remote, change));
                else if (IsOnlyTrashMark(change))
                {
                    if (!TryJoinTrash(slots, change))
                        notes.Add(RemovalNote(remote, change));
                }
                else if (!IsOnlyRestore(change) || !TryRestore(slots, change))
                    Unresolved(change, new Outside(remote, slots), suffix, added, notes);
            }

            var boxes = slots.Where(slot => !slot.Removed).Select(slot => slot.Box).Concat(added).ToList();
            return new MergeResult(boxes, notes);
        }

        private static bool TryReplace(List<Slot> slots, VaultChange change)
        {
            if (change.Before is null)
                return false;

            var slot = Find(slots, change.Before, change.UntouchedLikeBefore);
            if (slot is null)
                return false;

            slot.Used = true;
            if (change.After is null)
                slot.Removed = true;
            else
                slot.Box = Copy(change.After);

            return true;
        }

        // O arquivo de fora já tem o item como este aparelho o deixou.
        private static bool TryClaim(List<Slot> slots, SecretBox wanted, int untouched)
        {
            var slot = Find(slots, wanted, untouched);
            if (slot is null)
                return false;

            slot.Used = true;
            return true;
        }

        // Mandar para a Lixeira é a exclusão feita neste aparelho: se não dá para aplicá-la ao item
        // exato, o de fora fica como está, sem cópia.
        private static bool IsOnlyTrashMark(VaultChange change) =>
            change.Before is { } before
            && VaultTrash.IsInTrash(change.After!)
            && HaveSameText(before, change.After!);

        private static bool IsOnlyRestore(VaultChange change) =>
            change.Before is { } before
            && VaultTrash.IsInTrash(before)
            && !VaultTrash.IsInTrash(change.After!)
            && HaveSameText(before, change.After!);

        // Excluído dos dois lados, em horas diferentes. Vale a data mais nova, que apaga mais tarde.
        private static bool TryJoinTrash(List<Slot> slots, VaultChange change)
        {
            var slot = FindTrashed(slots, change.After!, change.UntouchedTrashedTwins);
            if (slot is null)
                return false;

            slot.Used = true;
            if (change.After!.ExcluidoEm > slot.Box.ExcluidoEm)
                slot.Box.ExcluidoEm = change.After.ExcluidoEm;

            return true;
        }

        // Restaurado aqui e ainda (ou de novo) na Lixeira lá: restaurar vence, porque não apaga nada.
        private static bool TryRestore(List<Slot> slots, VaultChange change)
        {
            var slot = FindTrashed(slots, change.After!, change.UntouchedTrashedTwins);
            if (slot is null)
                return false;

            slot.Used = true;
            slot.Box = Copy(change.After!);
            return true;
        }

        private static Slot? FindTrashed(List<Slot> slots, SecretBox wanted, int untouched)
        {
            var free = slots
                .Where(slot => !slot.Used && VaultTrash.IsInTrash(slot.Box) && HaveSameText(slot.Box, wanted))
                .ToList();
            return free.Count > untouched ? free[0] : null;
        }

        // Só há par certo se sobrarem, além dele, os gêmeos que este aparelho não mexeu: senão o único
        // idêntico pode ser o gêmeo, e o item alterado aqui é o que mudou lá.
        private static Slot? Find(List<Slot> slots, SecretBox wanted, int untouched)
        {
            var free = slots.Where(slot => !slot.Used && AreIdentical(slot.Box, wanted)).ToList();
            return free.Count > untouched ? free[0] : null;
        }

        private static void Unresolved(
            VaultChange change,
            Outside outside,
            string suffix,
            List<SecretBox> added,
            List<MergeNote> notes)
        {
            var after = Copy(change.After!);
            if (change.Before is not { } before)
            {
                added.Add(after);
                return;
            }

            if (OnlyFavoriteDiffers(before, after))
            {
                notes.Add(new MergeNote(MergeNoteKind.FavoriteNotApplied, after.BoxName));
                return;
            }

            notes.Add(new MergeNote(EditNoteKind(outside.Boxes, change, before), after.BoxName));
            after.BoxName = string.IsNullOrEmpty(after.BoxName) ? suffix.TrimStart() : after.BoxName + suffix;

            // Uma mescla anterior pode já ter deixado este item lá. Com um igual no arquivo nada se
            // perde, mesmo que ele não tenha vindo dela.
            if (!TryClaim(outside.Slots, after, untouched: 0))
                added.Add(after);
        }

        private static MergeNoteKind EditNoteKind(
            IReadOnlyList<SecretBox> remote, VaultChange change, SecretBox before)
        {
            var kind = NoteKind(
                remote, change, MergeNoteKind.EditedItemNotFound, MergeNoteKind.EditedOnBothSides, MergeNoteKind.EditedUnsureWhich);

            // Aqui só há um item com esse nome lá. Na Lixeira, a pessoa não o veria na lista.
            return kind == MergeNoteKind.EditedOnBothSides
                && VaultTrash.Trashed(remote).Any(box => HasName(box, before))
                    ? MergeNoteKind.EditedButTrashed
                    : kind;
        }

        private static MergeNote RemovalNote(IReadOnlyList<SecretBox> remote, VaultChange change) =>
            new(
                NoteKind(
                    remote,
                    change,
                    MergeNoteKind.RemovalSkippedNotFound,
                    MergeNoteKind.RemovalSkippedChangedOutside,
                    MergeNoteKind.RemovalUnsureWhich),
                change.Before!.BoxName);

        // Só o nome liga o item daqui a um de lá que já não é igual. Com nome repetido em qualquer dos
        // lados, o que está lá pode ser outro item, e a nota não pode afirmar que foi este que mudou.
        private static MergeNoteKind NoteKind(
            IReadOnlyList<SecretBox> remote,
            VaultChange change,
            MergeNoteKind notFound,
            MergeNoteKind changedOutside,
            MergeNoteKind unsure)
        {
            var sameName = remote.Count(box => SameText(box.BoxName, change.Before!.BoxName));
            if (sameName == 0)
                return notFound;

            return sameName == 1 && change.OthersNamedLikeBefore == 0 ? changedOutside : unsure;
        }

        // O próprio item está na lista e não conta.
        private static int CountOthersNamedLike(List<(SecretBox? Before, SecretBox? After)> boxes, SecretBox? wanted) =>
            wanted is null ? 0 : boxes.Count(box => HasName(box.Before, wanted) || HasName(box.After, wanted)) - 1;

        private static bool HasName(SecretBox? box, SecretBox wanted) =>
            box is not null && SameText(box.BoxName, wanted.BoxName);

        private static int CountIdentical(List<SecretBox> boxes, SecretBox? wanted) =>
            wanted is null ? 0 : boxes.Count(box => AreIdentical(box, wanted));

        private static int CountTrashedTwins(List<SecretBox> boxes, SecretBox? wanted) =>
            wanted is null ? 0 : boxes.Count(box => VaultTrash.IsInTrash(box) && HaveSameText(box, wanted));

        private static bool OnlyFavoriteDiffers(SecretBox first, SecretBox second) =>
            first.Favorito != second.Favorito && first.ExcluidoEm == second.ExcluidoEm && HaveSameText(first, second);

        private static bool AreIdentical(SecretBox first, SecretBox second) =>
            first.Favorito == second.Favorito && first.ExcluidoEm == second.ExcluidoEm && HaveSameText(first, second);

        private static bool HaveSameText(SecretBox first, SecretBox second) =>
            SameText(first.BoxName, second.BoxName)
            && SameText(first.Url, second.Url)
            && SameText(first.User, second.User)
            && SameText(first.Pass, second.Pass)
            && SameText(first.Obs, second.Obs);

        // Um JSON antigo pode trazer null onde o editor grava vazio: não é uma alteração.
        private static bool SameText(string? first, string? second) =>
            string.Equals(first ?? string.Empty, second ?? string.Empty, StringComparison.Ordinal);

        private static SecretBox? CopyOrNull(SecretBox? box) => box is null ? null : Copy(box);

        private static SecretBox Copy(SecretBox box) => new()
        {
            Favorito = box.Favorito,
            BoxName = box.BoxName,
            Url = box.Url,
            User = box.User,
            Pass = box.Pass,
            Obs = box.Obs,
            ExcluidoEm = box.ExcluidoEm,
        };

        // O arquivo de fora como chegou e como vai ficando.
        private sealed class Outside(IReadOnlyList<SecretBox> boxes, List<Slot> slots)
        {
            public IReadOnlyList<SecretBox> Boxes { get; } = boxes;

            public List<Slot> Slots { get; } = slots;
        }

        private sealed class Slot(SecretBox box)
        {
            public SecretBox Box { get; set; } = box;

            // Já atendeu uma alteração.
            public bool Used { get; set; }

            public bool Removed { get; set; }
        }
    }
}
