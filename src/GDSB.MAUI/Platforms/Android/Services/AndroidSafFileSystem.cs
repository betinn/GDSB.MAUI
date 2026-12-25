using GDSB.Domain.Interfaces;
using GDSB.Infrastructure;

namespace GDSB.MAUI.Platforms.Android.Services
{
    // ProfileFileService (Infrastructure) só enxerga uma "location" opaca. Aqui ela é normalmente
    // um content:// URI do Storage Access Framework, escolhido/criado pelo FilePickerService deste
    // projeto (ver lá o porquê).
    public class AndroidSafFileSystem : IVaultFileSystem
    {
        private const string ContentScheme = "content://";

        private static readonly LocalFileSystem LocalFiles = new();

        // False faz o ProfileFileService gravar sem backup, então só sai daqui com prova de que não há
        // o que preservar. "Não deu para saber" é IOException, nunca false.
        public bool Exists(string location)
        {
            if (!IsContentUri(location))
                return LocalFiles.Exists(location);

            Exception cause;
            try
            {
                using var stream = OpenContentInputStream(location);
                if (stream is not null)
                    return true;

                cause = new FileNotFoundException($"Não foi possível abrir o cofre em {location}.");
            }
            catch (Exception ex)
            {
                cause = ex;
            }

            // Alguns provedores não deixam ler o documento recém-criado pelo ACTION_CREATE_DOCUMENT
            // antes da primeira gravação: tamanho zero informado por eles é arquivo novo.
            if (IsReportedEmpty(location))
                return false;

            throw new IOException($"Não foi possível verificar o cofre em {location}.", cause);
        }

        // As exceções do lado Java (Java.IO.*, Java.Lang.SecurityException e afins) não derivam de
        // System.IO.IOException. Leitura e gravação convertem toda falha em IOException, com a causa
        // em InnerException, para o ViewModel distinguir "não deu para ler o arquivo" (nuvem fora do
        // ar, permissão revogada) de "senha errada".
        public byte[] ReadAllBytes(string location)
        {
            try
            {
                if (!IsContentUri(location))
                    return File.ReadAllBytes(location);

                using var stream = OpenContentInputStream(location)
                    ?? throw new FileNotFoundException($"Não foi possível abrir o cofre em {location}.");
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return memory.ToArray();
            }
            catch (Exception ex) when (ex is not IOException)
            {
                throw new IOException($"Não foi possível ler o cofre em {location}.", ex);
            }
        }

        public byte[] ReadPrefix(string location, int maxBytes)
        {
            try
            {
                using var stream = IsContentUri(location)
                    ? OpenContentInputStream(location)
                        ?? throw new FileNotFoundException($"Não foi possível abrir o cofre em {location}.")
                    : File.OpenRead(location);

                return LocalFileSystem.ReadUpTo(stream, maxBytes);
            }
            catch (Exception ex) when (ex is not IOException)
            {
                throw new IOException($"Não foi possível ler o cofre em {location}.", ex);
            }
        }

        public void WriteAllBytes(string location, byte[] data)
        {
            try
            {
                if (!IsContentUri(location))
                {
                    File.WriteAllBytes(location, data);
                    return;
                }

                var resolver = global::Android.App.Application.Context.ContentResolver
                    ?? throw new InvalidOperationException("ContentResolver indisponível.");
                var uri = global::Android.Net.Uri.Parse(location)
                    ?? throw new FileNotFoundException($"Não foi possível interpretar a localização do cofre: {location}.");

                // "wt" = write + truncate: sem isso, alguns provedores concatenam em vez de substituir.
                using var stream = resolver.OpenOutputStream(uri, "wt")
                    ?? throw new FileNotFoundException($"Não foi possível gravar o cofre em {location}.");
                stream.Write(data, 0, data.Length);
            }
            catch (Exception ex) when (ex is not IOException)
            {
                // O try cobre também o fechamento do stream, que é onde alguns provedores de nuvem
                // só então acusam a falha.
                throw new IOException($"Não foi possível gravar o cofre em {location}.", ex);
            }
        }

        private static bool IsContentUri(string location) =>
            location.StartsWith(ContentScheme, StringComparison.Ordinal);

        // Verdadeiro só se a consulta respondeu e o tamanho informado é zero. Tamanho ausente ou nulo
        // é desconhecido (GetLong de uma coluna nula devolveria zero).
        private static bool IsReportedEmpty(string location)
        {
            try
            {
                var sizeColumn = global::Android.Provider.IOpenableColumns.Size;
                var resolver = global::Android.App.Application.Context.ContentResolver;
                var uri = global::Android.Net.Uri.Parse(location);
                if (sizeColumn is null || uri is null)
                    return false;

                using var cursor = resolver?.Query(uri, new[] { sizeColumn }, null, null, null);
                if (cursor is null || !cursor.MoveToFirst())
                    return false;

                var columnIndex = cursor.GetColumnIndex(sizeColumn);
                return columnIndex >= 0 && !cursor.IsNull(columnIndex) && cursor.GetLong(columnIndex) == 0;
            }
            catch
            {
                // Consulta que falha não prova nada: o Exists lança com a causa da abertura.
                return false;
            }
        }

        // Uri.Parse devolve null se a location não for um URI válido: sem stream, quem chamou cai no
        // próprio tratamento de "não foi possível abrir".
        private static Stream? OpenContentInputStream(string location)
        {
            var resolver = global::Android.App.Application.Context.ContentResolver;
            var uri = global::Android.Net.Uri.Parse(location);
            if (uri is null)
                return null;

            return resolver?.OpenInputStream(uri);
        }
    }
}
