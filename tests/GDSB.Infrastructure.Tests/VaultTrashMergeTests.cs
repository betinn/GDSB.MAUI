using GDSB.Domain.Entities;
using GDSB.Domain.Merge;
using Xunit;

namespace GDSB.Infrastructure.Tests
{
    public class VaultTrashMergeTests
    {
        private const string Suffix = " (deste aparelho)";

        private static readonly DateTime Earlier = new(2027, 3, 1, 8, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime Later = new(2027, 3, 2, 8, 0, 0, DateTimeKind.Utc);

        private static SecretBox Box(string name, string pass = "1", DateTime? deletedAt = null) =>
            new() { BoxName = name, Pass = pass, ExcluidoEm = deletedAt };

        private static SecretBox Clone(SecretBox box) => new()
        {
            Favorito = box.Favorito,
            BoxName = box.BoxName,
            Url = box.Url,
            User = box.User,
            Pass = box.Pass,
            Obs = box.Obs,
            ExcluidoEm = box.ExcluidoEm,
        };

        private static MergeResult Merge(
            SecretBox[] common, Action<List<SecretBox>> here, Action<List<SecretBox>> there)
        {
            var local = common.Select(Clone).ToList();
            var baseline = VaultMerge.Snapshot(local);
            here(local);
            var remote = common.Select(Clone).ToList();
            there(remote);
            return VaultMerge.Apply(remote, VaultMerge.Diff(baseline, local), Suffix);
        }

        private static void AssertMerge(MergeResult result, string[] expected, params MergeNoteKind[] notes)
        {
            Assert.Equal(
                expected,
                result.Boxes.Select(b => $"{b.BoxName}={b.Pass}{(b.ExcluidoEm is null ? "" : " [lixeira]")}"));
            Assert.Equal(notes, result.Notes.Select(n => n.Kind));
        }

        private static readonly Action<List<SecretBox>> Nothing = _ => { };

        [Fact]
        public void DeletingAndRestoringHere_ReachesTheFileFromOutside()
        {
            var deleted = Merge(new[] { Box("A"), Box("B") }, here => here[0].ExcluidoEm = Earlier, Nothing);
            var restored = Merge(new[] { Box("A", deletedAt: Earlier) }, here => here[0].ExcluidoEm = null, Nothing);

            AssertMerge(deleted, new[] { "A=1 [lixeira]", "B=1" });
            Assert.Equal(Earlier, deleted.Boxes[0].ExcluidoEm);
            AssertMerge(restored, new[] { "A=1" });
        }

        [Fact]
        public void WhatWasDeletedThere_StaysDeletedAfterJoining()
        {
            var result = Merge(new[] { Box("A"), Box("B") }, here => here[1].Pass = "2", there => there[0].ExcluidoEm = Later);

            AssertMerge(result, new[] { "A=1 [lixeira]", "B=2" });
        }

        [Fact]
        public void DeletedHereAndEditedThere_TheLiveItemStays()
        {
            var result = Merge(new[] { Box("A") }, here => here[0].ExcluidoEm = Earlier, there => there[0].Pass = "de lá");

            AssertMerge(result, new[] { "A=de lá" }, MergeNoteKind.RemovalSkippedChangedOutside);
        }

        [Fact]
        public void EditedHereAndDeletedThere_TheEditComesBackAsALiveItem()
        {
            var result = Merge(new[] { Box("A") }, here => here[0].Pass = "daqui", there => there[0].ExcluidoEm = Later);

            AssertMerge(result, new[] { "A=1 [lixeira]", $"A{Suffix}=daqui" }, MergeNoteKind.EditedButTrashed);
            Assert.Equal("A", result.Notes[0].BoxName);
        }

        [Fact]
        public void EditedHereWithTwoOfThatNameInTheTrashThere_TheNoteDoesNotSayWhichOne()
        {
            var result = Merge(
                new[] { Box("A") },
                here => here[0].Pass = "daqui",
                there =>
                {
                    there[0].ExcluidoEm = Later;
                    there.Add(Box("A", "outra", Earlier));
                });

            AssertMerge(
                result,
                new[] { "A=1 [lixeira]", "A=outra [lixeira]", $"A{Suffix}=daqui" },
                MergeNoteKind.EditedUnsureWhich);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void DeletedOnBothSides_StaysOnceInTheTrash_WithTheNewestDate(bool newerHere)
        {
            var result = Merge(
                new[] { Box("A") },
                here => here[0].ExcluidoEm = newerHere ? Later : Earlier,
                there => there[0].ExcluidoEm = newerHere ? Earlier : Later);

            AssertMerge(result, new[] { "A=1 [lixeira]" });
            Assert.Equal(Later, result.Boxes[0].ExcluidoEm);
        }

        [Fact]
        public void DeletedHereWhileATrashedTwinExists_TheEditedItemThereIsNotTouched()
        {
            var result = Merge(
                new[] { Box("A"), Box("A", deletedAt: Earlier) },
                here => here[0].ExcluidoEm = Later,
                there => there[0].Pass = "de lá");

            AssertMerge(result, new[] { "A=de lá", "A=1 [lixeira]" }, MergeNoteKind.RemovalUnsureWhich);
        }

        [Fact]
        public void RestoredHereAndErasedThere_TheItemComesBack()
        {
            var result = Merge(
                new[] { Box("A", deletedAt: Earlier) },
                here => here[0].ExcluidoEm = null,
                there => there.Clear());

            AssertMerge(result, new[] { $"A{Suffix}=1" }, MergeNoteKind.EditedItemNotFound);
        }

        [Fact]
        public void RestoredHereAndDeletedAgainThere_TheItemStaysLive_WithoutACopy()
        {
            var result = Merge(
                new[] { Box("A", deletedAt: Earlier) },
                here => here[0].ExcluidoEm = null,
                there => there[0].ExcluidoEm = Later);

            AssertMerge(result, new[] { "A=1" });
        }

        [Fact]
        public void ErasedHereAndRestoredThere_TheLiveItemStays()
        {
            var result = Merge(
                new[] { Box("A", deletedAt: Earlier) },
                here => here.Clear(),
                there => there[0].ExcluidoEm = null);

            AssertMerge(result, new[] { "A=1" }, MergeNoteKind.RemovalSkippedChangedOutside);
        }

        [Fact]
        public void ErasedHere_LeavesTheFileFromOutside()
        {
            var result = Merge(new[] { Box("A", deletedAt: Earlier), Box("B") }, here => here.RemoveAt(0), Nothing);

            AssertMerge(result, new[] { "B=1" });
        }
    }
}
