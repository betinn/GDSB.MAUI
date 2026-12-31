using System.Globalization;
using System.Text;
using GDSB.Domain.Entities;

namespace GDSB.MAUI.Services
{
    /// <summary>Onde o termo buscado foi encontrado num item.</summary>
    public enum VaultSearchHit
    {
        None,

        /// <summary>No nome, no usuário ou no site - o que o card já mostra.</summary>
        Visible,

        /// <summary>Só na observação, que a lista nunca exibe.</summary>
        NotesOnly,
    }

    // Busca do cofre, ignorando acento e maiúsculas. A senha nunca é consultada: achar um item por um
    // pedaço dela revelaria o conteúdo de quem está mascarado.
    public static class VaultSearch
    {
        public static VaultSearchHit Match(SecretBox box, string term)
        {
            ArgumentNullException.ThrowIfNull(box);

            var wanted = Normalize(term?.Trim());

            if (Contains(box.BoxName, wanted) || Contains(box.User, wanted) || Contains(box.Url, wanted))
                return VaultSearchHit.Visible;

            return Contains(box.Obs, wanted) ? VaultSearchHit.NotesOnly : VaultSearchHit.None;
        }

        private static bool Contains(string? field, string wanted) =>
            Normalize(field).Contains(wanted, StringComparison.Ordinal);

        // Campo nulo (JSON antigo) vale como vazio.
        private static string Normalize(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            string decomposed;
            try
            {
                decomposed = value.Normalize(NormalizationForm.FormD);
            }
            catch (ArgumentException)
            {
                // Texto com Unicode inválido (meio par substituto, por exemplo) não se decompõe -
                // compara como está em vez de derrubar a busca.
                decomposed = value;
            }

            var builder = new StringBuilder(decomposed.Length);
            foreach (var character in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                    builder.Append(character);
            }

            return builder.ToString().ToUpperInvariant();
        }
    }
}
