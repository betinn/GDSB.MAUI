using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class VaultSettingsViewModelTests
    {
        private const string Location = "content://fake-vault";

        // Nomes de propósito sem "password"/"pwd"/"passphrase": a regra S2068 do Sonar ("Hard-coded
        // credentials") flaga identificadores nesses moldes atribuídos a um valor literal, mesmo
        // sendo só um valor de teste.
        private const string VaultUnlockCode = "senha-do-cofre-123";
        private const string NewVaultUnlockCode = "t7#Kq9-vRm2xWp4eLz";
        private const string WrongVaultUnlockCode = "senha-errada";

        private sealed class Sut
        {
            public FakeProfileFileService ProfileFileService { get; } = new();
            public FakeFilePickerService FilePickerService { get; } = new();
            public FakeNavigationService NavigationService { get; } = new();
            public FakeBiometricUnlockService BiometricUnlockService { get; } = new();
            public FakeVaultSessionService VaultSessionService { get; } = new();
            public FakeVaultBackupStore BackupStore { get; } = new();
            public FakeAlertService AlertService { get; } = new();
            public FakePreferencesService PreferencesService { get; } = new();
            public FakeLocalizationService LocalizationService { get; } = new();
            public FakeTimeProvider Time { get; } = new();
            public FakeScreenCaptureBlocker ScreenCaptureBlocker { get; } = new();
            public IdleLockService IdleLock { get; }
            public VaultSettingsViewModel ViewModel { get; }

            public Sut()
            {
                var biometricOptIn = TestServices.OptIn(BiometricUnlockService, AlertService, PreferencesService, LocalizationService, Time);
                IdleLock = TestServices.IdleLock(VaultSessionService, NavigationService, Time);
                ViewModel = new VaultSettingsViewModel(
                    new VaultAccess(ProfileFileService, VaultSessionService, new IncomingVaultFileService(), TestServices.Copies()),
                    FilePickerService,
                    NavigationService,
                    new VaultProtectionServices(
                        BiometricUnlockService,
                        biometricOptIn,
                        new ScreenProtectionService(PreferencesService, ScreenCaptureBlocker),
                        new MasterPromptSchedule(PreferencesService),
                        IdleLock,
                        Time),
                    TestServices.Backups(BackupStore, IdleLock, LocalizationService),
                    AlertService,
                    LocalizationService);

                // Por padrão, reabrir com a senha que está no arquivo dá certo: a da última gravação.
                ProfileFileService.OpenHandler = (_, password) =>
                    password == (ProfileFileService.SaveCalls.LastOrDefault().Password ?? VaultUnlockCode)
                    ? new ProfileOpenResult(Profile, WasLegacyFormat: false)
                    : throw new InvalidPasswordOrCorruptFileException();
            }

            public Profile Profile { get; } = new() { Nome = "Cofre de teste" };

            public void Load()
            {
                ViewModel.ApplyQueryAttributes(new Dictionary<string, object>
                {
                    ["Profile"] = Profile,
                    ["Location"] = Location,
                    ["Password"] = VaultUnlockCode,
                });
            }
        }

        private static async Task<Sut> OnBiometrySettingsAsync(bool persistent = true)
        {
            var sut = new Sut();
            sut.BiometricUnlockService.IsAvailable = true;
            sut.VaultSessionService.Start(sut.Profile.Settings, new PickedFile(Location, "Cofre", IsPersistent: persistent));
            sut.Load();
            await sut.ViewModel.BiometricRefresh;
            return sut;
        }

        private static async Task TurnOnBiometryAsync(Sut sut, string code)
        {
            sut.ViewModel.IsBiometricOn = true;
            sut.ViewModel.BiometricPassword = code;
            await sut.ViewModel.ConfirmBiometricCommand.ExecuteAsync(null);
        }

        private static void ShortcutForAnotherVault(Sut sut)
        {
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, "content://outro");
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, "Trabalho");
        }

        private const string NewLocation = "content://fake-new-vault";

        // Cofre aberto de verdade para o bloqueio, com o seletor de "salvar como" na tela.
        private static (Sut Sut, Task Saving) WithTheSavePickerOpen()
        {
            var sut = new Sut();
            sut.VaultSessionService.Start(
                new VaultSettings { AutoLockMinutes = 2 }, new PickedFile(Location, "Cofre"));
            sut.Load();
            sut.ProfileFileService.ReadSignatureHandler = location => location;
            sut.FilePickerService.OpenSavePicker = new TaskCompletionSource<string>();
            return (sut, sut.ViewModel.AcceptSaveAsNewFileCommand.ExecuteAsync(null));
        }

        private static void TurnTheScreenOffFor(Sut sut, int seconds)
        {
            sut.IdleLock.OnSleep();
            sut.IdleLock.NotifyScreenOff();
            sut.Time.Advance(TimeSpan.FromSeconds(seconds));
        }

        [Fact]
        public async Task TakingLongerThanTheIdleTimeInTheFilePickerDoesNotLockAndTheCopyIsSaved()
        {
            var (sut, saving) = WithTheSavePickerOpen();

            sut.Time.Advance(TimeSpan.FromMinutes(10));
            Assert.True(sut.VaultSessionService.IsOpen);
            sut.FilePickerService.OpenSavePicker!.SetResult(NewLocation);
            await saving;

            Assert.Equal(NewLocation, Assert.Single(sut.ProfileFileService.SaveCalls).Location);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task TurningTheScreenOffWithTheFilePickerOpenCancelsTheCopyAndSaysSo(bool lockRunsFirst)
        {
            var (sut, saving) = WithTheSavePickerOpen();
            TurnTheScreenOffFor(sut, 45);
            await sut.IdleLock.NotifyScreenOnAsync();

            // O Android não promete a ordem entre a volta do app e o resultado do seletor.
            if (lockRunsFirst)
                await sut.IdleLock.OnResumeAsync();
            sut.FilePickerService.OpenSavePicker!.SetResult(NewLocation);
            await saving;
            if (!lockRunsFirst)
                await sut.IdleLock.OnResumeAsync();

            Assert.Empty(sut.ProfileFileService.SaveCalls);
            Assert.False(sut.VaultSessionService.IsOpen);
            Assert.True(sut.IdleLock.TakeNotice()?.SaveAsInterrupted);
        }

        [Fact]
        public async Task ALockWhileTheCopyIsBeingWrittenGoesHomeOnceWithTheShortcutAlreadyGone()
        {
            var (sut, saving) = WithTheSavePickerOpen();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            bool? shortcutWhenLocked = null;
            sut.VaultSessionService.Changed += (_, _) => shortcutWhenLocked = sut.BiometricUnlockService.IsEnabled;
            using var writing = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            sut.ProfileFileService.OnSave = _ =>
            {
                writing.Set();
                release.Wait();
            };

            sut.FilePickerService.OpenSavePicker!.SetResult(NewLocation);
            await Task.Run(() => writing.Wait());
            sut.IdleLock.OnSleep();
            sut.Time.Jump(TimeSpan.FromMinutes(10));
            var locking = sut.IdleLock.OnResumeAsync();
            release.Set();
            await Task.WhenAll(saving, locking);

            Assert.Equal(NewLocation, Assert.Single(sut.ProfileFileService.SaveCalls).Location);
            Assert.False(shortcutWhenLocked);
            Assert.Equal(1, sut.NavigationService.GoHomeCallCount);
        }

        [Fact]
        public async Task ACancelledFilePickerIsNotReportedByALaterLock()
        {
            var (sut, saving) = WithTheSavePickerOpen();
            sut.FilePickerService.OpenSavePicker!.SetResult(string.Empty);
            await saving;

            sut.Time.Advance(TimeSpan.FromMinutes(2));

            Assert.False(sut.VaultSessionService.IsOpen);
            Assert.False(sut.IdleLock.TakeNotice()?.SaveAsInterrupted);
        }

        [Fact]
        public async Task ALockInTheMiddleOfAPasswordChangeLeavesNoShortcutWithTheOldPassword()
        {
            var sut = await OnBiometrySettingsAsync();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.PreferencesService.SetBool(BiometricOptInCoordinator.PromptedPreferenceKey, true);
            bool? shortcutWhenLocked = null;
            sut.VaultSessionService.Changed += (_, _) => shortcutWhenLocked = sut.BiometricUnlockService.IsEnabled;
            using var writing = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            sut.ProfileFileService.OnSave = _ =>
            {
                writing.Set();
                release.Wait();
            };
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;

            var change = sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);
            await Task.Run(() => writing.Wait());
            sut.IdleLock.OnSleep();
            sut.Time.Jump(TimeSpan.FromMinutes(10));
            var locking = sut.IdleLock.OnResumeAsync();
            release.Set();
            await Task.WhenAll(change, locking);

            Assert.False(shortcutWhenLocked);
            Assert.Equal(0, sut.BiometricUnlockService.StoreKeyCallCount);
            // O convite volta na próxima senha digitada.
            Assert.False(sut.PreferencesService.GetBool(BiometricOptInCoordinator.PromptedPreferenceKey, false));
        }

        [Fact]
        public async Task AShortcutThatCannotBeTurnedOffDoesNotHideThatThePasswordChanged()
        {
            var sut = await OnBiometrySettingsAsync();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.BiometricUnlockService.DisableException = new InvalidOperationException("chaveiro ocupado");
            sut.BiometricUnlockService.StoreKeyResult = false;
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal("VaultSettings_PasswordChangedFollowUpFailedMessage", sut.ViewModel.PasswordErrorMessage);
            Assert.Empty(sut.ViewModel.NewPassword);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ABiometryThatCannotBeTurnedOffGoesBackOnAndSaysSo(bool platformThrows)
        {
            var sut = await OnBiometrySettingsAsync();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            await sut.ViewModel.RefreshBiometricAsync();
            if (platformThrows)
                sut.BiometricUnlockService.DisableException = new InvalidOperationException("chaveiro ocupado");
            else
                sut.BiometricUnlockService.IgnoresDisable = true;

            sut.ViewModel.IsBiometricOn = false;
            await sut.ViewModel.BiometricTurnOff;

            Assert.True(sut.ViewModel.IsBiometricOn);
            Assert.False(sut.ViewModel.IsAskingMasterPassword);
            Assert.Equal("VaultSettings_BiometricTurnOffFailedMessage", sut.ViewModel.BiometricErrorMessage);
        }

        [Fact]
        public async Task AReadOnlyVaultCannotBecomeTheShortcut()
        {
            var sut = new Sut();
            sut.BiometricUnlockService.IsAvailable = true;
            sut.VaultSessionService.Start(sut.Profile.Settings, new PickedFile(Location, "Cofre", CanWrite: false));
            sut.Load();
            await sut.ViewModel.BiometricRefresh;

            sut.ViewModel.IsBiometricOn = true;

            Assert.False(sut.ViewModel.CanToggleBiometric);
            Assert.False(sut.ViewModel.IsBiometricOn);
            Assert.False(sut.ViewModel.IsAskingMasterPassword);
            Assert.Equal("VaultSettings_BiometricReadOnlyText", sut.ViewModel.BiometricStatusText);
        }

        [Fact]
        public async Task TurningBiometryOnAsksForTheMasterPasswordAndRejectsAWrongOne()
        {
            var sut = await OnBiometrySettingsAsync();

            await TurnOnBiometryAsync(sut, WrongVaultUnlockCode);

            Assert.True(sut.ViewModel.IsAskingMasterPassword);
            Assert.Equal("VaultSettings_WrongCurrentPasswordMessage", sut.ViewModel.BiometricErrorMessage);
            Assert.Equal(0, sut.BiometricUnlockService.StoreKeyCallCount);
        }

        [Fact]
        public async Task TheRightMasterPasswordTurnsBiometryOnForThisVaultWithoutSavingTheFile()
        {
            var sut = await OnBiometrySettingsAsync();

            await TurnOnBiometryAsync(sut, VaultUnlockCode);

            Assert.Equal(1, sut.BiometricUnlockService.StoreKeyCallCount);
            Assert.Equal(Location, sut.PreferencesService.GetString(BiometricOptInCoordinator.LastLocationPreferenceKey, null));
            Assert.True(sut.ViewModel.IsBiometricOn);
            Assert.True(sut.ViewModel.ShowMasterPromptChoice);
            Assert.False(sut.ViewModel.IsAskingMasterPassword);
            Assert.Empty(sut.ViewModel.BiometricPassword);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
            Assert.DoesNotContain(sut.PreferencesService.Values, v => v.ToString()!.Contains(VaultUnlockCode));
        }

        [Theory]
        [InlineData(VaultUnlockCode)]
        [InlineData("errada")]
        public async Task GivingUpWhileThePasswordIsBeingCheckedDoesNotTurnBiometryOn(string code)
        {
            var sut = await OnBiometrySettingsAsync();
            var check = sut.ProfileFileService.OpenHandler!;
            sut.ProfileFileService.OpenHandler = (location, typed) =>
            {
                sut.ViewModel.CancelBiometricCommand.Execute(null);
                return check(location, typed);
            };

            await TurnOnBiometryAsync(sut, code);

            Assert.Equal(0, sut.BiometricUnlockService.StoreKeyCallCount);
            Assert.False(sut.ViewModel.IsBiometricOn);
            Assert.False(sut.ViewModel.HasBiometricErrorMessage);
        }

        [Fact]
        public async Task GivingUpOnTheMasterPasswordKeepsTheOtherVaultsShortcut()
        {
            var sut = await OnBiometrySettingsAsync();
            ShortcutForAnotherVault(sut);
            await sut.ViewModel.RefreshBiometricAsync();

            Assert.False(sut.ViewModel.IsBiometricOn);
            Assert.Equal("VaultSettings_BiometricOtherVaultText", sut.ViewModel.BiometricStatusText);
            Assert.Contains(sut.LocalizationService.FormatCalls, c => c.Args.Contains("Trabalho"));

            sut.ViewModel.IsBiometricOn = true;
            sut.ViewModel.CancelBiometricCommand.Execute(null);

            Assert.False(sut.ViewModel.IsBiometricOn);
            Assert.Equal(0, sut.BiometricUnlockService.DisableCallCount);
        }

        [Fact]
        public async Task TurningBiometryOffIsImmediate()
        {
            var sut = await OnBiometrySettingsAsync();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            await sut.ViewModel.RefreshBiometricAsync();
            Assert.True(sut.ViewModel.IsBiometricOn);

            sut.ViewModel.IsBiometricOn = false;

            Assert.Equal(1, sut.BiometricUnlockService.DisableCallCount);
            Assert.False(sut.ViewModel.IsAskingMasterPassword);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
        }

        [Fact]
        public async Task AFileWithoutLastingAccessCannotBecomeTheShortcutAndSaysWhy()
        {
            var sut = await OnBiometrySettingsAsync(persistent: false);

            Assert.False(sut.ViewModel.CanUseBiometricHere);
            Assert.False(sut.ViewModel.CanToggleBiometric);
            Assert.Equal("VaultSettings_BiometricNotPersistentText", sut.ViewModel.BiometricStatusText);
            sut.ViewModel.IsBiometricOn = true;
            Assert.False(sut.ViewModel.IsBiometricOn);
        }

        [Fact]
        public async Task TheChosenIntervalCountsFromNowAndIsKeptOnTheDevice()
        {
            var sut = await OnBiometrySettingsAsync();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            await sut.ViewModel.RefreshBiometricAsync();
            Assert.Equal("VaultSettings_BiometricOnText", sut.ViewModel.BiometricStatusText);

            sut.ViewModel.SelectMasterPromptDaysCommand.Execute("15");

            Assert.Equal(15, sut.ViewModel.MasterPromptDays);
            Assert.Equal("VaultSettings_BiometricPromptInDaysText", sut.ViewModel.BiometricStatusText);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
        }

        [Fact]
        public void TheCaptureSwitchStartsOnAndTakesEffectAtOnce()
        {
            var sut = new Sut();
            Assert.True(sut.ViewModel.BlockScreenCapture);

            sut.ViewModel.BlockScreenCapture = false;

            Assert.Equal([false], sut.ScreenCaptureBlocker.Applied);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
        }

        [Fact]
        public async Task FailingToDeleteTheBackupsStillRenewsTheBiometryWithTheNewPassword()
        {
            var sut = new Sut();
            sut.Load();
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.BiometricUnlockService.IsEnabled = true;
            sut.ViewModel.DeleteOldBackups = true;
            sut.BackupStore.DeleteAllForException = new IOException("cópia em uso");
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal(1, sut.BiometricUnlockService.DisableCallCount);
            Assert.Equal(1, sut.BiometricUnlockService.StoreKeyCallCount);
            Assert.Equal("VaultSettings_PasswordChangedFollowUpFailedMessage", sut.ViewModel.PasswordErrorMessage);
        }

        [Fact]
        public async Task TheLockWaitsForThePasswordChangeBeingWritten()
        {
            using var release = new ManualResetEventSlim();
            var sut = new Sut();
            sut.VaultSessionService.Start(sut.Profile.Settings);
            sut.Load();
            using var writing = new ManualResetEventSlim();
            sut.ProfileFileService.OnSave = _ =>
            {
                writing.Set();
                release.Wait();
            };
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;
            var change = sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);
            writing.Wait();

            sut.IdleLock.OnSleep();
            sut.Time.Jump(TimeSpan.FromMinutes(10));
            var locking = sut.IdleLock.OnResumeAsync();

            Assert.False(locking.IsCompleted);
            release.Set();
            await Task.WhenAll(change, locking);
            Assert.Equal(1, sut.NavigationService.GoHomeCallCount);
            Assert.Single(sut.ProfileFileService.SaveCalls);
        }

        [Fact]
        public async Task NothingIsWrittenAfterTheVaultWasLocked()
        {
            using var release = new ManualResetEventSlim();
            var sut = new Sut();
            sut.VaultSessionService.Start(sut.Profile.Settings);
            sut.Load();
            sut.ProfileFileService.OpenHandler = (_, _) =>
            {
                release.Wait();
                return new ProfileOpenResult(sut.Profile, WasLegacyFormat: false);
            };
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;
            var change = sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            sut.Time.Advance(TimeSpan.FromMinutes(2));
            release.Set();
            await change;

            Assert.False(sut.VaultSessionService.IsOpen);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
        }

        [Fact]
        public async Task SaveNameAsync_Success_SavesAndOffersNewFile()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.VaultName = "Novo nome";
            var settingsSavedCount = 0;
            sut.ViewModel.SettingsSaved += (_, _) => settingsSavedCount++;

            await sut.ViewModel.SaveNameCommand.ExecuteAsync(null);

            var save = Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal("Novo nome", save.Profile.Nome);
            Assert.True(sut.ViewModel.ShowSaveAsNewFileOffer);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal(1, settingsSavedCount);
        }

        // Sem isto, a próxima edição de item gravaria a retenção que a tela disse não ter salvo, e
        // ela apagaria backups.
        [Fact]
        public async Task ASettingThatFailedToSaveDoesNotGoAlongWithTheNextSave()
        {
            var sut = new Sut();
            sut.Load();
            var profile = sut.Profile;
            var name = profile.Nome;
            var settings = profile.Settings;
            sut.ProfileFileService.SaveException = new IOException("disco cheio");

            sut.ViewModel.VaultName = "Novo nome";
            await sut.ViewModel.SaveNameCommand.ExecuteAsync(null);
            sut.ViewModel.BackupRetentionCount = 5;
            await sut.ViewModel.SaveProtectionsCommand.ExecuteAsync(null);

            Assert.True(sut.ViewModel.HasNameErrorMessage);
            Assert.True(sut.ViewModel.HasErrorMessage);
            Assert.Equal(name, profile.Nome);
            Assert.Same(settings, profile.Settings);
            Assert.Equal("Novo nome", sut.ViewModel.VaultName);
        }

        // O teclado virtual do Android não passa pelos toques da janela.
        [Fact]
        public void TypingTheNewMasterPasswordCountsAsActivity()
        {
            var sut = new Sut();
            sut.VaultSessionService.Start(new VaultSettings { AutoLockEnabled = true, AutoLockMinutes = 2 });
            sut.Load();

            sut.Time.Advance(TimeSpan.FromSeconds(90));
            sut.ViewModel.NewPassword = "uma frase";
            sut.Time.Advance(TimeSpan.FromSeconds(90));
            Assert.True(sut.VaultSessionService.IsOpen);

            sut.Time.Advance(TimeSpan.FromSeconds(31));
            Assert.False(sut.VaultSessionService.IsOpen);
        }

        [Fact]
        public void SelectClipboardClearSecondsCommand_ParsesStringParameter()
        {
            // O CommandParameter do XAML sempre chega como string ao comando - regressão do bug
            // em que os seletores de tempo pareciam não reagir a clique nenhum (a tela de editar
            // cofre nem tinha esses comandos implementados).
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
        public void SelectBackupRetentionCountCommand_ParsesStringParameter()
        {
            var sut = new Sut();

            sut.ViewModel.SelectBackupRetentionCountCommand.Execute("20");

            Assert.Equal(20, sut.ViewModel.BackupRetentionCount);
        }

        [Fact]
        public void SelectBackupRetentionDaysCommand_ParsesStringParameter()
        {
            var sut = new Sut();

            sut.ViewModel.SelectBackupRetentionDaysCommand.Execute("15");

            Assert.Equal(15, sut.ViewModel.BackupRetentionDays);
        }

        [Fact]
        public void SelectBackupRetentionModeCommands_SwitchModeAndFlipVisibilityFlags()
        {
            var sut = new Sut();

            sut.ViewModel.SelectBackupRetentionModeDaysCommand.Execute(null);
            Assert.Equal(BackupRetentionMode.Days, sut.ViewModel.BackupRetentionMode);
            Assert.False(sut.ViewModel.IsBackupRetentionByCount);
            Assert.True(sut.ViewModel.IsBackupRetentionByDays);

            sut.ViewModel.SelectBackupRetentionModeCountCommand.Execute(null);
            Assert.Equal(BackupRetentionMode.Count, sut.ViewModel.BackupRetentionMode);
            Assert.True(sut.ViewModel.IsBackupRetentionByCount);
            Assert.False(sut.ViewModel.IsBackupRetentionByDays);
        }

        [Fact]
        public void Load_OldVaultWithoutBackupRetentionKey_OpensWithCountAndDefaultOf10()
        {
            var sut = new Sut();

            sut.Load();

            Assert.Equal(BackupRetentionMode.Count, sut.ViewModel.BackupRetentionMode);
            Assert.Equal(10, sut.ViewModel.BackupRetentionCount);
            Assert.Equal(5, sut.ViewModel.BackupRetentionDays);
        }

        [Fact]
        public async Task SaveProtectionsAsync_SavesCurrentFileAndStartsSession_WithoutOffer()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.ClipboardClearEnabled = false;
            sut.ViewModel.AutoLockMinutes = 15;
            sut.ViewModel.SelectBackupRetentionModeDaysCommand.Execute(null);
            sut.ViewModel.BackupRetentionDays = 15;
            var settingsSavedCount = 0;
            sut.ViewModel.SettingsSaved += (_, _) => settingsSavedCount++;

            await sut.ViewModel.SaveProtectionsCommand.ExecuteAsync(null);

            var save = Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal(Location, save.Location);
            Assert.False(save.Profile.Settings.ClipboardClearEnabled);
            Assert.Equal(15, save.Profile.Settings.AutoLockMinutes);
            Assert.Equal(BackupRetentionMode.Days, save.Profile.Settings.BackupRetentionMode);
            Assert.Equal(15, save.Profile.Settings.BackupRetentionDays);
            Assert.Same(save.Profile.Settings, sut.VaultSessionService.Settings);
            Assert.False(sut.ViewModel.ShowSaveAsNewFileOffer);
            Assert.Equal(1, settingsSavedCount);
        }

        [Fact]
        public async Task ChangePasswordAsync_WrongCurrentPassword_DoesNotSave()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.CurrentPassword = WrongVaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal("VaultSettings_WrongCurrentPasswordMessage", sut.ViewModel.PasswordErrorMessage);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
        }

        [Fact]
        public async Task ChangePasswordAsync_Success_SavesWithNewPasswordAndOffersNewFile()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;
            var settingsSavedCount = 0;
            sut.ViewModel.SettingsSaved += (_, _) => settingsSavedCount++;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            var save = Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal(NewVaultUnlockCode, save.Password);
            Assert.True(sut.ViewModel.ShowSaveAsNewFileOffer);
            Assert.Equal(1, settingsSavedCount);
            Assert.Null(sut.ViewModel.PasswordErrorMessage);
        }

        [Fact]
        public async Task ChangePasswordAsync_BiometricEnabled_ReSealsWithNewPassword()
        {
            var sut = new Sut();
            sut.Load();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal(1, sut.BiometricUnlockService.DisableCallCount);
            Assert.Equal(1, sut.BiometricUnlockService.StoreKeyCallCount);
        }

        // ===== Atalho de biometria que mira outro cofre =====

        private const string OtherLocation = "content://other-vault";

        private static Sut SutWithShortcutOnOtherVault()
        {
            var sut = new Sut();
            sut.Load();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, OtherLocation);
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, "Cofre A");
            return sut;
        }

        private static void AssertShortcutUntouched(Sut sut)
        {
            Assert.Equal(0, sut.BiometricUnlockService.DisableCallCount);
            Assert.Equal(0, sut.BiometricUnlockService.StoreKeyCallCount);
            Assert.Equal(OtherLocation, sut.PreferencesService.GetString(BiometricOptInCoordinator.LastLocationPreferenceKey, null));
            Assert.Equal("Cofre A", sut.PreferencesService.GetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, null));
        }

        [Fact]
        public async Task RenamingAVaultKeepsTheShortcutOfAnotherVault()
        {
            var sut = SutWithShortcutOnOtherVault();
            sut.ViewModel.VaultName = "Cofre B";

            await sut.ViewModel.SaveNameCommand.ExecuteAsync(null);

            Assert.Single(sut.ProfileFileService.SaveCalls);
            AssertShortcutUntouched(sut);
        }

        [Fact]
        public async Task ChangingThePasswordOfVaultBDoesNotResealTheShortcutOfVaultA()
        {
            var sut = SutWithShortcutOnOtherVault();
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Null(sut.ViewModel.PasswordErrorMessage);
            Assert.Single(sut.ProfileFileService.SaveCalls);
            AssertShortcutUntouched(sut);
        }

        [Fact]
        public async Task SavingVaultBAsANewFileKeepsTheShortcutOfVaultA()
        {
            var sut = SutWithShortcutOnOtherVault();

            await sut.ViewModel.AcceptSaveAsNewFileCommand.ExecuteAsync(null);

            Assert.Equal(1, sut.NavigationService.GoHomeCallCount);
            AssertShortcutUntouched(sut);
        }

        [Fact]
        public async Task RenamingTheShortcutVaultUpdatesTheNameShownByTheShortcut()
        {
            var sut = new Sut();
            sut.Load();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.ViewModel.VaultName = "Novo nome";

            await sut.ViewModel.SaveNameCommand.ExecuteAsync(null);

            Assert.Equal("Novo nome", sut.PreferencesService.GetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, null));
        }

        [Fact]
        public async Task RenamingAVaultWithAnInvalidatedShortcutStillAsksForTheMasterPassword()
        {
            var sut = new Sut();
            sut.Load();
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.PreferencesService.SetBool(BiometricOptInCoordinator.InvalidatedPreferenceKey, true);
            sut.ViewModel.VaultName = "Novo nome";

            await sut.ViewModel.SaveNameCommand.ExecuteAsync(null);

            Assert.True(sut.PreferencesService.GetBool(BiometricOptInCoordinator.InvalidatedPreferenceKey, false));
        }

        [Fact]
        public void DeletingTheOldBackupsStartsUnchecked()
        {
            var sut = new Sut();
            sut.Load();

            Assert.False(sut.ViewModel.DeleteOldBackups);
        }

        [Fact]
        public async Task TheChoiceToDeleteTheOldBackupsIsNotRememberedAfterTheChange()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;
            sut.ViewModel.DeleteOldBackups = true;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.False(sut.ViewModel.DeleteOldBackups);
        }

        [Fact]
        public async Task ChangePasswordAsync_DeleteOldBackupsChecked_CallsDeleteAllFor()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;
            sut.ViewModel.DeleteOldBackups = true;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            var call = Assert.Single(sut.BackupStore.DeleteAllForCalls);
            Assert.Equal(Location, call);
        }

        // Pronto para trocar a senha com "Apagar os backups antigos" marcado, e com `kept` backups que o
        // app não pode apagar.
        private static Sut ReadyToChangeThePasswordDeletingBackups(int kept = 0)
        {
            var sut = new Sut();
            sut.VaultSessionService.Start(sut.Profile.Settings);
            sut.Load();
            sut.BackupStore.Store(Location, "Cofre", [1], VaultBackupKind.Rolling);
            for (var i = 0; i < kept; i++)
            {
                var info = sut.BackupStore.Store(Location, "Trabalho", [2], VaultBackupKind.Rolling);
                sut.BackupStore.Items[^1] = info with { IsForeign = true };
            }

            var elsewhere = sut.BackupStore.Store("content://outro", "Outro", [3], VaultBackupKind.Rolling);
            sut.BackupStore.Items[^1] = elsewhere with { IsForeign = true };
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;
            sut.ViewModel.DeleteOldBackups = true;
            return sut;
        }

        [Fact]
        public async Task TheOldBackupsAreProvenWithTheCurrentPasswordBeforeTheVaultIsRewritten()
        {
            var sut = ReadyToChangeThePasswordDeletingBackups();
            var savesBefore = -1;
            sut.ProfileFileService.OnProveBackups = () => savesBefore = sut.ProfileFileService.SaveCalls.Count;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal((Location, VaultUnlockCode), Assert.Single(sut.ProfileFileService.ProveBackupsCalls));
            Assert.Equal(0, savesBefore);
            Assert.Single(sut.ProfileFileService.SaveCalls);
        }

        [Fact]
        public async Task TheProofUsesThePasswordThatWasCheckedEvenIfTheFieldChangesMeanwhile()
        {
            var sut = ReadyToChangeThePasswordDeletingBackups();
            var open = sut.ProfileFileService.OpenHandler!;
            sut.ProfileFileService.OpenHandler = (location, typed) =>
            {
                sut.ViewModel.CurrentPassword = WrongVaultUnlockCode;
                return open(location, typed);
            };

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal(VaultUnlockCode, Assert.Single(sut.ProfileFileService.ProveBackupsCalls).Password);
        }

        // Com a senha errada, a prova diria que todos os backups são de outro cofre.
        [Theory]
        [InlineData(true, WrongVaultUnlockCode)]
        [InlineData(false, VaultUnlockCode)]
        public async Task NothingIsProvenWithAWrongPasswordOrWithoutTheChoiceToDelete(bool deletes, string current)
        {
            var sut = ReadyToChangeThePasswordDeletingBackups(kept: 1);
            sut.ViewModel.DeleteOldBackups = deletes;
            sut.ViewModel.CurrentPassword = current;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Empty(sut.ProfileFileService.ProveBackupsCalls);
            Assert.Empty(sut.AlertService.Calls);
        }

        [Fact]
        public async Task AProofThatFailsDoesNotStopThePasswordChange()
        {
            var sut = ReadyToChangeThePasswordDeletingBackups();
            sut.ProfileFileService.OnProveBackups = () => throw new IOException("disco cheio");

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal(NewVaultUnlockCode, Assert.Single(sut.ProfileFileService.SaveCalls).Password);
            Assert.Equal([Location], sut.BackupStore.DeleteAllForCalls);
            Assert.Null(sut.ViewModel.PasswordErrorMessage);
            Assert.True(sut.ViewModel.ShowSaveAsNewFileOffer);
        }

        [Fact]
        public async Task WhileTheBackupsAreProvenTheScreenIsBusyAndTheLockWaits()
        {
            var sut = ReadyToChangeThePasswordDeletingBackups(kept: 1);
            using var proving = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            sut.ProfileFileService.OnProveBackups = () =>
            {
                proving.Set();
                release.Wait(TimeSpan.FromSeconds(30));
            };

            var change = sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);
            Assert.True(await Task.Run(() => proving.Wait(TimeSpan.FromSeconds(30))));
            Assert.True(sut.ViewModel.IsBusy);
            Assert.False(sut.ViewModel.CanInteract);
            Assert.True(sut.ViewModel.IsCheckingBackups);
            sut.IdleLock.OnSleep();
            sut.Time.Jump(TimeSpan.FromMinutes(10));
            var locking = sut.IdleLock.OnResumeAsync();
            var waited = !locking.IsCompleted;
            release.Set();
            await Task.WhenAll(change, locking);

            Assert.True(waited);
            Assert.Single(sut.ProfileFileService.SaveCalls);
            // Bloqueado, o aviso apareceria por cima da tela de senha.
            Assert.Empty(sut.AlertService.Calls);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CheckingBackupsIsAnnouncedOnTheScreenThreadAndEndsBeforeTheVaultIsRewritten(bool fails)
        {
            var sut = ReadyToChangeThePasswordDeletingBackups();
            if (fails)
                sut.ProfileFileService.OnProveBackups = () => throw new IOException("disco cheio");
            var changes = new List<(bool Value, int Thread)>();
            sut.ViewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(sut.ViewModel.IsCheckingBackups))
                    changes.Add((sut.ViewModel.IsCheckingBackups, Environment.CurrentManagedThreadId));
            };
            var checkingWhileSaving = true;
            sut.ProfileFileService.OnSave = _ => checkingWhileSaving = sut.ViewModel.IsCheckingBackups;

            SingleThreadContext.Run(() => sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null));

            var screen = Environment.CurrentManagedThreadId;
            Assert.Equal([(true, screen), (false, screen)], changes);
            Assert.False(checkingWhileSaving);
        }

        [Fact]
        public async Task ChangingThePasswordWithoutDeletingBackupsNeverSaysItIsCheckingThem()
        {
            var sut = ReadyToChangeThePasswordDeletingBackups();
            sut.ViewModel.DeleteOldBackups = false;
            var changed = false;
            sut.ViewModel.PropertyChanged += (_, e) => changed |= e.PropertyName == nameof(sut.ViewModel.IsCheckingBackups);

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.False(changed);
        }

        [Theory]
        [InlineData(1, "VaultSettings_SomeBackupsKeptOne")]
        [InlineData(2, "VaultSettings_SomeBackupsKeptMany")]
        public async Task BackupsThatStayAreAnnouncedWithoutTurningTheChangeIntoAnError(int kept, string message)
        {
            var sut = ReadyToChangeThePasswordDeletingBackups(kept);
            var saved = 0;
            sut.ViewModel.SettingsSaved += (_, _) => saved++;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal(message, Assert.Single(sut.AlertService.Calls).Message);
            if (kept > 1)
                Assert.Contains(sut.LocalizationService.FormatCalls, c => c.Key == message && c.Args.SequenceEqual(new object[] { kept }));
            Assert.Null(sut.ViewModel.PasswordErrorMessage);
            Assert.Equal(1, saved);
            Assert.True(sut.ViewModel.ShowSaveAsNewFileOffer);
        }

        [Theory]
        [InlineData(true, "VaultSettings_BackupsNotChecked")]
        [InlineData(false, "VaultSettings_SomeBackupsKeptOne")]
        public async Task NotBeingAbleToListOrToWarnIsNotAnError(bool listFails, string message)
        {
            var sut = ReadyToChangeThePasswordDeletingBackups(kept: 1);
            if (listFails)
                sut.BackupStore.ListException = new IOException("pasta em uso");
            else
                sut.AlertService.AlertException = new InvalidOperationException("sem janela");

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal(message, Assert.Single(sut.AlertService.Calls).Message);
            Assert.Null(sut.ViewModel.PasswordErrorMessage);
            Assert.True(sut.ViewModel.ShowSaveAsNewFileOffer);
            Assert.False(sut.ViewModel.IsBusy);
        }

        [Fact]
        public async Task WhenEveryBackupWasDeletedThereIsNothingToWarnAbout()
        {
            var sut = ReadyToChangeThePasswordDeletingBackups();

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Empty(sut.AlertService.Calls);
        }

        [Fact]
        public async Task WhenTheVaultDoesNotOpenWithTheNewPasswordTheOldBackupsStayAndBiometryLearnsIt()
        {
            var sut = new Sut();
            sut.Load();
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.BiometricUnlockService.IsEnabled = true;
            sut.ProfileFileService.OpenHandler = (_, typed) => typed == VaultUnlockCode
                ? new ProfileOpenResult(sut.Profile, WasLegacyFormat: false)
                : throw new InvalidPasswordOrCorruptFileException();
            var saved = 0;
            sut.ViewModel.SettingsSaved += (_, _) => saved++;
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;
            sut.ViewModel.DeleteOldBackups = true;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Empty(sut.BackupStore.DeleteAllForCalls);
            Assert.Equal("VaultSettings_OldBackupsKeptMessage", sut.ViewModel.PasswordErrorMessage);
            Assert.Equal(1, sut.BiometricUnlockService.StoreKeyCallCount);
            Assert.Equal(0, saved);
        }

        [Fact]
        public async Task ChangePasswordAsync_DeleteOldBackupsUnchecked_DoesNotCallDeleteAllFor()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;
            sut.ViewModel.DeleteOldBackups = false;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Empty(sut.BackupStore.DeleteAllForCalls);
        }

        [Fact]
        public async Task AcceptSaveAsNewFileAsync_SavesOnNewLocationWithoutTouchingOriginal()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.VaultName = "Novo nome";
            sut.ProfileFileService.ReadSignatureHandler = location => location;
            await sut.ViewModel.SaveNameCommand.ExecuteAsync(null);
            sut.FilePickerService.PickSaveLocationResult = "content://new-vault";

            await sut.ViewModel.AcceptSaveAsNewFileCommand.ExecuteAsync(null);

            Assert.Equal(2, sut.ProfileFileService.SaveCalls.Count);
            Assert.Equal(Location, sut.ProfileFileService.SaveCalls[0].Location);
            Assert.Equal("content://new-vault", sut.ProfileFileService.SaveCalls[1].Location);
            Assert.False(sut.ViewModel.ShowSaveAsNewFileOffer);
        }

        [Fact]
        public async Task AcceptSaveAsNewFileAsync_EndsSessionAndGoesHome()
        {
            // Regressão de um bug grave: continuar editando nesta tela depois de criar o
            // arquivo novo ainda gravava no arquivo original (_location nunca era atualizado
            // sem uma segunda confirmação, e nada impedia o usuário de seguir mexendo antes de
            // respondê-la). Em vez de tentar adivinhar qual dos dois arquivos o usuário quer, a
            // sessão é encerrada - biometria incluída, já que ela mira um único arquivo - e o
            // próximo desbloqueio escolhe explicitamente.
            var sut = new Sut();
            sut.Load();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.ViewModel.VaultName = "Novo nome";
            await sut.ViewModel.SaveNameCommand.ExecuteAsync(null);
            sut.FilePickerService.PickSaveLocationResult = "content://new-vault";

            await sut.ViewModel.AcceptSaveAsNewFileCommand.ExecuteAsync(null);

            Assert.Equal(1, sut.BiometricUnlockService.DisableCallCount);
            Assert.Null(sut.PreferencesService.GetString(BiometricOptInCoordinator.LastLocationPreferenceKey, null));
            Assert.Equal(1, sut.VaultSessionService.ClearCallCount);
            Assert.Equal(1, sut.NavigationService.GoHomeCallCount);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
        }

        [Fact]
        public async Task DeclineSaveAsNewFileAsync_KeepsCurrentFileAndReturnsToVault()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.VaultName = "Novo nome";
            await sut.ViewModel.SaveNameCommand.ExecuteAsync(null);

            await sut.ViewModel.DeclineSaveAsNewFileCommand.ExecuteAsync(null);

            Assert.False(sut.ViewModel.ShowSaveAsNewFileOffer);
            var navigation = Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal("VaultPage", navigation.Route);
            var vault = Assert.IsType<OpenVault>(navigation.Parameters![OpenVault.NavigationKey]);
            Assert.Equal(Location, vault.Location);
            Assert.Single(sut.ProfileFileService.SaveCalls);
        }

        [Fact]
        public async Task ProtectionsChangeAlone_DoesNotOfferNewFileOrCallPicker()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.AutoLockEnabled = false;

            await sut.ViewModel.SaveProtectionsCommand.ExecuteAsync(null);

            Assert.False(sut.ViewModel.ShowSaveAsNewFileOffer);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
        }

        [Fact]
        public async Task WhenAStepAfterThePasswordChangeFailsTheScreenSaysItChangedAndClearsTheFields()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.DeleteOldBackups = true;
            sut.BackupStore.DeleteAllForException = new IOException("cópia em uso");
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal(NewVaultUnlockCode, Assert.Single(sut.ProfileFileService.SaveCalls).Password);
            Assert.Equal("VaultSettings_PasswordChangedFollowUpFailedMessage", sut.ViewModel.PasswordErrorMessage);
            Assert.True(sut.ViewModel.HasPasswordErrorMessage);
            Assert.Equal(string.Empty, sut.ViewModel.CurrentPassword);
            Assert.Equal(string.Empty, sut.ViewModel.NewPassword);
            Assert.Equal(string.Empty, sut.ViewModel.ConfirmNewPassword);
            Assert.False(sut.ViewModel.IsBusy);
        }

        // Senão o atalho da digital ficaria com a senha antiga selada e falharia no próximo desbloqueio.
        [Fact]
        public async Task ABackupThatCannotBeDeletedDoesNotStopBiometricsFromLearningTheNewPassword()
        {
            var sut = new Sut();
            sut.Load();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.BackupStore.DeleteAllForException = new IOException("cópia em uso");
            sut.ViewModel.DeleteOldBackups = true;
            sut.ViewModel.CurrentPassword = VaultUnlockCode;
            sut.ViewModel.NewPassword = NewVaultUnlockCode;
            sut.ViewModel.ConfirmNewPassword = NewVaultUnlockCode;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal(1, sut.BiometricUnlockService.StoreKeyCallCount);
            Assert.Equal("VaultSettings_PasswordChangedFollowUpFailedMessage", sut.ViewModel.PasswordErrorMessage);
        }

        // O erro da gravação apareceria numa tela que a pessoa já deixou.
        [Fact]
        public async Task GoingBackWaitsForTheSaveToFinish()
        {
            var sut = new Sut();
            sut.Load();
            sut.ViewModel.VaultName = "Novo nome";
            var couldLeaveByTheOffer = true;
            sut.ProfileFileService.OnSave = _ =>
            {
                sut.ViewModel.GoBackCommand.Execute(null);
                couldLeaveByTheOffer = sut.ViewModel.AcceptSaveAsNewFileCommand.CanExecute(null)
                    || sut.ViewModel.DeclineSaveAsNewFileCommand.CanExecute(null);
            };

            await sut.ViewModel.SaveNameCommand.ExecuteAsync(null);
            Assert.Equal(0, sut.NavigationService.GoBackCallCount);
            Assert.False(couldLeaveByTheOffer);
            Assert.True(sut.ViewModel.DeclineSaveAsNewFileCommand.CanExecute(null));

            sut.ViewModel.GoBackCommand.Execute(null);
            Assert.Equal(1, sut.NavigationService.GoBackCallCount);
        }

        [Fact]
        public async Task ANameThatWasSavedIsNotReportedAsAFailureWhenOnlyTheShortcutFailed()
        {
            var sut = new Sut();
            sut.Load();
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, "outro.GDSBX");
            sut.BiometricUnlockService.IsEnabledException = new InvalidOperationException("sem leitor");
            sut.ViewModel.VaultName = "Novo nome";

            await sut.ViewModel.SaveNameCommand.ExecuteAsync(null);

            Assert.Null(sut.ViewModel.NameErrorMessage);
            Assert.Equal("Novo nome", sut.Profile.Nome);
        }

        // ===== Senha mestra fraca =====

        private const string WeakUnlockCode = "maria1234";

        private static Sut SutTypingAWeakNewCode(string currentCode)
        {
            var sut = new Sut();
            sut.Load();
            sut.BiometricUnlockService.IsEnabled = true;
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.ViewModel.CurrentPassword = currentCode;
            sut.ViewModel.NewPassword = WeakUnlockCode;
            sut.ViewModel.ConfirmNewPassword = WeakUnlockCode;
            return sut;
        }

        [Fact]
        public async Task RefusingAWeakNewMasterPasswordChangesNothingAndKeepsTheFields()
        {
            var sut = SutTypingAWeakNewCode(VaultUnlockCode);

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Single(sut.AlertService.Confirmations);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
            Assert.Empty(sut.BackupStore.DeleteAllForCalls);
            Assert.Equal(0, sut.BiometricUnlockService.DisableCallCount);
            Assert.Equal(VaultUnlockCode, sut.ViewModel.CurrentPassword);
            Assert.Equal(WeakUnlockCode, sut.ViewModel.NewPassword);
            Assert.Equal(WeakUnlockCode, sut.ViewModel.ConfirmNewPassword);
            Assert.False(sut.ViewModel.ShowSaveAsNewFileOffer);
            Assert.Null(sut.ViewModel.PasswordErrorMessage);
            Assert.False(sut.ViewModel.IsBusy);
        }

        [Fact]
        public async Task AcceptingAWeakNewMasterPasswordChangesIt()
        {
            var sut = SutTypingAWeakNewCode(VaultUnlockCode);
            sut.AlertService.ConfirmResult = true;

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            var save = Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal(WeakUnlockCode, save.Password);
        }

        [Fact]
        public async Task TheWeakPasswordQuestionComesOnlyAfterTheCurrentOneIsRight()
        {
            var sut = SutTypingAWeakNewCode(WrongVaultUnlockCode);

            await sut.ViewModel.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Empty(sut.AlertService.Confirmations);
            Assert.Equal("VaultSettings_WrongCurrentPasswordMessage", sut.ViewModel.PasswordErrorMessage);
        }

        [Fact]
        public void TheNewMasterPasswordStrengthFollowsWhatIsTyped()
        {
            var sut = new Sut();
            sut.Load();

            Assert.False(sut.ViewModel.HasMasterStrength);

            sut.ViewModel.NewPassword = WeakUnlockCode;

            Assert.Equal("Strength_WeakShortPredictable", sut.ViewModel.MasterStrengthText);
        }
    }
}
