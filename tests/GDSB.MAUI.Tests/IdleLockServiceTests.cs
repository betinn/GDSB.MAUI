using GDSB.Domain.Entities;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public sealed class IdleLockServiceTests
    {
        private sealed class Sut
        {
            public FakeTimeProvider Time { get; } = new();
            public FakeNavigationService Navigation { get; } = new();
            public VaultSessionService Session { get; } = new();
            public IdleLockService Lock { get; }
            public int Lockings { get; private set; }
            public int NoticedActivities { get; private set; }

            public Sut()
            {
                Lock = TestServices.IdleLock(Session, Navigation, Time);
                Lock.Locking += (_, _) => Lockings++;
                Lock.ActivityNoticed += (_, _) => NoticedActivities++;
            }

            public Sut Open(int minutes = 2, bool idleLock = true)
            {
                Session.Start(new VaultSettings { AutoLockEnabled = idleLock, AutoLockMinutes = minutes });
                return this;
            }

            public void AssertLocked()
            {
                Assert.False(Session.IsOpen);
                Assert.Equal(1, Navigation.GoHomeCallCount);
                Assert.Equal(1, Lockings);
            }

            public void AssertStillOpen()
            {
                Assert.True(Session.IsOpen);
                Assert.Equal(0, Navigation.GoHomeCallCount);
            }
        }

        private static TimeSpan Seconds(int value) => TimeSpan.FromSeconds(value);

        private static TimeSpan Minutes(int value) => TimeSpan.FromMinutes(value);

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(5)]
        [InlineData(15)]
        public void TheOpenVaultLocksAfterTheChosenTimeWithoutTouchingTheApp(int minutes)
        {
            var sut = new Sut().Open(minutes);

            sut.Time.Advance(Minutes(minutes) - Seconds(1));
            sut.AssertStillOpen();

            sut.Time.Advance(Seconds(1));
            sut.AssertLocked();
        }

        [Fact]
        public void TouchingOrTypingRestartsTheCount()
        {
            var sut = new Sut().Open();

            for (var i = 0; i < 5; i++)
            {
                sut.Time.Advance(Seconds(90));
                sut.Lock.NotifyActivity();
            }

            sut.AssertStillOpen();
            sut.Time.Advance(Minutes(2));
            sut.AssertLocked();
        }

        [Fact]
        public void WhoTurnedTheIdleLockOffIsNotLockedForStandingStill()
        {
            var sut = new Sut().Open(idleLock: false);

            sut.Time.Advance(TimeSpan.FromHours(8));

            sut.AssertStillOpen();
        }

        [Fact]
        public void TurningTheScreenOffLocksAfterThirtySecondsEvenWithTheIdleLockOff()
        {
            var sut = new Sut().Open(idleLock: false);

            sut.Lock.NotifyScreenOff();
            sut.Time.Advance(Seconds(30));
            sut.AssertStillOpen();

            sut.Time.Advance(Seconds(1));
            sut.AssertLocked();
            Assert.Equal(LockReason.ScreenOff, sut.Lock.TakeNotice()?.Reason);
        }

        [Fact]
        public async Task AScreenThatComesBackWithinThirtySecondsDoesNotAskForThePassword()
        {
            var sut = new Sut().Open(idleLock: false);

            sut.Lock.NotifyScreenOff();
            sut.Time.Advance(Seconds(30));
            await sut.Lock.NotifyScreenOnAsync();
            sut.Time.Advance(Minutes(10));

            sut.AssertStillOpen();
        }

        [Fact]
        public async Task OnAndroidTheVaultIsLockedWhenTheScreenComesBackLateAndTheAppReturns()
        {
            var sut = new Sut().Open(idleLock: false);
            sut.Lock.OnSleep();
            sut.Lock.NotifyScreenOff();

            sut.Time.Advance(Seconds(45));
            sut.AssertStillOpen();
            await sut.Lock.NotifyScreenOnAsync();
            sut.AssertStillOpen();
            await sut.Lock.OnResumeAsync();

            sut.AssertLocked();
        }

        [Fact]
        public async Task InTheBackgroundNothingNavigatesAndTheReturnLocksIfTheTimePassed()
        {
            var sut = new Sut().Open();
            sut.Lock.OnSleep();

            sut.Time.Advance(Minutes(10));
            sut.AssertStillOpen();
            await sut.Lock.OnResumeAsync();

            sut.AssertLocked();
        }

        [Fact]
        public async Task ComingBackBeforeTheTimeKeepsTheVaultAndTheCountGoesOn()
        {
            var sut = new Sut().Open();
            sut.Lock.OnSleep();
            sut.Time.Advance(Minutes(1));

            await sut.Lock.OnResumeAsync();
            sut.AssertStillOpen();
            sut.Time.Advance(Minutes(1));

            sut.AssertLocked();
        }

        [Fact]
        public void ASmallAutomaticClockCorrectionDoesNotLockWhoIsTyping()
        {
            var sut = new Sut().Open();

            sut.Time.Jump(-Seconds(2));
            sut.Lock.NotifyActivity();
            sut.AssertStillOpen();

            sut.Time.Advance(Minutes(2) + Seconds(2));
            sut.AssertLocked();
        }

        [Fact]
        public void AScreenTurnedOffWhileTheFileIsStillBeingReadCountsForTheVaultThatOpens()
        {
            var sut = new Sut();
            using var opening = sut.Lock.TrackOpening();
            sut.Lock.NotifyScreenOff();
            sut.Time.Advance(Seconds(20));
            Assert.Null(opening.ExpiredReason);

            sut.Open(idleLock: false);
            sut.AssertStillOpen();

            sut.Time.Advance(Seconds(11));
            sut.AssertLocked();
        }

        [Fact]
        public async Task AVaultThatFinishedOpeningWithTheAppInTheBackgroundLocksWhenTheAppReturns()
        {
            var sut = new Sut();
            using var opening = sut.Lock.TrackOpening();
            sut.Lock.OnSleep();
            sut.Open();

            sut.Time.Advance(Minutes(3));
            sut.AssertStillOpen();

            await sut.Lock.OnResumeAsync();
            sut.AssertLocked();
        }

        [Fact]
        public async Task AClockThatWentBackwardsCountsAsExpired()
        {
            var sut = new Sut().Open();
            sut.Lock.OnSleep();
            sut.Time.Jump(-Minutes(60));

            await sut.Lock.OnResumeAsync();

            sut.AssertLocked();
        }

        [Fact]
        public void TouchingAfterTheMachineSleptPastTheTimeLocksInsteadOfRenewing()
        {
            var sut = new Sut().Open();
            sut.Time.Jump(Minutes(30));

            sut.Lock.NotifyActivity();
            sut.Time.Advance(Seconds(1));

            sut.AssertLocked();
        }

        [Fact]
        public async Task ScreenOffAndIdleTimeTogetherLockOnlyOnce()
        {
            var sut = new Sut().Open(minutes: 1);
            sut.Lock.OnSleep();
            sut.Lock.NotifyScreenOff();
            sut.Time.Advance(Minutes(5));

            await sut.Lock.OnResumeAsync();
            await sut.Lock.NotifyScreenOnAsync();

            sut.AssertLocked();
        }

        [Fact]
        public async Task WithNoVaultOpenNothingHappens()
        {
            var sut = new Sut();

            sut.Lock.NotifyActivity();
            sut.Lock.NotifyScreenOff();
            sut.Time.Advance(TimeSpan.FromHours(1));
            await sut.Lock.NotifyScreenOnAsync();
            await sut.Lock.OnResumeAsync();

            Assert.Equal(0, sut.Navigation.GoHomeCallCount);
            Assert.Equal(0, sut.Lockings);
            Assert.Null(sut.Lock.TakeNotice());
        }

        [Fact]
        public void TheReasonForTheLockIsToldOnceWithTheMinutes()
        {
            var sut = new Sut().Open(minutes: 5);
            sut.Time.Advance(Minutes(5));

            Assert.Equal(new LockNotice(LockReason.Idle, 5, UserIsBack: false), sut.Lock.TakeNotice());
            Assert.Null(sut.Lock.TakeNotice());
        }

        // O tempo anda até a tarefa que espera por ele terminar.
        private static async Task DriveAsync(FakeTimeProvider time, Task task)
        {
            while (!task.IsCompleted)
            {
                time.Advance(Seconds(1));
                await Task.Yield();
            }

            await task;
        }

        private static Task ReturnLate(Sut sut)
        {
            sut.Lock.OnSleep();
            sut.Time.Jump(Minutes(10));
            return sut.Lock.OnResumeAsync();
        }

        [Fact]
        public void AVaultOpenedAfterAReturnTheSystemNeverReportedStillLocksOnTime()
        {
            var sut = new Sut();
            sut.Lock.OnSleep();

            sut.Open();
            sut.Time.Advance(Minutes(2));

            sut.AssertLocked();
        }

        [Fact]
        public async Task ActivatingTheWindowAgainAndAgainDoesNotLockNorRestartTheCount()
        {
            var sut = new Sut().Open();
            sut.Time.Advance(Seconds(90));

            await sut.Lock.OnResumeAsync();
            await sut.Lock.OnResumeAsync();
            sut.AssertStillOpen();
            sut.Time.Advance(Seconds(30));

            sut.AssertLocked();
        }

        [Fact]
        public async Task ARecreatedWindowEndsTheSessionWithoutNavigating()
        {
            var sut = new Sut().Open(minutes: 5);
            sut.Lock.OnSleep();

            await sut.Lock.OnWindowCreatedAsync();

            Assert.False(sut.Session.IsOpen);
            Assert.Equal(1, sut.Lockings);
            Assert.Equal(0, sut.Navigation.GoHomeCallCount);
            Assert.Equal(new LockNotice(LockReason.WindowRecreated, 5, UserIsBack: true), sut.Lock.TakeNotice());
        }

        [Fact]
        public async Task TheFirstWindowOfTheAppHasNothingToLock()
        {
            var sut = new Sut();

            await sut.Lock.OnWindowCreatedAsync();

            Assert.Equal(0, sut.Lockings);
            Assert.Null(sut.Lock.TakeNotice());
        }

        [Theory]
        [InlineData(31, true)]
        [InlineData(30, false)]
        public async Task AScreenOffTheSystemDidNotReportCountsFromTheMomentTheAppLeftTheFront(int seconds, bool locks)
        {
            var sut = new Sut().Open(idleLock: false);
            sut.Lock.OnSleep();
            sut.Time.Advance(Seconds(seconds));

            await sut.Lock.NotifyScreenOnAsync(screenOffWasMissed: true);
            sut.AssertStillOpen();
            await sut.Lock.OnResumeAsync();

            if (locks)
                sut.AssertLocked();
            else
                sut.AssertStillOpen();
        }

        [Fact]
        public async Task AScreenOffReportedLateAlsoCountsFromTheMomentTheAppLeftTheFront()
        {
            var sut = new Sut().Open(idleLock: false);
            sut.Lock.OnSleep();
            sut.Time.Advance(Minutes(5));
            sut.Lock.NotifyScreenOff();

            await sut.Lock.NotifyScreenOnAsync(screenOffWasMissed: true);
            await sut.Lock.OnResumeAsync();

            sut.AssertLocked();
        }

        // O Android 14 pode entregar o aviso só depois de o app já ter voltado para a frente.
        [Theory]
        [InlineData(31, 5, true)]
        [InlineData(25, 9, false)]
        [InlineData(300, 11, false)]
        public async Task AScreenOffReportedRightAfterTheReturnStillCounts(int secondsAway, int secondsBack, bool locks)
        {
            var sut = new Sut().Open(idleLock: false);
            sut.Lock.OnSleep();
            sut.Time.Advance(Seconds(secondsAway));
            await sut.Lock.OnResumeAsync();
            await sut.Lock.OnResumeAsync();
            sut.Time.Advance(Seconds(secondsBack));

            await sut.Lock.NotifyScreenOnAsync(screenOffWasMissed: true);

            if (locks)
                sut.AssertLocked();
            else
                sut.AssertStillOpen();
        }

        [Fact]
        public async Task WithTheAppInFrontAMissedScreenOffChangesNothing()
        {
            var sut = new Sut().Open(idleLock: false);
            sut.Time.Advance(Minutes(10));

            await sut.Lock.NotifyScreenOnAsync(screenOffWasMissed: true);

            sut.AssertStillOpen();
        }

        [Fact]
        public void AnOpenFilePickerHoldsTheIdleCountAndRestartsItWhenItCloses()
        {
            var sut = new Sut().Open();
            var first = sut.Lock.PauseIdleCount();
            var second = sut.Lock.PauseIdleCount();

            sut.Time.Advance(Minutes(7));
            first.Dispose();
            first.Dispose();
            sut.Time.Advance(Minutes(7));
            sut.AssertStillOpen();

            second.Dispose();
            sut.Time.Advance(Minutes(2) - Seconds(1));
            sut.AssertStillOpen();
            sut.Time.Advance(Seconds(1));
            sut.AssertLocked();
        }

        [Fact]
        public void AFilePickerForgottenOpenStopsHoldingTheIdleCountAfterFifteenMinutes()
        {
            var sut = new Sut().Open();
            using var picker = sut.Lock.PauseIdleCount();

            sut.Time.Advance(Minutes(15) - Seconds(1));
            sut.AssertStillOpen();
            sut.Time.Advance(Seconds(1));

            sut.AssertLocked();
        }

        [Fact]
        public async Task ComingBackAnHourLaterToAnOpenFilePickerFindsTheVaultLocked()
        {
            var sut = new Sut().Open();
            var picker = sut.Lock.PauseIdleCount();
            sut.Lock.OnSleep();
            sut.Time.Advance(Minutes(60));

            // O resultado do seletor pode chegar antes do aviso de volta.
            picker.Dispose();
            await sut.Lock.OnResumeAsync();

            sut.AssertLocked();
        }

        [Fact]
        public void TurningTheScreenOffStillLocksWithAFilePickerOpen()
        {
            var sut = new Sut().Open();
            using var picker = sut.Lock.PauseIdleCount();

            sut.Lock.NotifyScreenOff();
            sut.Time.Advance(Seconds(31));

            sut.AssertLocked();
        }

        [Fact]
        public void APickerLeftBehindByAClosedVaultDoesNotHoldTheNextOne()
        {
            var sut = new Sut().Open();
            sut.Lock.PauseIdleCount();
            sut.Session.Clear();

            sut.Open();
            sut.Time.Advance(Minutes(2));

            sut.AssertLocked();
        }

        [Fact]
        public async Task ANavigationThatFailsWhileLockingIsTriedAgainRightAway()
        {
            var sut = new Sut().Open();
            sut.Navigation.GoHomeFailures = 1;

            await DriveAsync(sut.Time, ReturnLate(sut));

            Assert.False(sut.Session.IsOpen);
            Assert.Equal(2, sut.Navigation.GoHomeCallCount);
            sut.Lock.NotifyActivity();
            Assert.Equal(2, sut.Navigation.GoHomeCallCount);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WhenNavigationKeepsFailingTheNextTouchOrReturnTriesAgain(bool byReturning)
        {
            var sut = new Sut().Open();
            sut.Navigation.GoHomeFailures = 3;
            await DriveAsync(sut.Time, ReturnLate(sut));
            Assert.False(sut.Session.IsOpen);
            Assert.Equal(3, sut.Navigation.GoHomeCallCount);

            if (byReturning)
                await sut.Lock.OnResumeAsync();
            else
                sut.Lock.NotifyActivity();

            Assert.Equal(4, sut.Navigation.GoHomeCallCount);
            await sut.Lock.OnResumeAsync();
            Assert.Equal(4, sut.Navigation.GoHomeCallCount);
        }

        [Fact]
        public void ANewTimeChosenForTheOpenVaultAppliesRightAway()
        {
            var sut = new Sut().Open(minutes: 15);

            sut.Open(minutes: 1);
            sut.Time.Advance(Minutes(1));

            sut.AssertLocked();
        }

        [Fact]
        public void ATouchOnTheOpenVaultIsNoticed()
        {
            var sut = new Sut().Open();

            sut.Lock.NotifyActivity();

            Assert.Equal(1, sut.NoticedActivities);
        }

        [Fact]
        public void ATouchWithNoVaultOpenIsNotNoticed()
        {
            var sut = new Sut();

            sut.Lock.NotifyActivity();

            Assert.Equal(0, sut.NoticedActivities);
        }

        [Fact]
        public void ATouchWhileAVaultIsStillBeingOpenedIsNotNoticed()
        {
            var sut = new Sut();
            using var opening = sut.Lock.TrackOpening();

            sut.Lock.NotifyActivity();

            Assert.Equal(0, sut.NoticedActivities);
        }

        [Fact]
        public void ATouchOnAVaultThatAlreadyExpiredIsNotNoticed()
        {
            var sut = new Sut().Open();
            sut.Time.Jump(Minutes(30));

            sut.Lock.NotifyActivity();

            Assert.Equal(0, sut.NoticedActivities);
        }
    }
}
