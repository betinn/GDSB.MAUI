using Xunit;

namespace GDSB.MAUI.Tests
{
    // O que acontece com a versão deste aparelho: quando vai para os backups, o que se diz disso e
    // como ela sai para outro arquivo.
    public sealed partial class OutsideChangeEndToEndTests
    {
        private const string Mine = "meu.GDSBX";

        // ---- dizer que ela foi para os backups ---------------------------------------------------

        [Theory]
        [InlineData("merge", true, "Conflict_MergedKeptToast")]
        [InlineData("merge", false, "Conflict_MergedToast")]
        [InlineData("discard", true, "Conflict_DiscardedKeptToast")]
        [InlineData("discard", false, null)]
        public async Task TheAnswerSaysWhenTheVersionFromHereWentToTheBackups(string answer, bool isMissing, string? toast)
        {
            var vault = Open();
            ThereChanges(p =>
            {
                if (isMissing)
                    Find(p, "Banco").Pass = "de lá";
                else
                    p.Boxes.Add(Box("Mercado"));
            });
            await vault.DeleteItemCommand.ExecuteAsync(Item(vault, "Email"));

            await AnswerAsync(vault, answer);

            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(toast, _toasts.SingleOrDefault());
            Assert.Equal(isMissing, BackedUp().Exists(p => Find(p, "Banco").Pass == "um" && p.Boxes.Count == 2));
        }

        [Theory]
        [InlineData("merge", false, "Conflict_MergedKeptToast")]
        [InlineData("merge", true, "Conflict_MergedKeptToast")]
        [InlineData("discard", false, "Conflict_DiscardedKeptToast")]
        [InlineData("discard", true, "Conflict_DiscardedKeptToast")]
        public async Task AVersionKeptWhenTheDialogOpenedIsStillMentionedIfTheFileChangesAgain(
            string answer, bool wasCut, string toast)
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var complete = Bytes();
            if (wasCut)
                File.WriteAllBytes(_path, Half(complete));
            else
                ThereChanges(p => Find(p, "Banco").Pass = "de lá");

            await vault.DeleteItemCommand.ExecuteAsync(Item(vault, "Email"));
            File.WriteAllBytes(_path, complete);

            await AnswerAsync(vault, answer);

            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(toast, Assert.Single(_toasts));
        }

        // "Salvar e copiar senha": o aviso de cópia toma o lugar do anterior na tela.
        [Fact]
        public async Task CopyingThePasswordAfterMergingDoesNotHideThatTheVersionWasKept()
        {
            var vault = Open();
            ThereChanges(p => Find(p, "Email").Pass = "de lá");
            await SetPasswordAsync(vault, "Banco", "daqui");

            await AnswerAsync(vault, "merge");

            Assert.Equal("daqui", Assert.Single(_clipboard.Calls));
            Assert.Equal("Conflict_MergedKeptToast\nVault_CopiedClearSuffix", _toasts[^1]);

            await vault.CopyPasswordCommand.ExecuteAsync(Item(vault, "Banco"));

            Assert.DoesNotContain("Conflict_", _toasts[^1]);
        }

        [Theory]
        [InlineData("name")]
        [InlineData("protections")]
        [InlineData("retention")]
        public async Task ANameOrProtectionsThatOnlyExistedHereAlsoGoToTheBackups(string change)
        {
            var vault = Open();
            var old = Bytes();
            var settings = await OpenSettingsAsync(vault);
            await ChangeSettingsAsync(settings, change);
            File.WriteAllBytes(_path, old);

            await vault.CheckOutsideChangeAsync();

            Assert.Equal("Conflict_ReloadedKeptToast", Assert.Single(_toasts));
            Assert.Single(BackedUp(), p => change switch
            {
                "name" => p.Nome == "Meu cofre",
                "protections" => p.Settings.AutoLockMinutes == 5,
                _ => p.Settings.BackupRetentionCount == 3,
            });
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ALockDuringARefusedSaveKeepsTheVersionFromHereAndThePendingChange(bool hasRoom)
        {
            var vault = Open();
            var old = Bytes();
            await SetPasswordAsync(vault, "Banco", "daqui");
            File.WriteAllBytes(_path, old);
            var blocked = PathOf("backups");
            if (!hasRoom)
            {
                Directory.Move(blocked, blocked + "-antes");
                BlockBackups();
            }

            using var reading = HoldNextRead();
            var save = AddAsync(vault, "Nubank");
            reading.WaitUntilHeld();
            _time.Advance(TimeSpan.FromMinutes(2));
            reading.Release();
            await save.WaitAsync(Patience);
            await WaitUntilAsync(() => !_session.IsOpen);

            Assert.Equal("Nubank", Assert.Single(_drafts.Pending(_path)!).After!.BoxName);
            Assert.Equal(old, Bytes());
            if (hasRoom)
                Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "daqui");
        }

