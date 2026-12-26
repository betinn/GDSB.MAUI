using GDSB.Domain.Entities;

namespace GDSB.Domain.Merge
{
    // Um item como estava no último conteúdo lido ou gravado. Reference é o objeto que o app segue
    // editando (é por ele, em memória, que se reconhece o item); Snapshot é a cópia do que ele era.
    public sealed record BaseEntry(SecretBox Reference, SecretBox Snapshot)
    {
        public override string ToString() => nameof(BaseEntry);
    }

    // Uma alteração feita neste aparelho: Before nulo é item novo, After nulo é item excluído.
    // Mandar para a Lixeira é uma edição (After com ExcluidoEm); After nulo é a exclusão definitiva.
    public sealed record VaultChange(SecretBox? Before, SecretBox? After)
    {
        // Quantos itens que este aparelho não alterou são idênticos a Before (ou a After). A mescla
        // não usa esses "gêmeos" do arquivo de fora para aplicar a alteração.
        public int UntouchedLikeBefore { get; init; }

        public int UntouchedLikeAfter { get; init; }

        // Quantos outros itens deste aparelho, alterados ou não, têm ou tinham o nome de Before.
        public int OthersNamedLikeBefore { get; init; }

        // Itens não alterados que estão na Lixeira e têm o mesmo texto de After.
        public int UntouchedTrashedTwins { get; init; }

        public override string ToString() => nameof(VaultChange);
    }

    public enum MergeNoteKind
    {
        // Editado aqui e diferente no arquivo: ficaram o de lá e o daqui, com o sufixo.
        EditedOnBothSides,

        // Editado aqui e não achado no arquivo (excluído ou renomeado lá): o daqui entrou com o sufixo.
        EditedItemNotFound,

        // Excluído aqui, mas mudou no arquivo: foi mantido.
        RemovalSkippedChangedOutside,

        // Excluído aqui e não achado no arquivo: nada foi excluído.
        RemovalSkippedNotFound,

        // Só o favorito mudou aqui e não se achou o mesmo item no arquivo.
        FavoriteNotApplied,

        // Editado aqui, mas há mais de um item com esse nome: o de lá pode ser outro. Ficaram o de lá e
        // o daqui, com o sufixo.
        EditedUnsureWhich,

        // Excluído aqui, mas há mais de um item com esse nome: o que está no arquivo foi mantido.
        RemovalUnsureWhich,

        // Editado aqui, e o de mesmo nome no arquivo está na Lixeira: ficaram o de lá, na Lixeira, e o
        // daqui, com o sufixo.
        EditedButTrashed,
    }

    // BoxName é o nome que o item tem neste aparelho (sem o sufixo). Nunca leva outro campo.
    public sealed record MergeNote(MergeNoteKind Kind, string BoxName);

    public sealed record MergeResult(IReadOnlyList<SecretBox> Boxes, IReadOnlyList<MergeNote> Notes)
    {
        public override string ToString() => nameof(MergeResult);
    }
}
