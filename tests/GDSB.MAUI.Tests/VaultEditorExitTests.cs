using GDSB.Domain.Entities;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // Sair da edição e gravar: o que se pergunta, o que se perde e o que vai para o arquivo.
    public class VaultEditorExitTests
    {
        private const string Typed = "t7#Kq9-vRm2xWp4eLz";

        private sealed class Sut
        {
            public FakeClipboardService ClipboardService { get; } = new();
            public FakeAlertService AlertService { get; } = new();
            public FakeProfileFileService ProfileFileService { get; } = new();
            public FakeNavigationService NavigationService { get; } = new();
            public FakeVaultSessionService VaultSessionService { get; } = new();
            public FakeLocalizationService LocalizationService { get; } = new();
            public Profile Profile { get; } = new() { Nome = "Cofre" };
            public VaultViewModel ViewModel { get; }
            public int CloseAppRequests { get; private set; }

            public Sut()
            {
                var generator = new PasswordGeneratorViewModel(new FakePreferencesService(), LocalizationService);

                var access = TestServices.Access(ProfileFileService);
                ViewModel = new VaultViewModel(
                    new VaultInteractions(ClipboardService, AlertService, new FakeAppLauncherService(), new FakeUiDispatcher()),
                    access,
                    NavigationService,
                    TestServices.Lifecycle(VaultSessionService),
                    LocalizationService,
                    new ItemEditorViewModel(generator, LocalizationService), TestServices.Conflict(access, LocalizationService));

                Profile.Boxes.Add(Box("Banco"));
                Profile.Boxes.Add(Box("Email"));
                ViewModel.ApplyQueryAttributes(new Dictionary<string, object>
                {
                    ["Profile"] = Profile,
                    ["Location"] = "content://fake-vault",
                    ["Password"] = "senha-do-cofre-123",
                });
                ViewModel.CloseAppRequested += (_, _) => CloseAppRequests++;
            }

            public ItemEditorViewModel Editor => ViewModel.Editor;

            public SecretBoxItemViewModel Item(string name) => ViewModel.Items.Single(i => i.BoxName == name);

            public SecretBox Stored(string name) => Profile.Boxes.Single(b => b.BoxName == name);

            public Sut Editing(string name)
            {
                ViewModel.OpenEditorCommand.Execute(Item(name));
                ViewModel.EditItemCommand.Execute(ViewModel.SelectedItem);
                return this;
            }

            public Sut Changing(string name)
            {
                Editing(name);
                Editor.User = "joana";
                return this;
            }

            public Sut CreatingNew()
            {
                ViewModel.AddNewItemCommand.Execute(null);
                Editor.Name = "Loja";
                Editor.Password = Typed;
                return this;
            }

            public Task SaveAsync() => ViewModel.SaveItemCommand.ExecuteAsync(null);

            public void Leave(string path)
            {
                switch (path)
                {
                    case "close": ViewModel.RequestCloseEditorCommand.Execute(null); break;
                    case "back": ViewModel.GoBackCommand.Execute(null); break;
                    case "settings": ViewModel.OpenVaultSettingsCommand.Execute(null); break;
                    case "other item": ViewModel.OpenEditorCommand.Execute(Item("Email")); break;
                    case "edit other item": ViewModel.EditItemCommand.Execute(Item("Email")); break;
                    case "new item": ViewModel.AddNewItemCommand.Execute(null); break;
                    case "close app": ViewModel.CanCloseApp(); break;
                    default: throw new ArgumentOutOfRangeException(nameof(path));
                }
            }

            public void AssertArrived(string path)
            {
                switch (path)
                {
                    case "close":
                        Assert.False(ViewModel.IsEditorOpen);
                        Assert.Null(ViewModel.SelectedItem);
                        break;
                    case "back":
                        Assert.True(ViewModel.IsViewingItem);
                        Assert.Equal("Banco", ViewModel.SelectedItem?.BoxName);
                        Assert.Equal(0, NavigationService.GoHomeCallCount);
                        break;
                    case "settings":
                        Assert.Equal("VaultSettingsPage", Assert.Single(NavigationService.NavigateToCalls).Route);
                        Assert.False(ViewModel.IsEditingItem);
                        break;
                    case "other item":
                        Assert.True(ViewModel.IsViewingItem);
                        Assert.Equal("Email", ViewModel.SelectedItem?.BoxName);
                        Assert.Same(ViewModel.SelectedItem, Item("Email"));
                        break;
                    case "edit other item":
                        Assert.True(ViewModel.IsEditingItem);
                        Assert.Equal("Email", Editor.Name);
                        break;
                    case "new item":
                        Assert.True(ViewModel.IsEditingItem);
                        Assert.Null(ViewModel.SelectedItem);
                        Assert.Equal(string.Empty, Editor.Name);
                        break;
                    case "close app":
                        Assert.Equal(1, CloseAppRequests);
                        break;
                }
            }

            public void AssertStillEditingWhatWasTyped()
            {
                Assert.True(ViewModel.IsEditingItem);
                Assert.True(ViewModel.IsEditorOpen);
                Assert.Equal("Banco", Editor.Name);
                Assert.Equal("joana", Editor.User);
            }
        }

        private static SecretBox Box(string name) => new()
        {
            BoxName = name,
            Url = $"{name}.com",
            User = "maria",
            Pass = "antiga",
        };

        private static readonly string[] AllExits =
        {
            "close", "back", "settings", "other item", "edit other item", "new item", "close app",
        };

        public static TheoryData<string> Exits => new(AllExits);

        [Theory]
        [MemberData(nameof(Exits))]
        public void LeavingWithUnsavedChangesAsksFirstAndKeepsEverything(string path)
        {
            var sut = new Sut().Changing("Banco");

            sut.Leave(path);

            Assert.True(sut.ViewModel.IsConfirmingClose);
            sut.AssertStillEditingWhatWasTyped();
            Assert.Empty(sut.ProfileFileService.SaveCalls);
            Assert.Empty(sut.NavigationService.NavigateToCalls);
            Assert.Equal(0, sut.CloseAppRequests);
        }

        [Theory]
        [MemberData(nameof(Exits))]
        public async Task SaveAndLeaveWritesOnceAndThenDoesWhatWasAsked(string path)
        {
            var sut = new Sut().Changing("Banco");
            sut.Leave(path);

            await sut.ViewModel.SaveAndCloseCommand.ExecuteAsync(null);
            await sut.ViewModel.SaveAndCloseCommand.ExecuteAsync(null);
            await sut.ViewModel.DiscardAndCloseCommand.ExecuteAsync(null);

            Assert.False(sut.ViewModel.IsConfirmingClose);
            Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal("joana", sut.Stored("Banco").User);
            Assert.Equal(2, sut.Profile.Boxes.Count);
            if (path == "back")
                Assert.False(sut.ViewModel.IsEditingItem);
            else
                sut.AssertArrived(path);
        }

        [Theory]
        [MemberData(nameof(Exits))]
        public async Task DiscardingThrowsTheChangesAwayAndDoesWhatWasAsked(string path)
        {
            var sut = new Sut().Changing("Banco");
            sut.Leave(path);

            await sut.ViewModel.DiscardAndCloseCommand.ExecuteAsync(null);
            await sut.ViewModel.DiscardAndCloseCommand.ExecuteAsync(null);

            Assert.False(sut.ViewModel.IsConfirmingClose);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
            Assert.Equal("maria", sut.Stored("Banco").User);
            sut.AssertArrived(path);
        }

        [Theory]
        [MemberData(nameof(Exits))]
        public void LeavingWithoutChangesAsksNothing(string path)
        {
            var sut = new Sut().Editing("Banco");

            sut.Leave(path);

            Assert.False(sut.ViewModel.IsConfirmingClose);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
            // Fechar a janela sem pendência não passa pelo evento: a resposta já é "pode".
            if (path != "close app")
                sut.AssertArrived(path);
        }

        [Fact]
        public async Task KeepEditingForgetsWhatWasAsked()
        {
            var sut = new Sut().Changing("Banco");
            sut.Leave("settings");

            sut.ViewModel.KeepEditingCommand.Execute(null);

            Assert.False(sut.ViewModel.IsConfirmingClose);
            sut.AssertStillEditingWhatWasTyped();

            await sut.SaveAsync();

            Assert.Empty(sut.NavigationService.NavigateToCalls);
        }

        [Fact]
        public void BackWithTheQuestionOpenMeansKeepEditing()
        {
            var sut = new Sut().Changing("Banco");
            sut.Leave("back");

            sut.Leave("back");

            Assert.False(sut.ViewModel.IsConfirmingClose);
            sut.AssertStillEditingWhatWasTyped();
        }

        [Fact]
        public async Task ClosingTheAppWithTheQuestionAlreadyOpenDoesNotStackTwoActions()
        {
            var sut = new Sut().Changing("Banco");
            sut.Leave("settings");

            Assert.False(sut.ViewModel.CanCloseApp());
            await sut.ViewModel.DiscardAndCloseCommand.ExecuteAsync(null);

            Assert.Equal(1, sut.CloseAppRequests);
            Assert.Empty(sut.NavigationService.NavigateToCalls);
            Assert.False(sut.ViewModel.IsConfirmingClose);
            Assert.True(sut.ViewModel.CanCloseApp());
        }

        [Fact]
        public void TheAppClosesRightAwayWhenNothingIsPending()
        {
            var sut = new Sut();
            Assert.True(sut.ViewModel.CanCloseApp());

            sut.Editing("Banco");

            Assert.True(sut.ViewModel.CanCloseApp());
            Assert.False(sut.ViewModel.IsConfirmingClose);
        }

        [Fact]
        public void BackFromAnUnchangedNewItemClosesThePanelAndStaysInTheVault()
        {
            var sut = new Sut();
            sut.ViewModel.AddNewItemCommand.Execute(null);

            sut.Leave("back");

            Assert.False(sut.ViewModel.IsEditingItem);
            Assert.False(sut.ViewModel.IsEditorOpen);
            Assert.Equal(0, sut.NavigationService.GoHomeCallCount);
        }

        [Fact]
        public void BackWhileReadingOnThePhoneClosesThePanelBeforeLeavingTheVault()
        {
            var sut = new Sut();
            sut.ViewModel.OpenEditorCommand.Execute(sut.Item("Banco"));

            sut.Leave("back");

            Assert.False(sut.ViewModel.IsEditorOpen);
            Assert.Equal(0, sut.NavigationService.GoHomeCallCount);

            sut.Leave("back");

            Assert.Equal(1, sut.NavigationService.GoHomeCallCount);
        }

        [Fact]
        public void TappingTheItemBeingEditedKeepsEditingWithoutAsking()
        {
            var sut = new Sut().Changing("Banco");

            sut.ViewModel.OpenEditorCommand.Execute(sut.Item("Banco"));

            Assert.False(sut.ViewModel.IsConfirmingClose);
            sut.AssertStillEditingWhatWasTyped();
        }

        [Fact]
        public async Task AnInvalidFormStaysOpenAndForgetsWhatWasAsked()
        {
            var sut = new Sut().Changing("Banco");
            sut.Editor.Name = " ";
            sut.Leave("settings");

            await sut.ViewModel.SaveAndCloseCommand.ExecuteAsync(null);

            Assert.False(sut.ViewModel.IsConfirmingClose);
            Assert.True(sut.ViewModel.IsEditingItem);
            Assert.Equal("Vault_NameValidationMessage", sut.Editor.ValidationError);
            Assert.Equal("joana", sut.Editor.User);
            Assert.Empty(sut.ProfileFileService.SaveCalls);

            sut.Editor.Name = "Banco";
            await sut.SaveAsync();

            Assert.Empty(sut.NavigationService.NavigateToCalls);
        }

        [Fact]
        public async Task AFailedEditLeavesTheItemAsItWasAndCanBeRetried()
        {
            var sut = new Sut().Changing("Banco");
            sut.Editor.Password = Typed;
            sut.Editor.Favorito = true;
            sut.ProfileFileService.SaveException = new IOException("disco cheio");
            sut.Leave("settings");

            await sut.ViewModel.SaveAndCloseCommand.ExecuteAsync(null);

            var box = sut.Stored("Banco");
            Assert.Equal(("maria", "antiga", false), (box.User, box.Pass, box.Favorito));
            sut.AssertStillEditingWhatWasTyped();
            Assert.Equal(Typed, sut.Editor.Password);
            Assert.True(sut.Editor.IsDirty);
            Assert.Single(sut.AlertService.Calls);
            Assert.Empty(sut.ClipboardService.Calls);

            sut.ProfileFileService.SaveException = null;
            await sut.SaveAsync();

            Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal(2, sut.Profile.Boxes.Count);
            Assert.Equal(Typed, sut.Stored("Banco").Pass);
            Assert.Empty(sut.NavigationService.NavigateToCalls);
        }

        [Fact]
        public async Task AFailedNewItemIsNotKeptAndRetryingCreatesOnlyOne()
        {
            var sut = new Sut().CreatingNew();
            sut.ProfileFileService.SaveException = new IOException("disco cheio");
            var created = 0;
            sut.ViewModel.SecretCreated += (_, _) => created++;

            await sut.SaveAsync();

            Assert.Equal(2, sut.Profile.Boxes.Count);
            Assert.Equal(2, sut.ViewModel.Items.Count);
            Assert.True(sut.ViewModel.IsEditingItem);
            Assert.Equal("Loja", sut.Editor.Name);
            Assert.Equal(Typed, sut.Editor.Password);
            Assert.Empty(sut.ClipboardService.Calls);
            Assert.Equal(0, created);

            sut.ProfileFileService.SaveException = null;
            await sut.SaveAsync();

            Assert.Equal(3, sut.Profile.Boxes.Count);
            Assert.Single(sut.Profile.Boxes, b => b.BoxName == "Loja");
            Assert.Equal(1, created);
        }

        [Fact]
        public async Task AFailedDeleteBringsTheItemBackWhereItWas()
        {
            var sut = new Sut();
            sut.ViewModel.OpenEditorCommand.Execute(sut.Item("Banco"));
            sut.ProfileFileService.SaveException = new IOException("disco cheio");
            var deleted = 0;
            sut.ViewModel.SecretDeleted += (_, _) => deleted++;

            await sut.ViewModel.DeleteItemCommand.ExecuteAsync(sut.ViewModel.SelectedItem!);

            Assert.Equal(new[] { "Banco", "Email" }, sut.Profile.Boxes.Select(b => b.BoxName));
            Assert.Equal(2, sut.ViewModel.Items.Count);
            Assert.True(sut.ViewModel.IsEditorOpen);
            Assert.Equal("Banco", sut.ViewModel.SelectedItem?.BoxName);
            Assert.Single(sut.AlertService.Calls);
            Assert.Equal(0, deleted);
        }

        [Fact]
        public async Task AFailedFavoriteLeavesTheStarAsItWas()
        {
            var sut = new Sut();
            sut.ProfileFileService.SaveException = new IOException("disco cheio");

            await sut.ViewModel.ToggleFavoriteCommand.ExecuteAsync(sut.Item("Banco"));

            Assert.False(sut.Stored("Banco").Favorito);
            Assert.False(sut.Item("Banco").Favorito);
            Assert.Single(sut.AlertService.Calls);
        }

        [Fact]
        public async Task StarringTheItemBeingEditedIsNotUndoneBySaving()
        {
            var sut = new Sut().Editing("Banco");

            await sut.ViewModel.ToggleFavoriteCommand.ExecuteAsync(sut.Item("Banco"));

            Assert.True(sut.Editor.Favorito);
            Assert.False(sut.Editor.IsDirty);

            sut.Editor.User = "joana";
            await sut.SaveAsync();

            Assert.True(sut.Stored("Banco").Favorito);
        }

        [Theory]
        [InlineData("search")]
        [InlineData("favorites")]
        public async Task SavingAnItemHiddenBySearchOrFilterChangesThatItemInsteadOfCreatingAnother(string how)
        {
            var sut = new Sut().Changing("Banco");

            if (how == "search")
                sut.ViewModel.SearchText = "Email";
            else
                sut.ViewModel.SetFilterFavoritesCommand.Execute(null);

            Assert.DoesNotContain(sut.ViewModel.Items, i => i.BoxName == "Banco");
            Assert.Equal("Banco", sut.ViewModel.EditorHeaderTitle);
            sut.AssertStillEditingWhatWasTyped();

            await sut.SaveAsync();

            Assert.Equal(2, sut.Profile.Boxes.Count);
            Assert.Equal("joana", sut.Stored("Banco").User);
            Assert.False(sut.ViewModel.IsEditorOpen);
        }

        [Fact]
        public void TheEditedItemIsSelectedAgainWhenTheSearchShowsItAgain()
        {
            var sut = new Sut().Changing("Banco");

            sut.ViewModel.SearchText = "Email";
            sut.ViewModel.SearchText = string.Empty;

            Assert.Equal("Banco", sut.ViewModel.SelectedItem?.BoxName);
            sut.AssertStillEditingWhatWasTyped();
        }

        [Fact]
        public async Task DiscardingAnItemThatTheSearchHidClosesThePanel()
        {
            var sut = new Sut().Changing("Banco");
            sut.ViewModel.SearchText = "Email";
            sut.Leave("back");

            await sut.ViewModel.DiscardAndCloseCommand.ExecuteAsync(null);

            Assert.False(sut.ViewModel.IsEditorOpen);
            Assert.Null(sut.ViewModel.SelectedItem);
        }

        [Fact]
        public async Task TheNewPasswordIsCopiedOnlyAfterItIsWritten()
        {
            var sut = new Sut().Editing("Banco");
            sut.Editor.Password = Typed;
            var copiedWhileWriting = -1;
            sut.ProfileFileService.OnSave = _ => copiedWhileWriting = sut.ClipboardService.Calls.Count;
            string? toast = null;
            sut.ViewModel.ToastRequested += (_, message) => toast = message;

            await sut.SaveAsync();

            Assert.Equal(0, copiedWhileWriting);
            Assert.Equal(new[] { Typed }, sut.ClipboardService.Calls);
            Assert.Equal("Vault_CopiedClearSuffix", toast);
        }

        [Theory]
        [InlineData("close", 1)]
        [InlineData("settings", 1)]
        [InlineData("other item", 1)]
        [InlineData("close app", 0)]
        public async Task SaveAndLeaveCopiesTheNewPasswordUnlessTheAppIsClosing(string path, int copies)
        {
            var sut = new Sut().Editing("Banco");
            sut.Editor.Password = Typed;
            sut.Leave(path);

            await sut.ViewModel.SaveAndCloseCommand.ExecuteAsync(null);

            Assert.Equal(Typed, sut.Stored("Banco").Pass);
            Assert.Equal(copies, sut.ClipboardService.Calls.Count);
        }

        [Theory]
        [InlineData("close", 1)]
        [InlineData("close app", 0)]
        public async Task TheSavedAnimationDoesNotPlayOnAWindowThatIsClosing(string path, int animations)
        {
            var sut = new Sut().Editing("Banco");
            sut.Editor.Password = Typed;
            var played = 0;
            sut.ViewModel.SecretUpdated += (_, _) => played++;
            sut.Leave(path);

            await sut.ViewModel.SaveAndCloseCommand.ExecuteAsync(null);

            Assert.Equal(animations, played);
        }

        [Fact]
        public async Task SearchingDuringAnEditOnTheWideLayoutStillSavesTheSameItem()
        {
            var sut = new Sut();
            sut.ViewModel.OnSizeChanged(900);
            var original = sut.Stored("Banco");
            sut.Changing("Banco");

            sut.ViewModel.SearchText = "E";
            sut.ViewModel.SearchText = "Email";

            Assert.DoesNotContain(sut.ViewModel.Items, i => i.Box == original);
            Assert.True(sut.ViewModel.ShowItemEditor);

            await sut.SaveAsync();

            Assert.Equal(2, sut.Profile.Boxes.Count);
            Assert.Same(original, sut.Stored("Banco"));
            Assert.Equal("joana", original.User);
        }

        [Fact]
        public async Task SavingWithoutTouchingThePasswordCopiesNothing()
        {
            var sut = new Sut().Changing("Banco");

            await sut.SaveAsync();

            Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Empty(sut.ClipboardService.Calls);
        }

        [Fact]
        public async Task AClipboardFailureDoesNotUndoOrRepeatTheSave()
        {
            var sut = new Sut().CreatingNew();
            sut.ClipboardService.SetException = new InvalidOperationException("sem área de transferência");
            string? toast = null;
            sut.ViewModel.ToastRequested += (_, message) => toast = message;

            await sut.SaveAsync();

            Assert.False(sut.ViewModel.IsEditingItem);
            Assert.Single(sut.Profile.Boxes, b => b.BoxName == "Loja");
            Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal("Vault_CopyFailedToast", toast);
        }

        [Fact]
        public async Task WhileTheVaultIsBeingWrittenNothingElseLeavesOrChangesIt()
        {
            var sut = new Sut().Changing("Banco");
            using var writing = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            sut.ProfileFileService.OnSave = _ =>
            {
                writing.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            };

            var save = sut.SaveAsync();
            Assert.True(writing.Wait(TimeSpan.FromSeconds(10)));

            foreach (var path in AllExits)
                sut.Leave(path);
            await sut.ViewModel.ToggleFavoriteCommand.ExecuteAsync(sut.Item("Email"));
            await sut.ViewModel.DeleteItemCommand.ExecuteAsync(sut.Item("Email"));

            Assert.False(sut.ViewModel.CanCloseApp());
            Assert.False(sut.ViewModel.IsConfirmingClose);
            Assert.Empty(sut.NavigationService.NavigateToCalls);
            Assert.False(sut.Stored("Email").Favorito);
            sut.AssertStillEditingWhatWasTyped();

            release.Set();
            await save;

            Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal(2, sut.Profile.Boxes.Count);
        }

        [Fact]
        public void LeavingTheAppMasksThePasswordFieldAndKeepsWhatWasTyped()
        {
            var sut = new Sut().Changing("Banco");
            sut.Editor.TogglePasswordVisibilityCommand.Execute(null);

            sut.ViewModel.HideSecrets();

            Assert.True(sut.Editor.IsPasswordHidden);
            sut.AssertStillEditingWhatWasTyped();
        }

        [Fact]
        public async Task ClosingTheEditorEmptiesTheFieldsAndTheSuggestion()
        {
            var sut = new Sut().Editing("Banco");
            sut.Editor.ToggleGeneratorCommand.Execute(null);
            sut.Editor.UseSuggestionCommand.Execute(null);
            sut.Editor.ToggleGeneratorCommand.Execute(null);
            sut.Leave("close");

            await sut.ViewModel.DiscardAndCloseCommand.ExecuteAsync(null);

            Assert.Equal(string.Empty, sut.Editor.Password);
            Assert.Equal(string.Empty, sut.Editor.Name);
            Assert.False(sut.Editor.Generator.IsOpen);
            Assert.Equal(string.Empty, sut.Editor.Generator.Suggestion);
            Assert.False(sut.Editor.CanUndoSuggestion);
        }
    }
}
