using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GDSB.MAUI.Services
{
    /// <summary>O que o app sabe sobre a última cópia de um cofre e o que mudou desde então.</summary>
    public sealed record ExternalCopyState(
        DateTimeOffset? CopiedAtUtc,
        string? DestinationLabel,
        string? FileName,
        bool? IsOffDevice,
        int ChangesSinceCopy,
        bool UsesOldPassword = false,
        bool IsLost = false,
        string? AddressHash = null)
    {
        public static ExternalCopyState Empty { get; } = new(null, null, null, null, 0);
    }

    /// <summary>
    /// Estado das cópias por cofre, nas preferências do aparelho: nunca guarda senha nem nome de
    /// item, e os endereços só entram como hash. Nada aqui lança, porque roda junto de gravações que
    /// já deram certo.
    /// </summary>
    public sealed class ExternalCopyTracker(IPreferencesService preferences)
    {
        private const string KeyPrefix = "gdsb.externalCopy.";

        // De que cofre é a cópia que está em cada endereço.
        private const string OwnerKeyPrefix = "gdsb.externalCopyAt.";

        private readonly Lock _gate = new();

        public ExternalCopyState Get(string location) => Read(HashOf(location));

        private ExternalCopyState Read(string vault)
        {
            try
            {
                var json = preferences.GetString(KeyPrefix + vault, null);
                if (string.IsNullOrEmpty(json)
                    || JsonSerializer.Deserialize<ExternalCopyState>(json) is not { } state)
                    return ExternalCopyState.Empty;

                return state.ChangesSinceCopy < 0 ? state with { ChangesSinceCopy = 0 } : state;
            }
            catch (Exception)
            {
                return ExternalCopyState.Empty;
            }
        }

        public void RecordChange(string location, int count = 1) =>
            Update(location, state => state with { ChangesSinceCopy = state.ChangesSinceCopy + count });

        /// <summary>A senha mestra é uma alteração, e a cópia que existir continua com a anterior.</summary>
        public void RecordMasterPasswordChange(string location) =>
            Update(location, state => state with
            {
                ChangesSinceCopy = state.ChangesSinceCopy + 1,
                UsesOldPassword = state.CopiedAtUtc is not null,
            });

        // Uma cópia que ficou no próprio aparelho não protege contra perdê-lo: a contagem segue, e ela
        // não toma o lugar da que pode estar fora dele, nem o de uma que se perdeu.
        public void RecordCopy(
            string location, string address, CopyDestination destination, DateTimeOffset copiedAtUtc) =>
            Safely(() =>
            {
                var vault = HashOf(location);
                var place = HashOf(address);
                if (preferences.GetString(OwnerKeyPrefix + place, null) != vault)
                    LoseCopyIn(place);

                Write(vault, AfterCopy(Read(vault), place, destination, copiedAtUtc));
                preferences.SetString(OwnerKeyPrefix + place, vault);
            });

        /// <summary>
        /// O app estragou ou substituiu o arquivo que está neste endereço: se era a última cópia de um
        /// cofre, ela não existe mais.
        /// </summary>
        public void LoseCopyAt(string address) => Safely(() => LoseCopyIn(HashOf(address)));

        /// <summary>
        /// Para um lugar que passou a guardar outro cofre: o que se sabia dele não vale mais, nem a
        /// cópia que estava ali.
        /// </summary>
        public void Forget(string location) => Safely(() =>
        {
            LoseCopyIn(HashOf(location));
            preferences.Remove(KeyPrefix + HashOf(location));
        });

        /// <summary>
        /// O cofre de source acaba de ser gravado também em location: as alterações sem cópia valem para
        /// os dois, mas o arquivo novo nunca foi copiado.
        /// </summary>
        public void StartFrom(string source, string location) => Safely(() =>
        {
            var vault = HashOf(location);
            LoseCopyIn(vault);
            Write(vault, ExternalCopyState.Empty with { ChangesSinceCopy = Read(HashOf(source)).ChangesSinceCopy });
        });

        private static ExternalCopyState AfterCopy(
            ExternalCopyState state, string place, CopyDestination destination, DateTimeOffset copiedAtUtc)
        {
            var staysOnDevice = destination.IsOffDevice == false;
            if (staysOnDevice && (state.IsLost || state is { CopiedAtUtc: not null, IsOffDevice: not false }))
                return state;

            return new ExternalCopyState(
                copiedAtUtc,
                destination.Label,
                destination.FileName,
                destination.IsOffDevice,
                staysOnDevice ? state.ChangesSinceCopy : 0,
                AddressHash: place);
        }

        private void LoseCopyIn(string place)
        {
            if (preferences.GetString(OwnerKeyPrefix + place, null) is not { Length: > 0 } owner)
                return;

            // O dono pode ter uma cópia mais nova em outro endereço, e essa continua valendo.
            var state = Read(owner);
            if (state.AddressHash == place)
                Write(owner, state with { IsLost = true });

            preferences.Remove(OwnerKeyPrefix + place);
        }

        private void Update(string location, Func<ExternalCopyState, ExternalCopyState> change) =>
            Safely(() =>
            {
                var vault = HashOf(location);
                Write(vault, change(Read(vault)));
            });

        private void Write(string vault, ExternalCopyState state) =>
            preferences.SetString(KeyPrefix + vault, JsonSerializer.Serialize(state));

        private void Safely(Action change)
        {
            try
            {
                lock (_gate)
                    change();
            }
            catch (Exception)
            {
                // Intencional, ver o comentário da classe.
            }
        }

        private static string HashOf(string location) =>
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(location)));
    }
}
