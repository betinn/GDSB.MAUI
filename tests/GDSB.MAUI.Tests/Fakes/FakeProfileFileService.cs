using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeProfileFileService : IProfileFileService
    {
        public Func<string, string, ProfileOpenResult>? OpenHandler { get; set; }

        public List<(string Location, Profile Profile, string Password)> SaveCalls { get; } = new();

        public Exception? SaveException { get; set; }

        // Por padrão qualquer arquivo é um cofre atual.
        public Func<string, VaultFileKind> InspectHandler { get; set; } = _ => VaultFileKind.CurrentV2;

        public VaultFileKind Inspect(string location) => InspectHandler(location);

        public ProfileOpenResult Open(string location, string password) =>
            OpenHandler?.Invoke(location, password)
                ?? throw new InvalidOperationException("OpenHandler not configured.");

        // Roda dentro de Save, antes de qualquer resultado: para olhar o estado no meio da gravação
        // ou segurá-la em andamento.
        public Action<Profile>? OnSave { get; set; }

        public void Save(string location, Profile profile, string password)
        {
            OnSave?.Invoke(profile);

            if (SaveException is not null)
                throw SaveException;

            SaveCalls.Add((location, profile, password));
        }
    }
}
