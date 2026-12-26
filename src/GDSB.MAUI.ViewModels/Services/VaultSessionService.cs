using GDSB.Domain.Entities;
using GDSB.MAUI.Interfaces;

namespace GDSB.MAUI.Services
{
    public class VaultSessionService : IVaultSessionService
    {
        public VaultSettings Settings { get; private set; } = new();

        public bool IsOpen { get; private set; }

        public PickedFile? File { get; private set; }

        public event EventHandler? Changed;

        public void Start(VaultSettings settings, PickedFile? file = null)
        {
            Settings = settings;
            IsOpen = true;
            File = file;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Clear()
        {
            Settings = new();
            IsOpen = false;
            File = null;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
