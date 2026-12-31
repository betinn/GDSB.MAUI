using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class ExternalCopyTrackerTests
    {
        private const string Location = "content://fake-vault";
        private const string OtherVault = "content://outro-cofre";
        private const string Address = "content://drive/copia";
        private const string OtherAddress = "content://drive/copia-nova";

        private static readonly DateTimeOffset CopiedAt = new(2030, 1, 15, 12, 0, 0, TimeSpan.Zero);

        private readonly FakePreferencesService _preferences = new();

        [Theory]
        [InlineData("não é json")]
        [InlineData("null")]
        [InlineData("[1,2]")]
        public void AnUnreadablePreferenceIsAVaultNeverCopiedAndCountingGoesOn(string stored)
        {
            var tracker = new ExternalCopyTracker(_preferences);
            tracker.RecordChange(Location);
            var key = Assert.Single(_preferences.Keys);
            _preferences.SetString(key, stored);

            Assert.Equal(ExternalCopyState.Empty, tracker.Get(Location));

            tracker.RecordChange(Location);
            Assert.Equal(1, tracker.Get(Location).ChangesSinceCopy);
        }

        [Fact]
        public void EachVaultHasItsOwnCountUnderAHashedKeyThatSurvivesRestarts()
        {
            new ExternalCopyTracker(_preferences).RecordChange(Location, 3);

            var again = new ExternalCopyTracker(_preferences);

            Assert.Equal(3, again.Get(Location).ChangesSinceCopy);
            Assert.Equal(0, again.Get("content://outro").ChangesSinceCopy);
            Assert.Matches("^gdsb\\.externalCopy\\.[0-9a-f]{64}$", Assert.Single(_preferences.Keys));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(null)]
        public void ACopyKeptOnThisDeviceDoesNotHideTheOneThatMayBeOutsideIt(bool? isOffDevice)
        {
            var tracker = new ExternalCopyTracker(_preferences);
            tracker.RecordCopy(Location, Address, new CopyDestination("Drive", isOffDevice, "fora.GDSBX"), CopiedAt);
            tracker.RecordMasterPasswordChange(Location);
            var outside = tracker.Get(Location);

            tracker.RecordCopy(Location, Address, new CopyDestination(string.Empty, false, "local.GDSBX"), CopiedAt.AddDays(1));

            Assert.Equal(outside, tracker.Get(Location));
            Assert.Equal("fora.GDSBX", outside.FileName);
            Assert.Equal(1, outside.ChangesSinceCopy);
        }

        [Fact]
        public void ANewerCopyOnThisDeviceTakesThePlaceOfTheOlderOneOnThisDevice()
        {
            var tracker = new ExternalCopyTracker(_preferences);
            tracker.RecordChange(Location, 2);
            tracker.RecordCopy(Location, Address, new CopyDestination(string.Empty, false, "antiga.GDSBX"), CopiedAt);

            tracker.RecordCopy(Location, Address, new CopyDestination(string.Empty, false, "nova.GDSBX"), CopiedAt.AddDays(1));

            Assert.Equal("nova.GDSBX", tracker.Get(Location).FileName);
            Assert.Equal(CopiedAt.AddDays(1), tracker.Get(Location).CopiedAtUtc);
            Assert.Equal(2, tracker.Get(Location).ChangesSinceCopy);
        }

        private static CopyDestination OnDrive => new("Drive", true, "copia.GDSBX");

        [Fact]
        public void AStateSavedBeforeTheAppTrackedLostCopiesIsNotLost()
        {
            var tracker = new ExternalCopyTracker(_preferences);
            tracker.RecordChange(Location);
            _preferences.SetString(
                Assert.Single(_preferences.Keys),
                "{\"CopiedAtUtc\":\"2030-01-15T12:00:00+00:00\",\"DestinationLabel\":\"Drive\","
                + "\"FileName\":\"copia.GDSBX\",\"IsOffDevice\":true,\"ChangesSinceCopy\":2}");

            tracker.LoseCopyAt(Address);

            Assert.False(tracker.Get(Location).IsLost);
            Assert.Equal("copia.GDSBX", tracker.Get(Location).FileName);
            Assert.Equal(2, tracker.Get(Location).ChangesSinceCopy);
        }

        [Fact]
        public void AnOlderCopyBeingReplacedDoesNotLoseTheNewerOneKeptElsewhere()
        {
            var tracker = new ExternalCopyTracker(_preferences);
            tracker.RecordCopy(Location, Address, OnDrive, CopiedAt);
            tracker.RecordCopy(Location, OtherAddress, OnDrive, CopiedAt.AddDays(1));

            tracker.RecordCopy(OtherVault, Address, OnDrive, CopiedAt.AddDays(2));

            Assert.False(tracker.Get(Location).IsLost);
            Assert.False(tracker.Get(OtherVault).IsLost);
        }

        [Fact]
        public void ALostCopyKeepsCountingAndOnlyACopyThatMayBeOutsideTheDeviceReplacesIt()
        {
            var tracker = new ExternalCopyTracker(_preferences);
            tracker.RecordCopy(Location, Address, OnDrive, CopiedAt);
            tracker.LoseCopyAt(Address);
            tracker.RecordChange(Location, 2);

            tracker.RecordCopy(Location, OtherAddress, new CopyDestination(string.Empty, false, "local.GDSBX"), CopiedAt);
            Assert.True(tracker.Get(Location).IsLost);
            Assert.Equal(2, tracker.Get(Location).ChangesSinceCopy);

            tracker.RecordCopy(Location, OtherAddress, new CopyDestination(string.Empty, null, "fora.GDSBX"), CopiedAt);
            Assert.False(tracker.Get(Location).IsLost);
            Assert.Equal(0, tracker.Get(Location).ChangesSinceCopy);
        }

        [Fact]
        public void ALostCopyThatWasOnThisDeviceIsNotReplacedByAnotherOnThisDevice()
        {
            var tracker = new ExternalCopyTracker(_preferences);
            var onDevice = new CopyDestination(string.Empty, false, "local.GDSBX");
            tracker.RecordCopy(Location, Address, onDevice, CopiedAt);
            tracker.LoseCopyAt(Address);

            tracker.RecordCopy(Location, Address, onDevice, CopiedAt.AddDays(1));

            Assert.True(tracker.Get(Location).IsLost);
        }

        [Theory]
        [InlineData(3)]
        [InlineData(0)]
        public void AVaultSavedAsANewFileTakesOnlyTheCountOfChanges(int changes)
        {
            var tracker = new ExternalCopyTracker(_preferences);
            tracker.RecordCopy(Location, Address, OnDrive, CopiedAt);
            tracker.RecordMasterPasswordChange(Location);
            tracker.RecordCopy(Location, Address, OnDrive, CopiedAt);
            tracker.RecordChange(Location, changes);
            tracker.RecordCopy(OtherVault, OtherAddress, OnDrive, CopiedAt);
            tracker.RecordChange(OtherVault, 7);
            var original = tracker.Get(Location);

            tracker.StartFrom(Location, OtherVault);

            Assert.Equal(ExternalCopyState.Empty with { ChangesSinceCopy = changes }, tracker.Get(OtherVault));
            Assert.Equal(original, tracker.Get(Location));
        }

        [Fact]
        public void AVaultWhoseCopyWasLostSavedAsANewFileIsJustNeverCopied()
        {
            var tracker = new ExternalCopyTracker(_preferences);
            tracker.RecordCopy(Location, Address, OnDrive, CopiedAt);
            tracker.RecordChange(Location, 2);

            // O arquivo novo toma o lugar da própria cópia.
            tracker.StartFrom(Location, Address);

            Assert.True(tracker.Get(Location).IsLost);
            Assert.Equal(ExternalCopyState.Empty with { ChangesSinceCopy = 2 }, tracker.Get(Address));
        }

        [Fact]
        public void TheAddressOfACopyIsNeverStoredInTheClear()
        {
            new ExternalCopyTracker(_preferences).RecordCopy(Location, Address, OnDrive, CopiedAt);

            Assert.DoesNotContain(
                _preferences.Keys.Concat(_preferences.Values.Select(v => v.ToString()!)), v => v.Contains("content:"));
        }

        [Fact]
        public void APasswordChangeWithoutAnyCopyDoesNotSpeakOfAnOldOne()
        {
            var tracker = new ExternalCopyTracker(_preferences);

            tracker.RecordMasterPasswordChange(Location);

            Assert.False(tracker.Get(Location).UsesOldPassword);
            Assert.Equal(1, tracker.Get(Location).ChangesSinceCopy);
        }
    }
}
