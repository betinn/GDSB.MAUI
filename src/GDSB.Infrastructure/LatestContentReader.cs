using GDSB.Domain.Interfaces;
using System.Collections.Concurrent;

namespace GDSB.Infrastructure
{
    // O Drive no Android entrega a última versão que baixou e só busca a nova depois de alguém ler o
    // arquivo, sem avisar: ela aparece uns 2 segundos após a primeira leitura. Num lugar assim, só dá
    // para concluir que nada mudou relendo por um tempo. Nos outros, lê uma vez só.
    public class LatestContentReader(
        IVaultFileSystem fileSystem, TimeProvider? clock = null, Action<TimeSpan>? wait = null)
    {
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan RereadInterval = TimeSpan.FromMilliseconds(300);

        // Toques seguidos no favorito não podem custar a espera inteira cada um.
        private static readonly TimeSpan StaysCurrentFor = TimeSpan.FromSeconds(10);

        private readonly TimeProvider _clock = clock ?? TimeProvider.System;
        private readonly Action<TimeSpan> _wait = wait ?? Thread.Sleep;
        private readonly ConcurrentDictionary<string, Moment> _currentSince = new();

        public bool MayBeBehind(string location) =>
            fileSystem.MayServeStaleContent(location) && !IsCurrent(location);

        // Quem chama avisa quando o próprio app gravou ali.
        public void MarkCurrent(string location) =>
            _currentSince[location] = new Moment(_clock.GetTimestamp(), _clock.GetUtcNow());

        // needsNoWait: o conteúdo já responde a quem chamou, seja qual for a versão mais nova. Null
        // (comprovadamente sem arquivo) nunca espera. Uma releitura que falha lança.
        public LatestContent Read(string location, Func<byte[]?> read, Func<byte[], bool> needsNoWait)
        {
            var first = read();
            if (first is null || needsNoWait(first) || !MayBeBehind(location))
                return new LatestContent(first, null);

            var latest = WaitForAnother(location, first, read);
            MarkCurrent(location);
            return latest is null ? new LatestContent(first, null) : new LatestContent(latest, first);
        }

        // Uma leitura posterior que perdeu o que já se tinha visto não serve para decidir gravar: nem a
        // que veio sem nada, nem a que voltou à versão velha.
        public void EnsureNotBehind(string location, LatestContent? seen, byte[]? now)
        {
            if (seen?.Content is not { Length: > 0 } content)
                return;

            ThrowIfLost(location, content, now);
            if (seen.Outdated is null || !seen.Outdated.AsSpan().SequenceEqual(now))
                return;

            _currentSince.TryRemove(location, out _);
            throw new IOException($"O arquivo em {location} voltou a uma versão antiga; nada foi gravado.");
        }

        private byte[]? WaitForAnother(string location, byte[] first, Func<byte[]?> read)
        {
            var start = _clock.GetTimestamp();
            for (var left = MaxWait; left > TimeSpan.Zero; left = MaxWait - _clock.GetElapsedTime(start))
            {
                _wait(left < RereadInterval ? left : RereadInterval);

                var again = read();
                ThrowIfLost(location, first, again);
                if (!first.AsSpan().SequenceEqual(again))
                    return again;
            }

            return null;
        }

        // Vazio, ou ausente, depois de ter conteúdo é o provedor sem entregar o arquivo: não prova que não
        // há o que guardar.
        private static void ThrowIfLost(string location, byte[] before, byte[]? now)
        {
            if (before.Length > 0 && now is not { Length: > 0 })
                throw new IOException($"O arquivo em {location} deixou de vir com conteúdo; nada foi gravado.");
        }

        // Os dois relógios têm de concordar: o monotônico para enquanto o aparelho dorme, e o de parede
        // pode ser atrasado.
        private bool IsCurrent(string location)
        {
            if (!_currentSince.TryGetValue(location, out var since))
                return false;

            var onTheWall = _clock.GetUtcNow() - since.At;
            return _clock.GetElapsedTime(since.Timestamp) < StaysCurrentFor
                && onTheWall >= TimeSpan.Zero
                && onTheWall < StaysCurrentFor;
        }

        private readonly record struct Moment(long Timestamp, DateTimeOffset At);
    }

    // Outdated: a primeira leitura, quando outra versão apareceu durante a espera.
    public sealed record LatestContent(byte[]? Content, byte[]? Outdated);
}
