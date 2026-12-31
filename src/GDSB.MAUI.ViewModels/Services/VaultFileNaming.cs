using System.Globalization;
using System.Text;

namespace GDSB.MAUI.Services
{
    /// <summary>
    /// Nome sugerido ao seletor de salvar. O nome do cofre é texto livre e o arquivo pode ir para
    /// qualquer sistema, então a lista de proibidos é fixa e a data é invariante de cultura.
    /// </summary>
    public static class VaultFileNaming
    {
        private const string Extension = ".GDSBX";
        private const string FallbackName = "cofre";
        private const string ForbiddenCharacters = "/\\:*?\"<>|";

        // O nome de arquivo cabe em 255 bytes UTF-8, e ainda entram a data, a extensão e o " (1)"
        // que o provedor acrescenta a um nome repetido.
        private const int MaxStemBytes = 200;

        public static string For(string vaultName) => SafeStem(vaultName) + Extension;

        public static string ForCopy(string vaultName, DateTimeOffset localNow) =>
            $"{SafeStem(vaultName)} {localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}{Extension}";

        private static string SafeStem(string vaultName)
        {
            var name = (vaultName ?? string.Empty).Trim();
            if (name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                name = name[..^Extension.Length];

            var safe = new StringBuilder();
            var bytes = 0;
            foreach (var rune in name.EnumerateRunes())
            {
                bytes += rune.Utf8SequenceLength;
                if (bytes > MaxStemBytes)
                    break;

                if (Rune.IsControl(rune) || (rune.IsBmp && ForbiddenCharacters.Contains((char)rune.Value)))
                    safe.Append('_');
                else
                    safe.Append(rune.ToString());
            }

            // Ponto no começo esconde o arquivo; no fim, o Windows o descarta.
            var stem = safe.ToString().Trim(' ', '.');
            if (stem.Length == 0)
                return FallbackName;

            return IsReservedDeviceName(stem) ? "_" + stem : stem;
        }

        // CON, NUL, COM1... não podem nomear arquivo no Windows, com ou sem extensão.
        private static bool IsReservedDeviceName(string stem)
        {
            var first = stem.Split('.')[0].TrimEnd().ToUpperInvariant();
            return first is "CON" or "PRN" or "AUX" or "NUL"
                || (first.Length == 4
                    && (first.StartsWith("COM", StringComparison.Ordinal) || first.StartsWith("LPT", StringComparison.Ordinal))
                    && char.IsAsciiDigit(first[3]));
        }
    }
}
