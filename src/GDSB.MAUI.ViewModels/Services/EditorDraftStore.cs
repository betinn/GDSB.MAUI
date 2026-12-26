using GDSB.Domain.Entities;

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

    // Só em memória: nunca vai para preferências, arquivo ou log. Um rascunho por cofre.
    public sealed class EditorDraftStore
    {
        private readonly Dictionary<string, EditorDraft> _drafts = new(StringComparer.Ordinal);

        public void Save(string location, EditorDraft draft) => _drafts[location] = draft;

        public EditorDraft? Take(string location) => _drafts.Remove(location, out var draft) ? draft : null;

        public bool Has(string location) => _drafts.ContainsKey(location);

        public bool HasAny => _drafts.Count > 0;

        public void Clear() => _drafts.Clear();
    }
}
