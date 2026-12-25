using System.Globalization;
using System.Text;

namespace GDSB.MAUI.Services
{
    /// <summary>Tipo de um trecho da senha, para a tela dar uma cor a cada um.</summary>
    public enum PasswordCharKind
    {
        Letter,
        Digit,
        Symbol,
    }

    /// <summary>Caracteres consecutivos do mesmo tipo dentro de um bloco.</summary>
    public record PasswordRun(string Text, PasswordCharKind Kind);

    // Quebra a senha em blocos curtos para quem vai ditar ou digitar em outro aparelho.
    public static class PasswordBlocks
    {
        private const int BlockSize = 4;
        private const string VisibleSpace = "\u2423"; // o símbolo de espaço visível

        public static IReadOnlyList<IReadOnlyList<PasswordRun>> Split(string password)
        {
            var blocks = new List<IReadOnlyList<PasswordRun>>();
            if (string.IsNullOrEmpty(password))
                return blocks;

            var runs = new List<PasswordRun>();
            var elementsInBlock = 0;

            // Elemento de texto, e não char: um emoji ou uma letra com acento combinado ocupa mais de
            // um char e não pode ser partido entre dois blocos.
            var elements = StringInfo.GetTextElementEnumerator(password);
            while (elements.MoveNext())
            {
                var element = elements.GetTextElement();
                Append(runs, HasWhiteSpace(element) ? VisibleSpace : element, KindOf(element));

                if (++elementsInBlock == BlockSize)
                {
                    blocks.Add(runs);
                    runs = new List<PasswordRun>();
                    elementsInBlock = 0;
                }
            }

            if (runs.Count > 0)
                blocks.Add(runs);

            return blocks;
        }

        /// <summary>
        /// Qualquer branco, e não só o espaço comum: uma senha colada de uma página pode trazer
        /// tabulação ou espaço não separável, e um vazio sem marca faria a pessoa digitar errado.
        /// </summary>
        public static bool HasWhiteSpace(string? text) => text?.Any(char.IsWhiteSpace) == true;

        private static void Append(List<PasswordRun> runs, string text, PasswordCharKind kind)
        {
            if (runs.Count > 0 && runs[^1].Kind == kind)
                runs[^1] = runs[^1] with { Text = runs[^1].Text + text };
            else
                runs.Add(new PasswordRun(text, kind));
        }

        private static PasswordCharKind KindOf(string element)
        {
            if (!Rune.TryGetRuneAt(element, 0, out var rune))
                return PasswordCharKind.Symbol;

            if (Rune.IsLetter(rune))
                return PasswordCharKind.Letter;

            return Rune.IsDigit(rune) ? PasswordCharKind.Digit : PasswordCharKind.Symbol;
        }
    }
}
