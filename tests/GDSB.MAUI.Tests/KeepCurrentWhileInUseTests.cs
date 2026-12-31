using GDSB.Domain.Entities;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // A conferência do arquivo que roda em segundo plano enquanto o cofre está em uso.
    public sealed class KeepCurrentWhileInUseTests
    {
        private const string Location = "content://cofre";
        private const string ReadSignature = "lida";

        // Só se chega a ele quando o teste vai falhar.
        private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(5);

        private readonly FakeProfileFileService _files = new();
        private readonly FakeTimeProvider _time = new();
        private readonly Profile _profile = new() { Nome = "Cofre", Boxes = [] };
        private readonly OpenVault _vault;

        public KeepCurrentWhileInUseTests()
        {
            // A conferência não usa a senha.
            _vault = new OpenVault(Location, string.Empty, ReadSignature, _time);
        }

        // O laço dorme esperando o relógio: a volta terminou.
        private async Task WaitForSleepAsync() => Assert.True(await _time.TimerArmedAsync(Ceiling));

        private async Task UseAndWaitAsync()
        {
            _vault.KeepCurrentWhileInUse(_files);
            await WaitForSleepAsync();
        }

        private async Task RunRoundsAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                _time.Advance(TimeSpan.FromSeconds(1));
                await WaitForSleepAsync();
            }
        }

        // Sem contexto de sincronização, o laço acordado roda dentro do próprio Advance: na volta dele,
        // ou há outra espera armada ou o laço acabou.
        private Task WakeAsync() => Task.Run(() => _time.Advance(TimeSpan.FromSeconds(1)));

        private void AssertStopped(int checks)
        {
            Assert.False(_time.HasArmedTimer);
            Assert.Equal(checks, _files.KeepCurrentCalls.Count);
        }

        [Fact]
        public async Task AUseStartsCheckingTheVaultFileWithTheKnownSignature()
        {
            await UseAndWaitAsync();

            Assert.Equal((Location, ReadSignature), Assert.Single(_files.KeepCurrentCalls));
        }

        [Fact]
        public async Task ManyUsesInARowRunASingleLoop()
        {
            using var release = new ManualResetEventSlim();
            _files.OnKeepCurrent = () => release.Wait(Ceiling);
            _vault.KeepCurrentWhileInUse(_files);
            Assert.True(await _files.KeepCurrentCalledAsync(Ceiling));

            for (var i = 0; i < 20; i++)
                _vault.KeepCurrentWhileInUse(_files);
            Assert.Single(_files.KeepCurrentCalls);
            release.Set();
            await WaitForSleepAsync();
            await RunRoundsAsync(3);

            Assert.Equal(4, _files.KeepCurrentCalls.Count);
            Assert.Equal(1, _time.ArmedTimerCount);
        }

        [Fact]
        public async Task TheCheckRepeatsOncePerSecondWhileInUse()
        {
            await UseAndWaitAsync();

            _time.Advance(TimeSpan.FromMilliseconds(999));
            Assert.True(_time.HasArmedTimer);
            Assert.Single(_files.KeepCurrentCalls);
            _time.Advance(TimeSpan.FromMilliseconds(1));
            await WaitForSleepAsync();

            Assert.Equal(2, _files.KeepCurrentCalls.Count);
        }

        [Fact]
        public async Task TheCheckStopsTwoMinutesAfterTheLastUse()
        {
            await UseAndWaitAsync();
            await RunRoundsAsync(119);

            await WakeAsync();

            AssertStopped(checks: 120);
        }

        [Fact]
        public async Task AUseAfterTheCheckStoppedStartsItAgain()
        {
            await UseAndWaitAsync();
            await RunRoundsAsync(119);
            await WakeAsync();

            await UseAndWaitAsync();
            await RunRoundsAsync(1);

            Assert.Equal(122, _files.KeepCurrentCalls.Count);
        }

        [Fact]
        public async Task AfterASaveTheNextCheckUsesTheNewSignature()
        {
            await UseAndWaitAsync();

            _vault.Write(_profile, SaveBackup.Default, (_, _) => "gravada");
            await RunRoundsAsync(1);

            Assert.Equal((Location, "gravada"), _files.KeepCurrentCalls[^1]);
        }

        [Fact]
        public async Task FreezingTheVaultStopsTheCheck()
        {
            await UseAndWaitAsync();

            _vault.Freeze();
            await WakeAsync();

            AssertStopped(checks: 1);
        }

        [Fact]
        public void AUseOfAFrozenVaultStartsNothing()
        {
            _vault.Freeze();

            _vault.KeepCurrentWhileInUse(_files);

            AssertStopped(checks: 0);
        }

        [Fact]
        public async Task LeavingTheVaultStopsTheCheck()
        {
            await UseAndWaitAsync();

            _vault.StopKeepingCurrent();
            await WakeAsync();

            AssertStopped(checks: 1);
        }

        [Fact]
        public void AFailedCheckDoesNotKeepTheNextUseFromStartingAgain()
        {
            var failures = 0;
            _files.OnKeepCurrent = () =>
            {
                if (Interlocked.Increment(ref failures) == 1)
                    throw new IOException("sem rede");
            };
            _vault.KeepCurrentWhileInUse(_files);

            // Quem usa o app segue tocando: o primeiro toque depois da falha recomeça.
            var startedAgain = SpinWait.SpinUntil(
                () =>
                {
                    _vault.KeepCurrentWhileInUse(_files);
                    return _files.KeepCurrentCalls.Count > 1;
                },
                Ceiling);

            Assert.True(startedAgain);
        }

        [Fact]
        public async Task ACheckStuckOnTheCloudDoesNotHoldASave()
        {
            using var release = new ManualResetEventSlim();
            _files.OnKeepCurrent = () => release.Wait(Ceiling + Ceiling);
            _vault.KeepCurrentWhileInUse(_files);
            Assert.True(await _files.KeepCurrentCalledAsync(Ceiling));

            try
            {
                var save = Task.Run(() => _vault.Write(_profile, SaveBackup.Default, (_, _) => "gravada"));
                await save.WaitAsync(Ceiling);

                Assert.Equal("gravada", _vault.Signature);
            }
            finally
            {
                release.Set();
                await WaitForSleepAsync();
            }
        }

        [Fact]
        public async Task AClockSetBackDoesNotKeepTheCheckRunningForever()
        {
            await UseAndWaitAsync();

            _time.AdjustClock(TimeSpan.FromHours(-1));
            await WakeAsync();

            AssertStopped(checks: 1);
        }

        [Fact]
        public async Task OpeningTheVaultScreenStartsTheCheck()
        {
            using var screen = new Screen(_files, _time);

            screen.Open(_profile);
            await WaitForSleepAsync();

            Assert.Equal((Location, ReadSignature), Assert.Single(_files.KeepCurrentCalls));
        }

        [Fact]
        public async Task ATouchOnTheVaultScreenRenewsTheCheck()
        {
            using var screen = new Screen(_files, _time);
            screen.Open(_profile);
            await WaitForSleepAsync();
            await RunRoundsAsync(119);

            screen.IdleLock.NotifyActivity();
            await RunRoundsAsync(60);

            Assert.Equal(180, _files.KeepCurrentCalls.Count);
        }

        [Fact]
        public async Task EndingTheSessionStopsTheCheck()
        {
            using var screen = new Screen(_files, _time);
            screen.Open(_profile);
            await WaitForSleepAsync();

            screen.Session.Clear();
            await WakeAsync();

            AssertStopped(checks: 1);
        }

        [Fact]
        public async Task EndingTheSessionReleasesTheTouchSubscription()
        {
            using var screen = new Screen(_files, _time);
            screen.Open(_profile);
            await WaitForSleepAsync();
            Assert.Equal(1, screen.IdleLock.ActivityListeners);

            screen.Session.Clear();

            Assert.Equal(0, screen.IdleLock.ActivityListeners);
        }

        // A tela do cofre com a sessão aberta. O relógio do bloqueio é outro, para só a conferência
        // armar temporizadores no do teste.
        private sealed class Screen : IDisposable
        {
            private readonly IdleLockService _service;
            private readonly VaultViewModel _viewModel;

            public Screen(FakeProfileFileService files, FakeTimeProvider clock)
            {
                _service = TestServices.IdleLock(Session);
                IdleLock = new CountingIdleLock(_service);

                var localization = new FakeLocalizationService();
                var access = TestServices.Access(files);
                var conflict = new VaultConflictViewModel(
                    access, new FakeVaultFileSystem(), new FakeFilePickerService(), new FakeAlertService(),
                    IdleLock, clock, localization);
                var generator = new PasswordGeneratorViewModel(new FakePreferencesService(), localization);

                _viewModel = new VaultViewModel(
                    new VaultInteractions(
                        new FakeClipboardService(), new FakeAlertService(), new FakeAppLauncherService(),
                        new FakeUiDispatcher()),
                    access,
                    new FakeNavigationService(),
                    new VaultLifecycle(Session, IdleLock, new EditorDraftStore()),
                    localization,
                    new ItemEditorViewModel(generator, localization),
                    conflict);
            }

            public FakeVaultSessionService Session { get; } = new();

            public CountingIdleLock IdleLock { get; }

            public void Open(Profile profile)
            {
                Session.Start(new VaultSettings());
                _viewModel.ApplyQueryAttributes(new Dictionary<string, object>
                {
                    ["Profile"] = profile,
                    ["Location"] = Location,
                    ["Password"] = string.Empty,
                    ["Signature"] = ReadSignature,
                });
            }

            public void Dispose() => _service.Dispose();
        }

        // O serviço de verdade, contando quem ouve os toques.
        private sealed class CountingIdleLock(IIdleLockService inner) : IIdleLockService
        {
            private EventHandler? _listeners;

            public int ActivityListeners => _listeners?.GetInvocationList().Length ?? 0;

            public event EventHandler? ActivityNoticed
            {
                add
                {
                    _listeners += value;
                    inner.ActivityNoticed += value;
                }

                remove
                {
                    _listeners -= value;
                    inner.ActivityNoticed -= value;
                }
            }

            public event EventHandler<LockingEventArgs>? Locking
            {
                add => inner.Locking += value;
                remove => inner.Locking -= value;
            }

            public bool IsLockPending => inner.IsLockPending;

            public void NotifyActivity() => inner.NotifyActivity();

            public void OnSleep() => inner.OnSleep();

            public Task OnResumeAsync() => inner.OnResumeAsync();

            public Task OnWindowCreatedAsync() => inner.OnWindowCreatedAsync();

            public void NotifyScreenOff() => inner.NotifyScreenOff();

            public Task NotifyScreenOnAsync(bool screenOffWasMissed = false) =>
                inner.NotifyScreenOnAsync(screenOffWasMissed);

            public IDisposable PauseIdleCount() => inner.PauseIdleCount();

            public IPendingOpening TrackOpening() => inner.TrackOpening();

            public LockNotice? TakeNotice() => inner.TakeNotice();
        }
    }
}
