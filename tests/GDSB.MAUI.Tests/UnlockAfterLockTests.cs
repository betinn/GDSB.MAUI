using GDSB.Domain.Entities;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using System.Text;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // A tela de senha depois de um bloqueio, com o bloqueio de verdade por trás dela.
    public sealed class UnlockAfterLockTests
    {
        private const string Location = "content://fake-vault";
        private const string VaultUnlockCode = "senha-do-cofre-123";

        private readonly FakeTimeProvider _time = new();
        private readonly FakeNavigationService _navigation = new();
        private readonly FakeBiometricUnlockService _biometric = new() { IsAvailable = true };
        private readonly FakePreferencesService _preferences = new();
        private readonly FakeAlertService _alerts = new();
        private readonly FakeProfileFileService _files = new();
        private readonly VaultSessionService _session = new();
        private readonly EditorDraftStore _drafts = new();
        private readonly VaultSettings _settings = new() { AutoLockMinutes = 2 };
        private readonly IdleLockService _idleLock;
        private readonly UnlockViewModel _viewModel;

        public UnlockAfterLockTests()
        {
            var localization = new FakeLocalizationService();
            _idleLock = TestServices.IdleLock(_session, _navigation, _time);
            _files.OpenHandler = (_, _) => new ProfileOpenResult(
                new Profile { Nome = "Cofre", Settings = _settings }, WasLegacyFormat: false);
            _viewModel = new UnlockViewModel(
                new VaultAccess(_files, _session, new IncomingVaultFileService(), TestServices.Copies()),
                new FakeFilePickerService(),
                _navigation,
                new UnlockProtections(_biometric, _idleLock, _drafts),
                _preferences,
                _alerts,
                new UnlockOverlays(
                    TestServices.OptIn(_biometric, _alerts, _preferences, localization, _time, _idleLock),
                    new OnboardingViewModel(_preferences, localization),
                    new LanguageSelectorViewModel(localization)));
        }

        private void TurnShortcutOn()
        {
            _biometric.IsEnabled = true;
            _biometric.TryUnlockResult = Encoding.UTF8.GetBytes(VaultUnlockCode);
            _preferences.SetString(BiometricOptInCoordinator.LastLocationPreferenceKey, Location);
            _preferences.SetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, "Cofre");
        }

        private void OpenSession(bool idleLock = true)
        {
            _settings.AutoLockEnabled = idleLock;
            _session.Start(_settings, new PickedFile(Location, "Cofre.GDSBX"));
        }

        private void LockByScreenOff()
        {
            _idleLock.NotifyScreenOff();
            _time.Advance(TimeSpan.FromSeconds(31));
            Assert.False(_session.IsOpen);
        }

        // Digita a senha e para no convite da biometria.
        private async Task<Task> TypeUntilTheOfferAsync()
        {
            _viewModel.SelectedVaultLocation = Location;
            _viewModel.SelectedVaultFileName = "Cofre.GDSBX";
            _viewModel.Password = VaultUnlockCode;
            var opening = _viewModel.UnlockCommand.ExecuteAsync(null);
            while (!_viewModel.BiometricOptIn.IsVisible)
                await Task.Delay(10);

            return opening;
        }

        private async Task ScreenOffForAsync(int seconds)
        {
            _idleLock.OnSleep();
            _idleLock.NotifyScreenOff();
            _time.Advance(TimeSpan.FromSeconds(seconds));
            await _idleLock.NotifyScreenOnAsync();
            await _idleLock.OnResumeAsync();
        }

        private void AssertStayedOnTheUnlockScreen()
        {
            Assert.False(_session.IsOpen);
            Assert.Empty(_navigation.NavigateToRootCalls);
            Assert.Equal(Location, _viewModel.SelectedVaultLocation);
            Assert.Empty(_viewModel.Password);
        }

        [Fact]
        public async Task WhoTurnedTheIdleLockOffAndTheScreenOffIsToldWhy()
        {
            OpenSession(idleLock: false);
            LockByScreenOff();

            await _viewModel.InitializeAsync();

            Assert.True(_viewModel.HasScreenLockNotice);
            Assert.False(_viewModel.HasLockNotice);
            Assert.Equal(Location, _viewModel.SelectedVaultLocation);

            _viewModel.ClearPassword();
            Assert.False(_viewModel.HasScreenLockNotice);
        }

        [Fact]
        public async Task ARecreatedWindowBringsTheVaultBackChosenWithoutAWarning()
        {
            OpenSession();
            await _idleLock.OnWindowCreatedAsync();

            await _viewModel.InitializeAsync();

            Assert.Equal(Location, _viewModel.SelectedVaultLocation);
            Assert.False(_viewModel.HasLockNotice);
            Assert.False(_viewModel.HasScreenLockNotice);
            Assert.False(_viewModel.HasErrorMessage);
        }

        [Fact]
        public async Task ACopyInterruptedByTheLockIsExplainedAndNotHiddenByTheFingerprint()
        {
            TurnShortcutOn();
            OpenSession();
            _idleLock.Locking += (_, e) => e.ReportSaveAsInterrupted();
            _idleLock.OnSleep();
            _time.Jump(TimeSpan.FromMinutes(10));
            await _idleLock.OnResumeAsync();

            await _viewModel.InitializeAsync();

            Assert.Equal("Unlock_SaveAsInterruptedMessage", _viewModel.ErrorMessage);
            Assert.Equal(0, _biometric.TryUnlockCallCount);
        }

        [Fact]
        public async Task RefreshingTheScreenWithoutAskingLeavesTheFingerprintButtonAlone()
        {
            TurnShortcutOn();

            await _viewModel.InitializeAsync(mayPromptBiometric: false);

            Assert.True(_viewModel.ShowBiometricUnlock);
            Assert.Equal(0, _biometric.TryUnlockCallCount);
        }

        [Fact]
        public async Task TheUnlockScreenSaysThereIsADraftForTheShortcutVaultAndForTheChosenOne()
        {
            TurnShortcutOn();
            _drafts.Save(Location, new EditorDraft());
            var changed = new List<string?>();
            _viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            await _viewModel.InitializeAsync(mayPromptBiometric: false);
            Assert.True(_viewModel.HasPendingDraft);
            Assert.Equal("Unlock_PendingDraftMessage", _viewModel.PendingDraftText);

            changed.Clear();
            _viewModel.SelectedVaultLocation = "content://outro";
            Assert.False(_viewModel.HasPendingDraft);
            Assert.Empty(_viewModel.PendingDraftText);
            Assert.Contains(nameof(UnlockViewModel.PendingDraftText), changed);

            _viewModel.SelectedVaultLocation = Location;
            Assert.True(_viewModel.HasPendingDraft);
        }

        [Fact]
        public void ClosingWithNothingTypedDoesNotAsk()
        {
            Assert.True(_viewModel.CanCloseApp());
            Assert.Empty(_alerts.Confirmations);
        }

        [Fact]
        public void ClosingWithADraftAsksAndStayingKeepsIt()
        {
            _drafts.Save(Location, new EditorDraft());
            var closed = 0;
            _viewModel.CloseAppRequested += (_, _) => closed++;

            Assert.False(_viewModel.CanCloseApp());

            var question = Assert.Single(_alerts.Confirmations);
            Assert.Equal(
                ("Unlock_CloseWithDraftTitle", "Unlock_CloseWithDraftMessage",
                    "Unlock_CloseWithDraftDiscard", "Unlock_CloseWithDraftKeep"),
                (question.Title, question.Message, question.Accept, question.Cancel));
            Assert.Equal(0, closed);
            Assert.True(_drafts.Has(Location));
        }

        [Fact]
        public void ClosingAndChoosingToDiscardErasesTheDraftsAndCloses()
        {
            _drafts.Save(Location, new EditorDraft());
            _drafts.Save("content://outro", new EditorDraft());
            _alerts.ConfirmResult = true;
            var closed = 0;
            _viewModel.CloseAppRequested += (_, _) => closed++;

            Assert.False(_viewModel.CanCloseApp());

            Assert.Equal(1, closed);
            Assert.False(_drafts.HasAny);
            Assert.True(_viewModel.CanCloseApp());
        }

        [Fact]
        public void ClosingAgainWhileTheQuestionIsOpenDoesNotAskTwice()
        {
            _drafts.Save(Location, new EditorDraft());
            _alerts.OpenConfirmation = new TaskCompletionSource<bool>();

            Assert.False(_viewModel.CanCloseApp());
            Assert.False(_viewModel.CanCloseApp());

            Assert.Single(_alerts.Confirmations);
        }

        [Fact]
        public async Task AScreenTurnedOffWithTheOfferOpenDoesNotOpenTheVault()
        {
            _settings.AutoLockEnabled = false;
            var opening = await TypeUntilTheOfferAsync();

            await ScreenOffForAsync(45);
            _viewModel.BiometricOptIn.DeclineCommand.Execute(null);
            await opening;

            AssertStayedOnTheUnlockScreen();
            Assert.True(_viewModel.HasScreenLockNotice);
        }

        [Theory]
        [InlineData(45, false)]
        [InlineData(10, true)]
        public async Task AScreenTurnedOffWhileASlowCloudDeliversTheFileCounts(int seconds, bool opens)
        {
            _settings.AutoLockEnabled = false;

            // Quem não vai abrir também não recebe o convite, que ficaria esperando ninguém.
            _biometric.IsAvailable = !opens;
            _files.OpenHandler = (_, _) =>
            {
                ScreenOffForAsync(seconds).GetAwaiter().GetResult();
                return new ProfileOpenResult(new Profile { Nome = "Cofre", Settings = _settings }, WasLegacyFormat: false);
            };
            _viewModel.SelectedVaultLocation = Location;
            _viewModel.SelectedVaultFileName = "Cofre.GDSBX";
            _viewModel.Password = VaultUnlockCode;

            await _viewModel.UnlockCommand.ExecuteAsync(null);

            Assert.Equal(opens, _session.IsOpen);
            Assert.Equal(!opens, _viewModel.HasScreenLockNotice);
            if (!opens)
                AssertStayedOnTheUnlockScreen();
        }

        [Fact]
        public async Task AnOfferLeftOpenPastTheIdleTimeDoesNotOpenTheVault()
        {
            var opening = await TypeUntilTheOfferAsync();

            _time.Advance(TimeSpan.FromMinutes(2));
            // O toque em "Agora não" chega antes da resposta e não pode renovar o prazo.
            _idleLock.NotifyActivity();
            _viewModel.BiometricOptIn.DeclineCommand.Execute(null);
            await opening;

            AssertStayedOnTheUnlockScreen();
            Assert.True(_viewModel.HasLockNotice);
            Assert.Equal("Unlock_LockedAfterIdleMessage", _viewModel.LockNoticeText);
        }

        [Fact]
        public async Task AScreenThatComesBackSoonWithTheOfferOpenStillOpensTheVault()
        {
            var opening = await TypeUntilTheOfferAsync();

            await ScreenOffForAsync(10);
            _viewModel.BiometricOptIn.DeclineCommand.Execute(null);
            await opening;

            Assert.True(_session.IsOpen);
            Assert.Single(_navigation.NavigateToRootCalls);
        }
    }
}
