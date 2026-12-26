using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public sealed class ProtectionPreferencesTests
    {
        private readonly FakePreferencesService _preferences = new();
        private readonly FakeTimeProvider _time = new();

        [Fact]
        public void BlockingScreenCaptureStartsOnAndIsAppliedOnStartup()
        {
            var blocker = new FakeScreenCaptureBlocker();
            var protection = new ScreenProtectionService(_preferences, blocker);

            protection.Apply();

            Assert.True(protection.IsEnabled);
            Assert.Equal([true], blocker.Applied);
        }

        [Fact]
        public void TheCaptureChoiceIsRememberedAndAppliedAtOnce()
        {
            var blocker = new FakeScreenCaptureBlocker();

            new ScreenProtectionService(_preferences, blocker).SetEnabled(false);

            Assert.False(new ScreenProtectionService(_preferences, blocker).IsEnabled);
            Assert.Equal([false], blocker.Applied);
        }

        [Fact]
        public void WhereCaptureCannotReallyBeBlockedNothingIsApplied()
        {
            var blocker = new FakeScreenCaptureBlocker { IsSupported = false };
            var protection = new ScreenProtectionService(_preferences, blocker);

            protection.SetEnabled(true);

            Assert.False(protection.IsSupported);
            Assert.Empty(blocker.Applied);
        }

        [Fact]
        public void WhoUpdatesTheAppIsNeverAskedForTheMasterPasswordPeriodically()
        {
            var schedule = new MasterPromptSchedule(_preferences);
            _time.Jump(TimeSpan.FromDays(3650));

            Assert.Equal(0, schedule.Days);
            Assert.False(schedule.IsDue(_time.GetUtcNow()));
        }

        [Theory]
        [InlineData(7)]
        [InlineData(15)]
        [InlineData(30)]
        [InlineData(90)]
        public void TheMasterPasswordIsAskedAgainAfterTheChosenDays(int days)
        {
            var schedule = new MasterPromptSchedule(_preferences);
            schedule.SetDays(days, _time.GetUtcNow());

            _time.Jump(TimeSpan.FromDays(days) - TimeSpan.FromMinutes(1));
            Assert.False(schedule.IsDue(_time.GetUtcNow()));

            _time.Jump(TimeSpan.FromMinutes(1));
            Assert.True(schedule.IsDue(_time.GetUtcNow()));
        }

        [Fact]
        public void TurningTheClockBackDoesNotPostponeTheMasterPassword()
        {
            var schedule = new MasterPromptSchedule(_preferences);
            schedule.SetDays(30, _time.GetUtcNow());

            _time.Jump(TimeSpan.FromDays(-1));

            Assert.True(schedule.IsDue(_time.GetUtcNow()));
        }
    }
}
