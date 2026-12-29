using GDSB.Domain.Interfaces;

namespace GDSB.Infrastructure
{
    // Implementação padrão: location é sempre um caminho de arquivo real (Windows, testes, e
    // qualquer plataforma sem necessidade de um esquema de armazenamento próprio).
    public class LocalFileSystem : IVaultFileSystem
    {
        private const int ChunkSizeBytes = 81920;

        // Não usa File.Exists, que responde false para qualquer erro (acesso negado, rede fora).
        public bool Exists(string location)
        {
            try
            {
                File.GetAttributes(location);
                return true;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }
            catch (Exception ex) when (ex is not IOException)
            {
                throw new IOException($"Não foi possível verificar se o cofre existe em {location}.", ex);
            }
        }

        public long? ReportedSize(string location)
        {
            try
            {
                return new FileInfo(location) is { Exists: true } file ? file.Length : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public DateTime? GetLastModifiedUtc(string location)
        {
            try
            {
                // Arquivo ausente responde 1601 e mtime zerado responde 1970: os dois são "não se sabe".
                var modified = File.GetLastWriteTimeUtc(location);
                return modified > DateTime.UnixEpoch ? modified : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public byte[] ReadAllBytes(string location) => File.ReadAllBytes(location);

        public byte[] ReadPrefix(string location, int maxBytes)
        {
            using var stream = File.OpenRead(location);
            return ReadUpTo(stream, maxBytes);
        }

        public void WriteAllBytes(string location, byte[] data) => File.WriteAllBytes(location, data);

        // Caminhos diferentes não provam nada: junção, unidade mapeada ou link levam ao mesmo arquivo.
        public bool? IsSameFile(string first, string second)
        {
            try
            {
                return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase)
                    ? true
                    : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // O buffer cresce com o que de fato chega: pedir um teto alto para um arquivo pequeno não
        // aloca o teto.
        public static byte[] ReadUpTo(Stream stream, int maxBytes)
        {
            ArgumentNullException.ThrowIfNull(stream);
            ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);

            using var content = new MemoryStream();
            var chunk = new byte[ChunkSizeBytes];
            while (content.Length < maxBytes)
            {
                var read = stream.Read(chunk, 0, (int)Math.Min(chunk.Length, maxBytes - content.Length));
                if (read == 0)
                    break;

                content.Write(chunk, 0, read);
            }

            return content.ToArray();
        }
    }
}
