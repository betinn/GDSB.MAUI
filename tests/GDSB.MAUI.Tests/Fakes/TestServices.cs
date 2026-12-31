using GDSB.Domain.Interfaces;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;
using GDSB.MAUI.ViewModels;

namespace GDSB.MAUI.Tests.Fakes
{
    // Monta o que os ViewModels recebem agrupado, para os testes que não são sobre o bloqueio.
    internal static class TestServices
    {
        public static IdleLockService IdleLock(
            IVaultSessionService session, INavigationService? navigation = null, TimeProvider? time = null) =>
            new(navigation ?? new FakeNavigationService(), session, new FakeUiDispatcher(), time ?? new FakeTimeProvider());

        public static ExternalCopyTracker Copies(IPreferencesService? preferences = null) =>
            new(preferences ?? new FakePreferencesService());

        // Para os testes que não são sobre a cópia externa.
        public static VaultBackups Backups(
            IVaultBackupStore store, IIdleLockService idleLock, ILocalizationService localization) =>
            new(store, new VaultCopyViewModel(
                new FakeVaultCopyService(),
                new FakeCopyDestinationDescriber(),
                Copies(),
                new FakeFilePickerService(),
                idleLock,
                new FakeTimeProvider(),
                localization));

        public static VaultAccess Access(IProfileFileService files, ExternalCopyTracker? copies = null) =>
            new(files, new FakeVaultSessionService(), new IncomingVaultFileService(), copies ?? Copies());

        // Para os testes que não são sobre o conflito.
        public static VaultConflictViewModel Conflict(VaultAccess access, ILocalizationService localization) =>
            new(access, new FakeVaultFileSystem(), new FakeFilePickerService(), new FakeAlertService(),
                IdleLock(new FakeVaultSessionService()), new FakeTimeProvider(), localization);

        public static VaultLifecycle Lifecycle(IVaultSessionService session) =>
            new(session, IdleLock(session), new EditorDraftStore());

        public static UnlockProtections Protections(IBiometricUnlockService biometric) =>
            new(biometric, IdleLock(new FakeVaultSessionService()), new EditorDraftStore());

        public static BiometricOptInCoordinator OptIn(
            IBiometricUnlockService biometric,
            IAlertService alerts,
            IPreferencesService preferences,
            ILocalizationService localization,
            TimeProvider? time = null,
            IIdleLockService? idleLock = null) =>
            new(
                biometric,
                alerts,
                preferences,
                localization,
                new MasterPromptSchedule(preferences),
                time ?? new FakeTimeProvider(),
                idleLock ?? IdleLock(new FakeVaultSessionService()));
    }
}
