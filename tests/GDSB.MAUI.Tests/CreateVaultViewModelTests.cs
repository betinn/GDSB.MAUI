using GDSB.Domain.Entities;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class CreateVaultViewModelTests
    {
        // Forte, para os testes que não são sobre senha mestra fraca não passarem pela pergunta.
        private const string StrongUnlockCode = "t7#Kq9-vRm2xWp4eLz";

        private sealed class Sut
        {
            public FakeProfileFileService ProfileFileService { get; } = new();
            public FakeFilePickerService FilePickerService { get; } = new();
            public FakeNavigationService NavigationService { get; } = new();
            public FakeBiometricUnlockService BiometricUnlockService { get; } = new();
            public FakePreferencesService PreferencesService { get; } = new();
            public FakeAlertService AlertService { get; } = new();
            public FakeVaultSessionService VaultSessionService { get; } = new();
            public FakeLocalizationService LocalizationService { get; } = new();
            public FakeTimeProvider Time { get; } = new();
            public ExternalCopyTracker Copies { get; } = TestServices.Copies();
            public IdleLockService IdleLock { get; }
            public CreateVaultViewModel ViewModel { get; }

            public Sut()
            {
                IdleLock = TestServices.IdleLock(VaultSessionService, NavigationService, Time);
                var biometricOptIn = TestServices.OptIn(
                    BiometricUnlockService, AlertService, PreferencesService, LocalizationService, Time, IdleLock);
                ViewModel = new CreateVaultViewModel(
                    new VaultAccess(ProfileFileService, VaultSessionService, new IncomingVaultFileService(), Copies),
                    FilePickerService,
                    NavigationService,
                    BiometricUnlockService,
                    AlertService,
                    LocalizationService,
                    biometricOptIn);
            }
        }

        [Fact]
        public async Task CreatingAVaultOverTheCopyOfAnotherOneLosesThatCopy()
        {
            const string copiedVault = "content://cofre-copiado";
            var sut = new Sut();
            sut.Copies.RecordCopy(
                copiedVault,
                sut.FilePickerService.PickSaveLocationResult!,
                new CopyDestination("Drive", true, "copia.GDSBX"),
                sut.Time.GetUtcNow());
            sut.ViewModel.VaultName = "Meu Cofre";
            sut.ViewModel.Password = StrongUnlockCode;
            sut.ViewModel.ConfirmPassword = StrongUnlockCode;

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            Assert.True(sut.Copies.Get(copiedVault).IsLost);
        }

        [Fact]
        public async Task AScreenTurnedOffWithTheOfferOpenLeavesTheNewVaultClosed()
        {
            var sut = new Sut();
            sut.BiometricUnlockService.IsAvailable = true;
            sut.ViewModel.VaultName = "Meu Cofre";
            sut.ViewModel.Password = StrongUnlockCode;
            sut.ViewModel.ConfirmPassword = StrongUnlockCode;
            var creating = sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);
            while (!sut.ViewModel.BiometricOptIn.IsVisible)
                await Task.Delay(10);

            sut.IdleLock.NotifyScreenOff();
            sut.Time.Advance(TimeSpan.FromSeconds(45));
            sut.ViewModel.BiometricOptIn.DeclineCommand.Execute(null);
            await creating;

            Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.False(sut.VaultSessionService.IsOpen);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal(1, sut.NavigationService.GoHomeCallCount);
            var notice = sut.IdleLock.TakeNotice();
            Assert.Equal(LockReason.ScreenOff, notice?.Reason);
            Assert.Equal(sut.FilePickerService.PickSaveLocationResult, notice?.File?.Location);
        }

        [Fact]
        public async Task AScreenTurnedOffWhileTheNewVaultIsBeingSavedLeavesItClosed()
        {
            var sut = new Sut();
            sut.ViewModel.VaultName = "Meu Cofre";
            sut.ViewModel.Password = StrongUnlockCode;
            sut.ViewModel.ConfirmPassword = StrongUnlockCode;
            sut.ProfileFileService.OnSave = _ =>
            {
                sut.IdleLock.NotifyScreenOff();
                sut.Time.Advance(TimeSpan.FromSeconds(45));
            };

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.False(sut.VaultSessionService.IsOpen);
            Assert.Equal(LockReason.ScreenOff, sut.IdleLock.TakeNotice()?.Reason);
        }

        [Fact]
        public async Task CreateVaultAsync_ShortPassword_SetsError()
        {
            var sut = new Sut();
            sut.ViewModel.VaultName = "Meu Cofre";
            sut.ViewModel.Password = "123";
            sut.ViewModel.ConfirmPassword = "123";

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            Assert.Equal("CreateVault_MinPasswordLengthMessage", sut.ViewModel.ErrorMessage);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
        }

        [Fact]
        public async Task CreateVaultAsync_MismatchedPasswords_SetsError()
        {
            var sut = new Sut();
            sut.ViewModel.VaultName = "Meu Cofre";
            sut.ViewModel.Password = "senha12345";
            sut.ViewModel.ConfirmPassword = "outrasenha";

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            Assert.Equal("Vault_PasswordsDoNotMatchMessage", sut.ViewModel.ErrorMessage);
        }

        [Fact]
        public void NewViewModel_DefaultsVaultNameFromCatalog()
        {
            var sut = new Sut();

            Assert.Equal("CreateVault_DefaultVaultName", sut.ViewModel.VaultName);
        }

        [Fact]
        public async Task CreateVaultAsync_Success_SavesAndNavigatesToVault()
        {
            var sut = new Sut();
            sut.ViewModel.VaultName = "Meu Cofre";
            sut.ViewModel.Password = StrongUnlockCode;
            sut.ViewModel.ConfirmPassword = StrongUnlockCode;

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            Assert.Null(sut.ViewModel.ErrorMessage);
            var save = Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal("Meu Cofre", save.Profile.Nome);
            var navigation = Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal("VaultPage", navigation.Route);
            Assert.Equal("assinatura-1", navigation.Parameters!["Signature"]);
        }

        [Fact]
        public async Task ANewVaultIsSavedAsANewFileUnderASafeSuggestedName()
        {
            var sut = new Sut();
            sut.ViewModel.VaultName = "Casa/Trabalho";
            sut.ViewModel.Password = StrongUnlockCode;
            sut.ViewModel.ConfirmPassword = StrongUnlockCode;

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            Assert.Equal("Casa_Trabalho.GDSBX", Assert.Single(sut.FilePickerService.SuggestedNames));
            Assert.Equal(SaveOptions.NewFile, Assert.Single(sut.ProfileFileService.SaveOptionsCalls));
        }

        [Fact]
        public async Task CreateVaultAsync_Success_ProtectionTogglesReachSavedProfileAndSession()
        {
            var sut = new Sut();
            sut.ViewModel.VaultName = "Meu Cofre";
            sut.ViewModel.Password = StrongUnlockCode;
            sut.ViewModel.ConfirmPassword = StrongUnlockCode;
            sut.ViewModel.ClipboardClearEnabled = false;
            sut.ViewModel.AutoLockEnabled = false;
            sut.ViewModel.AutoLockMinutes = 15;

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            var save = Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.False(save.Profile.Settings.ClipboardClearEnabled);
            Assert.False(save.Profile.Settings.AutoLockEnabled);
            Assert.Equal(15, save.Profile.Settings.AutoLockMinutes);
            var started = Assert.Single(sut.VaultSessionService.StartCalls);
            Assert.Same(save.Profile.Settings, started);
        }

        [Fact]
        public void SelectClipboardClearSecondsCommand_ParsesStringParameter()
        {
            // O CommandParameter do XAML sempre chega como string ao comando - regressão do bug
            // em que os seletores de tempo pareciam não reagir a clique nenhum.
            var sut = new Sut();

            sut.ViewModel.SelectClipboardClearSecondsCommand.Execute("45");

            Assert.Equal(45, sut.ViewModel.ClipboardClearSeconds);
        }

        [Fact]
        public void SelectAutoLockMinutesCommand_ParsesStringParameter()
        {
            var sut = new Sut();

            sut.ViewModel.SelectAutoLockMinutesCommand.Execute("15");

            Assert.Equal(15, sut.ViewModel.AutoLockMinutes);
        }

        [Fact]
        public void NewViewModel_DefaultsToCountAndTen()
        {
            var sut = new Sut();

            Assert.Equal(BackupRetentionMode.Count, sut.ViewModel.BackupRetentionMode);
            Assert.Equal(10, sut.ViewModel.BackupRetentionCount);
            Assert.Equal(5, sut.ViewModel.BackupRetentionDays);
            Assert.True(sut.ViewModel.IsBackupRetentionByCount);
            Assert.False(sut.ViewModel.IsBackupRetentionByDays);
        }

        [Fact]
        public void SelectBackupRetentionCountCommand_ParsesStringParameter()
        {
            var sut = new Sut();

            sut.ViewModel.SelectBackupRetentionCountCommand.Execute("50");

            Assert.Equal(50, sut.ViewModel.BackupRetentionCount);
        }

        [Fact]
        public void SelectBackupRetentionDaysCommand_ParsesStringParameter()
        {
            var sut = new Sut();

            sut.ViewModel.SelectBackupRetentionDaysCommand.Execute("30");

            Assert.Equal(30, sut.ViewModel.BackupRetentionDays);
        }

        [Fact]
        public void SelectBackupRetentionModeDaysCommand_SwitchesModeAndFlipsVisibilityFlags()
        {
            var sut = new Sut();

            sut.ViewModel.SelectBackupRetentionModeDaysCommand.Execute(null);

            Assert.Equal(BackupRetentionMode.Days, sut.ViewModel.BackupRetentionMode);
            Assert.False(sut.ViewModel.IsBackupRetentionByCount);
            Assert.True(sut.ViewModel.IsBackupRetentionByDays);
        }

        [Fact]
        public async Task CreateVaultAsync_Success_BackupRetentionReachesSavedProfile()
        {
            var sut = new Sut();
            sut.ViewModel.VaultName = "Meu Cofre";
            sut.ViewModel.Password = StrongUnlockCode;
            sut.ViewModel.ConfirmPassword = StrongUnlockCode;
            sut.ViewModel.SelectBackupRetentionModeDaysCommand.Execute(null);
            sut.ViewModel.SelectBackupRetentionDaysCommand.Execute("30");

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            var save = Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal(BackupRetentionMode.Days, save.Profile.Settings.BackupRetentionMode);
            Assert.Equal(30, save.Profile.Settings.BackupRetentionDays);
        }

        // ===== Senha mestra fraca =====

        private const string WeakUnlockCode = "maria1234";

        private static Sut SutTypingAWeakCode()
        {
            var sut = new Sut();
            sut.ViewModel.VaultName = "Meu Cofre";
            sut.ViewModel.Password = WeakUnlockCode;
            sut.ViewModel.ConfirmPassword = WeakUnlockCode;
            return sut;
        }

        [Fact]
        public async Task RefusingAWeakMasterPasswordCreatesNothingAndKeepsTheFields()
        {
            var sut = SutTypingAWeakCode();

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            var question = Assert.Single(sut.AlertService.Confirmations);
            Assert.Equal("WeakMaster_Title", question.Title);
            Assert.Equal("WeakMaster_UseAnywayButton", question.Accept);
            Assert.Equal("WeakMaster_ChooseAnotherButton", question.Cancel);
            Assert.Equal(0, sut.FilePickerService.PickSaveLocationCallCount);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal(WeakUnlockCode, sut.ViewModel.Password);
            Assert.Equal(WeakUnlockCode, sut.ViewModel.ConfirmPassword);
            Assert.False(sut.ViewModel.IsBusy);
            Assert.Null(sut.ViewModel.ErrorMessage);
        }

        [Fact]
        public async Task AcceptingAWeakMasterPasswordCreatesTheVault()
        {
            var sut = SutTypingAWeakCode();
            sut.AlertService.ConfirmResult = true;

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            var save = Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal(WeakUnlockCode, save.Password);
        }

        [Fact]
        public async Task AStrongMasterPasswordIsNotQuestioned()
        {
            var sut = new Sut();
            sut.ViewModel.Password = StrongUnlockCode;
            sut.ViewModel.ConfirmPassword = StrongUnlockCode;

            await sut.ViewModel.CreateVaultCommand.ExecuteAsync(null);

            Assert.Empty(sut.AlertService.Confirmations);
            Assert.Single(sut.ProfileFileService.SaveCalls);
        }

        [Fact]
        public void TheMasterPasswordStrengthFollowsWhatIsTyped()
        {
            var sut = new Sut();
            var changed = new List<string?>();
            sut.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            Assert.False(sut.ViewModel.HasMasterStrength);
            Assert.Equal(string.Empty, sut.ViewModel.MasterStrengthText);

            sut.ViewModel.Password = WeakUnlockCode;

            Assert.True(sut.ViewModel.HasMasterStrength);
            Assert.Equal(PasswordStrengthLevel.Weak, sut.ViewModel.MasterStrengthLevel);
            Assert.Equal("Strength_WeakShortPredictable", sut.ViewModel.MasterStrengthText);
            Assert.Contains(nameof(CreateVaultViewModel.MasterStrengthText), changed);
        }
    }
}
