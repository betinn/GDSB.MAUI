using System.Text;
using System.Text.RegularExpressions;

namespace GDSB.MAUI.Services
{
    public enum PasswordStrengthLevel
    {
        None,
        Weak,
        Fair,
        Strong
    }

    public sealed record PasswordStrengthResult(PasswordStrengthLevel Level, string TextKey);

    // Estimativa local e deliberadamente simples: cada trecho previsível (palavra comum, sequência,
    // repetição) vale pouco, não importa quantos caracteres ocupe, e o resto vale caractere a
    // caractere. A senha só passa de "fraca" se o que sobra sustentar sozinho.
    public static partial class PasswordStrength
    {
        private const int ShortLength = 10;
        private const int LongEnoughForVarietyAdvice = 14;
        private const double FairBits = 45;
        private const double StrongBits = 70;

        // Repetição de bloco maior que isto já é longa o bastante para não mudar o resultado, e o
        // limite mantém a análise linear mesmo com texto enorme colado no campo.
        private const int MaxRepeatedBlock = 32;

        private const int MinSequenceLength = 3;
        private const int MaxSuffixDigits = 4;

        // "31/12/1999" e mais um, para ver se o número continua.
        private const int MaxDateLength = 11;

        // Ordenada da maior para a menor para que "iloveyou" vença "love".
        private static readonly int[][] CommonWords = new[]
        {
            "senha", "password", "brasil", "brazil", "maria", "jose", "joao", "pedro", "lucas",
            "gabriel", "flamengo", "corinthians", "palmeiras", "santos", "vasco", "gremio",
            "cruzeiro", "futebol", "football", "amor", "teamo", "love", "iloveyou", "deus", "jesus",
            "familia", "felicidade", "princesa", "princess", "dragon", "monkey", "master", "admin",
            "administrador", "welcome", "bemvindo", "login", "usuario", "user", "teste", "test",
            "secret", "segredo", "mudar", "trocar", "letmein", "sunshine", "superman", "batman",
            "michael", "shadow"
        }
            .OrderByDescending(word => word.Length)
            .Select(word => word.Select(c => Normalize(new Rune(c))).ToArray())
            .ToArray();

        private static readonly string[] Sequences =
        {
            "abcdefghijklmnopqrstuvwxyz", "0123456789", "1234567890", "qwertyuiop", "asdfghjkl", "zxcvbnm",
            // Subindo e descendo entre as fileiras do teclado.
            "1q2w3e4r5t6y7u8i9o0p", "1qaz2wsx3edc4rfv5tgb6yhn7ujm", "qazwsxedcrfvtgbyhnujm", "qawsedrftgyhujikolp"
        };

        public static PasswordStrengthResult Evaluate(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return new PasswordStrengthResult(PasswordStrengthLevel.None, string.Empty);

            var runes = value.EnumerateRunes().ToArray();
            var (effectiveLength, predictable) = Analyze(runes);
            var bits = effectiveLength * Math.Log2(AlphabetSize(runes));

            if (bits < FairBits)
                return new PasswordStrengthResult(PasswordStrengthLevel.Weak, WeakKey(runes.Length, predictable));

            if (bits < StrongBits)
            {
                var advice = runes.Length < LongEnoughForVarietyAdvice
                    ? "Strength_FairLonger"
                    : "Strength_FairVaried";
                return new PasswordStrengthResult(PasswordStrengthLevel.Fair, advice);
            }

            var strongKey = VarietyCount(runes) >= 3 ? "Strength_StrongLongVaried" : "Strength_StrongLong";
            return new PasswordStrengthResult(PasswordStrengthLevel.Strong, strongKey);
        }

        private static string WeakKey(int length, bool predictable)
        {
            if (length < ShortLength)
                return predictable ? "Strength_WeakShortPredictable" : "Strength_WeakShort";

            return predictable ? "Strength_WeakPredictable" : "Strength_WeakSimple";
        }

        private static (int EffectiveLength, bool Predictable) Analyze(Rune[] runes)
        {
            var lowered = Array.ConvertAll(runes, rune => Rune.ToLowerInvariant(rune).Value);
            var normalized = Array.ConvertAll(runes, Normalize);

            var effective = 0;
            var predictable = false;
            var afterWord = false;
            var index = 0;

            while (index < runes.Length)
            {
                var (consumed, cost) = MatchPattern(runes, lowered, normalized, index, ref afterWord);

                if (consumed == 0)
                {
                    // Símbolos entre a palavra e os dígitos ("Senha@2024") não desfazem o padrão.
                    if (Rune.IsLetterOrDigit(runes[index]))
                        afterWord = false;

                    effective++;
                    index++;
                    continue;
                }

                predictable = true;
                effective += cost;
                index += consumed;
            }

            return (effective, predictable);
        }

        private static (int Consumed, int Cost) MatchPattern(
            Rune[] runes, int[] lowered, int[] normalized, int index, ref bool afterWord)
        {
            var repeated = RepeatedLength(lowered, index);
            if (repeated > 0)
                return (repeated, 1);

            var word = CommonWordLength(runes, normalized, index);
            if (word > 0)
            {
                afterWord = true;
                return (word, 2);
            }

            if (afterWord && DateLength(runes, index) == 0)
            {
                var digits = SuffixDigitsLength(runes, index);
                if (digits > 0)
                {
                    afterWord = false;
                    return (digits, Math.Min(digits, 2));
                }
            }

            var date = DateLength(runes, index);
            if (date > 0)
                return (date, 3);

            var sequence = SequenceLength(lowered, index);
            return sequence > 0 ? (sequence, 1) : (0, 0);
        }