        // O que se digitava só existe no aviso de desfazer, que some com o bloqueio.
        [Theory]
        [InlineData("trash")]
        [InlineData("undo")]
        public async Task ALockDuringARefusedTrashChangeAlsoKeepsWhatWasTyped(string change)
        {
            var vault = Open();
            var old = Bytes();
            await SetPasswordAsync(vault, "Email", "daqui");
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            vault.Editor.Password = "digitada";
            if (change == "undo")
                await vault.DeleteItemCommand.ExecuteAsync(null);

            File.WriteAllBytes(_path, old);
            using var reading = HoldNextRead();
            var save = change == "undo"
                ? vault.TrashNotice.UndoCommand.ExecuteAsync(null)
                : vault.DeleteItemCommand.ExecuteAsync(null);
            reading.WaitUntilHeld();
            _time.Advance(TimeSpan.FromMinutes(2));
            reading.Release();
            await save.WaitAsync(Patience);
            await WaitUntilAsync(() => !_session.IsOpen);

            var pending = Assert.Single(_drafts.Pending(_path)!);
            Assert.Equal(change == "trash", pending.After!.ExcluidoEm is not null);
            Assert.Equal("digitada", _drafts.Take(_path)?.Password);
            Assert.False(vault.TrashNotice.IsVisible);
            Assert.Equal(old, Bytes());
            Assert.Contains(BackedUp(), p =>
                Find(p, "Email").Pass == "daqui" && Trashed(p).Contains("Banco") == (change == "undo"));
        }

        // ---- guardar o meu em outro arquivo --------------------------------------------------------

        [Theory]
        [InlineData(true, "elsewhere")]
        [InlineData(true, "discard")]
        [InlineData(false, "elsewhere")]
        [InlineData(false, "discard")]
        public async Task MineIsSavedElsewhereEvenWhenTheirsCannotBePutBackYet(bool isUnreadable, string retry)
        {
            var vault = await FailToMergeAsync(Half);
            if (isUnreadable)
                _fileSystem.UnreadableFile = _path;
            else
                InterruptNextWriteOfTheVault(_ => []);

            await AnswerAsync(vault, "elsewhere");

            Assert.True(vault.Conflict.IsOpen);
            Assert.Equal(
                "Conflict_SavedElsewhereToast "
                    + (isUnreadable ? "Conflict_WriteUncertainMessage" : "Conflict_WriteInterruptedMessage"),
                vault.Conflict.ErrorMessage);
            Assert.Equal(["Banco", "Email", "Nubank"], Names(Stored(PathOf(Mine))));
            Assert.NotNull(_drafts.Pending(_path));

            // A segunda tentativa só cuida do cofre: nem pergunta, nem grava o outro arquivo de novo.
            var mine = File.ReadAllBytes(PathOf(Mine));
            _fileSystem.UnreadableFile = null;
            await AnswerAsync(vault, retry);

            Assert.False(vault.Conflict.IsOpen);
            Assert.Single(_picker.SuggestedNames);
            Assert.Empty(_alerts.Confirmations);
            Assert.Equal(mine, File.ReadAllBytes(PathOf(Mine)));
            Assert.Equal(["Banco", "Email", "Mercado"], Names(Stored()));
            Assert.Equal("Conflict_SavedElsewhereToast", Assert.Single(_toasts));
            Assert.Null(_drafts.Pending(_path));
        }

        [Fact]
        public async Task AfterSavingElsewhereTheVersionsCanStillBeMerged()
        {
            var vault = await FailToMergeAsync(Half);
            _fileSystem.UnreadableFile = _path;
            await AnswerAsync(vault, "elsewhere");
            _fileSystem.UnreadableFile = null;

            await AnswerAsync(vault, "merge");

            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(["Banco", "Email", "Mercado", "Nubank"], Names(Stored()));
        }

