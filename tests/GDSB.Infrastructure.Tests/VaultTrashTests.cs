using GDSB.Domain.Entities;
using GDSB.Domain.Trash;
using System.Globalization;
using Xunit;

namespace GDSB.Infrastructure.Tests
{
    public class VaultTrashTests
    {
        private static readonly DateTime Now = new(2028, 3, 10, 12, 0, 0, DateTimeKind.Utc);

        private static SecretBox Box(string name, DateTime? deletedAt = null) =>
            new() { BoxName = name, Pass = "um", ExcluidoEm = deletedAt };

        private static SecretBox Deleted(TimeSpan ago, string name = "A") => Box(name, Now - ago);

        [Fact]
        public void DeletedItems_AreSeparatedFromTheLiveOnes()
        {
            var boxes = new[] { Box("A"), Box("B", Now), Box("C") };

            Assert.Equal(new[] { "A", "C" }, VaultTrash.Live(boxes).Select(b => b.BoxName));
            Assert.Equal(new[] { "B" }, VaultTrash.Trashed(boxes).Select(b => b.BoxName));
            Assert.False(VaultTrash.IsInTrash(boxes[0]));
            Assert.True(VaultTrash.IsInTrash(boxes[1]));
        }

        [Theory]
        [InlineData(0, 30)]
        [InlineData(1, 30)]
        [InlineData(24, 29)]
        [InlineData(29 * 24, 1)]
        [InlineData((29 * 24) + 23, 1)]
        public void Before30Days_TheItemStays_AndTheCardNeverSaysZeroDays(int hoursAgo, int daysLeft)
        {
            var box = Deleted(TimeSpan.FromHours(hoursAgo));

            Assert.Equal(daysLeft, VaultTrash.DaysLeft(box, Now));
            Assert.Empty(VaultTrash.Expired(new[] { box }, Now));
        }

        [Theory]
        [InlineData(30)]
        [InlineData(400)]
        public void From30DaysOn_TheItemIsDue(int daysAgo)
        {
            var box = Deleted(TimeSpan.FromDays(daysAgo));

            Assert.Equal(0, VaultTrash.DaysLeft(box, Now));
            Assert.Same(box, Assert.Single(VaultTrash.Expired(new[] { box, Box("vivo") }, Now)));
        }

        [Fact]
        public void WithTheClockSetBack_OrAFutureDate_NothingIsErased()
        {
            var deletedNow = Box("A", Now);
            var clockSetBack = Now.AddYears(-1).AddDays(40);
            var future = Box("B", Now.AddDays(365));

            Assert.Empty(VaultTrash.Expired(new[] { deletedNow }, clockSetBack));
            Assert.Equal(30, VaultTrash.DaysLeft(deletedNow, clockSetBack));
            Assert.Empty(VaultTrash.Expired(new[] { future }, Now));
            Assert.Equal(30, VaultTrash.DaysLeft(future, Now));
        }

        // Aparelho que excluiu com o relógio em 2000: ao acertar a hora, o item não pode sumir.
        [Fact]
        public void ADateFromBeforeTheTrashExisted_IsNotCountedAsExpired()
        {
            var box = Box("A", new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            Assert.True(VaultTrash.IsInTrash(box));
            Assert.Empty(VaultTrash.Expired(new[] { box }, Now));
            Assert.Equal(30, VaultTrash.DaysLeft(box, Now));
        }

        [Theory]
        [InlineData("2026-12-25T23:59:59Z", false)]
        [InlineData("2026-12-26T00:00:00Z", true)]
        public void TheTrashIsNotOlderThanTheDayItWasCreated(string deletedAt, bool isExpired)
        {
            var box = Box("A", DateTimeOffset.Parse(deletedAt, CultureInfo.InvariantCulture).UtcDateTime);

            Assert.Equal(isExpired, VaultTrash.Expired(new[] { box }, Now).Count == 1);
            Assert.Equal(isExpired ? 0 : 30, VaultTrash.DaysLeft(box, Now));
        }

        [Fact]
        public void TheFirstDeletion_AsksForAnOwnBackup()
        {
            Assert.True(VaultTrash.NeedsOwnBackup(
                new[] { Box("A"), Box("B") }, new[] { Box("A", Now), Box("B") }, []));
            Assert.True(VaultTrash.NeedsOwnBackup(Array.Empty<SecretBox>(), new[] { Box("A", Now) }, []));
        }

        [Fact]
        public void ErasingForGood_AsksForAnOwnBackup()
        {
            var two = new[] { Box("A", Now), Box("B", Now), Box("C") };

            Assert.True(VaultTrash.NeedsOwnBackup(two, new[] { two[1], two[2] }, []));
            Assert.True(VaultTrash.NeedsOwnBackup(two, new[] { two[2] }, []));
        }

        [Fact]
        public void ErasingATrashedItemThatHasALiveTwin_AsksForAnOwnBackup()
        {
            Assert.True(VaultTrash.NeedsOwnBackup(new[] { Box("A"), Box("A", Now) }, new[] { Box("A") }, []));
        }

        [Fact]
        public void AfterAnyRecentOwnBackup_StartingTheTrashAgainNeedsNoOther()
        {
            Assert.False(VaultTrash.NeedsOwnBackup(new[] { Box("A") }, new[] { Box("A", Now) }, [[Box("outro")]]));
        }

        [Fact]
        public void ErasingForGood_NeedsNoOtherBackupOnlyWhenOneVersionHasEverythingThatLeaves()
        {
            var before = new[] { Box("A", Now), Box("B", Now), Box("C") };
            var after = new[] { Box("C") };

            Assert.False(VaultTrash.NeedsOwnBackup(before, after, [[Box("outro")], [Box("A"), Box("B", Now)]]));
            Assert.True(VaultTrash.NeedsOwnBackup(before, after, [[Box("A", Now)], [Box("B", Now)]]));
        }

        [Fact]
        public void OtherChanges_DoNotAskForAnOwnBackup()
        {
            var clean = new[] { Box("A"), Box("B") };
            var oneDeleted = new[] { Box("A", Now), Box("B") };

            Assert.False(VaultTrash.NeedsOwnBackup(clean, clean, []));
            Assert.False(VaultTrash.NeedsOwnBackup(clean, new[] { Box("A") }, []));
            Assert.False(VaultTrash.NeedsOwnBackup(oneDeleted, new[] { Box("A", Now), Box("B", Now) }, []));
            Assert.False(VaultTrash.NeedsOwnBackup(oneDeleted, clean, []));
            Assert.False(VaultTrash.NeedsOwnBackup(oneDeleted, new[] { Box("A", Now), Box("editado") }, []));
        }
    }
}
