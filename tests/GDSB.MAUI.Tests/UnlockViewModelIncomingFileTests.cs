using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using System.Text;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // Compatibilidade decidida pelo conteúdo e arquivo recebido de fora do app ("Abrir com").
    public class UnlockViewModelIncomingFileTests
    {
        // Nome sem "password"/"pwd": ver UnlockViewModelTests (S2068).
        private const string VaultUnlockCode = "senha-do-cofre-123";
        private const string ShortcutLocation = "content://vault-a";
        private const string ShortcutName = "Cofre A";
        private const string OtherLocation = "content://vault-b";

        private sealed class Sut
        {
            public FakeProfileFileService ProfileFileService { get; } = new();
            public FakeFilePickerService FilePickerService { get; } = new();
            public FakeNavigationService NavigationService { get; } = new();
            public InterruptibleNavigationService Navigation { get; }
            public FakeBiometricUnlockService BiometricUnlockService { get; } = new();
            public FakePreferencesService PreferencesService { get; } = new();
            public FakeAlertService AlertService { get; } = new();
            public FakeVaultSessionService VaultSessionService { get; } = new();
            public FakeLocalizationService LocalizationService { get; } = new();
            public IncomingVaultFileService IncomingVaultFileService { get; } = new();
            public UnlockViewModel ViewModel { get; }

            public Sut()
            {
                Navigation = new InterruptibleNavigationService(NavigationService);
                var biometricOptIn = TestServices.OptIn(BiometricUnlockService, AlertService, PreferencesService, LocalizationService);
                ViewModel = new UnlockViewModel(
                    new VaultAccess(ProfileFileService, VaultSessionService, IncomingVaultFileService, TestServices.Copies()),
                    FilePickerService,
                    Navigation,
                    TestServices.Protections(BiometricUnlockService),
                    PreferencesService,
                    AlertService,
                    new UnlockOverlays(
                        biometricOptIn,
                        new OnboardingViewModel(PreferencesService, LocalizationService),
                        new LanguageSelectorViewModel(LocalizationService)));

                ProfileFileService.OpenHandler = (_, _) =>
                    new ProfileOpenResult(new Profile { Nome = "Cofre B" }, WasLegacyFormat: false);
            }

            // Atalho de biometria ligado no cofre A.
            public void EnableShortcut()
            {
                PreferencesService.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, ShortcutLocation);
                PreferencesService.SetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, ShortcutName);
                BiometricUnlockService.IsAvailable = true;
                BiometricUnlockService.IsEnabled = true;
            }

            public Task ReceiveAsync(PickedFile file)
            {
                IncomingVaultFileService.Publish(file);
                return ViewModel.InitializeAsync();
            }

            public async Task PickAndUnlockAsync(PickedFile file)
            {
                FilePickerService.PickFileNameResult = file;
                await ViewModel.PickVaultCommand.ExecuteAsync(null);
                await UnlockAsync();
            }

            public async Task UnlockAsync()
            {
                ViewModel.Password = VaultUnlockCode;
                // Com prazo: um convite de biometria indevido ficaria esperando resposta para sempre.
                await ViewModel.UnlockCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
            }

            public string? RememberedLocation =>
                PreferencesService.GetString(BiometricOptInCoordinator.LastLocationPreferenceKey, null);

            public void AssertFormatted(string key, string fileName) =>
                Assert.Contains(LocalizationService.FormatCalls, c => c.Key == key && c.Args.Contains(fileName));
        }

        [Fact]
        public async Task AFileSentBackForItsPasswordAsksForItEvenWhenTheFingerprintOpensIt()
        {
            var sut = new Sut();
            sut.EnableShortcut();

            await sut.ReceiveAsync(new PickedFile(ShortcutLocation, ShortcutName, RequiresPassword: true));

            Assert.Equal(ShortcutLocation, sut.ViewModel.SelectedVaultLocation);
            Assert.True(sut.ViewModel.ShowManualUnlock);
            Assert.False(sut.ViewModel.ShowBiometricUnlock);
            Assert.Equal(0, sut.BiometricUnlockService.TryUnlockCallCount);
        }

        [Fact]
        public async Task AFileSentBackForItsPasswordWaitsForTheHomeScreenWithoutAWarning()
        {
            var sut = new Sut();
            var file = new PickedFile(ShortcutLocation, ShortcutName, RequiresPassword: true);
            sut.IncomingVaultFileService.Publish(file);

            await sut.ViewModel.NotifyIncomingWhileVaultOpenAsync();

            Assert.Same(file, sut.IncomingVaultFileService.Pending);
            Assert.Empty(sut.AlertService.Calls);
        }

        // Deixa algo acontecer antes de a navegação para a raiz concluir.
        private sealed class InterruptibleNavigationService(INavigationService inner) : INavigationService
        {
            public Func<Task>? BeforeRootNavigationCompletes { get; set; }

            public async Task NavigateToRootAsync(string route, IDictionary<string, object>? parameters = null)
            {
                await inner.NavigateToRootAsync(route, parameters);
                if (BeforeRootNavigationCompletes is { } interruption)
                    await interruption();
            }

            public Task NavigateToAsync(string route, IDictionary<string, object>? parameters = null) =>
                inner.NavigateToAsync(route, parameters);

            public Task GoHomeAsync() => inner.GoHomeAsync();

            public Task GoBackAsync() => inner.GoBackAsync();
        }

        private static PickedFile ReceivedFile(string name = "recebido.GDSBX") => new(OtherLocation, name);

        // ===== Seleção pelo conteúdo =====

        [Theory]
        [InlineData(VaultFileKind.CurrentV2)]
        [InlineData(VaultFileKind.LegacyV1)]
        public async Task AFileWithAStrangeNameIsAcceptedWhenItsContentIsAVault(VaultFileKind kind)
        {
            var sut = new Sut();
            sut.ProfileFileService.InspectHandler = _ => kind;
            sut.FilePickerService.PickFileNameResult = new PickedFile(OtherLocation, "video.ts");

            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);

            Assert.Equal(OtherLocation, sut.ViewModel.SelectedVaultLocation);
            Assert.Equal("video.ts", sut.ViewModel.SelectedVaultFileName);
            Assert.Null(sut.ViewModel.ErrorMessage);
            Assert.Empty(sut.AlertService.Calls);
        }

        [Theory]
        [InlineData(VaultFileKind.NotAVault, "Unlock_FileNotAVaultMessage")]
        [InlineData(VaultFileKind.Truncated, "Unlock_FileTruncatedMessage")]
        [InlineData(VaultFileKind.Empty, "Unlock_FileEmptyMessage")]
        [InlineData(VaultFileKind.NewerVersion, "Unlock_FileNewerVersionMessage")]
        public async Task EachIncompatibleFileGetsItsOwnMessageAndIsNotSelected(VaultFileKind kind, string expectedKey)
        {
            var sut = new Sut();
            sut.ProfileFileService.InspectHandler = _ => kind;

            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);

            Assert.Equal(expectedKey, sut.ViewModel.ErrorMessage);
            Assert.False(sut.ViewModel.HasSelectedVault);
            sut.AssertFormatted(expectedKey, "cofre.GDSBX");
        }

        [Fact]
        public async Task AFileThatCannotBeReadShowsTheReadErrorAndIsNotSelected()
        {
            var sut = new Sut();
            sut.ProfileFileService.InspectHandler = _ => throw new IOException();

            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);

            Assert.Equal("Unlock_FileReadErrorMessage", sut.ViewModel.ErrorMessage);
            Assert.False(sut.ViewModel.HasSelectedVault);
            Assert.False(sut.ViewModel.IsBusy);
        }

        [Fact]
        public async Task TheScreenShowsItIsBusyWhileTheFileIsBeingRead()
        {
            var sut = new Sut();
            var busyWhileReading = false;
            sut.ProfileFileService.InspectHandler = _ =>
            {
                busyWhileReading = sut.ViewModel.IsBusy;
                return VaultFileKind.CurrentV2;
            };

            await sut.ViewModel.PickVaultCommand.ExecuteAsync(null);

            Assert.True(busyWhileReading);
            Assert.False(sut.ViewModel.IsBusy);
        }

        [Fact]
        public async Task AReadOnlyFileIsSelectedAndThePersonIsWarned()
        {
            var sut = new Sut();

            await sut.ReceiveAsync(ReceivedFile() with { CanWrite = false });

            Assert.True(sut.ViewModel.HasSelectedVault);
            var alert = Assert.Single(sut.AlertService.Calls);
            Assert.Equal("Unlock_ReadOnlyFileTitle", alert.Title);
            sut.AssertFormatted("Unlock_ReadOnlyFileMessage", "recebido.GDSBX");
        }

        // ===== Erros na hora de abrir =====

        [Theory]
        [InlineData(typeof(IOException), "Unlock_FileReadErrorMessage")]
        [InlineData(typeof(UnauthorizedAccessException), "Unlock_FileReadErrorMessage")]
        [InlineData(typeof(InvalidPasswordOrCorruptFileException), "Unlock_GenericErrorMessage")]
        [InlineData(typeof(InvalidOperationException), "Unlock_GenericErrorMessage")]
        public async Task OpeningExplainsReadFailuresAndKeepsTheRestGeneric(Type failure, string expectedKey)
        {
            var sut = new Sut();
            sut.ProfileFileService.OpenHandler = (_, _) => throw (Exception)Activator.CreateInstance(failure)!;

            await sut.PickAndUnlockAsync(ReceivedFile());

            Assert.Equal(expectedKey, sut.ViewModel.ErrorMessage);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
        }

        [Fact]
        public async Task AFileThatBecameIncompleteAfterBeingChosenSaysSoWhenOpening()
        {
            var sut = new Sut();
            sut.ProfileFileService.OpenHandler = (_, _) => throw new IncompatibleVaultFileException(VaultFileKind.Truncated);

            await sut.PickAndUnlockAsync(ReceivedFile());

            Assert.Equal("Unlock_FileTruncatedMessage", sut.ViewModel.ErrorMessage);
            sut.AssertFormatted("Unlock_FileTruncatedMessage", "recebido.GDSBX");
        }

        [Fact]
        public async Task ABiometricUnlockThatCannotReadTheFileNamesTheRememberedVault()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            sut.BiometricUnlockService.TryUnlockResult = Encoding.UTF8.GetBytes(VaultUnlockCode);
            sut.ProfileFileService.OpenHandler = (_, _) => throw new IOException();

            await sut.ViewModel.InitializeAsync();

            Assert.Equal("Unlock_FileReadErrorMessage", sut.ViewModel.ErrorMessage);
            sut.AssertFormatted("Unlock_FileReadErrorMessage", ShortcutName);
        }

        [Fact]
        public async Task AnOldVaultStillOpensWhenItCannotBeRewrittenInTheNewFormat()
        {
            var sut = new Sut();
            sut.ProfileFileService.OpenHandler = (_, _) =>
                new ProfileOpenResult(new Profile { Nome = "Antigo" }, WasLegacyFormat: true);
            sut.ProfileFileService.SaveException = new UnauthorizedAccessException();

            await sut.PickAndUnlockAsync(ReceivedFile());

            Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Null(sut.ViewModel.ErrorMessage);
            var alert = Assert.Single(sut.AlertService.Calls);
            Assert.Equal("Unlock_MigrationFailedMessage", alert.Message);
        }

        [Fact]
        public async Task AnOldReadOnlyVaultOpensWithoutBeingRewrittenOrWarnedAgain()
        {
            var sut = new Sut();
            sut.ProfileFileService.OpenHandler = (_, _) =>
                new ProfileOpenResult(new Profile { Nome = "Antigo" }, WasLegacyFormat: true);

            await sut.ReceiveAsync(ReceivedFile() with { CanWrite = false });
            await sut.UnlockAsync();

            Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
            var alert = Assert.Single(sut.AlertService.Calls);
            Assert.Equal("Unlock_ReadOnlyFileTitle", alert.Title);
        }

        // ===== Arquivo recebido de fora =====

        [Fact]
        public async Task AReceivedFileIsChosenWithoutAskingForTheFingerprintOfAnotherVault()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            var changed = new List<string?>();
            sut.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            await sut.ReceiveAsync(ReceivedFile());

            Assert.Equal(OtherLocation, sut.ViewModel.SelectedVaultLocation);
            Assert.True(sut.ViewModel.IsUsingIncomingFile);
            Assert.True(sut.ViewModel.ShowManualUnlock);
            Assert.False(sut.ViewModel.ShowBiometricUnlock);
            Assert.Equal(0, sut.BiometricUnlockService.TryUnlockCallCount);
            Assert.Null(sut.IncomingVaultFileService.Pending);
            Assert.Contains(nameof(UnlockViewModel.ShowBiometricUnlock), changed);
            Assert.Contains(nameof(UnlockViewModel.ShowManualUnlock), changed);
        }

        [Fact]
        public async Task OpeningTheAppFromAFileDoesNotShowTheTutorialOnTop()
        {
            var sut = new Sut();

            await sut.ReceiveAsync(ReceivedFile());

            Assert.False(sut.ViewModel.Onboarding.IsVisible);
        }

        [Fact]
        public async Task ComingBackToTheAppKeepsTheReceivedFileAndWhatWasTyped()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            await sut.ReceiveAsync(ReceivedFile());
            sut.ViewModel.Password = VaultUnlockCode;

            await sut.ViewModel.InitializeAsync();

            Assert.Equal(OtherLocation, sut.ViewModel.SelectedVaultLocation);
            Assert.Equal(VaultUnlockCode, sut.ViewModel.Password);
            Assert.Equal(0, sut.BiometricUnlockService.TryUnlockCallCount);
        }

        [Fact]
        public async Task ANewerReceivedFileReplacesTheOneOnScreen()
        {
            var sut = new Sut();
            await sut.ReceiveAsync(ReceivedFile("primeiro.GDSBX"));

            await sut.ReceiveAsync(new PickedFile("content://vault-c", "segundo.GDSBX"));

            Assert.Equal("segundo.GDSBX", sut.ViewModel.SelectedVaultFileName);
            Assert.True(sut.ViewModel.IsUsingIncomingFile);
        }

        [Fact]
        public async Task AFileArrivingWhileAnotherIsBeingReadWins()
        {
            var sut = new Sut();
            sut.ProfileFileService.InspectHandler = location =>
            {
                if (location == OtherLocation)
                    sut.IncomingVaultFileService.Publish(new PickedFile("content://vault-c", "segundo.GDSBX"));
                return VaultFileKind.CurrentV2;
            };

            await sut.ReceiveAsync(ReceivedFile());

            Assert.Equal("segundo.GDSBX", sut.ViewModel.SelectedVaultFileName);
            Assert.Null(sut.IncomingVaultFileService.Pending);
        }

        [Fact]
        public async Task ChangingTheReceivedFileBringsTheShortcutBack()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            await sut.ReceiveAsync(ReceivedFile());

            sut.ViewModel.ClearSelectedVaultCommand.Execute(null);

            Assert.False(sut.ViewModel.IsUsingIncomingFile);
            Assert.False(sut.ViewModel.HasSelectedVault);
            Assert.True(sut.ViewModel.ShowBiometricUnlock);
            Assert.False(sut.ViewModel.ShowManualUnlock);
        }

        // UnlockPage.OnAppearing: ClearPassword e depois InitializeAsync.
        [Fact]
        public async Task ComingBackFromTheVaultRestoresTheUsualBiometricFlow()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            await sut.ReceiveAsync(ReceivedFile());
            await sut.UnlockAsync();

            sut.ViewModel.ClearPassword();
            await sut.ViewModel.InitializeAsync();

            Assert.False(sut.ViewModel.IsUsingIncomingFile);
            Assert.Equal(1, sut.BiometricUnlockService.TryUnlockCallCount);
        }

        [Fact]
        public async Task AnIncompatibleReceivedFileShowsTheErrorOnTheUsualScreen()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            sut.ProfileFileService.InspectHandler = _ => VaultFileKind.NotAVault;

            await sut.ReceiveAsync(ReceivedFile("foto.jpg"));

            Assert.Equal("Unlock_FileNotAVaultMessage", sut.ViewModel.ErrorMessage);
            Assert.False(sut.ViewModel.IsUsingIncomingFile);
            Assert.False(sut.ViewModel.HasSelectedVault);
            Assert.True(sut.ViewModel.ShowBiometricUnlock);
            Assert.Equal(0, sut.BiometricUnlockService.TryUnlockCallCount);
        }

        [Fact]
        public async Task ReceivingTheShortcutVaultAsksForTheFingerprintAsUsual()
        {
            var sut = new Sut();
            sut.EnableShortcut();

            await sut.ReceiveAsync(new PickedFile(ShortcutLocation, "cofre-a.GDSBX"));

            Assert.Equal(1, sut.BiometricUnlockService.TryUnlockCallCount);
            Assert.False(sut.ViewModel.IsUsingIncomingFile);
            Assert.True(sut.ViewModel.ShowBiometricUnlock);
            Assert.Null(sut.IncomingVaultFileService.Pending);
        }

        [Fact]
        public async Task AFileArrivingDuringTheFingerprintPromptShowsUpWhenThePromptIsCancelled()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            sut.BiometricUnlockService.OnTryUnlock = () => sut.IncomingVaultFileService.Publish(ReceivedFile());

            await sut.ViewModel.InitializeAsync();

            Assert.Equal(OtherLocation, sut.ViewModel.SelectedVaultLocation);
            Assert.True(sut.ViewModel.IsUsingIncomingFile);
        }

        // ===== Arquivo recebido durante o prompt de biometria =====

        [Fact]
        public async Task AnAcceptedFingerprintDoesNotOpenTheShortcutVaultWhenAnotherFileArrivedMeanwhile()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            var secret = Encoding.UTF8.GetBytes(VaultUnlockCode);
            sut.BiometricUnlockService.TryUnlockResult = secret;
            sut.BiometricUnlockService.OnTryUnlock = () => sut.IncomingVaultFileService.Publish(ReceivedFile());
            var openCount = 0;
            sut.ProfileFileService.OpenHandler = (_, _) =>
            {
                openCount++;
                return new ProfileOpenResult(new Profile { Nome = ShortcutName }, WasLegacyFormat: false);
            };

            await sut.ViewModel.InitializeAsync();

            Assert.Equal(0, openCount);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal(OtherLocation, sut.ViewModel.SelectedVaultLocation);
            Assert.True(sut.ViewModel.IsUsingIncomingFile);
            Assert.True(sut.ViewModel.ShowManualUnlock);
            Assert.Null(sut.IncomingVaultFileService.Pending);
            Assert.False(sut.ViewModel.IsBusy);
            Assert.All(secret, b => Assert.Equal(0, b));
        }

        [Fact]
        public async Task AnAcceptedFingerprintOpensTheShortcutVaultWhenThatIsTheFileThatArrived()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            var secret = Encoding.UTF8.GetBytes(VaultUnlockCode);
            sut.BiometricUnlockService.TryUnlockResult = secret;
            sut.BiometricUnlockService.OnTryUnlock = () =>
                sut.IncomingVaultFileService.Publish(new PickedFile(ShortcutLocation, "cofre-a.GDSBX"));

            await sut.ViewModel.InitializeAsync();

            var navigation = Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal(ShortcutLocation, navigation.Parameters!["Location"]);
            Assert.Equal(VaultUnlockCode, navigation.Parameters!["Password"]);
            Assert.Null(sut.IncomingVaultFileService.Pending);
            Assert.Empty(sut.AlertService.Calls);
            Assert.All(secret, b => Assert.Equal(0, b));
        }

        // ===== Arquivo recebido enquanto o cofre abre =====

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AFileArrivingWhileTheVaultOpensIsAnnouncedAfterwardsAndKeptWaiting(bool byFingerprint)
        {
            var sut = new Sut();
            sut.ProfileFileService.OpenHandler = (_, _) =>
            {
                sut.IncomingVaultFileService.Publish(new PickedFile("content://vault-c", "segundo.GDSBX"));
                return new ProfileOpenResult(new Profile { Nome = ShortcutName }, WasLegacyFormat: false);
            };

            if (byFingerprint)
            {
                sut.EnableShortcut();
                sut.BiometricUnlockService.TryUnlockResult = Encoding.UTF8.GetBytes(VaultUnlockCode);
                await sut.ViewModel.InitializeAsync();
            }
            else
            {
                await sut.PickAndUnlockAsync(ReceivedFile());
            }

            Assert.Single(sut.NavigationService.NavigateToRootCalls);
            var alert = Assert.Single(sut.AlertService.Calls);
            Assert.Equal("Unlock_IncomingWhileOpenTitle", alert.Title);
            sut.AssertFormatted("Unlock_IncomingWhileOpenMessage", "segundo.GDSBX");
            Assert.Equal("content://vault-c", sut.IncomingVaultFileService.Pending?.Location);
        }

        [Fact]
        public async Task TheVaultBeingOpenedArrivingAgainIsDiscardedWithoutWarning()
        {
            var sut = new Sut();
            sut.ProfileFileService.OpenHandler = (location, _) =>
            {
                sut.IncomingVaultFileService.Publish(new PickedFile(location, "recebido.GDSBX"));
                return new ProfileOpenResult(new Profile { Nome = "Cofre B" }, WasLegacyFormat: false);
            };

            await sut.PickAndUnlockAsync(ReceivedFile());

            Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Null(sut.IncomingVaultFileService.Pending);
            Assert.Empty(sut.AlertService.Calls);
        }

        [Fact]
        public async Task TheSameReceivedFileIsAnnouncedOnlyOnce()
        {
            var sut = new Sut();
            sut.IncomingVaultFileService.Publish(ReceivedFile());

            await sut.ViewModel.NotifyIncomingWhileVaultOpenAsync();
            await sut.ViewModel.NotifyIncomingWhileVaultOpenAsync();

            Assert.Single(sut.AlertService.Calls);

            sut.IncomingVaultFileService.Publish(ReceivedFile());
            await sut.ViewModel.NotifyIncomingWhileVaultOpenAsync();

            Assert.Equal(2, sut.AlertService.Calls.Count);
        }

        // ===== Falha ao abrir pelo atalho =====

        [Theory]
        [InlineData(typeof(InvalidPasswordOrCorruptFileException), "Unlock_BiometricOpenFailedMessage")]
        [InlineData(typeof(InvalidOperationException), "Unlock_BiometricOpenFailedMessage")]
        [InlineData(typeof(UnauthorizedAccessException), "Unlock_FileReadErrorMessage")]
        public async Task AFailedBiometricOpenDoesNotBlameATypedPassword(Type failure, string expectedKey)
        {
            var sut = new Sut();
            sut.EnableShortcut();
            sut.BiometricUnlockService.TryUnlockResult = Encoding.UTF8.GetBytes(VaultUnlockCode);
            sut.ProfileFileService.OpenHandler = (_, _) => throw (Exception)Activator.CreateInstance(failure)!;

            await sut.ViewModel.InitializeAsync();

            Assert.Equal(expectedKey, sut.ViewModel.ErrorMessage);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
        }

        [Fact]
        public async Task ABiometricOpenOfAnIncompatibleFileKeepsItsOwnMessage()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            sut.BiometricUnlockService.TryUnlockResult = Encoding.UTF8.GetBytes(VaultUnlockCode);
            sut.ProfileFileService.OpenHandler = (_, _) => throw new IncompatibleVaultFileException(VaultFileKind.Truncated);

            await sut.ViewModel.InitializeAsync();

            Assert.Equal("Unlock_FileTruncatedMessage", sut.ViewModel.ErrorMessage);
            sut.AssertFormatted("Unlock_FileTruncatedMessage", ShortcutName);
        }

        // ===== Arquivo recebido com um cofre aberto =====

        [Fact]
        public async Task AFileReceivedWithAVaultOpenWarnsAndWaitsForTheStartScreen()
        {
            var sut = new Sut();
            sut.IncomingVaultFileService.Publish(ReceivedFile());

            await sut.ViewModel.NotifyIncomingWhileVaultOpenAsync();

            var alert = Assert.Single(sut.AlertService.Calls);
            Assert.Equal("Unlock_IncomingWhileOpenTitle", alert.Title);
            sut.AssertFormatted("Unlock_IncomingWhileOpenMessage", "recebido.GDSBX");
            Assert.NotNull(sut.IncomingVaultFileService.Pending);
            Assert.False(sut.ViewModel.HasSelectedVault);
        }

        [Fact]
        public async Task NoWarningIsShownWhenNoFileIsWaiting()
        {
            var sut = new Sut();

            await sut.ViewModel.NotifyIncomingWhileVaultOpenAsync();

            Assert.Empty(sut.AlertService.Calls);
        }

        [Fact]
        public async Task TappingTheOpenVaultAgainIsDiscardedWithoutWarning()
        {
            var sut = new Sut();
            await sut.PickAndUnlockAsync(ReceivedFile());
            sut.IncomingVaultFileService.Publish(ReceivedFile());

            await sut.ViewModel.NotifyIncomingWhileVaultOpenAsync();

            Assert.Empty(sut.AlertService.Calls);
            Assert.Null(sut.IncomingVaultFileService.Pending);
        }

        [Fact]
        public async Task TappingAnotherFileWithAVaultOpenStillWarns()
        {
            var sut = new Sut();
            await sut.PickAndUnlockAsync(ReceivedFile());
            sut.IncomingVaultFileService.Publish(new PickedFile("content://vault-c", "segundo.GDSBX"));

            await sut.ViewModel.NotifyIncomingWhileVaultOpenAsync();

            var alert = Assert.Single(sut.AlertService.Calls);
            Assert.Equal("Unlock_IncomingWhileOpenTitle", alert.Title);
            Assert.NotNull(sut.IncomingVaultFileService.Pending);
        }

        [Fact]
        public async Task TheOpenVaultIsForgottenWhenTheStartScreenComesBack()
        {
            var sut = new Sut();
            await sut.PickAndUnlockAsync(ReceivedFile());
            await sut.ViewModel.InitializeAsync();
            sut.IncomingVaultFileService.Publish(ReceivedFile());

            await sut.ViewModel.NotifyIncomingWhileVaultOpenAsync();

            Assert.Single(sut.AlertService.Calls);
        }

        [Fact]
        public async Task TheOpenVaultArrivingBeforeTheNavigationEndsIsDiscardedWithoutWarning()
        {
            var sut = new Sut();
            sut.Navigation.BeforeRootNavigationCompletes = () => sut.ReceiveAsync(ReceivedFile());

            await sut.PickAndUnlockAsync(ReceivedFile());

            Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Empty(sut.AlertService.Calls);
            Assert.Null(sut.IncomingVaultFileService.Pending);
        }

        // ===== O atalho de biometria mira um cofre só =====

        [Fact]
        public async Task OpeningAReceivedFileKeepsTheShortcutAimedAtTheOtherVault()
        {
            var sut = new Sut();
            sut.EnableShortcut();
            await sut.ReceiveAsync(ReceivedFile());

            await sut.UnlockAsync();

            Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal(ShortcutLocation, sut.RememberedLocation);
            Assert.Equal(ShortcutName, sut.PreferencesService.GetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, null));
            Assert.Equal(0, sut.BiometricUnlockService.StoreKeyCallCount);
            Assert.Equal(0, sut.BiometricUnlockService.DisableCallCount);
        }

        [Fact]
        public async Task AFileWithTemporaryAccessNeverBecomesTheShortcutVault()
        {
            var sut = new Sut();
            sut.BiometricUnlockService.IsAvailable = true;
            await sut.ReceiveAsync(ReceivedFile() with { IsPersistent = false });

            await sut.UnlockAsync();

            Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Null(sut.RememberedLocation);
            Assert.False(sut.PreferencesService.GetBool(BiometricOptInCoordinator.PromptedPreferenceKey, false));
        }

        [Fact]
        public async Task AReadOnlyFileNeverBecomesTheShortcutVault()
        {
            var sut = new Sut();
            sut.BiometricUnlockService.IsAvailable = true;
            await sut.ReceiveAsync(ReceivedFile() with { CanWrite = false });

            await sut.UnlockAsync();

            Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Null(sut.RememberedLocation);
            Assert.False(sut.PreferencesService.GetBool(BiometricOptInCoordinator.PromptedPreferenceKey, false));
            Assert.Equal(0, sut.BiometricUnlockService.StoreKeyCallCount);
        }

        [Fact]
        public async Task AReceivedFileWithLastingAccessCanBecomeTheShortcutVaultWhenThereIsNone()
        {
            var sut = new Sut();
            await sut.ReceiveAsync(ReceivedFile());

            await sut.UnlockAsync();

            Assert.Equal(OtherLocation, sut.RememberedLocation);
        }
    }
}