        // Nada daqui falhou: a nuvem só está fora do ar, e não há o que repor.
        [Fact]
        public async Task SavingElsewhereWithTheCloudOfflineFinishes()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");
            _fileSystem.UnreadableFile = _path;

            await AnswerAsync(vault, "elsewhere");

            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(["Banco", "Email", "Nubank"], Names(Stored(PathOf(Mine))));
        }

        [Theory]
        [InlineData("merge")]
        [InlineData("discard")]
        public async Task WithTheVaultUnreadableAfterAFailedWriteTheDialogWaitsAndDoesNotGuess(string answer)
        {
            var vault = await FailToMergeAsync(Half);
            _fileSystem.UnreadableFile = _path;

            await AnswerAsync(vault, answer);

            Assert.True(vault.Conflict.IsOpen);
            Assert.Equal("Conflict_WriteUncertainMessage", vault.Conflict.ErrorMessage);
            Assert.NotNull(_drafts.Pending(_path));
        }

        // Vazio por uma gravação daqui, o cofre escolhido sob outro endereço parece um arquivo novo.
        [Fact]
        public async Task ChoosingTheEmptiedVaultUnderAnotherAddressPutsTheirsBack()
        {
            var vault = await FailToMergeAsync(_ => []);
            _picker.PickSaveLocationResult = PathOf(Path.Combine(".", Path.GetFileName(_path)));

            await vault.Conflict.SaveElsewhereCommand.ExecuteAsync(null);

            Assert.True(vault.Conflict.IsOpen);
            Assert.Equal("Conflict_SameFileMessage", vault.Conflict.ErrorMessage);
            Assert.Equal(["Banco", "Email", "Mercado"], Names(Stored()));
        }

        // ---- repetir a mescla ------------------------------------------------------------------------

        [Fact]
        public async Task MergingAgainAfterALockDoesNotRepeatWhatTheFirstOneWrote()
        {
            var vault = Open();
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");
            await SetPasswordAsync(vault, "Banco", "daqui");
            _fileSystem.NextWriteLeaves = Whole;
            await AnswerAsync(vault, "merge");
            _time.Advance(TimeSpan.FromMinutes(2));
            var again = Open();
            await again.ConflictRestore;

            await AnswerAsync(again, "merge");

            Assert.Equal(["Banco", "BancoConflict_ThisDeviceSuffix", "Email"], Names(Stored()));
            Assert.Equal("Conflict_NoteEditedOnBothSides", Assert.Single(_alerts.Calls).Message);
        }

        [Fact]
        public async Task ADraftThatIsAlreadyThereWithTheSuffixIsNotAddedAgain()
        {
            var vault = Open();
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            vault.Editor.Password = "daqui";
            ThereChanges(p =>
            {
                Find(p, "Banco").Pass = "de lá";
                p.Boxes.Add(new() { BoxName = "BancoConflict_ThisDeviceSuffix", User = "maria", Pass = "daqui" });
            });
            await vault.CheckOutsideChangeAsync();

            await vault.SaveItemCommand.ExecuteAsync(null);

            Assert.False(vault.IsEditingItem);
            Assert.Equal(["Banco", "BancoConflict_ThisDeviceSuffix", "Email"], Names(Stored()));
            Assert.Equal("Conflict_NoteEditedOnBothSides", Assert.Single(_alerts.Calls).Message);
        }

        // ---- apoio --------------------------------------------------------------------------------

        // O aviso aberto depois de uma mescla que deu erro e deixou "left" no cofre.
        private async Task<ViewModels.VaultViewModel> FailToMergeAsync(Func<byte[], byte[]> left)
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");
            _fileSystem.NextWriteLeaves = left;
            await vault.Conflict.MergeCommand.ExecuteAsync(null);
            Assert.Equal("Conflict_WriteInterruptedMessage", vault.Conflict.ErrorMessage);
            return vault;
        }

        private void InterruptNextWriteOfTheVault(Func<byte[], byte[]> left)
        {
            _fileSystem.InterruptedFile = _path;
            _fileSystem.NextWriteLeaves = left;
        }
    }
}
