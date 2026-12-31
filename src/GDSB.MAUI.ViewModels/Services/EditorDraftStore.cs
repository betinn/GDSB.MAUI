using GDSB.Domain.Entities;
using GDSB.Domain.Merge;

namespace GDSB.MAUI.Services
{
    /// <summary>
    /// O que estava sendo digitado no editor. Original é o item como estava gravado quando a edição
    /// começou; null é um item novo. Classe, e não record, para nunca imprimir os campos.
    /// </summary>
    public sealed class EditorDraft
    {
        public SecretBox? Original { get; init; }

        public string Name { get; init; } = string.Empty;

        public string Url { get; init; } = string.Empty;

        public string User { get; init; } = string.Empty;

        public string Password { get; init; } = string.Empty;

        public string Obs { get; init; } = string.Empty;

        public bool Favorito { get; init; }
    }

    // Só em memória: nunca vai para preferências, arquivo ou log. Um rascunho, uma pendência de
    // conflito e as notas ainda não mostradas por cofre.
    public sealed class EditorDraftStore
    {
        private readonly Dictionary<string, EditorDraft> _drafts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyList<VaultChange>> _pending = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyList<MergeNote>> _notes = new(StringComparer.Ordinal);

        public void Save(string location, EditorDraft draft) => _drafts[location] = draft;

        public EditorDraft? Take(string location) => _drafts.Remove(location, out var draft) ? draft : null;

        /// <summary>Alterações que não foram gravadas porque o arquivo mudou por fora.</summary>
        public void KeepPending(string location, IReadOnlyList<VaultChange> changes) => _pending[location] = changes;

        public IReadOnlyList<VaultChange>? Pending(string location) => _pending.GetValueOrDefault(location);

        public void ForgetPending(string location) => _pending.Remove(location);

        /// <summary>O que dizer de uma mescla já gravada; fica aqui até ser mostrado.</summary>
        public void KeepNotes(string location, IReadOnlyList<MergeNote> notes)
        {
            if (notes.Count > 0)
                _notes[location] = [.. _notes.GetValueOrDefault(location, []), .. notes];
        }

        public IReadOnlyList<MergeNote> TakeNotes(string location) =>
            _notes.Remove(location, out var notes) ? notes : [];

        // As notas não entram: o que elas dizem já está gravado.
        // Para quem está na tela inicial, rascunho e pendência são a mesma coisa: o que falta salvar.
        public bool Has(string location) => _drafts.ContainsKey(location) || _pending.ContainsKey(location);

        public bool HasAny => _drafts.Count + _pending.Count > 0;

        public void Clear()
        {
            _drafts.Clear();
            _pending.Clear();
            _notes.Clear();
        }
    }
}