        // Quantos caracteres a partir de "index" só repetem o bloco que vem logo antes. Um único
        // caractere repetido precisa aparecer três vezes para contar (letra dobrada é normal).
        private static int RepeatedLength(int[] values, int index)
        {
            var best = 0;

            for (var block = 1; block <= Math.Min(index, MaxRepeatedBlock); block++)
            {
                var length = 0;
                while (index + length + block <= values.Length
                       && values.AsSpan(index + length, block).SequenceEqual(values.AsSpan(index - block, block)))
                {
                    length += block;
                }

                best = Math.Max(best, length);
            }

            return best >= 2 ? best : 0;
        }

        private static int CommonWordLength(Rune[] runes, int[] normalized, int index)
        {
            foreach (var word in CommonWords)
            {
                if (index + word.Length <= normalized.Length
                    && normalized.AsSpan(index, word.Length).SequenceEqual(word)
                    && runes.Skip(index).Take(word.Length).Any(Rune.IsLetter))
                {
                    return word.Length;
                }
            }

            return 0;
        }

        private static int SuffixDigitsLength(Rune[] runes, int index)
        {
            var length = 0;
            while (length <= MaxSuffixDigits && index + length < runes.Length && Rune.IsDigit(runes[index + length]))
                length++;

            return length <= MaxSuffixDigits ? length : 0;
        }

        // Data de nascimento e parecidas: dia, mês e ano, em qualquer ordem usual, com ou sem separador.
        private static int DateLength(Rune[] runes, int index)
        {
            if (index > 0 && Rune.IsDigit(runes[index - 1]))
                return 0;

            var tail = string.Concat(runes.Skip(index).Take(MaxDateLength).Select(rune => rune.ToString()));
            var match = DatePattern().Match(tail);
            return match.Success ? match.Length : 0;
        }

        [GeneratedRegex(
            @"^(?:(?:0?[1-9]|[12]\d|3[01])([-/. ])(?:0?[1-9]|1[0-2])\1(?:(?:19|20)\d\d|\d\d)"
            + @"|(?:0?[1-9]|1[0-2])([-/. ])(?:0?[1-9]|[12]\d|3[01])\2(?:19|20)\d\d"
            + @"|(?:19|20)\d\d([-/. ]?)(?:0[1-9]|1[0-2])\3(?:0[1-9]|[12]\d|3[01])"
            + @"|(?:0[1-9]|[12]\d|3[01])(?:0[1-9]|1[0-2])(?:19|20)\d\d"
            + @"|(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01])(?:19|20)\d\d)(?!\d)",
            RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
        private static partial Regex DatePattern();

        private static int SequenceLength(int[] values, int index)
        {
            var best = 0;

            foreach (var sequence in Sequences)
            {
                best = Math.Max(best, RunLength(values, index, sequence, 1));
                best = Math.Max(best, RunLength(values, index, sequence, -1));
            }

            return best >= MinSequenceLength ? best : 0;
        }

        private static int RunLength(int[] values, int index, string sequence, int step)
        {
            var position = PositionIn(sequence, values[index]);
            if (position < 0)
                return 0;

            var length = 1;
            while (index + length < values.Length)
            {
                var next = position + (length * step);
                if (next < 0 || next >= sequence.Length || values[index + length] != sequence[next])
                    break;

                length++;
            }

            return length;
        }

        private static int PositionIn(string sequence, int value) =>
            value <= char.MaxValue ? sequence.IndexOf((char)value) : -1;

        // Desfaz as trocas mais comuns, para que "S3nh@" seja reconhecida como "senha".
        private static int Normalize(Rune rune) => Rune.ToLowerInvariant(rune).Value switch
        {
            '@' or '4' => 'a',
            '0' => 'o',
            '3' => 'e',
            '1' => 'i',
            '$' or '5' => 's',
            var other => other
        };

        private static int AlphabetSize(Rune[] runes)
        {
            var size = 0;

            if (runes.Any(Rune.IsLower))
                size += 26;
            if (runes.Any(Rune.IsUpper))
                size += 26;
            if (runes.Any(Rune.IsDigit))
                size += 10;
            if (runes.Any(rune => rune.Value == ' '))
                size += 1;
            if (runes.Any(IsAsciiSymbol))
                size += 32;
            if (runes.Any(rune => !rune.IsAscii && !Rune.IsLower(rune) && !Rune.IsUpper(rune) && !Rune.IsDigit(rune)))
                size += 100;

            return Math.Max(size, 2);
        }

        private static int VarietyCount(Rune[] runes)
        {
            var count = 0;

            if (runes.Any(Rune.IsLower))
                count++;
            if (runes.Any(Rune.IsUpper))
                count++;
            if (runes.Any(Rune.IsDigit))
                count++;
            // Espaço não conta como variedade: uma frase é longa, não variada.
            if (runes.Any(rune => !Rune.IsLetterOrDigit(rune) && !Rune.IsWhiteSpace(rune)))
                count++;

            return count;
        }

        private static bool IsAsciiSymbol(Rune rune) =>
            rune.IsAscii && rune.Value != ' ' && !Rune.IsLetterOrDigit(rune);
    }
}
