using GDSB.Domain.Entities;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeVaultSessionService : IVaultSessionService
    {
        public VaultSettings Settings { get; private set; } = new();

        public List<VaultSettings> StartCalls { get; } = new();

        public int ClearCallCount { get; private set; }

        public bool IsOpen { get; private set; }

        public PickedFile? File { get; private set; }

        public event EventHandler? Changed;

        public void Start(VaultSettings settings, PickedFile? file = null)
        {
            Settings = settings;
            IsOpen = true;
            File = file;
            StartCalls.Add(settings);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Clear()
        {
            Settings = new();
            IsOpen = false;
            File = null;
            ClearCallCount++;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
