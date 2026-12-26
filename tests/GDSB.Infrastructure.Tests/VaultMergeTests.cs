using GDSB.Domain.Entities;
using GDSB.Domain.Merge;
using Xunit;

namespace GDSB.Infrastructure.Tests
{
    // Cada caso parte de uma lista comum, altera "aqui" e "lá" e junta. Os casos de conflito são
    // conferidos nos dois sentidos, trocando qual aparelho é o que junta.
    public class VaultMergeTests
    {
        private const string Suffix = " (deste aparelho)";

        private static SecretBox Box(string name, string pass, bool favorite = false) =>
            new() { BoxName = name, Pass = pass, User = "ana", Url = "u", Obs = "o", Favorito = favorite };

        private static SecretBox Clone(SecretBox box) => new()
        {
            Favorito = box.Favorito,
            BoxName = box.BoxName,
            Url = box.Url,
            User = box.User,
            Pass = box.Pass,
            Obs = box.Obs,
        };

        private static MergeResult Merge(
            IReadOnlyList<SecretBox> common, Action<List<SecretBox>> here, Action<List<SecretBox>> there)
        {
            var local = common.Select(Clone).ToList();
            var baseline = VaultMerge.Snapshot(local);
            here(local);
            var remote = common.Select(Clone).ToList();
            there(remote);
            return VaultMerge.Apply(remote, VaultMerge.Diff(baseline, local), Suffix);
        }

        private static string[] Show(MergeResult result) =>
            result.Boxes.Select(b => $"{b.BoxName}={b.Pass}{(b.Favorito ? "*" : "")}").ToArray();

        private static void AssertMerge(
            MergeResult result, string[] expected, params MergeNoteKind[] notes)
        {
            Assert.Equal(expected, Show(result));
            Assert.Equal(notes, result.Notes.Select(n => n.Kind));
        }

        private static readonly Action<List<SecretBox>> Nothing = _ => { };

        [Fact]
        public void ChangesOnDifferentItems_AreBothApplied_KeepingTheOrderOfTheFileFromOutside()
        {
            var common = new[] { Box("A", "1"), Box("B", "2"), Box("C", "3") };

            var result = Merge(
                common,
                here => here[2].Pass = "daqui",
                there =>
                {
                    there.Reverse();
                    there.Insert(1, Box("D", "4"));
                });

            AssertMerge(result, new[] { "C=daqui", "D=4", "B=2", "A=1" });
        }

        [Fact]
        public void TheSameItemEditedOnBothSides_StaysTwice()
        {
            var common = new[] { Box("Nubank", "velha"), Box("B", "2") };
            Action<List<SecretBox>> one = l => l[0].Pass = "um";
            Action<List<SecretBox>> two = l => l[0].Pass = "dois";

            AssertMerge(Merge(common, one, two), new[] { "Nubank=dois", "B=2", $"Nubank{Suffix}=um" }, MergeNoteKind.EditedOnBothSides);
            AssertMerge(Merge(common, two, one), new[] { "Nubank=um", "B=2", $"Nubank{Suffix}=dois" }, MergeNoteKind.EditedOnBothSides);
        }

        [Fact]
        public void TheSameEditOnBothSides_IsNotDuplicated()
        {
            var common = new[] { Box("A", "1") };
            Action<List<SecretBox>> edit = l => l[0].Pass = "igual";

            AssertMerge(Merge(common, edit, edit), new[] { "A=igual" });
        }

        [Fact]
        public void TheSameNewItemOnBothSides_EntersOnce_AndDifferentOnesBothEnter()
        {
            var common = new[] { Box("A", "1") };
            Action<List<SecretBox>> add = l => l.Add(Box("N", "x"));

            AssertMerge(Merge(common, add, add), new[] { "A=1", "N=x" });
            AssertMerge(Merge(common, add, l => l.Add(Box("N", "y"))), new[] { "A=1", "N=y", "N=x" });
        }

        [Fact]
        public void RemovedOnOneSideAndEditedOnTheOther_SurvivesEdited()
        {
            var common = new[] { Box("A", "1"), Box("B", "2") };
            Action<List<SecretBox>> remove = l => l.RemoveAt(0);
            Action<List<SecretBox>> edit = l => l[0].Pass = "nova";

            AssertMerge(Merge(common, remove, edit), new[] { "A=nova", "B=2" }, MergeNoteKind.RemovalSkippedChangedOutside);
            AssertMerge(Merge(common, edit, remove), new[] { "B=2", $"A{Suffix}=nova" }, MergeNoteKind.EditedItemNotFound);
        }

