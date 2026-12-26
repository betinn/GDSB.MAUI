using GDSB.Domain.Interfaces;
using GDSB.MAUI.Services;

// Agrupamentos só para manter os construtores dentro do limite de parâmetros do analisador.
namespace GDSB.MAUI.ViewModels
{
    public sealed class VaultLifecycle(
        IVaultSessionService vaultSessionService,
        IIdleLockService idleLockService,
        EditorDraftStore drafts)
    {
        public IVaultSessionService VaultSessionService { get; } = vaultSessionService;

        public IIdleLockService IdleLockService { get; } = idleLockService;

        public EditorDraftStore Drafts { get; } = drafts;
    }

    public sealed class UnlockProtections(
        IBiometricUnlockService biometricUnlockService,
        IIdleLockService idleLockService,
        EditorDraftStore drafts)
    {
        public IBiometricUnlockService BiometricUnlockService { get; } = biometricUnlockService;

        public IIdleLockService IdleLockService { get; } = idleLockService;

        public EditorDraftStore Drafts { get; } = drafts;
    }

    public sealed class VaultBackups(IVaultBackupStore store, VaultCopyViewModel copy)
    {
        public IVaultBackupStore Store { get; } = store;

        public VaultCopyViewModel Copy { get; } = copy;
    }

    public sealed class VaultProtectionServices(
        IBiometricUnlockService biometricUnlockService,
        BiometricOptInCoordinator biometricOptIn,
        IScreenProtectionService screenProtectionService,
        MasterPromptSchedule masterPromptSchedule,
        IIdleLockService idleLockService,
        TimeProvider timeProvider)
    {
        public IBiometricUnlockService BiometricUnlockService { get; } = biometricUnlockService;

        public BiometricOptInCoordinator BiometricOptIn { get; } = biometricOptIn;

        public IScreenProtectionService ScreenProtectionService { get; } = screenProtectionService;

        public MasterPromptSchedule MasterPromptSchedule { get; } = masterPromptSchedule;

        public IIdleLockService IdleLockService { get; } = idleLockService;

        public TimeProvider TimeProvider { get; } = timeProvider;
    }
}
