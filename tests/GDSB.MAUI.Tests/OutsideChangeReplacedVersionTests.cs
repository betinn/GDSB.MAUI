using GDSB.Domain.Entities;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // A versão que o arquivo de fora tira da tela vai sempre para os backups, em vagas só dela. Não se perde
    // num bloqueio nem prende a pessoa no aviso.
    public sealed partial class OutsideChangeEndToEndTests
    {
        [Fact]
        public async Task ADeviceThatOnlyReadsKeepsEveryBackupOfItsOwnHoweverManyTimesItReloads()
        {
            await ChangeSettingsAsync(await OpenSettingsAsync(Open()), "retention");
            for (var i = 0; i < 5; i++)
                _files.Save(_path, Stored(), FirstCode, new SaveOptions
                {
                    Backup = SaveBackup.Keep,
                    ExpectedSignature = _files.ReadSignature(_path),
                });

            var vault = Open();
            var own = BackupIds();
            Assert.Equal(3, own.Count);

            for (var i = 0; i < 12; i++)
            {
                ThereChanges(p => Find(p, "Banco").Pass = $"de lá {i}");
                await vault.CheckOutsideChangeAsync();
                Assert.Equal($"de lá {i}", Item(vault, "Banco").Pass);
            }

            Assert.Equal(own, _backups.List().Where(b => !b.IsReplaced).Select(b => b.Id).Order());
            Assert.Equal(
                Enumerable.Range(1, 10).Select(i => $"de lá {i}").Order(),
                Replaced().Select(p => Find(p, "Banco").Pass).Order());
            Assert.Equal(Enumerable.Repeat("Conflict_ReloadedKeptToast", 12), _toasts);
        }

        [Fact]
        public async Task AVersionWrittenBeforeTheAppWasReopenedStillGoesToTheBackups()
        {
            var first = Open();
            var old = Bytes();
            await SetPasswordAsync(first, "Banco", "daqui");
            (_backups, _files) = StartServices();
            var vault = Open();
            File.WriteAllBytes(_path, old);

            await vault.CheckOutsideChangeAsync();

            Assert.Equal("Conflict_ReloadedKeptToast", Assert.Single(_toasts));
            Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "daqui");
        }

        // O outro aparelho gravou por cima mantendo tudo, e só depois a nuvem devolveu a versão antiga.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WhatWasSavedHereGoesToTheBackupsEvenAfterAReloadInBetween(bool reopensInBetween)
        {
            var vault = Open();
            var old = Bytes();
            await SetPasswordAsync(vault, "Banco", "daqui");
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            if (reopensInBetween)
                vault = Open();
            else
                await vault.CheckOutsideChangeAsync();

            _toasts.Clear();
            File.WriteAllBytes(_path, old);

            await vault.CheckOutsideChangeAsync();

            Assert.Equal("Conflict_ReloadedKeptToast", Assert.Single(_toasts));
            Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "daqui" && p.Boxes.Exists(b => b.BoxName == "Mercado"));
        }

        [Fact]
        public async Task ACloudThatKeepsSwappingTwoVersionsTakesOnePlaceForEach()
        {
            var vault = Open();
            var old = Bytes();
            await SetPasswordAsync(vault, "Banco", "daqui");
            var mine = Bytes();
            var own = BackupIds();
            _toasts.Clear();

            for (var i = 0; i < 12; i++)
            {
                File.WriteAllBytes(_path, i % 2 == 0 ? old : mine);
                await vault.CheckOutsideChangeAsync();
            }

            Assert.Equal(Enumerable.Repeat("Conflict_ReloadedKeptToast", 12), _toasts);
            Assert.Equal(["daqui", "um"], Replaced().Select(p => Find(p, "Banco").Pass).Order());
            Assert.Equal(own, _backups.List().Where(b => !b.IsReplaced).Select(b => b.Id).Order());
        }

        [Fact]
        public async Task DiscardingWithABrokenFileKeepsTheLastWholeVersionEvenIfItWasOnlyReadHere()
        {
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");
            var vault = Open();
            File.WriteAllBytes(_path, Half(Bytes()));
            await AddAsync(vault, "Nubank");
            Assert.False(vault.Conflict.CanMerge);

            await AnswerAsync(vault, "discard");

            Assert.Equal("Conflict_DiscardUnopenableOne", Assert.Single(_alerts.Confirmations).Message);
            Assert.False(_session.IsOpen);
            Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "de lá");
        }

        // ---- bloquear com o aviso aberto -------------------------------------------------------------

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ALockTriesAgainToKeepTheVersionTheDialogCouldNotKeep(bool isUnreadable)
        {
            var vault = Open();
            var old = Bytes();
            await SetPasswordAsync(vault, "Banco", "daqui");
            File.WriteAllBytes(_path, old);
            if (isUnreadable)
                _fileSystem.AfterNextRead = () => _fileSystem.FailReads = true;
            else
                BlockBackups();

            await AddAsync(vault, "Nubank");
            Assert.True(vault.Conflict.IsOpen);
            if (!isUnreadable)
                UnblockBackups();

            Assert.DoesNotContain(BackedUp(), p => Find(p, "Banco").Pass == "daqui");

            _time.Advance(TimeSpan.FromMinutes(2));
            await WaitUntilAsync(() => !_session.IsOpen);

            Assert.False(vault.Conflict.IsOpen);
            Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "daqui");
            Assert.NotNull(_drafts.Pending(_path));
        }

        [Fact]
        public async Task ALockDoesNotWaitForAReadThatNeverEndsAndStillKeepsTheVersion()
        {
            var vault = Open();
            var old = Bytes();
            await SetPasswordAsync(vault, "Banco", "daqui");
            File.WriteAllBytes(_path, old);
            using var reading = new HeldRead();

            // A primeira leitura é a que recusa a gravação; a segunda, a do aviso.
            _fileSystem.AfterNextRead = () => _fileSystem.AfterNextRead = reading.Wait;
            var save = AddAsync(vault, "Nubank");
            reading.WaitUntilHeld();

            _time.Advance(TimeSpan.FromMinutes(2));
            await WaitUntilAsync(() => !_session.IsOpen);

            Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "daqui");

            reading.Release();
            await save.WaitAsync(Patience);
            Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "daqui");
        }

        [Fact]
        public async Task ALockKeepsOnlyOnceTheVersionTheDialogAlreadyKept()
        {
            ThereChanges(p => Find(p, "Banco").Pass = "de lá 1");
            var vault = Open();
            ThereChanges(p => Find(p, "Banco").Pass = "de lá 2");
            await AddAsync(vault, "Nubank");
            Assert.True(vault.Conflict.IsOpen);

            _time.Advance(TimeSpan.FromMinutes(2));
            await WaitUntilAsync(() => !_session.IsOpen);

            Assert.Equal("de lá 1", Find(Assert.Single(Replaced()), "Banco").Pass);
        }

        // Ao abrir o aviso a versão daqui estava inteira no arquivo; antes do bloqueio, já não estava.
        [Fact]
        public async Task ALockKeepsTheVersionThatLeftTheFileWhileTheDialogWasOpen()
        {
            var vault = Open();
            var old = Bytes();
            await SetPasswordAsync(vault, "Banco", "daqui");
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");
            Assert.True(vault.Conflict.IsOpen);
            Assert.Empty(Replaced());
            File.WriteAllBytes(_path, old);

            _time.Advance(TimeSpan.FromMinutes(2));
            await WaitUntilAsync(() => !_session.IsOpen);

            Assert.Equal("daqui", Find(Assert.Single(Replaced()), "Banco").Pass);
            Assert.NotNull(_drafts.Pending(_path));
        }

        // ---- o arquivo sumiu depois de uma gravação interrompida -------------------------------------

        [Theory]
        [InlineData("elsewhere")]
        [InlineData("discard")]
        public async Task WithMineSavedElsewhereAVaultThatIsGoneDoesNotHoldTheDialog(string retry)
        {
            var vault = await FailToMergeAsync(Half);
            File.Delete(_path);

            await AnswerAsync(vault, "elsewhere");

            Assert.True(vault.Conflict.IsOpen);
            Assert.Equal(
                "Conflict_SavedElsewhereToast Conflict_WriteUncertainMessage", vault.Conflict.ErrorMessage);

            await AnswerAsync(vault, retry);

            Assert.Empty(_alerts.Confirmations);
            Assert.False(vault.Conflict.IsOpen);
            Assert.False(_session.IsOpen);
            Assert.Equal(1, _navigation.GoHomeCallCount);
            Assert.Equal(_path, _incoming.Pending?.Location);
            Assert.True(_incoming.Pending?.RequiresPassword);
            Assert.Null(_drafts.Pending(_path));
            Assert.Single(_picker.SuggestedNames);
            Assert.False(File.Exists(_path));
            Assert.Equal(["Banco", "Email", "Nubank"], Names(Stored(PathOf(Mine))));
            Assert.Contains(BackedUp(), p => p.Boxes.Exists(b => b.BoxName == "Mercado"));
        }

        // ---- o arquivo não se deixa ler depois de uma gravação interrompida -----------------------------

        [Theory]
        [InlineData("offline", "elsewhere")]
        [InlineData("offline", "discard")]
        [InlineData("held", "elsewhere")]
        [InlineData("unplugged", "elsewhere")]
        public async Task WithTheVaultOutOfReachStayingKeepsTheDialogAsItWas(string reason, string retry)
        {
            var vault = await SaveElsewhereWithTheVaultOutOfReachAsync(reason);
            var error = vault.Conflict.ErrorMessage;
            _alerts.ConfirmResult = false;

            await RetryAsync(vault, retry);

            var question = Assert.Single(_alerts.Confirmations);
            Assert.Equal("Conflict_LeaveIncompleteTitle", question.Title);
            Assert.Equal("Conflict_LeaveIncompleteMessage", question.Message);
            Assert.Equal("Conflict_LeaveIncompleteAccept", question.Accept);
            Assert.Equal("Conflict_LeaveIncompleteStay", question.Cancel);
            Assert.True(vault.Conflict.IsOpen);
            Assert.True(vault.Conflict.CanInteract);
            Assert.Equal("Conflict_SavedElsewhereToast Conflict_WriteUncertainMessage", error);
            Assert.Equal(error, vault.Conflict.ErrorMessage);
            Assert.True(_session.IsOpen);
            Assert.NotNull(_drafts.Pending(_path));

            BringTheVaultBack();
            await RetryAsync(vault, retry);

            Assert.Single(_alerts.Confirmations);
            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(["Banco", "Email", "Mercado"], Names(Stored()));
        }

        [Theory]
        [InlineData("elsewhere")]
        [InlineData("discard")]
        public async Task WithTheVaultOutOfReachThePersonCanLeaveAndNoVersionIsLost(string retry)
        {
            var vault = await SaveElsewhereWithTheVaultOutOfReachAsync("offline");
            _alerts.ConfirmResult = true;

            await RetryAsync(vault, retry);

            Assert.Single(_alerts.Confirmations);
            Assert.False(vault.Conflict.IsOpen);
            Assert.False(_session.IsOpen);
            Assert.Equal(1, _navigation.GoHomeCallCount);
            Assert.True(_incoming.Pending?.RequiresPassword);
            Assert.Null(_drafts.Pending(_path));
            Assert.Single(_picker.SuggestedNames);
            Assert.Equal(["Banco", "Email", "Nubank"], Names(Stored(PathOf(Mine))));
            Assert.Contains(BackedUp(), p => p.Boxes.Exists(b => b.BoxName == "Mercado"));
        }

        [Fact]
        public async Task ALockWithTheLeavingQuestionOpenGoesAheadAndTheLateAnswerDoesNothing()
        {
            var vault = await SaveElsewhereWithTheVaultOutOfReachAsync("offline");
            var question = new TaskCompletionSource<bool>();
            _alerts.OpenConfirmation = question;
            var retry = RetryAsync(vault, "elsewhere");
            await WaitUntilAsync(() => _alerts.Confirmations.Count == 1);

            _time.Advance(TimeSpan.FromMinutes(2));
            await WaitUntilAsync(() => !_session.IsOpen);

            Assert.False(vault.Conflict.IsOpen);
            var trips = _navigation.GoHomeCallCount;

            question.SetResult(true);
            await retry.WaitAsync(Patience);

            Assert.Equal(trips, _navigation.GoHomeCallCount);
            Assert.Null(_incoming.Pending);
            Assert.NotNull(_drafts.Pending(_path));
        }

        // ---- apoio --------------------------------------------------------------------------------

        // O meu já está no outro arquivo, e o cofre, com uma gravação pela metade, não se deixa ler.
        private async Task<VaultViewModel> SaveElsewhereWithTheVaultOutOfReachAsync(string reason)
        {
            var vault = await FailToMergeAsync(Half);
            _fileSystem.UnreadableFile = _path;
            await AnswerAsync(vault, "elsewhere");
            Assert.True(vault.Conflict.IsOpen);
            Assert.Empty(_alerts.Confirmations);
            _fileSystem.ExistsWhenUnreadable = reason switch
            {
                "held" => _ => true,
                "unplugged" => _ => false,
                _ => _ => throw new IOException("nuvem fora do ar"),
            };
            return vault;
        }

        private void BringTheVaultBack()
        {
            _fileSystem.UnreadableFile = null;
            _fileSystem.ExistsWhenUnreadable = null;
        }

        private static Task RetryAsync(VaultViewModel vault, string retry) =>
            (retry == "elsewhere" ? vault.Conflict.SaveElsewhereCommand : vault.Conflict.DiscardCommand).ExecuteAsync(null);

        private List<Profile> Replaced() =>
            _backups.List().Where(b => b.IsReplaced).Select(b => _otherDevice.Open(b.Id, FirstCode).Profile).ToList();

        private List<string> BackupIds() => _backups.List().Select(b => b.Id).Order().ToList();
    }
}