        [Fact]
        public void RemovedOnOneSideOnly_IsRemoved_AndRemovedOnBothStaysRemoved()
        {
            var common = new[] { Box("A", "1"), Box("B", "2") };
            Action<List<SecretBox>> remove = l => l.RemoveAt(0);

            AssertMerge(Merge(common, remove, Nothing), new[] { "B=2" });
            AssertMerge(Merge(common, Nothing, remove), new[] { "B=2" });
            AssertMerge(Merge(common, remove, remove), new[] { "B=2" }, MergeNoteKind.RemovalSkippedNotFound);
        }

        // Gêmeos não se distinguem: o único que sobrou lá pode ser o que ninguém mexeu aqui, então não
        // se escreve por cima dele. Vale tanto para o mesmo item quanto para um de cada lado.
        [Theory]
        [InlineData(0, 0)]
        [InlineData(0, 1)]
        [InlineData(1, 0)]
        public void IdenticalDuplicates_EditedOnBothSides_KeepBothEditsAndTheTwin(int first, int second)
        {
            var common = new[] { Box("A", "1"), Box("A", "1") };
            Action<List<SecretBox>> one = l => l[first].Pass = "x";
            Action<List<SecretBox>> two = l => l[second].Pass = "y";

            var oneMerges = Merge(common, one, two);
            var twoMerges = Merge(common, two, one);

            Assert.Equal(new[] { "1", "x", "y" }, oneMerges.Boxes.Select(b => b.Pass).Order());
            Assert.Equal(new[] { "1", "x", "y" }, twoMerges.Boxes.Select(b => b.Pass).Order());
            Assert.Equal($"A{Suffix}", oneMerges.Boxes[^1].BoxName);
            Assert.Equal("x", oneMerges.Boxes[^1].Pass);
            Assert.Equal("y", twoMerges.Boxes[^1].Pass);
            Assert.Equal(MergeNoteKind.EditedUnsureWhich, Assert.Single(oneMerges.Notes).Kind);
        }

        [Fact]
        public void IdenticalDuplicates_RemovingOne_RemovesExactlyOne_UnlessTheOtherSideAlreadyChangedOne()
        {
            var common = new[] { Box("A", "1"), Box("A", "1") };
            Action<List<SecretBox>> remove = l => l.RemoveAt(0);
            Action<List<SecretBox>> edit = l => l[0].Pass = "x";

            AssertMerge(Merge(common, remove, Nothing), new[] { "A=1" });
            AssertMerge(Merge(common, Nothing, remove), new[] { "A=1" });
            AssertMerge(Merge(common, remove, edit), new[] { "A=x", "A=1" }, MergeNoteKind.RemovalUnsureWhich);
            AssertMerge(Merge(common, edit, remove), new[] { "A=1", $"A{Suffix}=x" }, MergeNoteKind.EditedUnsureWhich);
        }

        [Fact]
        public void CopyingAnItemOnThisDevice_KeepsTheCopy()
        {
            var common = new[] { Box("A", "1") };
            Action<List<SecretBox>> copy = l => l.Add(Clone(l[0]));

            AssertMerge(Merge(common, copy, Nothing), new[] { "A=1", "A=1" });
            AssertMerge(Merge(common, Nothing, copy), new[] { "A=1", "A=1" });
        }

        [Fact]
        public void RepeatedName_ChangesOnlyTheItemThatWasEdited()
        {
            var common = new[] { Box("A", "1"), Box("A", "2") };
            Action<List<SecretBox>> first = l => l[0].Pass = "x";
            Action<List<SecretBox>> second = l => l[1].Pass = "y";

            AssertMerge(Merge(common, second, first), new[] { "A=x", "A=y" });
            AssertMerge(Merge(common, first, second), new[] { "A=x", "A=y" });
        }

        // Com nome repetido, o item que está lá pode não ser o que mudou aqui: a nota não afirma que é.
        [Fact]
        public void RepeatedName_WhenTheOtherSideRemovedOneOfThem_TheNoteSaysItIsUnsure()
        {
            var common = new[] { Box("Google", "1"), Box("Google", "2") };
            Action<List<SecretBox>> removeFirst = l => l.RemoveAt(0);
            Action<List<SecretBox>> editFirst = l => l[0].Pass = "x";

            AssertMerge(Merge(common, editFirst, removeFirst), new[] { "Google=2", $"Google{Suffix}=x" }, MergeNoteKind.EditedUnsureWhich);
            AssertMerge(Merge(common, removeFirst, removeFirst), new[] { "Google=2" }, MergeNoteKind.RemovalUnsureWhich);
        }

