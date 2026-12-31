using GDSB.Domain.Entities;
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
            IsEnabled |= StoreKeyResult;
            return Task.FromResult(StoreKeyResult);
        }

        public bool IsInvalidated { get; set; }

        public Task<BiometricUnlockResult> TryUnlockAsync()
        {
            TryUnlockCallCount++;
            OnTryUnlock?.Invoke();
            if (IsInvalidated)
                return Task.FromResult(BiometricUnlockResult.Invalidated);

            return Task.FromResult(TryUnlockResult is { } secret
                ? BiometricUnlockResult.Success(secret)
                : BiometricUnlockResult.Unavailable);
        }

        public Exception? DisableException { get; set; }

        // A plataforma diz que apagou, mas o atalho continua lá.
        public bool IgnoresDisable { get; set; }

        public Task DisableAsync()
        {
            DisableCallCount++;
            if (DisableException is not null)
                return Task.FromException(DisableException);

            if (!IgnoresDisable)
                IsEnabled = false;
            return Task.CompletedTask;
        }
    }
}
