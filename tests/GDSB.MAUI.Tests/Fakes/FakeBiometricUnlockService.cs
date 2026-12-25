using GDSB.Domain.Interfaces;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeBiometricUnlockService : IBiometricUnlockService
    {
        public bool IsAvailable { get; set; }

        public bool IsEnabled { get; set; }

        public bool StoreKeyResult { get; set; } = true;

        public byte[]? TryUnlockResult { get; set; }

        public int DisableCallCount { get; private set; }

        public int StoreKeyCallCount { get; private set; }

        public int TryUnlockCallCount { get; private set; }

        // Para simular algo acontecendo enquanto o prompt do sistema está aberto.
        public Action? OnTryUnlock { get; set; }

        public Task<bool> IsAvailableAsync() => Task.FromResult(IsAvailable);

        public Exception? IsEnabledException { get; set; }

        public Task<bool> IsEnabledAsync() =>
            IsEnabledException is null ? Task.FromResult(IsEnabled) : Task.FromException<bool>(IsEnabledException);

        public Task<bool> StoreKeyAsync(byte[] derivedKey)
        {
            StoreKeyCallCount++;
            return Task.FromResult(StoreKeyResult);
        }

        public Task<byte[]?> TryUnlockAsync()
        {
            TryUnlockCallCount++;
            OnTryUnlock?.Invoke();
            return Task.FromResult(TryUnlockResult);
        }

        public Task DisableAsync()
        {
            DisableCallCount++;
            return Task.CompletedTask;
        }
    }
}