        // Um "Google" de cada lado agora, mas eram dois aqui: o outro foi excluído, renomeado ou chegou
        // depois.
        [Fact]
        public void RepeatedNameOnThisDeviceOnly_InAnyMoment_MakesTheNoteUnsure()
        {
            var two = new[] { Box("Google", "1"), Box("Google", "2") };
            Action<List<SecretBox>> leaveOneChanged = l =>
            {
                l.RemoveAt(1);
                l[0].Pass = "de lá";
            };

            var removedHere = Merge(two, l => { l[0].Pass = "x"; l.RemoveAt(1); }, leaveOneChanged);
            var renamedHere = Merge(two, l => { l[0].Pass = "x"; l[1].BoxName = "Outro"; }, leaveOneChanged);
            var addedHere = Merge(
                new[] { Box("Google", "1") }, l => { l[0].Pass = "x"; l.Add(Box("Google", "novo")); }, l => l[0].Pass = "de lá");

            Assert.Equal(
                new[] { MergeNoteKind.EditedUnsureWhich, MergeNoteKind.RemovalUnsureWhich },
                removedHere.Notes.Select(n => n.Kind));
            Assert.Equal(
                new[] { MergeNoteKind.EditedUnsureWhich, MergeNoteKind.EditedUnsureWhich },
                renamedHere.Notes.Select(n => n.Kind));
            Assert.Equal(MergeNoteKind.EditedUnsureWhich, Assert.Single(addedHere.Notes).Kind);
        }

        [Fact]
        public void RepeatedNameOnlyInTheFileFromOutside_MakesTheNoteUnsure()
        {
            var common = new[] { Box("Google", "1") };
            Action<List<SecretBox>> editAndAdd = l =>
            {
                l[0].Pass = "de lá";
                l.Add(Box("Google", "novo"));
            };

            AssertMerge(
                Merge(common, l => l[0].Pass = "x", editAndAdd),
                new[] { "Google=de lá", "Google=novo", $"Google{Suffix}=x" },
                MergeNoteKind.EditedUnsureWhich);
            AssertMerge(
                Merge(common, l => l.RemoveAt(0), editAndAdd),
                new[] { "Google=de lá", "Google=novo" },
                MergeNoteKind.RemovalUnsureWhich);
        }

        [Fact]
        public void OnlyOneItemWithThatName_TheNoteStillSaysItChangedOnBothSides()
        {
            var common = new[] { Box("Google", "1"), Box("Nubank", "2"), Box("Nubank", "3") };
            Action<List<SecretBox>> editThere = l => l[0].Pass = "de lá";

            Assert.Equal(
                MergeNoteKind.EditedOnBothSides,
                Assert.Single(Merge(common, l => l[0].Pass = "x", editThere).Notes).Kind);
            Assert.Equal(
                MergeNoteKind.RemovalSkippedChangedOutside,
                Assert.Single(Merge(common, l => l.RemoveAt(0), editThere).Notes).Kind);
        }

        [Fact]
        public void ItemsWithoutAName_AreKeptAndMarked()
        {
            var common = new[] { Box("", "1"), Box("", "2") };
            Action<List<SecretBox>> one = l => l[0].Pass = "x";
            Action<List<SecretBox>> two = l => l[0].Pass = "y";

            AssertMerge(Merge(common, one, two), new[] { "=y", "=2", $"{Suffix.TrimStart()}=x" }, MergeNoteKind.EditedUnsureWhich);
            AssertMerge(Merge(common, two, one), new[] { "=x", "=2", $"{Suffix.TrimStart()}=y" }, MergeNoteKind.EditedUnsureWhich);
        }

        [Fact]
        public void FavoritedOnBothSides_IsFavoritedOnce()
        {
            var common = new[] { Box("A", "1"), Box("B", "2", favorite: true) };
            Action<List<SecretBox>> toggle = l =>
            {
                l[0].Favorito = true;
                l[1].Favorito = false;
            };

            AssertMerge(Merge(common, toggle, toggle), new[] { "A=1*", "B=2" });
            AssertMerge(Merge(common, toggle, Nothing), new[] { "A=1*", "B=2" });
            AssertMerge(Merge(common, Nothing, toggle), new[] { "A=1*", "B=2" });
        }

