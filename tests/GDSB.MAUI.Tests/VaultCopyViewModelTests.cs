using GDSB.Domain.Entities;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // O que a tela diz e permite em cada desfecho, inclusive os que o disco não produz a pedido.
    public sealed class VaultCopyViewModelTests
    {
        private const string Location = "content://fake-vault";
        private const string VaultUnlockCode = "senha-do-cofre-123";
        private const string Destination = "content://drive/copia";

        private readonly FakeVaultCopyService _copyService = new();
        private readonly FakeProfileFileService _files = new();
        private readonly FakeFilePickerService _picker = new()
        {
            PickSaveLocationResult = Destination,
            PickFileNameResult = new PickedFile(Destination, "cofre.GDSBX"),
        };
        private readonly FakePreferencesService _preferences = new();
        private readonly FakeNavigationService _navigation = new();
        private readonly FakeVaultSessionService _session = new();
        private readonly FakeLocalizationService _localization = new();
        private readonly FakeCopyDestinationDescriber _describer = new();
        private readonly FakeTimeProvider _time = new();
        private readonly ExternalCopyTracker _tracker;
        private readonly VaultSettingsViewModel _settings;
        private readonly IdleLockService _idleLock;

        public VaultCopyViewModelTests()
        {
            _tracker = new ExternalCopyTracker(_preferences);
            var biometric = new FakeBiometricUnlockService();
            var alerts = new FakeAlertService();
            _idleLock = TestServices.IdleLock(_session, _navigation, _time);
            var copy = new VaultCopyViewModel(
                _copyService, _describer, _tracker, _picker, _idleLock, _time, _localization);
            _settings = new VaultSettingsViewModel(
                new VaultAccess(_files, _session, new IncomingVaultFileService(), _tracker),
                _picker,
                _navigation,
                new VaultProtectionServices(
                    biometric,
                    TestServices.OptIn(biometric, alerts, _preferences, _localization),
                    new ScreenProtectionService(_preferences, new FakeScreenCaptureBlocker()),
                    new MasterPromptSchedule(_preferences),
                    _idleLock,
                    _time),
                new VaultBackups(new FakeVaultBackupStore(), copy),
                alerts,
                _localization);

            var profile = new Profile { Nome = "Cofre" };
            _session.Start(profile.Settings);
            _settings.ApplyQueryAttributes(new Dictionary<string, object>
            {
                ["Profile"] = profile,
                ["Location"] = Location,
                ["Password"] = VaultUnlockCode,
            });
        }

        private VaultCopyViewModel Copy => _settings.Copy;

        [Theory]
        [InlineData(VaultCopyStatus.MayBeTheVaultItself, "Copy_MayBeTheVaultItself")]
        [InlineData(VaultCopyStatus.SameAsSource, "Copy_SameAsSource")]
        [InlineData(VaultCopyStatus.SourceUnreadable, "Copy_SourceFailed")]
        [InlineData(VaultCopyStatus.SourceNotOpened, "Copy_SourceFailed")]
        [InlineData(VaultCopyStatus.SourceChanged, "Copy_SourceChanged")]
        [InlineData(VaultCopyStatus.DestinationUnreadable, "Copy_DestinationUnreadable")]
        [InlineData(VaultCopyStatus.BackupFailed, "Copy_BackupFailed")]
        [InlineData(VaultCopyStatus.WriteFailed, "Copy_WriteFailed")]
        [InlineData(VaultCopyStatus.VerificationFailed, "Copy_VerificationFailed")]
        public async Task EachFailedCopyHasItsOwnMessageAndRecordsNothing(VaultCopyStatus status, string message)
        {
            _copyService.CopyResult = new VaultCopyResult(status, VaultCopyDestinationState.Untouched);

            await Copy.SaveCopyCommand.ExecuteAsync(null);

            Assert.Equal(message, Copy.SaveResultText);
            Assert.False(Copy.IsSaveSuccess);
            Assert.False(Copy.HasSaveResultTitle);
            Assert.False(Copy.HasCopy);
        }

        [Fact]
        public async Task AnIncompleteFileLeftBehindIsNotToBeTrusted()
        {
            _copyService.CopyResult = new VaultCopyResult(VaultCopyStatus.WriteFailed, VaultCopyDestinationState.Incomplete);

            await Copy.SaveCopyCommand.ExecuteAsync(null);

            Assert.Equal("Copy_WriteFailed Copy_DestinationIncomplete", Copy.SaveResultText);
        }

        [Theory]
        [InlineData(VaultCopyDestinationState.Untouched, "Copy_SourceChanged")]
        [InlineData(VaultCopyDestinationState.Incomplete, "Copy_SourceChanged Copy_DestinationIncomplete")]
        public async Task AVaultChangedOutsideTheAppIsNotCopiedAndTheCountStays(
            VaultCopyDestinationState destination, string message)
        {
            _tracker.RecordChange(Location, 2);
            _copyService.CopyResult = new VaultCopyResult(VaultCopyStatus.SourceChanged, destination);

            await Copy.SaveCopyCommand.ExecuteAsync(null);

            Assert.Equal(message, Copy.SaveResultText);
            Assert.True(Copy.IsNeverCopied);
            Assert.Equal(2, _tracker.Get(Location).ChangesSinceCopy);
        }

        [Fact]
        public async Task ADestinationThatAlreadyHadTheSameVaultCountsAsCopied()
        {
            _tracker.RecordChange(Location);
            _copyService.CopyResult = new VaultCopyResult(VaultCopyStatus.AlreadyUpToDate, VaultCopyDestinationState.Untouched);

            await Copy.SaveCopyCommand.ExecuteAsync(null);

            Assert.Equal("Copy_AlreadyUpToDate", Copy.SaveResultText);
            Assert.True(Copy.IsSaveSuccess);
            Assert.False(Copy.HasPendingChanges);
        }

        [Fact]
        public async Task ACopyThatStayedOnThisDeviceDoesNotSendThePersonToCheckTheCloud()
        {
            _describer.IsOffDevice = false;
            await Copy.SaveCopyCommand.ExecuteAsync(null);

            Assert.True(Copy.IsSaveSuccess);
            Assert.True(Copy.IsCopyOnThisDevice);
            Assert.Equal("Copy_Checked\nCopy_OnThisDevice", Copy.SaveResultText);

            _describer.IsOffDevice = true;
            await Copy.SaveCopyCommand.ExecuteAsync(null);

            Assert.Equal("Copy_CloudNote", Copy.SaveResultText);
        }

        [Fact]
        public async Task ACopyOnThisDeviceSaysSoAndTheOneOutsideStaysOnTheScreen()
        {
            await Copy.SaveCopyCommand.ExecuteAsync(null);
            var when = Copy.CopyWhenText;
            _tracker.RecordChange(Location);
            _time.Advance(TimeSpan.FromSeconds(5));
            _describer.IsOffDevice = false;
            _describer.Label = string.Empty;

            await Copy.SaveCopyCommand.ExecuteAsync(null);

            Assert.True(Copy.IsSaveSuccess);
            Assert.Equal("Copy_Checked\nCopy_OnThisDevice", Copy.SaveResultText);
            Assert.False(Copy.IsCopyOnThisDevice);
            Assert.Equal("Google Drive", _tracker.Get(Location).DestinationLabel);
            Assert.Equal(when, Copy.CopyWhenText);
            Assert.True(Copy.IsCopyOutdated);
        }

        [Fact]
        public async Task AFileOnThisDeviceThatAlreadyHadTheSameVaultIsNotTakenForOneOutside()
        {
            _describer.IsOffDevice = false;
            _copyService.CopyResult = new VaultCopyResult(VaultCopyStatus.AlreadyUpToDate, VaultCopyDestinationState.Untouched);

            await Copy.SaveCopyCommand.ExecuteAsync(null);

            Assert.Equal("Copy_AlreadyUpToDate\nCopy_OnThisDevice", Copy.SaveResultText);
        }

        [Theory]
        [InlineData(null, true)]
        [InlineData(true, false)]
        [InlineData(false, false)]
        public async Task TheScreenSaysWhenTheAppDoesNotKnowIfTheCopyIsOutsideTheDevice(bool? isOffDevice, bool isUnknown)
        {
            Assert.False(Copy.IsCopyPlaceUnknown);
            _tracker.RecordChange(Location);
            _describer.IsOffDevice = isOffDevice;
            var seenByTheScreen = false;
            Copy.PropertyChanged += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.PropertyName))
                    seenByTheScreen = Copy.IsCopyPlaceUnknown;
            };

            await Copy.SaveCopyCommand.ExecuteAsync(null);

            Assert.Equal(isUnknown, Copy.IsCopyPlaceUnknown);
            Assert.Equal(isUnknown, seenByTheScreen);
            Assert.Equal(isOffDevice == false, Copy.HasPendingChanges);
        }

        [Fact]
        public async Task APlatformThatCannotDescribeTheDestinationDoesNotUndoTheCopy()
        {
            _describer.Exception = new InvalidOperationException("sem resposta");

            await Copy.SaveCopyCommand.ExecuteAsync(null);

            Assert.True(Copy.IsSaveSuccess);
            Assert.True(Copy.HasCopy);
            Assert.False(Copy.HasCopyWhere);
        }

        [Fact]
        public async Task WhileTheCopyRunsNothingElseIsSavedAndTheLockWaitsForIt()
        {
            using var started = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            _copyService.DuringCopy = () =>
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            };

            var copying = Copy.SaveCopyCommand.ExecuteAsync(null);
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)));

            Assert.True(Copy.IsSavingCopy);
            Assert.False(_settings.CanInteract);
            Assert.False(_settings.SaveNameCommand.CanExecute(null));
            Assert.False(_settings.ChangePasswordCommand.CanExecute(null));
            _time.Advance(TimeSpan.FromMinutes(5));
            Assert.Equal(0, _navigation.GoHomeCallCount);

            release.Set();
            await copying;
            for (var i = 0; i < 500 && _navigation.GoHomeCallCount == 0; i++)
                await Task.Delay(10);

            Assert.Equal(1, _navigation.GoHomeCallCount);
            Assert.True(_settings.CanInteract);
            Assert.NotNull(_tracker.Get(Location).CopiedAtUtc);
        }

        [Fact]
        public async Task TakingLongToChooseWhereTheCopyGoesDoesNotLockTheVault()
        {
            _picker.OpenSavePicker = new TaskCompletionSource<string>();
            var copying = Copy.SaveCopyCommand.ExecuteAsync(null);

            _time.Advance(TimeSpan.FromMinutes(10));
            Assert.True(_session.IsOpen);
            _picker.OpenSavePicker.SetResult(Destination);
            await copying;

            Assert.NotNull(_tracker.Get(Location).CopiedAtUtc);
        }

        // Com o app atrás do seletor: o bloqueio só roda quando ele volta para a frente.
        private async Task TurnTheScreenOffAndOnAsync()
        {
            _idleLock.OnSleep();
            _idleLock.NotifyScreenOff();
            _time.Advance(TimeSpan.FromSeconds(45));
            await _idleLock.NotifyScreenOnAsync();
        }

        // O Android não promete a ordem entre a volta do app e o resultado do seletor.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ACopyCancelledByTheLockIsReportedAndNotCountedAsDone(bool lockRunsFirst)
        {
            _picker.OpenSavePicker = new TaskCompletionSource<string>();
            var copying = Copy.SaveCopyCommand.ExecuteAsync(null);

            await TurnTheScreenOffAndOnAsync();
            if (lockRunsFirst)
                await _idleLock.OnResumeAsync();
            _picker.OpenSavePicker.SetResult(Destination);
            await copying;
            if (!lockRunsFirst)
                await _idleLock.OnResumeAsync();

            Assert.False(_session.IsOpen);
            Assert.Empty(_copyService.CopyCalls);
            Assert.Null(_tracker.Get(Location).CopiedAtUtc);
            Assert.True(_idleLock.TakeNotice()?.SaveAsInterrupted);
        }

        [Fact]
        public async Task ACancelledPickerIsNotReportedAsAnInterruptedCopyByTheLock()
        {
            _picker.OpenSavePicker = new TaskCompletionSource<string>();
            var copying = Copy.SaveCopyCommand.ExecuteAsync(null);

            await TurnTheScreenOffAndOnAsync();
            _picker.OpenSavePicker.SetResult(string.Empty);
            await copying;
            await _idleLock.OnResumeAsync();

            Assert.False(_session.IsOpen);
            Assert.False(_idleLock.TakeNotice()?.SaveAsInterrupted);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task AScreenTurnedOffWhileChoosingTheCopyToTestAsksForNoPassword(bool lockRunsFirst)
        {
            _picker.OpenFilePicker = new TaskCompletionSource<PickedFile?>();
            var picking = Copy.PickCopyToTestCommand.ExecuteAsync(null);

            await TurnTheScreenOffAndOnAsync();
            if (lockRunsFirst)
                await _idleLock.OnResumeAsync();
            _picker.OpenFilePicker.SetResult(new PickedFile(Destination, "copia.GDSBX"));
            await picking;

            Assert.False(Copy.IsTestingCopy);
            Assert.Empty(Copy.TestFileName);
            if (!lockRunsFirst)
                await _idleLock.OnResumeAsync();
            Assert.False(_session.IsOpen);
        }

        [Theory]
        [InlineData(1, "Copy_PendingHintOne")]
        [InlineData(2, "Copy_PendingHint")]
        public void TheHintSpeaksOfOneChangeInTheSingular(int changes, string hint)
        {
            _tracker.RecordChange(Location, changes);
            // A volta para a tela relê o estado.
            _settings.ApplyQueryAttributes(new Dictionary<string, object> { ["Profile"] = new Profile { Nome = "Cofre" } });

            Assert.Equal(hint, Copy.PendingChangesHint);
        }

        [Fact]
        public async Task WhileTheVaultIsBeingSavedNoCopyStarts()
        {
            using var release = new ManualResetEventSlim();
            _files.OnSave = _ => release.Wait(TimeSpan.FromSeconds(10));
            _settings.VaultName = "Outro";

            var saving = _settings.SaveNameCommand.ExecuteAsync(null);

            Assert.False(Copy.SaveCopyCommand.CanExecute(null));
            release.Set();
            await saving;
            Assert.True(Copy.SaveCopyCommand.CanExecute(null));
        }

        [Fact]
        public async Task LeavingTheScreenEmptiesThePasswordField()
        {
            await Copy.PickCopyToTestCommand.ExecuteAsync(null);
            Copy.TestPassword = VaultUnlockCode;

            await _settings.GoBackCommand.ExecuteAsync(null);

            Assert.Empty(Copy.TestPassword);
        }

        [Theory]
        [InlineData(Location)]
        [InlineData("CONTENT://Fake-Vault")]
        public async Task ChoosingTheOpenVaultToTestIsRefusedBeforeAskingForThePassword(string address)
        {
            await Copy.PickCopyToTestCommand.ExecuteAsync(null);
            Copy.TestPassword = VaultUnlockCode;
            _picker.PickFileNameResult = new PickedFile(address, "cofre.GDSBX");

            await Copy.PickCopyToTestCommand.ExecuteAsync(null);

            Assert.Equal("Copy_TestIsTheVault", Copy.TestResultText);
            Assert.False(Copy.IsTestSuccess);
            Assert.False(Copy.IsTestingCopy);
            Assert.Empty(Copy.TestPassword);
            Assert.True(Copy.CanInteract);

            // Nem o arquivo escolhido antes continua à espera.
            Copy.TestPassword = VaultUnlockCode;
            await Copy.RunTestCommand.ExecuteAsync(null);
            Assert.Empty(_copyService.TestCalls);
        }

        [Fact]
        public async Task TestingWithoutAPasswordAsksForItAndCancellingClosesTheField()
        {
            await Copy.PickCopyToTestCommand.ExecuteAsync(null);
            Assert.True(Copy.IsTestingCopy);
            Assert.Equal("cofre.GDSBX", Copy.TestFileName);

            await Copy.RunTestCommand.ExecuteAsync(null);

            Assert.Equal("Unlock_EmptyPasswordMessage", Copy.TestResultText);
            Assert.Empty(_copyService.TestCalls);
            Copy.CancelTestCommand.Execute(null);
            Assert.False(Copy.IsTestingCopy);
            Assert.False(Copy.HasTestResult);
        }

        [Fact]
        public async Task AVaultWithOneItemHasItsOwnSentence()
        {
            _copyService.TestResult = new VaultCopyTestResult(VaultCopyTestStatus.Opened, VaultFileKind.CurrentV2, "Cofre", 1);
            await Copy.PickCopyToTestCommand.ExecuteAsync(null);
            Copy.TestPassword = VaultUnlockCode;

            await Copy.RunTestCommand.ExecuteAsync(null);

            Assert.Equal("Copy_TestOpenedOneFormat", Copy.TestResultText);
        }
    }
}
