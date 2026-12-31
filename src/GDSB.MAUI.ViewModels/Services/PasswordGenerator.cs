using System.Security.Cryptography;

namespace GDSB.MAUI.Services
{
    public sealed record PasswordGeneratorOptions(
        int Length,
        bool Letters,
        bool Digits,
        bool Symbols,
        bool AvoidLookalikes,
        bool LowercaseOnly)
    {
        public static PasswordGeneratorOptions Default { get; } = new(18, true, true, true, true, false);
    }

    public static class PasswordGenerator
    {
        public const int MinLength = 4;
        public const int MaxLength = 64;

        private const string Lower = "abcdefghijklmnopqrstuvwxyz";
        private const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        private const string Numbers = "0123456789";
        private const string Punctuation = "!@#$%&*?-_+=.";
        private const string Lookalikes = "0Oo1lI|";

        public static string Generate(PasswordGeneratorOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);

            if (options.Length is < MinLength or > MaxLength)
                throw new ArgumentOutOfRangeException(nameof(options), options.Length, "Tamanho fora do intervalo aceito.");

            var classes = SelectClasses(options);
            if (classes.Count == 0)
                throw new ArgumentException("Nenhuma classe de caractere escolhida.", nameof(options));

            var alphabet = string.Concat(classes);

            // Descarta a senha inteira, em vez de forçar um caractere de cada classe numa posição:
            // é o que mantém o sorteio uniforme entre todas as senhas válidas.
            string candidate;
            do
            {
                candidate = RandomNumberGenerator.GetString(alphabet, options.Length);
            }
            while (!classes.TrueForAll(characters => candidate.AsSpan().IndexOfAny(characters) >= 0));

            return candidate;
        }

        private static List<string> SelectClasses(PasswordGeneratorOptions options)
        {
            var classes = new List<string>();

            if (options.Letters)
            {
                classes.Add(Lower);
                if (!options.LowercaseOnly)
                    classes.Add(Upper);
            }

            if (options.Digits)
                classes.Add(Numbers);

            if (options.Symbols)
                classes.Add(Punctuation);

            if (options.AvoidLookalikes)
                return classes.ConvertAll(characters => string.Concat(characters.Where(c => !Lookalikes.Contains(c))));

            return classes;
        }
    }
}