        [Fact]
        public void FavoritedHereAndEditedThere_KeepsTheEditAndSaysTheFavoriteWasNotApplied()
        {
            var common = new[] { Box("A", "1") };
            Action<List<SecretBox>> favorite = l => l[0].Favorito = true;
            Action<List<SecretBox>> edit = l => l[0].Pass = "x";

            AssertMerge(Merge(common, favorite, edit), new[] { "A=x" }, MergeNoteKind.FavoriteNotApplied);
            AssertMerge(Merge(common, edit, favorite), new[] { "A=1*", $"A{Suffix}=x" }, MergeNoteKind.EditedOnBothSides);
        }

        // Todas as combinações de manter, editar, excluir e favoritar três itens (dois deles iguais)
        // nos dois aparelhos.
        [Fact]
        public void AnyCombinationOfChanges_NeverLosesAnItemAliveOnBothSides()
        {
            var common = new[] { Box("A", "1"), Box("A", "1"), Box("A", "2") };
            var scripts = (from a in Enumerable.Range(0, 5)
                           from b in Enumerable.Range(0, 5)
                           from c in Enumerable.Range(0, 5)
                           select new[] { a, b, c }).ToList();

            foreach (var here in scripts)
            {
                foreach (var there in scripts)
                    AssertNothingAliveIsLost(common, here, there);
            }
        }

        private static void AssertNothingAliveIsLost(SecretBox[] common, int[] here, int[] there)
        {
            var local = common.Select(Clone).ToList();
            var baseline = VaultMerge.Snapshot(local);
            local = Change(local, here);
            var remote = Change(common.Select(Clone).ToList(), there);
            var changes = VaultMerge.Diff(baseline, local);

            var merged = VaultMerge.Apply(remote, changes, Suffix).Boxes;

            var context = $"aqui {string.Join("", here)}, lá {string.Join("", there)}";
            foreach (var key in local.Select(Key).Distinct())
            {
                var expected = Math.Min(Count(local, key), Count(remote, key));
                Assert.True(Count(merged, key) >= expected, $"{context}: {key}");
            }

            foreach (var key in remote.Select(Key).Distinct())
            {
                var touchedHere = changes.Count(c => c.Before is not null && Key(c.Before) == key);
                Assert.True(Count(merged, key) >= Count(remote, key) - touchedHere, $"{context}: {key}");
            }

            // A senha escrita aqui está no resultado (um favorito sozinho vira nota).
            foreach (var change in changes.Where(c => c.After is not null && c.Before!.Pass != c.After.Pass))
                Assert.True(merged.Any(b => b.Pass == change.After!.Pass), context);
        }

        private static int Count(IEnumerable<SecretBox> boxes, (string, string, bool) key) =>
            boxes.Count(b => Key(b) == key);

        private static (string Name, string Pass, bool Favorite) Key(SecretBox box) =>
            (box.BoxName.Replace(Suffix, string.Empty), box.Pass, box.Favorito);

        // 0 mantém, 1 e 2 trocam a senha, 3 exclui, 4 inverte o favorito. Altera os itens no lugar, como o
        // editor, e devolve a lista que fica.
        private static List<SecretBox> Change(List<SecretBox> boxes, int[] script)
        {
            for (var i = 0; i < script.Length; i++)
            {
                if (script[i] is 1 or 2)
                    boxes[i].Pass = script[i] == 1 ? "2" : "3";
                else if (script[i] == 4)
                    boxes[i].Favorito = !boxes[i].Favorito;
            }

            return boxes.Where((_, i) => script[i] != 3).ToList();
        }

        [Fact]
        public void MergingAgain_DoesNotRepeatWhatTheFirstMergeAdded_AndStillSaysWhy()
        {
            var local = new List<SecretBox> { Box("A", "1"), Box("", "1") };
            var baseline = VaultMerge.Snapshot(local);
            local[0].Pass = "daqui";
            local[1].Pass = "daqui";
            var changes = VaultMerge.Diff(baseline, local);
            var first = VaultMerge.Apply(new[] { Box("A", "de lá"), Box("", "de lá") }, changes, Suffix);

            var second = VaultMerge.Apply(first.Boxes, changes, Suffix);

            Assert.Equal(Show(first), Show(second));
            Assert.Equal(first.Notes, second.Notes);
            Assert.Equal(2, second.Notes.Count);
        }

