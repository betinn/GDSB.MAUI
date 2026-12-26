using System.Security.Cryptography;
using System.Text.Json;
using GDSB.Domain.Entities;

namespace GDSB.Infrastructure.Backup
{
    // O bastante de um cofre lido ou gravado para reconhecer outra versão dele. Dos itens fica só um
    // resumo com chave sorteada a cada execução: nada aqui revela uma senha, nem a segura na memória.
    internal sealed class SeenVault
    {
        private static readonly byte[] SessionKey = RandomNumberGenerator.GetBytes(32);

        private readonly HashSet<string> _items;

        // Os itens de agora e os que o cofre já teve desde que o app abriu.
        private readonly HashSet<string> _pastItems;
        private readonly byte[]? _contentHash;

        // Os objetos já lidos deste cofre: um deles é o que está aberto na tela.
        private readonly List<WeakReference<Profile>> _instances;

        // content é o arquivo em que profile está gravado; nulo quando não se sabe. earlier é o que se viu
        // antes no mesmo lugar.
        public SeenVault(Profile profile, byte[]? content = null, SeenVault? earlier = null)
        {
            Name = profile.Nome ?? string.Empty;
            _items = ItemsOf(profile);
            _contentHash = content is null ? null : SHA256.HashData(content);
            var sameBefore = earlier is not null && earlier.IsSameVault(profile) ? earlier : null;
            _pastItems = [.. _items, .. sameBefore?._pastItems ?? []];
            _instances = sameBefore?._instances.FindAll(instance => instance.TryGetTarget(out _)) ?? [];
            _instances.Add(new WeakReference<Profile>(profile));
        }

        public string Name { get; }

        public bool Holds(byte[] content) =>
            _contentHash is not null && _contentHash.AsSpan().SequenceEqual(SHA256.HashData(content));

        // O mesmo objeto, alterado na tela, é o mesmo cofre ainda que nenhum item continue igual. O nome só
        // decide entre cofres sem nenhum item: o sugerido é igual para todos.
        public bool IsSameVault(Profile profile)
        {
            if (_instances.Exists(instance => instance.TryGetTarget(out var seen) && ReferenceEquals(seen, profile)))
                return true;

            var items = ItemsOf(profile);
            return _items.Overlaps(items)
                || (_items.Count == 0 && items.Count == 0 && Name == (profile.Nome ?? string.Empty));
        }

        // backup pode ser uma versão antiga: basta um item que este cofre tenha tido.
        public bool HasHadAnItemOf(Profile backup) => _pastItems.Overlaps(ItemsOf(backup));

        private static HashSet<string> ItemsOf(Profile profile) => (profile.Boxes ?? []).Select(Summarize).ToHashSet();

        private static string Summarize(SecretBox item)
        {
            string[] parts = [item.BoxName ?? string.Empty, item.User ?? string.Empty, item.Pass ?? string.Empty];
            return Convert.ToHexString(HMACSHA256.HashData(SessionKey, JsonSerializer.SerializeToUtf8Bytes(parts)));
        }
    }
}
