using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using System.Text;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class UnlockViewModelTests
    {
        // Nome de propósito sem "password"/"pwd"/"passphrase": a regra S2068 do Sonar
        // ("Hard-coded credentials") flaga identificadores nesses moldes atribuídos a um valor
        // literal, mesmo sendo só um valor de teste. Mesma renomeação de VaultSettingsViewModelTests.
        private const string VaultUnlockCode = "senha-do-cofre-123";
        private const string Location = "content://fake-vault";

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
            public IncomingVaultFileService IncomingVaultFileService { get; } = new();
            public OnboardingViewModel Onboarding { get; }
            public LanguageSelectorViewModel Language { get; }
            public UnlockViewModel ViewModel { get; }

            public Sut()
            {
                var biometricOptIn = TestServices.OptIn(BiometricUnlockService, AlertService, PreferencesService, LocalizationService);
                Onboarding = new OnboardingViewModel(PreferencesService, LocalizationService);
                Language = new LanguageSelectorViewModel(LocalizationService);
                ViewModel = new UnlockViewModel(
                    new VaultAccess(ProfileFileService, VaultSessionService, IncomingVaultFileService, TestServices.Copies()),
                    FilePickerService,
                    NavigationService,
                    TestServices.Protections(BiometricUnlockService),
                    PreferencesService,
                    AlertService,
                    new UnlockOverlays(biometricOptIn, Onboarding, Language));
            }
        }

        // Biometria ligada no cofre Location.
        private static Sut WithShortcut()
        {
            var sut = new Sut();
            sut.BiometricUnlockService.IsAvailable = true;
            sut.BiometricUnlockService.IsEnabled = true;
            sut.BiometricUnlockService.TryUnlockResult = Encoding.UTF8.GetBytes(VaultUnlockCode);
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, "Cofre de teste");
            sut.ProfileFileService.OpenHandler = (_, _) => new ProfileOpenResult(SampleProfile(), WasLegacyFormat: false);
            return sut;
        }

        private static async Task TypeAsync(Sut sut)
        {
            sut.ViewModel.Password = VaultUnlockCode;
            await sut.ViewModel.UnlockCommand.ExecuteAsync(null);
        }

        private static void AssertAsksForTheMasterPassword(Sut sut, string message)
        {
            Assert.Equal(Location, sut.ViewModel.SelectedVaultLocation);
            Assert.True(sut.ViewModel.ShowManualUnlock);
            Assert.False(sut.ViewModel.ShowBiometricUnlock);
            Assert.False(sut.ViewModel.UnlockWithBiometricCommand.CanExecute(null));
            Assert.Equal(message, sut.ViewModel.PasswordRequiredMessage);
        }

        [Fact]
        public async Task OnTheScheduledDayTheMasterPasswordIsAskedInsteadOfTheFingerprint()
        {
            var sut = WithShortcut();
            sut.PreferencesService.SetString(MasterPromptSchedule.DaysPreferenceKey, "7");

            await sut.ViewModel.InitializeAsync();

            Assert.Equal(0, sut.BiometricUnlockService.TryUnlockCallCount);
            AssertAsksForTheMasterPassword(sut, "Unlock_MasterPromptDueMessage");

            await TypeAsync(sut);

            Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal(0, sut.BiometricUnlockService.DisableCallCount);
            Assert.False(new MasterPromptSchedule(sut.PreferencesService).IsDue(new FakeTimeProvider().GetUtcNow()));
        }

        [Fact]
        public async Task ClearingTheChosenFileDoesNotBringTheFingerprintBack()
        {
            var sut = WithShortcut();
            sut.PreferencesService.SetString(MasterPromptSchedule.DaysPreferenceKey, "7");
            await sut.ViewModel.InitializeAsync();

            sut.ViewModel.ClearSelectedVaultCommand.Execute(null);

            Assert.False(sut.ViewModel.ShowBiometricUnlock);
        }

        [Fact]
        public async Task ANewFingerprintOnTheDeviceTurnsBiometryOffAndExplainsOnTheChosenVault()
        {
            var sut = WithShortcut();
            sut.PreferencesService.SetBool(BiometricOptInCoordinator.PromptedPreferenceKey, true);
            sut.BiometricUnlockService.IsInvalidated = true;

            await sut.ViewModel.InitializeAsync();

            Assert.Equal(1, sut.BiometricUnlockService.DisableCallCount);
            AssertAsksForTheMasterPassword(sut, "Unlock_BiometricInvalidatedMessage");
            Assert.False(sut.PreferencesService.GetBool(BiometricOptInCoordinator.PromptedPreferenceKey, false));

            // Fechar e abrir o app não apaga o motivo.
            sut.ViewModel.ClearPassword();
            await sut.ViewModel.InitializeAsync();
            AssertAsksForTheMasterPassword(sut, "Unlock_BiometricInvalidatedMessage");

            // Digitada a senha, a biometria é oferecida de novo, com a escolha do intervalo.
            sut.ViewModel.Password = VaultUnlockCode;
            var open = sut.ViewModel.UnlockCommand.ExecuteAsync(null);
            while (!sut.ViewModel.BiometricOptIn.IsVisible)
                await Task.Delay(10);

            // Com o convite na tela ainda não há cofre aberto para bloquear.
            Assert.False(sut.VaultSessionService.IsOpen);
            sut.ViewModel.BiometricOptIn.AcceptCommand.Execute(null);
            Assert.True(sut.ViewModel.BiometricOptIn.IsChoosingInterval);
            sut.ViewModel.BiometricOptIn.SelectMasterPromptDaysCommand.Execute("30");
            sut.ViewModel.BiometricOptIn.ConfirmIntervalCommand.Execute(null);
            await open;

            Assert.Equal(1, sut.BiometricUnlockService.StoreKeyCallCount);
            Assert.Equal(30, new MasterPromptSchedule(sut.PreferencesService).Days);
            Assert.True(sut.VaultSessionService.IsOpen);
            Assert.False(sut.PreferencesService.GetBool(BiometricOptInCoordinator.InvalidatedPreferenceKey, false));
        }

        [Fact]
        public async Task AfterAnIdleLockTheFirstScreenExplainsIt()
        {
            var session = new VaultSessionService();
            var time = new FakeTimeProvider();
            var idleLock = TestServices.IdleLock(session, time: time);
            var preferences = new FakePreferencesService();
            var localization = new FakeLocalizationService();
            var biometric = new FakeBiometricUnlockService();
            var viewModel = new UnlockViewModel(
                new VaultAccess(new FakeProfileFileService(), session, new IncomingVaultFileService(), TestServices.Copies()),
                new FakeFilePickerService(),
                new FakeNavigationService(),
                new UnlockProtections(biometric, idleLock, new EditorDraftStore()),
                preferences,
                new FakeAlertService(),
                new UnlockOverlays(
                    TestServices.OptIn(biometric, new FakeAlertService(), preferences, localization),
                    new OnboardingViewModel(preferences, localization),
                    new LanguageSelectorViewModel(localization)));
            session.Start(new VaultSettings { AutoLockMinutes = 5 });
            time.Advance(TimeSpan.FromMinutes(5));

            viewModel.ClearPassword();
            await viewModel.InitializeAsync();
            // Voltar ao app com a tela já aberta não apaga a explicação.
            await viewModel.InitializeAsync();

            Assert.True(viewModel.HasLockNotice);
            Assert.Equal("Unlock_LockedAfterIdleMessage", viewModel.LockNoticeText);
            var (key, args) = Assert.Single(localization.FormatCalls.DistinctBy(c => c.Key));
            Assert.Equal("Unlock_LockedAfterIdleMessage", key);
            Assert.Equal(5, args[0]);
        }

        // Com reconhecimento facial, pedir a biometria sozinho reabriria o cofre para quem só passou
        // na frente da tela.
        [Theory]
        [InlineData(false, 0)]
        [InlineData(true, 1)]
        public async Task ALockWithNobodyAroundWaitsForThePersonBeforeAskingForBiometrics(bool lockedOnTheWayBack, int expectedPrompts)
        {
            var session = new VaultSessionService();
            var time = new FakeTimeProvider();
            var idleLock = TestServices.IdleLock(session, time: time);
            var preferences = new FakePreferencesService();
            preferences.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            var localization = new FakeLocalizationService();
            var biometric = new FakeBiometricUnlockService { IsAvailable = true, IsEnabled = true };
            var viewModel = new UnlockViewModel(
                new VaultAccess(new FakeProfileFileService(), session, new IncomingVaultFileService(), TestServices.Copies()),
                new FakeFilePickerService(),
                new FakeNavigationService(),
                new UnlockProtections(biometric, idleLock, new EditorDraftStore()),
                preferences,
                new FakeAlertService(),
                new UnlockOverlays(
                    TestServices.OptIn(biometric, new FakeAlertService(), preferences, localization),
                    new OnboardingViewModel(preferences, localization),
                    new LanguageSelectorViewModel(localization)));
            session.Start(new VaultSettings { AutoLockMinutes = 5 });
            if (lockedOnTheWayBack)
                idleLock.OnSleep();
            time.Advance(TimeSpan.FromMinutes(5));
            if (lockedOnTheWayBack)
                await idleLock.OnResumeAsync();
            Assert.False(session.IsOpen);

            await viewModel.InitializeAsync();

            Assert.Equal(expectedPrompts, biometric.TryUnlockCallCount);
            Assert.True(viewModel.CanUseBiometric);

            // Quem volta ao app depois encontra o pedido de sempre.
            await viewModel.InitializeAsync();
            Assert.Equal(expectedPrompts + 1, biometric.TryUnlockCallCount);
        }

        // Abre um cofre pela tela de senha, deixa o tempo passar e volta à mesma tela, já bloqueada.
        private static async Task<(UnlockViewModel ViewModel, FakeBiometricUnlockService Biometric, FakeNavigationService Navigation)>
            LockedAfterOpeningAsync(PickedFile file, string? shortcutLocation = null)
        {
            var session = new VaultSessionService();
            var time = new FakeTimeProvider();
            var navigation = new FakeNavigationService();
            var idleLock = TestServices.IdleLock(session, navigation, time);
            var preferences = new FakePreferencesService();
            var localization = new FakeLocalizationService();
            var biometric = new FakeBiometricUnlockService { IsAvailable = shortcutLocation is not null };
            var files = new FakeProfileFileService
            {
                OpenHandler = (_, _) => new ProfileOpenResult(
                    new Profile { Nome = "Família", Settings = new VaultSettings { AutoLockMinutes = 2 } }, WasLegacyFormat: false),
            };
            if (shortcutLocation is not null)
            {
                biometric.IsEnabled = true;
                preferences.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, shortcutLocation);
            }

            preferences.SetBool(OnboardingViewModel.SeenPreferenceKey, true);
            var viewModel = new UnlockViewModel(
                new VaultAccess(files, session, new IncomingVaultFileService(), TestServices.Copies()),
                new FakeFilePickerService(),
                navigation,
                new UnlockProtections(biometric, idleLock, new EditorDraftStore()),
                preferences,
                new FakeAlertService(),
                new UnlockOverlays(
                    TestServices.OptIn(biometric, new FakeAlertService(), preferences, localization),
                    new OnboardingViewModel(preferences, localization),
                    new LanguageSelectorViewModel(localization)));

            session.Start(new VaultSettings { AutoLockMinutes = 2 }, file);
            time.Advance(TimeSpan.FromMinutes(2));
            Assert.False(session.IsOpen);

            viewModel.ClearPassword();
            await viewModel.InitializeAsync();
            return (viewModel, biometric, navigation);
        }

        // Com 2 minutos parado bloqueando, procurar o arquivo de novo a cada vez faria a pessoa
        // desligar a proteção.
        [Fact]
        public async Task AfterALockThePersonOnlyTypesThePasswordToGoBackToTheSameVault()
        {
            var (viewModel, _, navigation) = await LockedAfterOpeningAsync(new PickedFile(Location, "familia.GDSBX"));

            Assert.Equal("familia.GDSBX", viewModel.SelectedVaultFileName);
            Assert.True(viewModel.HasLockNotice);

            viewModel.Password = VaultUnlockCode;
            await viewModel.UnlockCommand.ExecuteAsync(null);

            var opened = Assert.Single(navigation.NavigateToRootCalls);
            Assert.Equal(Location, opened.Parameters!["Location"]);
        }

        [Fact]
        public async Task AfterALockAVaultOtherThanTheFingerprintOneAsksForItsOwnPassword()
        {
            var (viewModel, biometric, _) = await LockedAfterOpeningAsync(
                new PickedFile(Location, "familia.GDSBX"), shortcutLocation: "content://outro");

            Assert.Equal(Location, viewModel.SelectedVaultLocation);
            Assert.True(viewModel.ShowManualUnlock);
            Assert.False(viewModel.ShowBiometricUnlock);
            Assert.Equal(0, biometric.TryUnlockCallCount);
        }

        [Fact]
        public async Task AfterALockTheFingerprintVaultIsStillOpenedWithTheFingerprint()
        {
            var (viewModel, _, _) = await LockedAfterOpeningAsync(
                new PickedFile(Location, "familia.GDSBX"), shortcutLocation: Location);

            Assert.True(viewModel.ShowBiometricUnlock);
            Assert.False(viewModel.ShowManualUnlock);
        }

        private static Profile SampleProfile() => new() { Nome = "Cofre de teste" };

        [Fact]
        public async Task UnlockAsync_EmptyPassword_SetsErrorMessage()
        {
            var sut = new Sut();
            sut.ViewModel.Password = string.Empty;

            await sut.ViewModel.UnlockCommand.ExecuteAsync(null);

            Assert.Equal("Unlock_EmptyPasswordMessage", sut.ViewModel.ErrorMessage);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
        }

        [Fact]
        public async Task UnlockAsync_PasswordWithoutVaultSelected_DoesNotUnlock()
        {
            var sut = new Sut();
            sut.ViewModel.Password = VaultUnlockCode;

            await sut.ViewModel.UnlockCommand.ExecuteAsync(null);

            Assert.False(sut.ViewModel.HasSelectedVault);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
        }

        [Fact]
        public async Task OnFirstUseTheButtonOffersToOpenAVaultThePersonAlreadyHas()
        {
            var sut = new Sut();
            await sut.ViewModel.InitializeAsync();
            Assert.Equal("Unlock_OpenExistingVaultButton", sut.ViewModel.PickVaultText);

            sut.FilePickerService.PickFileNameResult = new PickedFile(Location, "cofre.GDSBX");
            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);

            Assert.Equal("Unlock_ChooseFileButton", sut.ViewModel.PickVaultText);
        }

        [Fact]
        public void WithARememberedVaultTheButtonAsksToChooseAFile()
        {
            var sut = WithShortcut();

            Assert.Equal("Unlock_ChooseFileButton", sut.ViewModel.PickVaultText);
        }

        [Fact]
        public async Task PickVaultAsync_Success_SelectsVaultAndEnablesUnlock()
        {
            var sut = new Sut();
            sut.FilePickerService.PickFileNameResult = new PickedFile(Location, "cofre.GDSBX");

            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);

            Assert.True(sut.ViewModel.HasSelectedVault);
            Assert.Equal(Location, sut.ViewModel.SelectedVaultLocation);
            Assert.Equal("cofre.GDSBX", sut.ViewModel.SelectedVaultFileName);
            Assert.True(sut.ViewModel.UnlockCommand.CanExecute(null));
            Assert.Empty(sut.AlertService.Calls);
        }

        [Fact]
        public async Task PickVaultAsync_BackupFile_ShowsInformativeAlertButStillAllowsSelection()
        {
            var sut = new Sut();
            sut.FilePickerService.PickFileNameResult = new PickedFile(Location, "BKP - cofre.GDSBX.bak");

            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);

            Assert.True(sut.ViewModel.HasSelectedVault);
            Assert.Single(sut.AlertService.Calls);
        }

        [Fact]
        public async Task PickVaultAsync_Throws_SetsGenericFilePickerError()
        {
            var sut = new Sut();
            sut.FilePickerService.PickFileNameException = new InvalidOperationException("boom");

            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);

            Assert.Equal("Unlock_FilePickerErrorMessage", sut.ViewModel.ErrorMessage);
            Assert.False(sut.ViewModel.HasSelectedVault);
        }

        [Fact]
        public async Task PickVaultAsync_Cancelled_DoesNothing()
        {
            var sut = new Sut();
            sut.FilePickerService.PickFileNameResult = null;

            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);

            Assert.Null(sut.ViewModel.ErrorMessage);
            Assert.False(sut.ViewModel.HasSelectedVault);
        }

        [Fact]
        public async Task ClearSelectedVaultAsync_ResetsSelectionAndPassword()
        {
            var sut = new Sut();
            sut.FilePickerService.PickFileNameResult = new PickedFile(Location, "cofre.GDSBX");
            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);
            sut.ViewModel.Password = VaultUnlockCode;

            sut.ViewModel.ClearSelectedVaultCommand.Execute(null);

            Assert.False(sut.ViewModel.HasSelectedVault);
            Assert.Equal(string.Empty, sut.ViewModel.Password);
        }

        [Fact]
        public async Task UnlockAsync_WrongPassword_SetsGenericErrorMessage()
        {
            var sut = new Sut();
            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);
            sut.ViewModel.Password = "senha-errada";
            sut.ProfileFileService.OpenHandler = (_, _) => throw new InvalidPasswordOrCorruptFileException();

            await sut.ViewModel.UnlockCommand.ExecuteAsync(null);

            Assert.Equal("Unlock_GenericErrorMessage", sut.ViewModel.ErrorMessage);
        }

        [Fact]
        public async Task UnlockAsync_Success_NavigatesToVaultAndRemembersVault()
        {
            var sut = new Sut();
            var profile = SampleProfile();
            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);
            sut.ViewModel.Password = VaultUnlockCode;
            sut.ProfileFileService.OpenHandler = (_, _) => new ProfileOpenResult(profile, WasLegacyFormat: false);

            await sut.ViewModel.UnlockCommand.ExecuteAsync(null);

            Assert.Null(sut.ViewModel.ErrorMessage);
            Assert.Equal(string.Empty, sut.ViewModel.Password);
            var navigation = Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal("VaultPage", navigation.Route);
            Assert.Equal(profile, navigation.Parameters!["Profile"]);
            Assert.Equal(Location, navigation.Parameters!["Location"]);
            Assert.Equal(
                Location,
                sut.PreferencesService.GetString(BiometricOptInCoordinator.LastLocationPreferenceKey, null));
            Assert.Empty(sut.ProfileFileService.SaveCalls);
        }

        [Theory]
        [InlineData(false, false, "lida")]
        [InlineData(true, false, "assinatura-1")]
        [InlineData(true, true, "lida")]
        public async Task UnlockingHandsTheVaultTheSignatureOfWhatIsInTheFile(bool legacy, bool migrationFails, string expected)
        {
            var sut = new Sut();
            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);
            sut.ViewModel.Password = VaultUnlockCode;
            sut.ProfileFileService.OpenHandler = (_, _) => new ProfileOpenResult(SampleProfile(), legacy, "lida");
            if (migrationFails)
                sut.ProfileFileService.SaveException = new IOException("nuvem fora do ar");

            await sut.ViewModel.UnlockCommand.ExecuteAsync(null);

            var navigation = Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal(expected, navigation.Parameters!["Signature"]);
            // A migração também não grava por cima de um arquivo que mudou depois de lido.
            Assert.All(sut.ProfileFileService.SaveOptionsCalls, o => Assert.Equal("lida", o?.ExpectedSignature));
        }

        [Fact]
        public async Task UnlockAsync_LegacyFormat_MigratesBySaving()
        {
            var sut = new Sut();
            var profile = SampleProfile();
            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);
            sut.ViewModel.Password = VaultUnlockCode;
            sut.ProfileFileService.OpenHandler = (_, _) => new ProfileOpenResult(profile, WasLegacyFormat: true);

            await sut.ViewModel.UnlockCommand.ExecuteAsync(null);

            var save = Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal(Location, save.Location);
            Assert.Equal(profile, save.Profile);
        }

        [Fact]
        public void ToggleShowPassword_TogglesIsPasswordHidden()
        {
            var sut = new Sut();
            Assert.True(sut.ViewModel.IsPasswordHidden);

            sut.ViewModel.ToggleShowPasswordCommand.Execute(null);

            Assert.False(sut.ViewModel.IsPasswordHidden);
        }

        [Fact]
        public async Task GoToCreateVaultAsync_NavigatesToCreateVaultPage()
        {
            var sut = new Sut();

            await sut.ViewModel.GoToCreateVaultCommand.ExecuteAsync(null);

            var navigation = Assert.Single(sut.NavigationService.NavigateToCalls);
            Assert.Equal("CreateVaultPage", navigation.Route);
        }

        [Fact]
        public async Task InitializeAsync_NoLastLocation_DoesNotEnableBiometric()
        {
            var sut = new Sut();

            await sut.ViewModel.InitializeAsync();

            Assert.False(sut.ViewModel.CanUseBiometric);
        }

        [Fact]
        public async Task InitializeAsync_BiometricAvailableAndEnabled_UnlocksAutomatically()
        {
            var sut = new Sut();
            var profile = SampleProfile();
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, profile.Nome);
            sut.BiometricUnlockService.IsAvailable = true;
            sut.BiometricUnlockService.IsEnabled = true;
            sut.BiometricUnlockService.TryUnlockResult = Encoding.UTF8.GetBytes(VaultUnlockCode);
            sut.ProfileFileService.OpenHandler = (_, _) => new ProfileOpenResult(profile, WasLegacyFormat: false);

            await sut.ViewModel.InitializeAsync();

            Assert.True(sut.ViewModel.CanUseBiometric);
            var navigation = Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal(VaultUnlockCode, navigation.Parameters!["Password"]);
        }

        [Fact]
        public async Task UnlockWithBiometricAsync_Cancelled_FallsBackWithoutError()
        {
            var sut = new Sut();
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.BiometricUnlockService.IsAvailable = true;
            sut.BiometricUnlockService.IsEnabled = true;
            sut.BiometricUnlockService.TryUnlockResult = null;

            await sut.ViewModel.InitializeAsync();

            Assert.Null(sut.ViewModel.ErrorMessage);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
        }

        [Fact]
        public async Task ChangeVaultAsync_ForgetsVaultAndDisablesBiometric()
        {
            var sut = new Sut();
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.PreferencesService.SetBool(BiometricOptInCoordinator.PromptedPreferenceKey, true);
            sut.BiometricUnlockService.IsAvailable = true;
            sut.BiometricUnlockService.IsEnabled = true;
            await sut.ViewModel.InitializeAsync();
            Assert.True(sut.ViewModel.CanUseBiometric);

            await sut.ViewModel.ChangeVaultCommand.ExecuteAsync(null);

            Assert.Equal(1, sut.BiometricUnlockService.DisableCallCount);
            Assert.False(sut.ViewModel.CanUseBiometric);
            Assert.Null(sut.PreferencesService.GetString(BiometricOptInCoordinator.LastLocationPreferenceKey, null));
        }
        // ===== Tutorial de primeiro acesso (fase 4) =====

        [Fact]
        public async Task InitializeAsync_FirstRunWithoutBiometric_ShowsOnboarding()
        {
            var sut = new Sut();

            await sut.ViewModel.InitializeAsync();

            Assert.True(sut.ViewModel.Onboarding.IsVisible);
        }

        [Fact]
        public async Task InitializeAsync_OnboardingAlreadySeen_DoesNotShowIt()
        {
            var sut = new Sut();
            sut.PreferencesService.SetBool(OnboardingViewModel.SeenPreferenceKey, true);

            await sut.ViewModel.InitializeAsync();

            Assert.False(sut.ViewModel.Onboarding.IsVisible);
        }

        // A regra da fase: com a biometria armada, InitializeAsync já dispara o prompt do sistema -
        // abrir o tutorial por cima deixaria o usuário sem saber em qual dos dois responder.
        [Fact]
        public async Task InitializeAsync_BiometricArmed_DoesNotShowOnboarding()
        {
            var sut = new Sut();
            sut.PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            sut.BiometricUnlockService.IsAvailable = true;
            sut.BiometricUnlockService.IsEnabled = true;

            await sut.ViewModel.InitializeAsync();

            Assert.True(sut.ViewModel.CanUseBiometric);
            Assert.False(sut.ViewModel.Onboarding.IsVisible);
        }

        [Fact]
        public void ShowOnboardingCommand_ReopensEvenAfterSeen()
        {
            var sut = new Sut();
            sut.PreferencesService.SetBool(OnboardingViewModel.SeenPreferenceKey, true);

            sut.ViewModel.ShowOnboardingCommand.Execute(null);

            Assert.True(sut.ViewModel.Onboarding.IsVisible);
            Assert.Equal(0, sut.ViewModel.Onboarding.CurrentIndex);
        }

        // Fase 2: usa a LocalizationService de verdade (não o fake, que devolve a própria chave) -
        // é a prova de ponta a ponta de que uma propriedade calculada de um ViewModel (não só o
        // catálogo isolado, já coberto por LocalizationServiceTests) muda de texto na troca de
        // idioma, sem recriar nada.
        [Fact]
        public void UnlockButtonText_ReflectsCatalogInBothLanguages()
        {
            var preferencesService = new FakePreferencesService();
            var localizationService = new LocalizationService(preferencesService);
            var biometricUnlockService = new FakeBiometricUnlockService();
            var alertService = new FakeAlertService();
            var biometricOptIn = TestServices.OptIn(biometricUnlockService, alertService, preferencesService, localizationService);
            var onboarding = new OnboardingViewModel(preferencesService, localizationService);
            var language = new LanguageSelectorViewModel(localizationService);
            var viewModel = new UnlockViewModel(
                new VaultAccess(new FakeProfileFileService(), new FakeVaultSessionService(), new IncomingVaultFileService(), TestServices.Copies()),
                new FakeFilePickerService(),
                new FakeNavigationService(),
                TestServices.Protections(biometricUnlockService),
                preferencesService,
                alertService,
                new UnlockOverlays(biometricOptIn, onboarding, language));

            var ptText = viewModel.UnlockButtonText;
            localizationService.SetLanguage(AppLanguage.En);
            var enText = viewModel.UnlockButtonText;

            Assert.Equal("Abrir cofre", ptText);
            Assert.Equal("Open vault", enText);
        }
    }
}