        [Fact]
        public void TwoEqualEdits_NeedTwoItemsInTheOtherVersion()
        {
            var local = new List<SecretBox> { Box("A", "1"), Box("A", "2") };
            var baseline = VaultMerge.Snapshot(local);
            local[0].Pass = "x";
            local[1].Pass = "x";
            var changes = VaultMerge.Diff(baseline, local);
            var remote = new[] { Box("A", "de lá"), Box($"A{Suffix}", "x") };

            var merged = VaultMerge.Apply(remote, changes, Suffix);

            Assert.Equal(new[] { "A=de lá", $"A{Suffix}=x", $"A{Suffix}=x" }, Show(merged));
            Assert.Equal(2, merged.Notes.Count);
        }

        [Fact]
        public void AnItemWithTheSuffixButOtherContent_DoesNotTakeThePlaceOfTheEdit()
        {
            var local = new List<SecretBox> { Box("A", "1") };
            var baseline = VaultMerge.Snapshot(local);
            local[0].Pass = "x";
            var remote = new[] { Box("A", "de lá"), Box($"A{Suffix}", "anterior") };

            var merged = VaultMerge.Apply(remote, VaultMerge.Diff(baseline, local), Suffix);

            Assert.Equal(new[] { "A=de lá", $"A{Suffix}=anterior", $"A{Suffix}=x" }, Show(merged));
        }

        [Fact]
        public void Merging_DoesNotTouchWhatItReceives()
        {
            var local = new List<SecretBox> { Box("A", "1"), Box("B", "2") };
            var baseline = VaultMerge.Snapshot(local);
            local[0].Pass = "daqui";
            local.RemoveAt(1);
            var changes = VaultMerge.Diff(baseline, local);
            var remote = new List<SecretBox> { Box("A", "de lá"), Box("B", "2") };

            var first = VaultMerge.Apply(remote, changes, Suffix);
            foreach (var box in first.Boxes)
                box.Pass = "mexido depois";
            var second = VaultMerge.Apply(remote, changes, Suffix);

            Assert.Equal(new[] { "de lá", "2" }, remote.Select(b => b.Pass));
            Assert.Equal(new[] { "A", "B" }, remote.Select(b => b.BoxName));
            Assert.Equal("daqui", Assert.Single(local).Pass);
            Assert.Equal("A", local[0].BoxName);
            Assert.Equal(new[] { "A=de lá", $"A{Suffix}=daqui" }, Show(second));
        }

        [Fact]
        public void Diff_NoticesAChangeInEveryFieldOfAnItem()
        {
            var ofEachType = new Dictionary<Type, object>
            {
                [typeof(bool)] = true,
                [typeof(DateTime?)] = DateTime.UnixEpoch,
                [typeof(string)] = "outro",
            };

            foreach (var property in typeof(SecretBox).GetProperties())
            {
                var box = Box("A", "1");
                var baseline = VaultMerge.Snapshot(new[] { box });
                property.SetValue(box, ofEachType[property.PropertyType]);

                var change = Assert.Single(VaultMerge.Diff(baseline, new[] { box }));

                Assert.Equal(property.GetValue(box), property.GetValue(change.After));
                Assert.NotEqual(property.GetValue(box), property.GetValue(change.Before));
            }
        }

        [Fact]
        public void Diff_TakesAnEmptyFieldAndAMissingOneAsTheSame()
        {
            var box = Box("A", "1");
            box.Url = null!;
            var baseline = VaultMerge.Snapshot(new[] { box });
            box.Url = string.Empty;

            Assert.Empty(VaultMerge.Diff(baseline, new[] { box }));
        }

        [Fact]
        public void NothingThatDescribesAMerge_ShowsAPassword()
        {
            const string Marker = "marca-que-nao-pode-aparecer";
            var box = Box("A", Marker);
            var baseline = VaultMerge.Snapshot(new[] { box });
            box.Obs = "mudou";
            var changes = VaultMerge.Diff(baseline, new[] { box });
            var result = VaultMerge.Apply(Array.Empty<SecretBox>(), changes, Suffix);

            var texts = new object[] { baseline[0], changes[0], result, result.Notes[0] }.Select(o => o.ToString());

            Assert.All(texts, text => Assert.DoesNotContain(Marker, text));
        }
    }
}
