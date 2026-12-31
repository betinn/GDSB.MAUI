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

        // A renovação se repete enquanto a pessoa usa o cofre: relê menos, e não recomeça logo em seguida.
        private static readonly TimeSpan RefreshRereadInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan RefreshNotNeededFor = TimeSpan.FromSeconds(2);

        private readonly TimeProvider _clock = clock ?? TimeProvider.System;
        private readonly Action<TimeSpan> _wait = wait ?? Thread.Sleep;
        private readonly ConcurrentDictionary<string, Moment> _currentSince = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _refreshing = new();

        public bool MayBeBehind(string location) =>
            fileSystem.MayServeStaleContent(location) && !IsCurrent(location);

        // Quem chama avisa quando o próprio app gravou ali.
        public void MarkCurrent(string location) =>
            _currentSince[location] = Now();

        // Quem chama avisa quando viu ali o que não esperava: o provedor ainda pode voltar à versão velha,
        // e a próxima gravação tem de esperar por inteiro. Vence uma renovação em andamento.
        public void MarkBehind(string location) => _currentSince[location] = NotCurrent();

        // Faz em segundo plano a espera de Read. Só vale se todas as leituras trouxerem o que o app já
        // conhece; senão quem gravar espera por inteiro. Não lança.
        public void Refresh(string location, Func<byte[]?> read, Func<byte[], bool> isKnown)
        {
            // Lida uma vez só, antes de tudo: é contra ela que se descobre se alguém marcou no meio.
            var before = _currentSince.GetValueOrDefault(location);
            if (!fileSystem.MayServeStaleContent(location) || IsWithin(before, RefreshNotNeededFor))
                return;

            var refresh = new TaskCompletionSource();
            if (!_refreshing.TryAdd(location, refresh))
                return;

            try
            {
                Replace(location, before, StaysKnown(location, read, isKnown) ? Now() : NotCurrent());
            }
            finally
            {
                _refreshing.TryRemove(location, out _);
                refresh.SetResult();
            }
        }

        // Para quem vai esperar de qualquer jeito: a renovação em andamento já fez parte da espera. O teto
        // é porque uma leitura da nuvem pode travar. Quem chama confere MayBeBehind de novo.
        public void WaitForRefresh(string location)
        {
            if (_refreshing.TryGetValue(location, out var refresh) && MayBeBehind(location))
                refresh.Task.Wait(MaxWait);
        }

        // needsNoWait: o conteúdo já responde a quem chamou, seja qual for a versão mais nova. Null
        // (comprovadamente sem arquivo) nunca espera. Uma releitura que falha lança.
        public LatestContent Read(string location, Func<byte[]?> read, Func<byte[], bool> needsNoWait)
        {
            var first = read();
            if (first is null || needsNoWait(first) || !MayBeBehind(location))
                return new LatestContent(first, null);

            var latest = WaitForAnother(location, first, read, RereadInterval);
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

            MarkBehind(location);
            throw new IOException($"O arquivo em {location} voltou a uma versão antiga; nada foi gravado.");
        }

        private bool StaysKnown(string location, Func<byte[]?> read, Func<byte[], bool> isKnown)
        {
            try
            {
                return read() is { Length: > 0 } first
                    && isKnown(first)
                    && WaitForAnother(location, first, read, RefreshRereadInterval) is null;
            }
            catch (Exception)
            {
                // Uma leitura que falhou não prova nada sobre o que está lá.
                return false;
            }
        }

        // Uma gravação do próprio app durante a renovação vale mais do que ela, que conferia o conteúdo
        // anterior: se a marca já é outra, fica como está.
        private void Replace(string location, Moment? before, Moment after)
        {
            if (before is null)
                _currentSince.TryAdd(location, after);
            else
                _currentSince.TryUpdate(location, after, before);
        }

        private byte[]? WaitForAnother(string location, byte[] first, Func<byte[]?> read, TimeSpan interval)
        {
            var start = _clock.GetTimestamp();
            for (var left = MaxWait; left > TimeSpan.Zero; left = MaxWait - _clock.GetElapsedTime(start))
            {
                _wait(left < interval ? left : interval);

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
        private bool IsWithin(Moment? since, TimeSpan limit)
        {
            if (since is null)
                return false;

            var onTheWall = _clock.GetUtcNow() - since.At;
            return _clock.GetElapsedTime(since.Timestamp) < limit
                && onTheWall >= TimeSpan.Zero
                && onTheWall < limit;
        }

        private bool IsCurrent(string location) =>
            IsWithin(_currentSince.GetValueOrDefault(location), StaysCurrentFor);

        private Moment Now() => new(_clock.GetTimestamp(), _clock.GetUtcNow());

        // Em vez de tirar a marca: sem nada no lugar, uma renovação que começou antes não veria que ela
        // foi posta e invalidada no meio.
        private static Moment NotCurrent() => new(0, DateTimeOffset.MinValue);

        // Classe, e não record: duas marcas do mesmo instante têm de ser diferentes para Replace.
        private sealed class Moment(long timestamp, DateTimeOffset at)
        {
            public long Timestamp { get; } = timestamp;

            public DateTimeOffset At { get; } = at;
        }
    }

    // Outdated: a primeira leitura, quando outra versão apareceu durante a espera.
    public sealed record LatestContent(byte[]? Content, byte[]? Outdated);
}
