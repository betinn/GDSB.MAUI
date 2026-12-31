using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Merge;
using Xunit;
using static GDSB.Infrastructure.Tests.VaultHarness;

namespace GDSB.Infrastructure.Tests
{
    // O mesmo arquivo sincronizado aberto em dois aparelhos, com arquivos v1 e v2 de verdade.
    public sealed class VaultOutsideChangeTests : IDisposable
    {
        private const string Suffix = " (deste aparelho)";

        private readonly VaultHarness _app = new();
        private readonly ProfileFileService _other;
        private readonly string _path;

        public VaultOutsideChangeTests()
        {
            _path = _app.PathOf();
            _other = _app.NewOtherDevice();
        }

        public void Dispose() => _app.Dispose();

        private void CreateSharedVault(bool startsAsOldVault)
        {
            if (startsAsOldVault)
                _app.CreateOldVault(_path);
            else
                _app.CreateVault(_path);
        }

        private static SaveOptions Expecting(string signature, SaveBackup backup = SaveBackup.Default) =>
            new() { ExpectedSignature = signature, Backup = backup };

        private void OtherDeviceEdits(Action<Profile> change)
        {
            var opened = _other.Open(_path, VaultUnlockCode);
            change(opened.Profile);
            _other.Save(_path, opened.Profile, VaultUnlockCode, Expecting(opened.Signature));
        }

        private static IEnumerable<(string Name, string Pass)> NamesAndPasses(string path, ProfileFileService device) =>
            device.Open(path, VaultUnlockCode).Profile.Boxes.Select(b => (b.BoxName, b.Pass));

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SavingSeveralTimesWithNobodyElseTouchingTheFile_NeverComplains(bool startsAsOldVault)
        {
            CreateSharedVault(startsAsOldVault);
            var opened = _app.Vaults.Open(_path, VaultUnlockCode);
            Assert.Equal(opened.Signature, _app.Vaults.ReadSignature(_path));
            var signature = opened.Signature;

            for (var i = 1; i <= 3; i++)
            {
                opened.Profile.Boxes[0].Obs = $"edição {i}";
                signature = _app.Vaults.Save(_path, opened.Profile, VaultUnlockCode, Expecting(signature));

                Assert.Equal(signature, _app.Vaults.ReadSignature(_path));
                Assert.Equal(signature, _app.Vaults.Open(_path, VaultUnlockCode).Signature);
            }

            Assert.Equal("edição 3", _app.NoteIn(_path));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SavingAfterTheOtherDeviceSaved_ChangesNotAByteAndCreatesNoBackup(bool startsAsOldVault)
        {
            CreateSharedVault(startsAsOldVault);
            var here = _app.Vaults.Open(_path, VaultUnlockCode);
            OtherDeviceEdits(p => p.Boxes[0].Pass = "trocada lá");
            var onDisk = File.ReadAllBytes(_path);
            var writes = _app.Files.Writes;
            var backups = _app.BackupsOf(_path).Count;
            here.Profile.Boxes[1].Pass = "trocada aqui";

            Assert.NotEqual(here.Signature, _app.Vaults.ReadSignature(_path));
            foreach (var backup in Enum.GetValues<SaveBackup>())
            {
                Assert.Throws<VaultChangedOutsideException>(
                    () => _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(here.Signature, backup)));
            }

            Assert.Equal(writes, _app.Files.Writes);
            Assert.Equal(onDisk, File.ReadAllBytes(_path));
            Assert.Equal(backups, _app.BackupsOf(_path).Count);
        }

        public static TheoryData<Exception> ReadFailures => new()
        {
            new IOException("nuvem fora do ar"),
            new UnauthorizedAccessException("permissão revogada"),
        };

        [Theory]
        [MemberData(nameof(ReadFailures))]
        public void WhenTheFileCannotBeReadForTheCheck_NothingIsWritten(Exception failure)
        {
            var profile = _app.CreateVault(_path);
            var signature = _app.Vaults.ReadSignature(_path);
            var writes = _app.Files.Writes;
            _app.Files.ReadError = failure;

            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, profile, VaultUnlockCode, Expecting(signature)));
            Assert.Throws<IOException>(() => _app.Vaults.ReadSignature(_path));

