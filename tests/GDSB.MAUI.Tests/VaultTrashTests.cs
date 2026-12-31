using GDSB.Domain.Entities;
using GDSB.Domain.Trash;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // Excluir com volta: o que a pessoa vê, o que vai para o arquivo e o que nunca some sem ela pedir.
    public sealed class VaultTrashTests : IDisposable
    {
        private const string Location = "content://fake-vault";
        private const string Typed = "t7#Kq9-vRm2xWp4eLz";

        private readonly FakeTimeProvider _time = new();
        private readonly FakeNavigationService _navigation = new();
        private readonly FakeProfileFileService _files = new();
        private readonly FakeAlertService _alerts = new();
        private readonly FakeClipboardService _clipboard = new();
        private readonly FakePreferencesService _preferences = new();
        private readonly FakeLocalizationService _localization = new();
        private readonly VaultSessionService _session = new();
        private readonly EditorDraftStore _drafts = new();
        private readonly ExternalCopyTracker _tracker;
        private readonly IdleLockService _idleLock;
        private readonly Profile _profile = new() { Nome = "Cofre" };
        private readonly VaultViewModel _vault;

        public VaultTrashTests()
        {
            _idleLock = TestServices.IdleLock(_session, _navigation, _time);
            _tracker = TestServices.Copies(_preferences);
            _profile.Boxes.Add(Box("Banco"));
            _profile.Boxes.Add(Box("Email"));
            _profile.Boxes.Add(Box("Spotify"));
            _vault = Open();
        }

        public void Dispose() => _idleLock.Dispose();

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        private int Saves => _files.SaveCalls.Count;

        private SaveBackup LastBackup => _files.SaveOptionsCalls[^1]!.Backup;

        private static SecretBox Box(string name) => new() { BoxName = name, User = "maria", Pass = "antiga" };

        private SecretBox Stored(string name) => _profile.Boxes.Single(b => b.BoxName == name);

        private SecretBoxItemViewModel Item(string name) => _vault.Items.Single(i => i.BoxName == name);

        private TrashItemViewModel Trashed(string name) => _vault.TrashItems.Single(i => i.Name == name);

        private string[] Listed => _vault.Items.Select(i => i.BoxName).ToArray();

        private string[] InTrash => _vault.TrashItems.Select(i => i.Name).ToArray();

        private Task DeleteAsync(string name) => _vault.DeleteItemCommand.ExecuteAsync(Item(name));

        // Como o desbloqueio: sessão iniciada e um ViewModel novo.
        private VaultViewModel Open()
        {
            _session.Start(new VaultSettings { AutoLockMinutes = 2 });
            var access = TestServices.Access(_files, _tracker);
            var vault = new VaultViewModel(
                new VaultInteractions(_clipboard, _alerts, new FakeAppLauncherService(), new FakeUiDispatcher()),
                access,
                _navigation,
                new VaultLifecycle(_session, _idleLock, _drafts),
                _localization,
                new ItemEditorViewModel(new PasswordGeneratorViewModel(_preferences, _localization), _localization),
                new VaultConflictViewModel(
                    access, new FakeVaultFileSystem(), new FakeFilePickerService(), _alerts, _idleLock, _time, _localization));
            vault.ApplyQueryAttributes(new Dictionary<string, object>
            {
                ["Profile"] = _profile,
                ["Location"] = Location,
                ["Password"] = "senha-do-cofre-123",
            });
            return vault;
        }

        // Já estava na Lixeira quando o cofre foi aberto.
        private VaultViewModel OpenWithTrash(params (string Name, int DaysAgo)[] trashed)
        {
            foreach (var (name, daysAgo) in trashed)
            {
                var box = Box(name);
                box.ExcluidoEm = Now.AddDays(-daysAgo);
                _profile.Boxes.Add(box);
            }

            return Open();
        }

        private void EditAndType(string name)
        {
            _vault.EditItemCommand.Execute(Item(name));
            _vault.Editor.User = "joana";
            _vault.Editor.Password = Typed;
        }

        // ---- excluir e desfazer ----------------------------------------------------------------

        [Fact]
        public async Task DeletingAsksNothingAndOffersToUndo()
        {
            _vault.OpenEditorCommand.Execute(Item("Spotify"));
            var sealsPlayed = 0;
            _vault.SecretDeleted += (_, _) => sealsPlayed++;

            await _vault.DeleteItemCommand.ExecuteAsync(null);

            Assert.Empty(_alerts.Confirmations);
            Assert.Equal(["Banco", "Email"], Listed);
            Assert.False(_vault.IsEditorOpen);
            Assert.False(_vault.ShowItemEditor);
            Assert.True(_vault.TrashNotice.IsVisible);
            Assert.Equal("Trash_MovedNotice", _vault.TrashNotice.Text);
            Assert.Contains(_localization.FormatCalls, c => c.Key == "Trash_MovedNotice" && c.Args.Contains("Spotify"));
            Assert.Equal(Now, Stored("Spotify").ExcluidoEm);
            Assert.Equal(DateTimeKind.Utc, Stored("Spotify").ExcluidoEm!.Value.Kind);
            Assert.Equal(1, Saves);
            Assert.Equal(0, sealsPlayed);
        }

        [Fact]
        public async Task UndoingBringsTheItemBackAsItWas()
        {
            await DeleteAsync("Spotify");

            await _vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            Assert.Equal(["Banco", "Email", "Spotify"], Listed);
            Assert.Null(Stored("Spotify").ExcluidoEm);
            Assert.False(_vault.HasTrash);
            Assert.False(_vault.TrashNotice.IsVisible);
            Assert.Equal(2, Saves);
        }

        [Fact]
        public async Task TheNoticeStaysLongEnoughToReadAndThenLeaves()
        {
            await DeleteAsync("Spotify");

            _time.Advance(TimeSpan.FromSeconds(7));
            Assert.True(_vault.TrashNotice.IsVisible);

            _time.Advance(TimeSpan.FromSeconds(1));
            Assert.False(_vault.TrashNotice.IsVisible);

            await _vault.TrashNotice.UndoCommand.ExecuteAsync(null);
            Assert.Equal(["Spotify"], InTrash);
        }

        [Fact]
        public async Task TheNoticeDoesNotLeaveWhileTheFocusIsOnIt()
        {
            await DeleteAsync("Spotify");
            _vault.TrashNotice.Hold();

            _time.Advance(TimeSpan.FromSeconds(60));
            Assert.True(_vault.TrashNotice.IsVisible);

            _vault.TrashNotice.Release();
            _time.Advance(TimeSpan.FromSeconds(7));
            Assert.True(_vault.TrashNotice.IsVisible);
            _time.Advance(TimeSpan.FromSeconds(1));
            Assert.False(_vault.TrashNotice.IsVisible);
        }

        [Fact]
        public async Task DeletingAnotherItemMovesTheUndoToTheLastOneWithItsOwnTime()
        {
            var shown = 0;
            _vault.TrashNotice.Shown += (_, _) => shown++;
            await DeleteAsync("Spotify");
            _time.Advance(TimeSpan.FromSeconds(6));
            await DeleteAsync("Email");
            _time.Advance(TimeSpan.FromSeconds(6));

            Assert.Equal(2, shown);
            Assert.True(_vault.TrashNotice.IsVisible);
            await _vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            Assert.Equal(["Banco", "Email"], Listed);
            Assert.Equal(["Spotify"], InTrash);
        }

        [Theory]
        [InlineData("")]
        [InlineData("banco")]
        public async Task WhatWasTypedAndNotSavedComesBackWithTheUndo(string search)
        {
            EditAndType("Spotify");

            await _vault.DeleteItemCommand.ExecuteAsync(null);

            Assert.False(_vault.IsEditingItem);
            Assert.False(_vault.IsConfirmingClose);
            Assert.Equal(("maria", "antiga"), (Stored("Spotify").User, Stored("Spotify").Pass));

            // Mesmo com a busca escondendo o item, ele reabre como o que é, e não como um novo.
            _vault.SearchText = search;
            await _vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            Assert.True(_vault.IsEditingItem);
            Assert.True(_vault.IsEditorOpen);
            Assert.Equal(("joana", Typed), (_vault.Editor.User, _vault.Editor.Password));
            Assert.True(_vault.Editor.IsDirty);

            await _vault.SaveItemCommand.ExecuteAsync(null);
            Assert.Equal(3, _profile.Boxes.Count);
            Assert.Equal(("joana", Typed), (Stored("Spotify").User, Stored("Spotify").Pass));
        }

        [Fact]
        public async Task UndoingWithADraftAsksBeforeLeavingAnotherUnsavedEdit()
        {
            EditAndType("Spotify");
            await _vault.DeleteItemCommand.ExecuteAsync(null);
            _vault.EditItemCommand.Execute(Item("Banco"));
            _vault.Editor.Obs = "anotação";

            await _vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            Assert.True(_vault.IsConfirmingClose);
            Assert.Equal("anotação", _vault.Editor.Obs);
            Assert.Equal(["Spotify"], InTrash);

            await _vault.SaveAndCloseCommand.ExecuteAsync(null);

            Assert.Equal("anotação", Stored("Banco").Obs);
            Assert.False(_vault.HasTrash);
            Assert.Equal("Spotify", _vault.Editor.Name);
            Assert.Equal(Typed, _vault.Editor.Password);
        }

        [Fact]
        public async Task UndoingWithoutADraftLeavesAnotherEditAlone()
        {
            await DeleteAsync("Spotify");
            EditAndType("Banco");

            await _vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            Assert.False(_vault.HasTrash);
            Assert.True(_vault.IsEditingItem);
            Assert.Equal(("Banco", Typed), (_vault.Editor.Name, _vault.Editor.Password));
        }

        [Fact]
        public async Task ADeleteThatCannotBeSavedKeepsTheItemAndWhatWasTyped()
        {
            EditAndType("Spotify");
            _files.SaveException = new IOException("disco cheio");

            await _vault.DeleteItemCommand.ExecuteAsync(null);

            Assert.Null(Stored("Spotify").ExcluidoEm);
            Assert.Contains("Spotify", Listed);
            Assert.False(_vault.HasTrash);
            Assert.False(_vault.TrashNotice.IsVisible);
            Assert.True(_vault.IsEditingItem);
            Assert.Equal(Typed, _vault.Editor.Password);
            Assert.Equal("Vault_GenericSaveErrorMessage", Assert.Single(_alerts.Calls).Message);
        }

        [Fact]
        public async Task AnUndoThatCannotBeSavedLeavesTheItemInTheTrashAndCanBeTriedAgain()
        {
            EditAndType("Spotify");
            await _vault.DeleteItemCommand.ExecuteAsync(null);
            _files.SaveException = new IOException("disco cheio");

            await _vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            Assert.Equal(["Spotify"], InTrash);
            Assert.Single(_alerts.Calls);
            Assert.False(_vault.IsEditingItem);
            Assert.True(_vault.TrashNotice.IsVisible);

            _files.SaveException = null;
            await _vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            Assert.False(_vault.HasTrash);
            Assert.Equal(Typed, _vault.Editor.Password);
        }

        [Fact]
        public async Task ANewItemHasNothingToDelete()
        {
            _vault.AddNewItemCommand.Execute(null);
            Assert.False(_vault.ShowItemActions);

            await _vault.DeleteItemCommand.ExecuteAsync(null);

            Assert.True(_vault.IsEditingItem);
            Assert.Equal(0, Saves);
        }

        // ---- a Lixeira --------------------------------------------------------------------------

        [Fact]
        public async Task TheTrashOnlyAppearsWhenThereIsSomethingInIt()
        {
            Assert.False(_vault.HasTrash);
            _vault.SetFilterTrashCommand.Execute(null);
            Assert.False(_vault.IsTrashSelected);

            await DeleteAsync("Spotify");

            Assert.True(_vault.HasTrash);
            Assert.Equal(1, _vault.TrashCount);
            Assert.Equal("Trash_ChipFormat", _vault.TrashChipText);
            Assert.False(_vault.IsTrashSelected);
        }

        [Fact]
        public async Task TheTrashShowsTheMostRecentFirstWhateverIsInTheSearch()
        {
            await DeleteAsync("Email");
            _time.Advance(TimeSpan.FromSeconds(10));
            await DeleteAsync("Spotify");
            _vault.SearchText = "banco";

            _vault.SetFilterTrashCommand.Execute(null);

            Assert.Equal(["Spotify", "Email"], InTrash);
            Assert.False(_vault.IsVaultListVisible);
            Assert.False(_vault.HasSearchResultCount);
            Assert.False(_vault.IsListEmpty);

            _vault.SetFilterAllCommand.Execute(null);

            Assert.Equal("banco", _vault.SearchText);
            Assert.Equal(["Banco"], Listed);
        }

        [Fact]
        public async Task OneFilterIsChosenAtATime()
        {
            await DeleteAsync("Spotify");
            _vault.SetFilterFavoritesCommand.Execute(null);

            _vault.SetFilterTrashCommand.Execute(null);
            Assert.Equal((false, false, true), (_vault.IsAllFilterSelected, _vault.FilterFavoritesOnly, _vault.IsTrashSelected));

            _vault.SetFilterFavoritesCommand.Execute(null);
            Assert.Equal((false, true, false), (_vault.IsAllFilterSelected, _vault.FilterFavoritesOnly, _vault.IsTrashSelected));

            _vault.SetFilterAllCommand.Execute(null);
            Assert.Equal((true, false, false), (_vault.IsAllFilterSelected, _vault.FilterFavoritesOnly, _vault.IsTrashSelected));
        }

        [Fact]
        public void WhatIsInTheTrashIsOutOfTheSearchTheFavoritesAndTheCounts()
        {
            var starred = Box("Netflix");
            starred.Favorito = true;
            starred.ExcluidoEm = Now.AddDays(-1);
            _profile.Boxes.Add(starred);
            var vault = Open();

            vault.SearchText = "netflix";
            Assert.Empty(vault.Items);
            Assert.Equal("Vault_EmptySearchTitle", vault.EmptyListTitle);

            vault.SearchText = "maria";
            Assert.Equal(3, vault.Items.Count);
            Assert.Equal("Vault_SearchResultCountMany", vault.SearchResultCountText);
            Assert.Contains(_localization.FormatCalls, c => c.Key == "Vault_SearchResultCountMany" && c.Args.Contains(3));

            vault.SearchText = string.Empty;
            vault.SetFilterFavoritesCommand.Execute(null);
            Assert.Empty(vault.Items);
            Assert.Equal("Vault_EmptyFavoritesTitle", vault.EmptyListTitle);
        }

        [Fact]
        public async Task AVaultWithOnlyDeletedItemsIsAnEmptyVault()
        {
            foreach (var name in new[] { "Banco", "Email", "Spotify" })
                await DeleteAsync(name);

            Assert.True(_vault.IsListEmpty);
            Assert.Equal("Vault_EmptyVaultTitle", _vault.EmptyListTitle);
        }

        // O card não tem por onde ler nem copiar.
        [Fact]
        public void ACardInTheTrashOffersOnlyRestoreAndMoreOptions()
        {
            var members = typeof(TrashItemViewModel).GetProperties().Select(p => p.Name).Order();

            Assert.Equal(
                ["DaysLeftText", "DeleteForeverCommand", "Initial", "IsMenuOpen", "MoreOptionsCommand", "Name", "RestoreCommand"],
                members);
        }

        [Fact]
        public async Task AnItemInTheTrashCannotBeOpenedEditedOrStarred()
        {
            var stale = Item("Spotify");
            await DeleteAsync("Spotify");

            await _vault.OpenEditorCommand.ExecuteAsync(stale);
            await _vault.EditItemCommand.ExecuteAsync(stale);
            await _vault.ToggleFavoriteCommand.ExecuteAsync(stale);
            await _vault.DeleteItemCommand.ExecuteAsync(stale);

            Assert.False(_vault.IsEditorOpen);
            Assert.False(_vault.ShowItemEditor);
            Assert.False(Stored("Spotify").Favorito);
            Assert.Equal(1, Saves);
        }

        [Fact]
        public async Task InTheTrashThereIsNoNewItemNoSearchAndNoItemInThePanel()
        {
            await DeleteAsync("Spotify");
            _vault.OnSizeChanged(1200);
            _vault.OpenEditorCommand.Execute(Item("Banco"));
            var searches = 0;
            _vault.FocusSearchRequested += (_, _) => searches++;

            _vault.SetFilterTrashCommand.Execute(null);
            Assert.False(_vault.ShowItemEditor);

            await _vault.AddNewItemCommand.ExecuteAsync(null);
            _vault.FocusSearchCommand.Execute(null);

            Assert.False(_vault.IsEditingItem);
            Assert.Equal(0, searches);
        }

        [Theory]
        [InlineData("save")]
        [InlineData("discard")]
        [InlineData("close")]
        public async Task AnEditThatEndsWithTheTrashChosenLeavesNoItemInThePanel(string end)
        {
            await DeleteAsync("Spotify");
            _vault.OnSizeChanged(1200);
            _vault.EditItemCommand.Execute(Item("Banco"));
            if (end != "close")
                _vault.Editor.User = "joana";

            _vault.SetFilterTrashCommand.Execute(null);
            Assert.True(_vault.IsEditingItem);

            if (end == "save")
                await _vault.SaveItemCommand.ExecuteAsync(null);
            else
                await _vault.GoBackCommand.ExecuteAsync(null);

            if (end == "discard")
                await _vault.DiscardAndCloseCommand.ExecuteAsync(null);

            Assert.Equal(end == "save" ? "joana" : "maria", Stored("Banco").User);
            Assert.True(_vault.IsTrashSelected);
            Assert.False(_vault.IsEditingItem);
            Assert.False(_vault.ShowItemEditor);
            Assert.False(_vault.IsEditorOpen);
        }

        [Fact]
        public async Task RestoringTheLastOneGoesBackToAllItems()
        {
            await DeleteAsync("Spotify");
            await DeleteAsync("Email");
            _vault.SetFilterTrashCommand.Execute(null);

            await Trashed("Spotify").RestoreCommand.ExecuteAsync(null);
            Assert.True(_vault.IsTrashSelected);

            await Trashed("Email").RestoreCommand.ExecuteAsync(null);
            Assert.False(_vault.IsTrashSelected);
            Assert.True(_vault.IsAllFilterSelected);
            Assert.Equal(["Banco", "Email", "Spotify"], Listed);
            Assert.False(_vault.TrashNotice.IsVisible);
        }

        [Fact]
        public async Task RestoringFromTheListAlsoBringsBackWhatTheNoticeStillOffered()
        {
            EditAndType("Spotify");
            await _vault.DeleteItemCommand.ExecuteAsync(null);
            _vault.SetFilterTrashCommand.Execute(null);

            await Trashed("Spotify").RestoreCommand.ExecuteAsync(null);

            Assert.True(_vault.IsEditingItem);
            Assert.Equal(Typed, _vault.Editor.Password);
            Assert.False(_vault.TrashNotice.IsVisible);
        }

        [Fact]
        public async Task ARestoreThatCannotBeSavedLeavesTheItemInTheTrash()
        {
            var vault = OpenWithTrash(("Netflix", 3));
            vault.SetFilterTrashCommand.Execute(null);
            _files.SaveException = new IOException("disco cheio");

            await vault.TrashItems.Single().RestoreCommand.ExecuteAsync(null);

            Assert.Equal(Now.AddDays(-3), Stored("Netflix").ExcluidoEm);
            Assert.True(vault.IsTrashSelected);
            Assert.Single(vault.TrashItems);
            Assert.Single(_alerts.Calls);
            Assert.False(vault.TrashNotice.IsVisible);
        }

        [Theory]
        [InlineData(0, "Trash_DaysLeftMany", 30)]
        [InlineData(3, "Trash_DaysLeftMany", 27)]
        [InlineData(29, "Trash_DaysLeftOne", null)]
        [InlineData(30, "Trash_DueOnNextSave", null)]
        [InlineData(400, "Trash_DueOnNextSave", null)]
        [InlineData(-5, "Trash_DaysLeftMany", 30)]
        public void EachCardSaysHowLongIsLeft(int daysAgo, string text, int? days)
        {
            var vault = OpenWithTrash(("Netflix", daysAgo));

            Assert.Equal(text, vault.TrashItems.Single().DaysLeftText);
            if (days is { } left)
                Assert.Contains(_localization.FormatCalls, c => c.Key == text && c.Args.Contains(left));
        }

        [Fact]
        public void ChangingTheLanguageRefreshesTheTrashAndTheNotice()
        {
            var vault = OpenWithTrash(("Netflix", 3));
            var changed = new List<string?>();
            vault.TrashItems.Single().PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            vault.TrashNotice.PropertyChanged += (_, e) => changed.Add($"aviso:{e.PropertyName}");

            _localization.SetLanguage(GDSB.MAUI.Localization.AppLanguage.En);

            Assert.Contains(nameof(TrashItemViewModel.DaysLeftText), changed);
            Assert.Contains("aviso:", changed);
        }

        [Fact]
        public async Task OnlyOneMenuIsOpenAtATimeAndGoingBackClosesItFirst()
        {
            await DeleteAsync("Spotify");
            await DeleteAsync("Email");
            _vault.SetFilterTrashCommand.Execute(null);

            Trashed("Spotify").MoreOptionsCommand.Execute(null);
            Trashed("Email").MoreOptionsCommand.Execute(null);
            Assert.Equal((false, true), (Trashed("Spotify").IsMenuOpen, Trashed("Email").IsMenuOpen));

            await _vault.GoBackCommand.ExecuteAsync(null);
            Assert.False(Trashed("Email").IsMenuOpen);
            Assert.Equal(0, _navigation.GoHomeCallCount);

            await _vault.GoBackCommand.ExecuteAsync(null);
            Assert.Equal(1, _navigation.GoHomeCallCount);
        }

        // ---- apagar de vez ----------------------------------------------------------------------

        [Fact]
        public async Task DeletingForeverAsksFirstAndCancellingWritesNothing()
        {
            var vault = OpenWithTrash(("Netflix", 3));

            await vault.TrashItems.Single().DeleteForeverCommand.ExecuteAsync(null);

            var question = Assert.Single(_alerts.Confirmations);
            Assert.Equal(
                ("Trash_DeleteForeverTitle", "Trash_DeleteForeverMessage", "Trash_DeleteForeverButton", "Common_Cancel"),
                question);
            Assert.Contains(_localization.FormatCalls, c => c.Key == "Trash_DeleteForeverMessage" && c.Args.Contains("Netflix"));
            Assert.Equal(0, Saves);
            Assert.Single(vault.TrashItems);
        }

        [Fact]
        public async Task DeletingForeverTakesOnlyThatItemAndKeepsABackupFirst()
        {
            var vault = OpenWithTrash(("Netflix", 3), ("Orkut", 5));
            var sealsPlayed = 0;
            vault.SecretDeleted += (_, _) => sealsPlayed++;
            _alerts.ConfirmResult = true;

            await vault.TrashItems.Single(i => i.Name == "Netflix").DeleteForeverCommand.ExecuteAsync(null);

            Assert.Equal(["Banco", "Email", "Spotify", "Orkut"], _profile.Boxes.Select(b => b.BoxName));
            Assert.Equal(SaveBackup.Keep, LastBackup);
            Assert.Equal(1, sealsPlayed);
            Assert.Equal(1, _tracker.Get(Location).ChangesSinceCopy);
        }

        [Fact]
        public async Task EmptyingTheTrashSaysHowManyAndCancellingWritesNothing()
        {
            var vault = OpenWithTrash(("Netflix", 3), ("Orkut", 5));
            vault.SetFilterTrashCommand.Execute(null);

            await vault.EmptyTrashCommand.ExecuteAsync(null);

            Assert.Equal("Trash_EmptyMessageMany", Assert.Single(_alerts.Confirmations).Message);
            Assert.Contains(_localization.FormatCalls, c => c.Key == "Trash_EmptyMessageMany" && c.Args.Contains(2));
            Assert.Equal(0, Saves);
            Assert.Equal(2, vault.TrashCount);
            Assert.True(vault.IsTrashSelected);
        }

        [Fact]
        public async Task EmptyingTheTrashLeavesTheLiveItemsKeepsABackupAndCountsEachItem()
        {
            var vault = OpenWithTrash(("Netflix", 3), ("Orkut", 40));
            vault.SetFilterTrashCommand.Execute(null);
            _alerts.ConfirmResult = true;

            await vault.EmptyTrashCommand.ExecuteAsync(null);

            Assert.Equal(["Banco", "Email", "Spotify"], _profile.Boxes.Select(b => b.BoxName));
            Assert.Equal(1, Saves);
            Assert.Equal(SaveBackup.Keep, LastBackup);
            Assert.Equal(2, _tracker.Get(Location).ChangesSinceCopy);
            Assert.False(vault.HasTrash);
            Assert.True(vault.IsAllFilterSelected);
        }

        [Fact]
        public async Task EmptyingATrashWithOneItemHasItsOwnSentence()
        {
            var vault = OpenWithTrash(("Netflix", 3));

            await vault.EmptyTrashCommand.ExecuteAsync(null);

            Assert.Equal("Trash_EmptyMessageOne", Assert.Single(_alerts.Confirmations).Message);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WhatCannotBeSavedAsGoneStaysInTheTrash(bool everything)
        {
            var vault = OpenWithTrash(("Netflix", 3), ("Orkut", 40));
            _alerts.ConfirmResult = true;
            _files.SaveException = new IOException("disco cheio");

            await (everything
                ? vault.EmptyTrashCommand.ExecuteAsync(null)
                : vault.TrashItems[0].DeleteForeverCommand.ExecuteAsync(null));

            Assert.Equal(["Banco", "Email", "Spotify", "Netflix", "Orkut"], _profile.Boxes.Select(b => b.BoxName));
            Assert.Equal(2, vault.TrashCount);
            Assert.Single(_alerts.Calls);
            Assert.Equal(0, _tracker.Get(Location).ChangesSinceCopy);
        }

        [Fact]
        public async Task SayingYesAfterTheVaultLockedDeletesNothing()
        {
            var vault = OpenWithTrash(("Netflix", 3));
            _alerts.OpenConfirmation = new TaskCompletionSource<bool>();
            var asking = vault.EmptyTrashCommand.ExecuteAsync(null);

            _time.Advance(TimeSpan.FromMinutes(2));
            Assert.False(_session.IsOpen);
            _alerts.OpenConfirmation.SetResult(true);
            await asking;

            Assert.Equal(0, Saves);
            Assert.Contains(_profile.Boxes, b => b.BoxName == "Netflix");
            Assert.Empty(_alerts.Calls);
        }

        // ---- 30 dias ----------------------------------------------------------------------------

        [Fact]
        public async Task AnExpiredItemOnlyLeavesWhenThePersonSavesAnItem()
        {
            var vault = OpenWithTrash(("Orkut", 40), ("Netflix", 3));
            await vault.CheckOutsideChangeAsync();
            Assert.Equal(0, Saves);

            await vault.ToggleFavoriteCommand.ExecuteAsync(vault.Items.Single(i => i.BoxName == "Banco"));
            Assert.Equal(SaveBackup.Transient, LastBackup);
            Assert.Contains(_profile.Boxes, b => b.BoxName == "Orkut");

            vault.EditItemCommand.Execute(vault.Items.Single(i => i.BoxName == "Banco"));
            vault.Editor.User = "joana";
            await vault.SaveItemCommand.ExecuteAsync(null);

            Assert.DoesNotContain(_profile.Boxes, b => b.BoxName == "Orkut");
            Assert.Equal(["Netflix"], vault.TrashItems.Select(i => i.Name));
            Assert.Equal(SaveBackup.Keep, LastBackup);

            // Só a edição conta: a expiração não é uma alteração da pessoa.
            Assert.Equal(1, _tracker.Get(Location).ChangesSinceCopy);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task EveryItemSaveTakesTheExpiredOnesAlong(bool isNew)
        {
            var vault = OpenWithTrash(("Orkut", 40), ("Netflix", 3));
            if (isNew)
            {
                vault.AddNewItemCommand.Execute(null);
                vault.Editor.Name = "Loja";
            }
            else
            {
                vault.EditItemCommand.Execute(vault.Items[0]);
            }

            vault.Editor.Password = Typed;
            await vault.SaveItemCommand.ExecuteAsync(null);

            Assert.DoesNotContain(_profile.Boxes, b => b.BoxName == "Orkut");
            Assert.Contains(_profile.Boxes, b => b.BoxName == "Netflix");
            Assert.Equal(SaveBackup.Keep, LastBackup);
        }

        // Quem mexe num vencido pode querer os outros, e a pergunta de "Excluir de vez" fala de um só.
        [Theory]
        [InlineData("excluir", 1)]
        [InlineData("desfazer", 2)]
        [InlineData("restaurar", 1)]
        [InlineData("excluir de vez", 1)]
        public async Task ChangingAnotherItemLeavesTheExpiredOneInTheTrash(string action, int saves)
        {
            var vault = OpenWithTrash(("Orkut", 40), ("Netflix", 35));
            var netflix = vault.TrashItems.Single(i => i.Name == "Netflix");
            var written = new List<string[]>();
            _files.OnSave = p => written.Add(VaultTrash.Trashed(p.Boxes).Select(b => b.BoxName).ToArray());
            _alerts.ConfirmResult = true;

            switch (action)
            {
                case "restaurar":
                    await netflix.RestoreCommand.ExecuteAsync(null);
                    break;
                case "excluir de vez":
                    await netflix.DeleteForeverCommand.ExecuteAsync(null);
                    break;
                default:
                    await vault.DeleteItemCommand.ExecuteAsync(vault.Items[0]);
                    if (action == "desfazer")
                        await vault.TrashNotice.UndoCommand.ExecuteAsync(null);
                    break;
            }

            Assert.Equal(saves, written.Count);
            Assert.All(written, names => Assert.Contains("Orkut", names));
            Assert.Contains(vault.TrashItems, i => i.Name == "Orkut");
        }

        [Fact]
        public async Task ASaveThatFailsKeepsTheExpiredItemsInTheTrash()
        {
            var vault = OpenWithTrash(("Orkut", 40));
            _files.SaveException = new IOException("disco cheio");

            // Digitar na busca durante a gravação refaz a lista sem o vencido.
            var duringTheSave = -1;
            _files.OnSave = _ =>
            {
                vault.SearchText = "banco";
                duringTheSave = vault.TrashCount;
            };
            vault.EditItemCommand.Execute(vault.Items.Single(i => i.BoxName == "Banco"));
            vault.Editor.User = "joana";
            await vault.SaveItemCommand.ExecuteAsync(null);

            Assert.Equal(0, duringTheSave);

            Assert.Equal(["Banco", "Email", "Spotify", "Orkut"], _profile.Boxes.Select(b => b.BoxName));
            Assert.Equal(["Orkut"], vault.TrashItems.Select(i => i.Name));
            Assert.Equal(["Banco"], vault.Items.Select(i => i.BoxName));
        }

        [Fact]
        public async Task AnExpiredItemCanStillBeRestored()
        {
            var vault = OpenWithTrash(("Orkut", 40));

            await vault.TrashItems.Single().RestoreCommand.ExecuteAsync(null);

            Assert.Contains(vault.Items, i => i.BoxName == "Orkut");
        }

        [Fact]
        public async Task AClockSetBackNeverDeletesWhatIsInTheTrash()
        {
            await DeleteAsync("Spotify");

            _time.Jump(TimeSpan.FromDays(-400));
            await DeleteAsync("Email");
            EditAndType("Banco");
            await _vault.SaveItemCommand.ExecuteAsync(null);

            Assert.Equal(["Spotify", "Email"], InTrash);
            Assert.All(_vault.TrashItems, i => Assert.Equal("Trash_DaysLeftMany", i.DaysLeftText));
        }

        // ---- bloqueio ---------------------------------------------------------------------------

        [Fact]
        public async Task LockingEndsTheUndoAndTheItemStaysInTheTrash()
        {
            await DeleteAsync("Spotify");

            await _idleLock.OnWindowCreatedAsync();

            Assert.False(_vault.TrashNotice.IsVisible);
            await _vault.TrashNotice.UndoCommand.ExecuteAsync(null);
            Assert.Equal(1, Saves);

            var again = Open();
            Assert.False(again.TrashNotice.IsVisible);
            Assert.Equal(["Spotify"], again.TrashItems.Select(i => i.Name));
        }

        [Fact]
        public async Task LeavingTheVaultEndsTheUndo()
        {
            await DeleteAsync("Spotify");

            await _vault.GoBackCommand.ExecuteAsync(null);

            Assert.False(_session.IsOpen);
            Assert.False(_vault.TrashNotice.IsVisible);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ALockInTheMiddleOfADeleteShowsNothingAfterwards(bool fails)
        {
            using var release = new ManualResetEventSlim();
            EditAndType("Spotify");
            _files.OnSave = _ => release.Wait(TimeSpan.FromSeconds(10));
            _files.SaveException = fails ? new IOException("nuvem fora do ar") : null;
            var deleting = _vault.DeleteItemCommand.ExecuteAsync(null);

            _idleLock.OnSleep();
            _time.Jump(TimeSpan.FromMinutes(10));
            var locking = _idleLock.OnResumeAsync();
            release.Set();
            await Task.WhenAll(deleting, locking);

            Assert.False(_session.IsOpen);
            Assert.False(_vault.TrashNotice.IsVisible);
            Assert.Empty(_alerts.Calls);
            Assert.Equal(!fails, VaultTrash.IsInTrash(Stored("Spotify")));

            // Não gravou: o item segue no cofre, e o que se digitava volta com a senha.
            Assert.Equal(fails ? Typed : null, _drafts.Take(Location)?.Password);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ALockInTheMiddleOfAnUndoStillKeepsWhatWasTyped(bool fails)
        {
            using var release = new ManualResetEventSlim();
            EditAndType("Spotify");
            await _vault.DeleteItemCommand.ExecuteAsync(null);
            _files.OnSave = _ => release.Wait(TimeSpan.FromSeconds(10));
            _files.SaveException = fails ? new IOException("nuvem fora do ar") : null;
            var undoing = _vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            _idleLock.OnSleep();
            _time.Jump(TimeSpan.FromMinutes(10));
            var locking = _idleLock.OnResumeAsync();
            release.Set();
            await Task.WhenAll(undoing, locking);

            Assert.False(_session.IsOpen);
            Assert.Empty(_alerts.Calls);
            Assert.Equal(fails, VaultTrash.IsInTrash(Stored("Spotify")));
            Assert.Equal(Typed, _drafts.Take(Location)?.Password);
        }

        [Fact]
        public async Task ADraftOfAnItemThatIsNowInTheTrashComesBackAsANewItem()
        {
            EditAndType("Spotify");
            await _idleLock.OnWindowCreatedAsync();
            Stored("Spotify").ExcluidoEm = Now;

            var again = Open();

            Assert.True(again.IsDraftRecovered);
            Assert.False(again.ShowItemActions);
            Assert.Equal(Typed, again.Editor.Password);

            await again.SaveItemCommand.ExecuteAsync(null);

            Assert.Equal("antiga", Stored("Spotify").Pass);
            Assert.True(VaultTrash.IsInTrash(Stored("Spotify")));
            Assert.Equal(Typed, Stored("SpotifyConflict_ThisDeviceSuffix").Pass);
            Assert.Contains("Conflict_NoteEditedButTrashed", Assert.Single(_alerts.Calls).Message);
        }

        // Com dois de mesmo nome não dá para dizer qual era, e o vencido sai nesta mesma gravação.
        [Theory]
        [InlineData(0, 1)]
        [InlineData(40, null)]
        public async Task TheNoteOnlyPointsToTheTrashWhenTheItemIsSurelyThere(int daysAgo, int? anotherDaysAgo)
        {
            EditAndType("Spotify");
            await _idleLock.OnWindowCreatedAsync();
            Stored("Spotify").ExcluidoEm = Now.AddDays(-daysAgo);

            var again = anotherDaysAgo is { } days ? OpenWithTrash(("Spotify", days)) : Open();
            await again.SaveItemCommand.ExecuteAsync(null);

            Assert.Equal(Typed, Stored("SpotifyConflict_ThisDeviceSuffix").Pass);
            Assert.Contains("Conflict_NoteEditedItemNotFound", Assert.Single(_alerts.Calls).Message);
        }
    }
}
