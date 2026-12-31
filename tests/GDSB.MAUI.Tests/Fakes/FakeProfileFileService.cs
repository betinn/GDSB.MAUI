using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;
using System.Collections.Concurrent;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeProfileFileService : IProfileFileService
    {
        public Func<string, string, ProfileOpenResult>? OpenHandler { get; set; }

        public List<(string Location, Profile Profile, string Password)> SaveCalls { get; } = new();

        // Mesma ordem de SaveCalls.
        public List<SaveOptions?> SaveOptionsCalls { get; } = new();

        public Exception? SaveException { get; set; }

        // Por padrão qualquer arquivo é um cofre atual.
        public Func<string, VaultFileKind> InspectHandler { get; set; } = _ => VaultFileKind.CurrentV2;

        public VaultFileKind Inspect(string location) => InspectHandler(location);

        public ProfileOpenResult Open(string location, string password) =>
            OpenHandler?.Invoke(location, password)
                ?? throw new InvalidOperationException("OpenHandler not configured.");

        // Sem ele, responde o mesmo que Open.
        public Func<string, string, ProfileOpenResult>? PeekHandler { get; set; }

        public List<(string Location, string Password)> PeekCalls { get; } = new();

        public ProfileOpenResult Peek(string location, string password)
        {
            PeekCalls.Add((location, password));
            return PeekHandler?.Invoke(location, password) ?? Open(location, password);
        }

        // Roda dentro de Save, antes de qualquer resultado: para olhar o estado no meio da gravação
        // ou segurá-la em andamento.
        public Action<Profile>? OnSave { get; set; }

        public List<(string Location, string Password)> ProveBackupsCalls { get; } = new();

        // Roda dentro de ProveBackups, para falhar ou para segurá-lo em andamento.
        public Action? OnProveBackups { get; set; }

        public void ProveBackups(string location, Profile profile, string password)
        {
            ProveBackupsCalls.Add((location, password));
            OnProveBackups?.Invoke();
        }

        // Vazio por padrão: nenhum arquivo em disco a conferir.
        public Func<string, string> ReadSignatureHandler { get; set; } = _ => string.Empty;

        public string ReadSignature(string location) => ReadSignatureHandler(location);

        // KeepCurrent chega de outra thread.
        private readonly ConcurrentQueue<(string Location, string Signature)> _keepCurrentCalls = new();
        private readonly SemaphoreSlim _keepCurrentCalled = new(0);

        public IReadOnlyList<(string Location, string Signature)> KeepCurrentCalls => _keepCurrentCalls.ToArray();

        // Roda dentro de KeepCurrent, para falhar ou para segurá-lo em andamento.
        public Action? OnKeepCurrent { get; set; }

        /// <summary>Espera a próxima chamada de KeepCurrent. Cada uma é entregue a uma espera só.</summary>
        public Task<bool> KeepCurrentCalledAsync(TimeSpan ceiling) => _keepCurrentCalled.WaitAsync(ceiling);

        public void KeepCurrent(string location, string knownSignature)
        {
            _keepCurrentCalls.Enqueue((location, knownSignature));
            _keepCurrentCalled.Release();
            OnKeepCurrent?.Invoke();
        }

        public List<(string Location, Profile Profile, string Password, string Signature)> KeepVersionCalls { get; } = new();

        public Exception? KeepVersionException { get; set; }

        public void KeepVersion(string location, Profile profile, string password, string signature)
        {
            if (KeepVersionException is not null)
                throw KeepVersionException;

            KeepVersionCalls.Add((location, profile, password, signature));
        }

        // Por padrão nenhuma gravação deixou resto.
        public Func<string, OwnWriteState> InspectOwnWriteHandler { get; set; } = _ => OwnWriteState.None;

        public OwnWriteState InspectOwnWrite(string location) => InspectOwnWriteHandler(location);

        public string Save(string location, Profile profile, string password, SaveOptions? options = null)
        {
            OnSave?.Invoke(profile);

            if (SaveException is not null)
                throw SaveException;

            SaveCalls.Add((location, profile, password));
            SaveOptionsCalls.Add(options);
            return $"assinatura-{SaveCalls.Count}";
        }
    }
}
