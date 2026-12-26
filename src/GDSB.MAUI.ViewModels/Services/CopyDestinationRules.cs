namespace GDSB.MAUI.Services
{
    // O que dá para afirmar de um caminho do Windows, sem consultar o sistema. Só texto: Path do .NET
    // muda de separador fora do Windows, e estes testes rodam também no Linux do CI.
    public static class CopyDestinationRules
    {
        // O Google Drive para computador monta um disco que se apresenta como fixo, com este rótulo.
        private const string GoogleDriveName = "Google Drive";

        // Pastas que esses programas criam e espelham. O nome basta para não afirmar que a cópia
        // só existe aqui, mas não diz que ela já subiu.
        private static readonly Dictionary<string, string> SyncedFolders = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Dropbox"] = "Dropbox",
            [GoogleDriveName] = GoogleDriveName,
            ["Meu Drive"] = GoogleDriveName,
            ["My Drive"] = GoogleDriveName,
        };

        /// <summary>
        /// <paramref name="fullPath"/> é absoluto e sem o prefixo "\\?\".
        /// <paramref name="isExternalDisk"/>: HD externo, que o Windows também chama de fixo.
        /// </summary>
        public static CopyDestination ForWindowsPath(
            string fullPath,
            DriveType driveType,
            bool isExternalDisk,
            string? volumeLabel,
            IReadOnlyList<string?> oneDriveFolders,
            string machineName)
        {
            ArgumentNullException.ThrowIfNull(fullPath);
            ArgumentNullException.ThrowIfNull(oneDriveFolders);

            var segments = fullPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var fileName = segments.LastOrDefault(string.Empty);

            if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            {
                var server = segments.FirstOrDefault(string.Empty);
                return IsThisMachine(server, machineName)
                    ? new(string.Empty, false, fileName)
                    : new(server, true, fileName);
            }

            var root = HasDriveLetter(fullPath) ? fullPath[..3] : string.Empty;
            if (isExternalDisk || driveType is DriveType.Removable or DriveType.Network or DriveType.CDRom)
                return new(root, true, fileName);

            if (SyncServiceOf(fullPath, segments.SkipLast(1), volumeLabel, oneDriveFolders) is { } service)
                return new(service, null, fileName);

            return driveType is DriveType.Fixed or DriveType.Ram
                ? new(string.Empty, false, fileName)
                : new(string.Empty, null, fileName);
        }

        private static string? SyncServiceOf(
            string fullPath, IEnumerable<string> folders, string? volumeLabel, IReadOnlyList<string?> oneDriveFolders)
        {
            if (oneDriveFolders.Any(folder => IsUnder(fullPath, folder)))
                return "OneDrive";

            if (string.Equals(volumeLabel, GoogleDriveName, StringComparison.OrdinalIgnoreCase))
                return GoogleDriveName;

            return folders.Select(folder => SyncedFolders.GetValueOrDefault(folder)).FirstOrDefault(service => service is not null);
        }

        /// <summary>Só caminho com letra de unidade tem disco para consultar; o de rede não.</summary>
        public static bool HasDriveLetter(string path)
        {
            ArgumentNullException.ThrowIfNull(path);
            return path.Length >= 3 && path[1] == ':' && path[2] == '\\';
        }

        // Endereços que apontam para o próprio computador, inclusive as pastas do WSL.
        private static bool IsThisMachine(string server, string machineName) =>
            new[] { "localhost", "127.0.0.1", "wsl$", "wsl.localhost", machineName }
                .Contains(server, StringComparer.OrdinalIgnoreCase);

        // Por segmento: "C:\OneDrive2" não está dentro de "C:\OneDrive".
        private static bool IsUnder(string path, string? folder) =>
            !string.IsNullOrWhiteSpace(folder)
            && path.StartsWith(folder.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase);
    }
}
