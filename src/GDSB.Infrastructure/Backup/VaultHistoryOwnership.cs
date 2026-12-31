using System.Collections.Concurrent;
using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;

namespace GDSB.Infrastructure.Backup
{
    // Os backups são guardados por endereço, e um endereço pode trocar de cofre. Aqui se decide se os
    // que já estão lá são do cofre que vai ser gravado; sem prova, passam a ser de outro, e nenhuma
    // regra automática os apaga. Os que uma versão anterior guardou não provam nem são provados em
    // conjunto: cada um é conferido só quando for sair (ver ProofFor).
    internal sealed class VaultHistoryOwnership(IVaultBackupStore store, Func<byte[], string, Profile?> tryOpen)
    {
        // O dono dos backups próprios de cada endereço. Nulo: procurou-se, e não deu para saber.
        private readonly ConcurrentDictionary<string, SeenVault?> _owners = new();

        // O último cofre lido ou gravado em cada endereço, seja ou não o dono dos backups.
        private readonly ConcurrentDictionary<string, SeenVault> _lastSeen = new();

        // content acabou de ser aberto com password, e profile é o que havia nele. É aqui que a troca de
        // senha ganha a prova dela: na gravação, os backups já não abrem com a senha nova.
        public void Opened(string location, byte[] content, Profile profile, string password)
        {
            var opened = See(location, content, profile);
            var isOwner = store.IsKnownContent(location, content) || IsOwner(location, profile, password);
            _owners[location] = isOwner ? opened : null;
        }

        // Depois daqui, os backups próprios do endereço são de profile. O que está no arquivo agora não entra
        // na conta: a sincronização pode tê-lo trocado depois de profile sair dele. Lança se não der para
        // separar os backups de outro.
        public void Claim(string location, Profile profile, string password)
        {
            if (IsOwner(location, profile, password))
                return;

            store.ProtectHistory(location, onlyProven: true);
            _owners[location] = new SeenVault(profile);
        }

        // Responde se um backup sem prova é do mesmo cofre que profile: abre com password e tem um item em
        // comum com profile ou com outro backup já provado por esta mesma via, nunca só com um vizinho de
        // lista. Um backup sem nenhum item não tem o que perder.
        public Func<byte[], bool> ProofFor(string location, Profile profile, string password)
        {
            var proven = new List<SeenVault> { new(profile) };
            if (_lastSeen.TryGetValue(location, out var seen) && seen.IsSameVault(profile))
                proven.Add(seen);

            return content =>
            {
                if (tryOpen(content, password) is not { } found)
                    return false;

                if (found.Boxes is null or { Count: 0 })
                    return true;

                if (!proven.Exists(known => known.HasHadAnItemOf(found)))
                    return false;

                proven.Add(new SeenVault(found));
                return true;
            };
        }

        // Um destino escolhido agora: nem o que está lá, nem os backups, são de quem chega.
        public void TakeOver(string location, Profile profile)
        {
            store.ProtectHistory(location);
            _owners[location] = new SeenVault(profile);
        }

        // ownsHistory: Claim ou TakeOver deram certo para esta gravação.
        public void Written(string location, byte[] content, Profile profile, bool ownsHistory)
        {
            var written = See(location, content, profile);
            if (ownsHistory)
                _owners[location] = written;
        }

        // content é a última coisa que o app leu ou gravou ali, e é uma versão de profile.
        public bool IsLastSeenVersionOf(Profile profile, string location, byte[] content) =>
            _lastSeen.TryGetValue(location, out var seen) && seen.Holds(content) && seen.IsSameVault(profile);

        // Null quando content não abre com password.
        public SeenVault? Identify(string location, byte[] content, string password)
        {
            if (_lastSeen.TryGetValue(location, out var seen) && seen.Holds(content))
                return seen;

            return tryOpen(content, password) is { } profile ? new SeenVault(profile, content) : null;
        }

        private SeenVault See(string location, byte[] content, Profile profile) =>
            _lastSeen.AddOrUpdate(
                location,
                _ => new SeenVault(profile, content),
                (_, earlier) => new SeenVault(profile, content, earlier));

        // Abrir um backup custa a derivação da chave: no máximo uma vez por endereço.
        private bool IsOwner(string location, Profile profile, string password) =>
            _owners.GetOrAdd(location, address => ReadNewest(address, password))?.IsSameVault(profile) == true;

        private SeenVault? ReadNewest(string location, string password)
        {
            try
            {
                var newest = store.ProvenHistoryOf(location).FirstOrDefault();
                return newest is not null && tryOpen(store.Read(newest), password) is { } profile
                    ? new SeenVault(profile)
                    : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
