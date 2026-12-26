using GDSB.MAUI.Services;

namespace GDSB.MAUI.ViewModels
{
    // Os serviços são singletons: a assinatura vale só enquanto o cofre está aberto, senão a tela (com o
    // Profile e a senha) nunca seria solta.
    internal sealed class OpenVaultEvents(
        IVaultSessionService session,
        IIdleLockService idleLock,
        EventHandler<LockingEventArgs> onLocking,
        EventHandler<VaultReloadedEventArgs> onReloaded,
        Action? onStopped = null)
    {
        private OpenVault? _vault;

        public void Follow(OpenVault vault)
        {
            Stop();
            idleLock.Locking += onLocking;
            session.Changed += OnSessionChanged;
            _vault = vault;
            vault.Reloaded += onReloaded;
        }

        private void Stop()
        {
            idleLock.Locking -= onLocking;
            session.Changed -= OnSessionChanged;
            if (_vault is not null)
                _vault.Reloaded -= onReloaded;
            onStopped?.Invoke();
        }

        private void OnSessionChanged(object? sender, EventArgs e)
        {
            if (!session.IsOpen)
                Stop();
        }
    }
}