            Assert.Equal(writes, _app.Files.Writes);
            Assert.Empty(_app.BackupsOf(_path));
        }

        // Com o tamanho informado, a leitura vazia é uma falha do provedor; sem ele, vale como mudança.
        [Theory]
        [InlineData(false, typeof(IOException))]
        [InlineData(true, typeof(VaultChangedOutsideException))]
        public void WhenTheProviderShowsTheOpenVaultAsEmpty_ItIsNotOverwritten(bool hidesSizes, Type refusal)
        {
            _app.Files.HidesSizes = hidesSizes;
            var profile = _app.CreateVault(_path);
            var signature = _app.Vaults.ReadSignature(_path);
            var writes = _app.Files.Writes;
            _app.Files.ShownAsEmpty = _path;

            Assert.Throws(refusal, () => _app.Vaults.Save(_path, profile, VaultUnlockCode, Expecting(signature)));

            Assert.Equal(writes, _app.Files.Writes);
            Assert.Empty(_app.BackupsOf(_path));
        }

        [Fact]
        public void WhenTheFileNoLongerExists_SavingPutsTheVaultBack()
        {
            var profile = _app.CreateVault(_path);
            var signature = _app.Vaults.ReadSignature(_path);
            File.Delete(_path);
            profile.Boxes[0].Obs = "de volta";

            _app.Vaults.Save(_path, profile, VaultUnlockCode, Expecting(signature));

            Assert.Equal("de volta", _app.NoteIn(_path));
        }

        [Theory]
        [InlineData(false, 0)]
        [InlineData(false, 20)]
        [InlineData(true, 0)]
        [InlineData(true, 20)]
        public void TryingAgainAfterASaveThatStoppedHalfway_IsNotTakenForAnotherDevice(bool startsAsOldVault, int bytesWritten)
        {
            CreateSharedVault(startsAsOldVault);
            var here = _app.Vaults.Open(_path, VaultUnlockCode);
            here.Profile.Boxes[0].Obs = "nova";
            _app.Files.FailWritesAfterBytes = bytesWritten;
            _app.Files.FailingWrites = 2;
            var options = Expecting(here.Signature);

            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, options));
            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, options));
            _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, options);

            Assert.Equal("nova", _app.NoteIn(_path));
        }

        [Fact]
        public void TryingAgainAfterASaveThatReportedAnErrorButReachedTheFile_IsNotTakenForAnotherDevice()
        {
            var profile = _app.CreateVault(_path);
            var options = Expecting(_app.Vaults.ReadSignature(_path));
            _app.Files.FailAfterWriting = true;
            profile.Boxes[0].Obs = "chegou";

            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, profile, VaultUnlockCode, options));
            _app.Files.FailAfterWriting = false;
            _app.Vaults.Save(_path, profile, VaultUnlockCode, options);

            Assert.Equal("chegou", _app.NoteIn(_path));
            Assert.Contains("antes", _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void AfterAFailedSave_WhatTheOtherDevicePutThereIsStillProtected()
        {
            var profile = _app.CreateVault(_path);
            var options = Expecting(_app.Vaults.ReadSignature(_path));
            _app.Files.RejectWrites = true;
            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, profile, VaultUnlockCode, options));
            _app.Files.RejectWrites = false;
            OtherDeviceEdits(p => p.Boxes[0].Obs = "de lá");

            Assert.Throws<VaultChangedOutsideException>(
                () => _app.Vaults.Save(_path, profile, VaultUnlockCode, options));

            Assert.Equal("de lá", _app.NoteIn(_path));
        }

        [Fact]
        public void CreatingOrSavingElsewhere_DoesNotCheckAnything()
        {
            var profile = _app.CreateVault(_path);
            OtherDeviceEdits(p => p.Boxes[0].Obs = "de lá");
            var copy = _app.PathOf("outro.gdsbx");

            var signature = _app.Vaults.Save(copy, profile, VaultUnlockCode, SaveOptions.NewFile);

            Assert.Equal(signature, _app.Vaults.ReadSignature(copy));
            Assert.Equal("antes", _app.NoteIn(copy));
            Assert.Equal("de lá", _app.NoteIn(_path));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void JoiningTheTwoVersions_KeepsWhatBothDevicesDidAndBacksUpTheOneFromOutside(bool startsAsOldVault)
        {
            CreateSharedVault(startsAsOldVault);
            var here = _app.Vaults.Open(_path, VaultUnlockCode);
            var baseline = VaultMerge.Snapshot(here.Profile.Boxes);
            here.Profile.Boxes[0].Pass = "daqui";
            here.Profile.Boxes.Add(new SecretBox { BoxName = "Mercado", Pass = "novo daqui" });
            OtherDeviceEdits(p =>
            {
                p.Boxes[0].Pass = "de lá";
                p.Boxes.Add(new SecretBox { BoxName = "Correio", Pass = "novo de lá" });
            });
            Assert.Throws<VaultChangedOutsideException>(
                () => _app.Vaults.Save(_path, here.Profile, VaultUnlockCode, Expecting(here.Signature)));
            var outsideBytes = File.ReadAllBytes(_path);
            _app.Advance(TimeSpan.FromMinutes(8));

            var outside = _app.Vaults.Open(_path, VaultUnlockCode);
            var merged = VaultMerge.Apply(outside.Profile.Boxes, VaultMerge.Diff(baseline, here.Profile.Boxes), Suffix);
            outside.Profile.Boxes = merged.Boxes.ToList();
            _app.Vaults.Save(_path, outside.Profile, VaultUnlockCode, Expecting(outside.Signature, SaveBackup.Keep));

            Assert.Equal(
                new[]
                {
                    ("Netflix", "de lá"), ("Banco", "áéí+<>&"), ("Correio", "novo de lá"),
                    ("Netflix" + Suffix, "daqui"), ("Mercado", "novo daqui"),
                },
                NamesAndPasses(_path, _app.Vaults));
            Assert.Equal(MergeNoteKind.EditedOnBothSides, Assert.Single(merged.Notes).Kind);
            Assert.Contains(_app.BackupsOf(_path), b => _app.Store.Read(b).SequenceEqual(outsideBytes));
        }

        [Fact]
        public void IfTheOtherDeviceSavesAgainWhileJoining_ItIsRefusedAgainAndTheSecondJoinKeepsEverything()
        {
            _app.CreateVault(_path);
            var here = _app.Vaults.Open(_path, VaultUnlockCode);
            var baseline = VaultMerge.Snapshot(here.Profile.Boxes);
            here.Profile.Boxes.Add(new SecretBox { BoxName = "Daqui", Pass = "a" });
            var changes = VaultMerge.Diff(baseline, here.Profile.Boxes);
            OtherDeviceEdits(p => p.Boxes.Add(new SecretBox { BoxName = "Lá 1", Pass = "b" }));
            var first = _app.Vaults.Open(_path, VaultUnlockCode);
            first.Profile.Boxes = VaultMerge.Apply(first.Profile.Boxes, changes, Suffix).Boxes.ToList();
            OtherDeviceEdits(p => p.Boxes.Add(new SecretBox { BoxName = "Lá 2", Pass = "c" }));
            var onDisk = File.ReadAllBytes(_path);

            Assert.Throws<VaultChangedOutsideException>(() => _app.Vaults.Save(
                _path, first.Profile, VaultUnlockCode, Expecting(first.Signature, SaveBackup.Keep)));
            Assert.Equal(onDisk, File.ReadAllBytes(_path));

            var second = _app.Vaults.Open(_path, VaultUnlockCode);
            second.Profile.Boxes = VaultMerge.Apply(second.Profile.Boxes, changes, Suffix).Boxes.ToList();
            _app.Vaults.Save(_path, second.Profile, VaultUnlockCode, Expecting(second.Signature, SaveBackup.Keep));

            Assert.Equal(
                new[] { "Netflix", "Banco", "Lá 1", "Lá 2", "Daqui" },
                NamesAndPasses(_path, _app.Vaults).Select(b => b.Name));
        }

        [Fact]
        public void KeepingThisDevicesVersion_StoresItAsABackupAndLeavesTheVaultAlone()
        {
            _app.CreateVault(_path);
            var here = _app.Vaults.Open(_path, VaultUnlockCode).Profile;
            _app.Edit(_path, here, "mais antiga");
            OtherDeviceEdits(p => p.Boxes[0].Obs = "de lá");
            var onDisk = File.ReadAllBytes(_path);
            var writes = _app.Files.Writes;
            here.Boxes[0].Obs = "só daqui";
            here.Boxes.Add(new SecretBox { BoxName = "Mercado", Pass = "novo daqui" });
            here.Settings.BackupRetentionCount = 1;
            var before = Assert.Single(_app.BackupsOf(_path));
            _app.Files.Unreadable = _path;

            _app.Vaults.KeepVersion(_path, here, VaultUnlockCode, "a daqui");

            _app.Files.Unreadable = null;
            Assert.Equal(writes, _app.Files.Writes);
            Assert.Equal(onDisk, File.ReadAllBytes(_path));
            Assert.Contains(_app.BackupsOf(_path), b => b.Id == before.Id && !b.IsReplaced);
            var kept = Assert.Single(_app.BackupsOf(_path), b => b.Id != before.Id);
            Assert.True(kept.IsReplaced);
            Assert.Equal(here.Nome, kept.VaultName);
            Assert.Equal("só daqui", _app.NoteIn(kept.Id));
            Assert.Equal(
                new[] { ("Netflix", "um"), ("Banco", "áéí+<>&"), ("Mercado", "novo daqui") },
                NamesAndPasses(kept.Id, _app.Vaults));
        }

        [Fact]
        public void TheKeptVersion_IsNotReplacedByTheSavesThatFollow()
        {
            var profile = _app.CreateVault(_path);
            _app.Edit(_path, profile, "um");
            profile.Boxes[0].Obs = "guardada";
            _app.Vaults.KeepVersion(_path, profile, VaultUnlockCode, "a daqui");

            for (var i = 0; i < 4; i++)
            {
                _app.Advance(TimeSpan.FromMinutes(1));
                _app.Edit(_path, profile, $"depois {i}");
            }

            Assert.Contains("guardada", _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void KeepingAVersion_NeverReachesTheBackupsOfAnotherVault()
        {
            _app.CreateVault(_path, Sample("do vizinho", "Vizinho"), OtherVaultUnlockCode);
            var profile = _app.CreateVault(_path);
            profile.Settings.BackupRetentionCount = 1;

            _app.Vaults.KeepVersion(_path, profile, VaultUnlockCode, "a daqui");

            Assert.Equal(2, _app.BackupsOf(_path).Count);
            Assert.Equal("do vizinho", _app.NoteIn(_app.BackupsOf(_path).Single(b => b.IsForeign).Id, OtherVaultUnlockCode));
        }

        [Fact]
        public void WhenTheVersionCannotBeKept_ItThrows_ButAFailureToPruneDoesNot()
        {
            var profile = _app.CreateVault(_path);
            var broken = new SabotagedBackupStore(_app.Store) { FailStore = true };
            var vaults = _app.NewProfileService(broken);

            Assert.Throws<IOException>(() => vaults.KeepVersion(_path, profile, VaultUnlockCode, "a daqui"));
            Assert.Empty(_app.BackupsOf(_path));

            broken.FailStore = false;
            broken.FailCommit = true;
            vaults.KeepVersion(_path, profile, VaultUnlockCode, "a daqui");
            Assert.Single(_app.BackupsOf(_path));
        }

        // O arquivo é só um pedaço: a cópia feita antes da tentativa é a única versão íntegra de lá.
        [Fact]
        public void KeepingAVersionOverAnUnfinishedWrite_DoesNotPruneTheOnlyIntactCopyOfTheFile()
        {
            var here = LeaveAnUnfinishedWriteOverTheOutsideVersion(20).Here;

            _app.Vaults.KeepVersion(_path, here, VaultUnlockCode, "a daqui");

            Assert.Equal(new[] { "de lá", "daqui" }, _app.NotesBackedUpFor(_path));
        }

        // Outro aparelho gravou "de lá", e a gravação da mescla por cima parou no meio.
        private (ProfileOpenResult Outside, Profile Here) LeaveAnUnfinishedWriteOverTheOutsideVersion(int bytesWritten)
        {
            _app.CreateVault(_path);
            var here = _app.Vaults.Open(_path, VaultUnlockCode).Profile;
            here.Boxes[0].Obs = "daqui";
            here.Settings.BackupRetentionCount = 1;
            OtherDeviceEdits(p =>
            {
                p.Boxes[0].Obs = "de lá";
                p.Settings.BackupRetentionCount = 1;
            });
            var outside = _app.Vaults.Open(_path, VaultUnlockCode);

            _app.Files.FailWritesAfterBytes = bytesWritten;
            _app.Files.FailingWrites = 1;
            Assert.Throws<IOException>(() => _app.Vaults.Save(
                _path, here, VaultUnlockCode, Expecting(outside.Signature, SaveBackup.Keep)));
            return (outside, here);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(20)]
        public void PuttingTheOutsideVersionBackOverAnUnfinishedWrite_IsAcceptedAndKeepsItsBackup(int bytesWritten)
        {
            var outside = LeaveAnUnfinishedWriteOverTheOutsideVersion(bytesWritten).Outside;
            var before = Assert.Single(_app.BackupsOf(_path));
            Assert.Equal(OwnWriteState.Partial, _app.Vaults.InspectOwnWrite(_path));

            _app.Vaults.Save(_path, outside.Profile, VaultUnlockCode, Expecting(outside.Signature));

            Assert.Equal("de lá", _app.NoteIn(_path));
            Assert.Equal(before.Id, Assert.Single(_app.BackupsOf(_path)).Id);
            Assert.Equal("de lá", _app.NoteIn(before.Id));
            Assert.Equal(OwnWriteState.None, _app.Vaults.InspectOwnWrite(_path));
        }

        [Fact]
        public void InspectingOwnWrite_TellsAPieceFromAWholeOneAndFromSomeoneElses()
        {
            var profile = _app.CreateVault(_path);
            Assert.Equal(OwnWriteState.None, _app.Vaults.InspectOwnWrite(_path));

            _app.Files.RejectWrites = true;
            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, profile, VaultUnlockCode));
            _app.Files.RejectWrites = false;
            Assert.Equal(OwnWriteState.None, _app.Vaults.InspectOwnWrite(_path));

            _app.Files.FailAfterWriting = true;
            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, profile, VaultUnlockCode));
            _app.Files.FailAfterWriting = false;
            var whole = File.ReadAllBytes(_path);
            Assert.Equal(OwnWriteState.Complete, _app.Vaults.InspectOwnWrite(_path));

            foreach (var length in new[] { 1, whole.Length - 1 })
            {
                File.WriteAllBytes(_path, whole[..length]);
                Assert.Equal(OwnWriteState.Partial, _app.Vaults.InspectOwnWrite(_path));
            }

            File.WriteAllBytes(_path, [.. whole, 0]);
            Assert.Equal(OwnWriteState.None, _app.Vaults.InspectOwnWrite(_path));

            File.WriteAllBytes(_path, whole);
            OtherDeviceEdits(p => p.Boxes[0].Obs = "de lá");
            Assert.Equal(OwnWriteState.None, _app.Vaults.InspectOwnWrite(_path));
        }

        [Theory]
        [MemberData(nameof(ReadFailures))]
        public void InspectingOwnWrite_WhenTheFileCannotBeRead_ThrowsOnlyIfAWriteHadFailed(Exception failure)
        {
            var profile = _app.CreateVault(_path);
            _app.Files.ReadError = failure;
            Assert.Equal(OwnWriteState.None, _app.Vaults.InspectOwnWrite(_path));

            _app.Files.ReadError = null;
            _app.Files.RejectWrites = true;
            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, profile, VaultUnlockCode));
            _app.Files.ReadError = failure;

            Assert.Throws<IOException>(() => _app.Vaults.InspectOwnWrite(_path));
        }

        // Um cofre íntegro que o provedor entrega vazio não pode passar por resto de gravação.
        [Fact]
        public void InspectingOwnWrite_WhenTheProviderShowsAVaultAsEmpty_Throws()
        {
            var profile = _app.CreateVault(_path);
            _app.Files.RejectWrites = true;
            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, profile, VaultUnlockCode));
            _app.Files.ShownAsEmpty = _path;

            Assert.Throws<IOException>(() => _app.Vaults.InspectOwnWrite(_path));
        }

        private void FailToSave(Profile profile) =>
            Assert.Throws<IOException>(() => _app.Vaults.Save(_path, profile, VaultUnlockCode));

        // A gravação foi recusada sem tocar no arquivo, e ele continuou lá com o conteúdo de antes.
        private void FailWithoutTouchingTheFile(Profile profile)
        {
            _app.Files.RejectWrites = true;
            FailToSave(profile);
            _app.Files.RejectWrites = false;
        }

        private void FailLeavingItEmpty(Profile profile)
        {
            _app.Files.FailWritesAfterBytes = 0;
            FailToSave(profile);
            _app.Files.FailWritesAfterBytes = null;
        }

        private void FailWithoutBeingAbleToCheck(Profile profile)
        {
            _app.Files.DuringWrite = () => _app.Files.ReadError = new UnauthorizedAccessException("permissão revogada");
            FailWithoutTouchingTheFile(profile);
            _app.Files.DuringWrite = null;
            _app.Files.ReadError = null;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnEmptyFileSeenAfterAWriteThatLeftItIntact_IsNotOverwritten(bool triesTwice)
        {
            var profile = _app.CreateVault(_path);
            var signature = _app.Vaults.ReadSignature(_path);
            FailWithoutTouchingTheFile(profile);
            if (triesTwice)
                FailWithoutTouchingTheFile(profile);
            File.WriteAllBytes(_path, []);
            var writes = _app.Files.Writes;

            Assert.Equal(OwnWriteState.None, _app.Vaults.InspectOwnWrite(_path));
            var refusal = Assert.Throws<IOException>(() => _app.Vaults.Save(_path, profile, VaultUnlockCode));
            Assert.Contains("veio vazio; nada foi gravado", refusal.Message);
            Assert.Throws<VaultChangedOutsideException>(
                () => _app.Vaults.Save(_path, profile, VaultUnlockCode, Expecting(signature)));

            Assert.Equal(writes, _app.Files.Writes);
        }

        public enum FailedWrite
        {
            LeftItEmpty,
            CouldNotBeChecked,
        }

        [Theory]
        [InlineData(FailedWrite.LeftItEmpty, false)]
        [InlineData(FailedWrite.LeftItEmpty, true)]
        [InlineData(FailedWrite.CouldNotBeChecked, false)]
        [InlineData(FailedWrite.CouldNotBeChecked, true)]
        public void WhenAnyFailedWriteMayHaveEmptiedTheFile_SavingAgainIsAccepted(FailedWrite failure, bool intactOneComesFirst)
        {
            var profile = _app.CreateVault(_path);
            var signature = _app.Vaults.ReadSignature(_path);
            var intact = File.ReadAllBytes(_path);
            Action<Profile> failsMaybeEmptying = failure == FailedWrite.LeftItEmpty ? FailLeavingItEmpty : FailWithoutBeingAbleToCheck;

            if (intactOneComesFirst)
                FailWithoutTouchingTheFile(profile);
            failsMaybeEmptying(profile);
            if (!intactOneComesFirst)
            {
                File.WriteAllBytes(_path, intact);
                FailWithoutTouchingTheFile(profile);
            }

            File.WriteAllBytes(_path, []);
            Assert.Equal(OwnWriteState.Partial, _app.Vaults.InspectOwnWrite(_path));
            profile.Boxes[0].Obs = "salva";
            _app.Vaults.Save(_path, profile, VaultUnlockCode, Expecting(signature));

            Assert.Equal("salva", _app.NoteIn(_path));
            Assert.Contains("antes", _app.NotesBackedUpFor(_path));
        }

        [Fact]
        public void TheRefusalAndTheOpenResult_NeverShowAPassword()
        {
            var profile = _app.CreateVault(_path);
            var opened = _app.Vaults.Open(_path, VaultUnlockCode);

            var refusal = Assert.Throws<VaultChangedOutsideException>(
                () => _app.Vaults.Save(_path, profile, VaultUnlockCode, Expecting("outra")));

            Assert.DoesNotContain(VaultUnlockCode, refusal.ToString());
            Assert.DoesNotContain("áéí+<>&", refusal.ToString());
            Assert.Equal(nameof(ProfileOpenResult), opened.ToString());
        }

        [Fact]
        public void TheModificationTime_IsTheOneOfTheFileOrNothing()
        {
            var fileSystem = new LocalFileSystem();
            var saved = new DateTime(2026, 9, 2, 7, 52, 0, DateTimeKind.Utc);
            _app.CreateVault(_path);

            File.SetLastWriteTimeUtc(_path, saved);
            Assert.Equal(saved, fileSystem.GetLastModifiedUtc(_path));

            File.SetLastWriteTimeUtc(_path, DateTime.UnixEpoch);
            Assert.Null(fileSystem.GetLastModifiedUtc(_path));

            Assert.Null(fileSystem.GetLastModifiedUtc(_app.PathOf("não existe.gdsbx")));
            Assert.Null(fileSystem.GetLastModifiedUtc("cofre\0.gdsbx"));
        }
    }
}
