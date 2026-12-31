using GDSB.Domain.Entities;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // Abrir em leitura, "Mostrar grande", busca, estados vazios e avisos de cópia.
    public class VaultReadingAndSearchTests
    {
        private const string Mask = "••••••••••";

        private sealed class Sut
        {
            public FakeClipboardService ClipboardService { get; } = new();
            public FakeProfileFileService ProfileFileService { get; } = new();
            public FakeVaultSessionService VaultSessionService { get; } = new();
            public FakeLocalizationService LocalizationService { get; } = new();
            public VaultViewModel ViewModel { get; }

            public Sut()
            {
                var generator = new PasswordGeneratorViewModel(new FakePreferencesService(), LocalizationService);

                var access = TestServices.Access(ProfileFileService);
                ViewModel = new VaultViewModel(
                    new VaultInteractions(ClipboardService, new FakeAlertService(), new FakeAppLauncherService(), new FakeUiDispatcher()),
                    access,
                    new FakeNavigationService(),
                    TestServices.Lifecycle(VaultSessionService),
                    LocalizationService,
                    new ItemEditorViewModel(generator, LocalizationService), TestServices.Conflict(access, LocalizationService));
            }

            public Sut Load(params SecretBox[] boxes)
            {
                ViewModel.ApplyQueryAttributes(new Dictionary<string, object>
                {
                    ["Profile"] = new Profile { Nome = "Cofre", Boxes = boxes.ToList() },
                    ["Location"] = "content://fake-vault",
                    ["Password"] = "senha-do-cofre-123",
                });
                return this;
            }

            public SecretBoxItemViewModel Item(string name) => ViewModel.Items.Single(i => i.BoxName == name);

            public SecretBoxItemViewModel Open(string name)
            {
                var item = Item(name);
                ViewModel.OpenEditorCommand.Execute(item);
                return item;
            }

            public string ShownLarge() => string.Concat(
                ViewModel.PasswordLargeBlocks.SelectMany(block => block).Select(run => run.Text));

            public object[] ArgsOf(string key) => LocalizationService.FormatCalls.Last(c => c.Key == key).Args;

            public async Task<string?> CopyPasswordToastAsync(SecretBoxItemViewModel item)
            {
                string? toast = null;
                ViewModel.ToastRequested += (_, message) => toast = message;
                await ViewModel.CopyPasswordCommand.ExecuteAsync(item);
                return toast;
            }
        }

        private static SecretBox Box(string name, string pass = "abc123", bool favorito = false, string obs = "") => new()
        {
            BoxName = name,
            User = "maria",
            Url = "exemplo.com",
            Pass = pass,
            Favorito = favorito,
            Obs = obs,
        };

        private static Sut WithLargePassword()
        {
            var sut = new Sut().Load(Box("Banco"), Box("Email", pass: "outra"));
            sut.Open("Banco");
            sut.ViewModel.ToggleLargePasswordCommand.Execute(null);
            return sut;
        }

        private static void AssertLargePasswordClosed(Sut sut)
        {
            Assert.False(sut.ViewModel.IsPasswordLarge);
            Assert.Empty(sut.ViewModel.PasswordLargeBlocks);
            Assert.False(sut.ViewModel.HasSpaceInLargePassword);
        }

        [Fact]
        public void TappingACardOpensItForReadingWithThePasswordMasked()
        {
            var sut = new Sut().Load(Box("Banco"));

            sut.Item("Banco").OpenEditorCommand.Execute(null);

            Assert.True(sut.ViewModel.IsViewingItem);
            Assert.Equal(Mask, sut.ViewModel.PasswordDisplay);
            AssertLargePasswordClosed(sut);
        }

        [Fact]
        public void ShowLargeRevealsThePasswordWhileTheFieldStaysMasked()
        {
            var sut = WithLargePassword();

            Assert.True(sut.ViewModel.IsPasswordLarge);
            Assert.Equal("abc123", sut.ShownLarge());
            Assert.Equal(Mask, sut.ViewModel.PasswordDisplay);
        }

        [Fact]
        public void ShowLargeClosesWhenToggledAgain()
        {
            var sut = WithLargePassword();

            sut.ViewModel.ToggleLargePasswordCommand.Execute(null);

            AssertLargePasswordClosed(sut);
        }

        [Fact]
        public void ShowLargeClosesWithItsCloseButton()
        {
            var sut = WithLargePassword();

            sut.ViewModel.HideLargePasswordCommand.Execute(null);

            AssertLargePasswordClosed(sut);
        }

        [Fact]
        public void ShowLargeClosesWhenTheScreenGoesAway()
        {
            var sut = WithLargePassword();

            sut.ViewModel.HideSecrets();

            AssertLargePasswordClosed(sut);
        }

        [Fact]
        public void ShowLargeClosesWithTheItem()
        {
            var sut = WithLargePassword();

            sut.ViewModel.RequestCloseEditorCommand.Execute(null);
            sut.Open("Banco");

            AssertLargePasswordClosed(sut);
        }

        [Fact]
        public void ShowLargeDoesNotFollowToAnotherItem()
        {
            var sut = WithLargePassword();

            sut.ViewModel.SelectedItem = sut.Item("Email");

            AssertLargePasswordClosed(sut);
        }

        [Fact]
        public void ShowLargeClosesWhenEditingStarts()
        {
            var sut = WithLargePassword();

            sut.ViewModel.EditItemCommand.Execute(sut.ViewModel.SelectedItem);

            AssertLargePasswordClosed(sut);
        }

        [Fact]
        public async Task ShowLargeClosesWhenTheItemIsDeleted()
        {
            var sut = WithLargePassword();

            await sut.ViewModel.DeleteItemCommand.ExecuteAsync(sut.ViewModel.SelectedItem!);

            AssertLargePasswordClosed(sut);
        }

        [Fact]
        public async Task ShowLargeStaysOnTheSameItemWhenTheListIsRebuilt()
        {
            var sut = WithLargePassword();
            var before = sut.ViewModel.SelectedItem!;

            await sut.ViewModel.ToggleFavoriteCommand.ExecuteAsync(before);

            Assert.NotSame(before, sut.ViewModel.SelectedItem);
            Assert.True(sut.ViewModel.IsPasswordLarge);
            Assert.Equal("abc123", sut.ShownLarge());
        }

        [Fact]
        public void ShowLargeDoesNotReopenWhenTheItemLeavesTheListAndReturns()
        {
            var sut = WithLargePassword();

            sut.ViewModel.SearchText = "Email";
            sut.ViewModel.SearchText = string.Empty;

            AssertLargePasswordClosed(sut);
        }

        [Fact]
        public void ShowLargeDoesNotOpenWithoutAnItem()
        {
            var sut = new Sut().Load(Box("Banco"));

            sut.ViewModel.ToggleLargePasswordCommand.Execute(null);

            AssertLargePasswordClosed(sut);
        }

        [Theory]
        [InlineData("duas palavras", true)]
        [InlineData("semespaco", false)]
        public void TheSpaceLegendOnlyAppearsForAPasswordWithSpaces(string pass, bool expected)
        {
            var sut = new Sut().Load(Box("Banco", pass: pass));
            sut.Open("Banco");

            sut.ViewModel.ToggleLargePasswordCommand.Execute(null);

            Assert.Equal(expected, sut.ViewModel.HasSpaceInLargePassword);
        }

        [Fact]
        public void TheSearchMarksItemsFoundOnlyInTheNotes()
        {
            var sut = new Sut().Load(Box("Banco", obs: "agência central"), Box("Agencia de viagens"));

            sut.ViewModel.SearchText = "agencia";

            Assert.True(sut.Item("Banco").IsFoundInNotes);
            Assert.False(sut.Item("Agencia de viagens").IsFoundInNotes);
        }

        [Fact]
        public void WithoutASearchNoItemIsMarkedAsFoundInTheNotes()
        {
            var sut = new Sut().Load(Box("Banco", obs: "agência central"));

            Assert.False(sut.Item("Banco").IsFoundInNotes);
        }

        [Fact]
        public void FavoritesStillComeFirstAndThenByName()
        {
            var sut = new Sut().Load(Box("Zeta", favorito: true), Box("Beta"), Box("Alfa", obs: "x"));

            sut.ViewModel.SearchText = "exemplo";

            Assert.Equal(new[] { "Zeta", "Alfa", "Beta" }, sut.ViewModel.Items.Select(i => i.BoxName));
        }

        [Fact]
        public void ASearchShowsHowManyItemsWereFound()
        {
            var sut = new Sut().Load(Box("Banco"), Box("Banca"), Box("Email"));

            sut.ViewModel.SearchText = "banc";

            Assert.True(sut.ViewModel.HasSearchResultCount);
            Assert.Equal("Vault_SearchResultCountMany", sut.ViewModel.SearchResultCountText);
            Assert.Equal(new object[] { 2 }, sut.ArgsOf("Vault_SearchResultCountMany"));
        }

        [Fact]
        public void ASingleResultUsesTheSingularText()
        {
            var sut = new Sut().Load(Box("Banco"), Box("Email"));

            sut.ViewModel.SearchText = "banco";

            Assert.Equal("Vault_SearchResultCountOne", sut.ViewModel.SearchResultCountText);
        }

        [Fact]
        public void ASearchWithNothingFoundCountsZero()
        {
            var sut = new Sut().Load(Box("Banco"));

            sut.ViewModel.SearchText = "nada";

            Assert.Equal("Vault_SearchResultCountMany", sut.ViewModel.SearchResultCountText);
            Assert.Equal(new object[] { 0 }, sut.ArgsOf("Vault_SearchResultCountMany"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void NoCountIsShownWithoutASearch(string term)
        {
            var sut = new Sut().Load(Box("Banco"));

            sut.ViewModel.SearchText = term;

            Assert.False(sut.ViewModel.HasSearchResultCount);
            Assert.Equal(string.Empty, sut.ViewModel.SearchResultCountText);
        }

        [Fact]
        public void NoEmptyMessageAppearsBeforeTheVaultIsLoaded()
        {
            var sut = new Sut();

            sut.ViewModel.SearchText = "banco";

            Assert.False(sut.ViewModel.IsListEmpty);
            Assert.False(sut.ViewModel.HasSearchResultCount);
            Assert.Equal(string.Empty, sut.ViewModel.EmptyListTitle);
            Assert.Equal(string.Empty, sut.ViewModel.EmptyListMessage);
        }

        [Fact]
        public void AListWithItemsHasNoEmptyMessage()
        {
            var sut = new Sut().Load(Box("Banco"));

            Assert.False(sut.ViewModel.IsListEmpty);
            Assert.Equal(string.Empty, sut.ViewModel.EmptyListTitle);
            Assert.Equal(string.Empty, sut.ViewModel.EmptyListMessage);
        }

        [Fact]
        public void AnEmptyVaultSaysSo()
        {
            var sut = new Sut().Load();

            Assert.True(sut.ViewModel.IsListEmpty);
            Assert.Equal("Vault_EmptyVaultTitle", sut.ViewModel.EmptyListTitle);
            Assert.Equal("Vault_EmptyVaultMessage", sut.ViewModel.EmptyListMessage);
        }

        [Fact]
        public void ASearchWithoutResultsQuotesOnlyTheTypedTerm()
        {
            var sut = new Sut().Load(Box("Banco", obs: "trecho reservado"));

            sut.ViewModel.SearchText = " viagem ";

            Assert.Equal("Vault_EmptySearchTitle", sut.ViewModel.EmptyListTitle);
            Assert.Equal("Vault_EmptySearchMessage", sut.ViewModel.EmptyListMessage);
            Assert.Equal(new object[] { "viagem" }, sut.ArgsOf("Vault_EmptySearchTitle"));
        }

        [Fact]
        public void ASearchWithoutResultsAmongFavoritesSaysOnlyFavoritesWereSearched()
        {
            var sut = new Sut().Load(Box("Banco"), Box("Email", favorito: true));
            sut.ViewModel.SetFilterFavoritesCommand.Execute(null);

            sut.ViewModel.SearchText = "banco";

            Assert.Equal("Vault_EmptySearchTitle", sut.ViewModel.EmptyListTitle);
            Assert.Equal("Vault_EmptySearchInFavoritesMessage", sut.ViewModel.EmptyListMessage);
        }

        [Fact]
        public void HavingNoFavoritesSaysHowToMarkOne()
        {
            var sut = new Sut().Load(Box("Banco"));

            sut.ViewModel.SetFilterFavoritesCommand.Execute(null);

            Assert.Equal("Vault_EmptyFavoritesTitle", sut.ViewModel.EmptyListTitle);
            Assert.Equal("Vault_EmptyFavoritesMessage", sut.ViewModel.EmptyListMessage);
        }

        [Fact]
        public async Task DeletingTheLastItemUpdatesTheScreenToTheEmptyVault()
        {
            var sut = new Sut().Load(Box("Banco"));
            var changed = new List<string?>();
            sut.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            await sut.ViewModel.DeleteItemCommand.ExecuteAsync(sut.Item("Banco"));

            Assert.Contains(nameof(VaultViewModel.IsListEmpty), changed);
            Assert.Contains(nameof(VaultViewModel.EmptyListTitle), changed);
            Assert.Equal("Vault_EmptyVaultTitle", sut.ViewModel.EmptyListTitle);
        }

        [Fact]
        public void ControlFTakesTheCursorToTheSearch()
        {
            var sut = new Sut().Load(Box("Banco"));
            var requests = 0;
            sut.ViewModel.FocusSearchRequested += (_, _) => requests++;

            sut.ViewModel.FocusSearchCommand.Execute(null);

            Assert.Equal(1, requests);
        }

        [Theory]
        [InlineData(400, 0)]
        [InlineData(900, 1)]
        public void ControlFOnlyMovesTheCursorWhenTheSearchIsNotCovered(double width, int expected)
        {
            var sut = new Sut().Load(Box("Banco"));
            sut.ViewModel.OnSizeChanged(width);
            sut.Open("Banco");
            var requests = 0;
            sut.ViewModel.FocusSearchRequested += (_, _) => requests++;

            sut.ViewModel.FocusSearchCommand.Execute(null);

            Assert.Equal(expected, requests);
        }

        [Fact]
        public async Task ControlFDuringAnEditGoesToTheSearchAndSavingStillChangesTheSameItem()
        {
            var sut = new Sut().Load(Box("Banco"), Box("Email"));
            sut.ViewModel.OnSizeChanged(900);
            var original = sut.Open("Banco").Box;
            sut.ViewModel.EditItemCommand.Execute(sut.ViewModel.SelectedItem);
            sut.ViewModel.Editor.User = "joana";
            var requests = 0;
            sut.ViewModel.FocusSearchRequested += (_, _) => requests++;

            sut.ViewModel.FocusSearchCommand.Execute(null);
            sut.ViewModel.SearchText = "Email";
            await sut.ViewModel.SaveItemCommand.ExecuteAsync(null);

            Assert.Equal(1, requests);
            var saved = Assert.Single(sut.ProfileFileService.SaveCalls).Profile;
            Assert.Equal(2, saved.Boxes.Count);
            Assert.Contains(original, saved.Boxes);
            Assert.Equal("joana", original.User);
        }

        [Fact]
        public void ControlFDoesNothingWhileTheUnsavedChangesQuestionIsOpen()
        {
            var sut = new Sut().Load(Box("Banco"));
            sut.ViewModel.OnSizeChanged(900);
            sut.Open("Banco");
            sut.ViewModel.EditItemCommand.Execute(sut.ViewModel.SelectedItem);
            sut.ViewModel.Editor.User = "joana";
            sut.ViewModel.RequestCloseEditorCommand.Execute(null);
            var requests = 0;
            sut.ViewModel.FocusSearchRequested += (_, _) => requests++;

            sut.ViewModel.FocusSearchCommand.Execute(null);

            Assert.True(sut.ViewModel.IsConfirmingClose);
            Assert.Equal(0, requests);
        }

        [Fact]
        public void AnItemWithoutPasswordSaysSoInsteadOfShowingAMask()
        {
            var sut = new Sut().Load(Box("Antigo", pass: ""), Box("Banco"));

            sut.Open("Antigo");
            Assert.Equal("ItemEditor_NoPassword", sut.ViewModel.PasswordDisplay);
            Assert.False(sut.Item("Antigo").HasPass);

            sut.Open("Banco");
            Assert.Equal("••••••••••", sut.ViewModel.PasswordDisplay);
            Assert.True(sut.Item("Banco").HasPass);
        }

        [Fact]
        public void TheStarTellsAScreenReaderWhatTappingItWillDo()
        {
            var sut = new Sut().Load(Box("Banco", favorito: true), Box("Cinema"));

            Assert.Equal("Vault_UnfavoriteDescription", sut.Item("Banco").FavoriteDescription);
            Assert.Equal("Vault_FavoriteDescription", sut.Item("Cinema").FavoriteDescription);
        }

        [Fact]
        public async Task TheCopyNoticeNamesTheItemAndSaysWhenTheClipboardIsCleared()
        {
            var sut = new Sut().Load(Box("Itaú"));
            sut.VaultSessionService.Start(new VaultSettings { ClipboardClearEnabled = true, ClipboardClearSeconds = 45 });

            var toast = await sut.CopyPasswordToastAsync(sut.Item("Itaú"));

            Assert.Equal("Vault_CopiedClearSuffix", toast);
            Assert.Equal(new object[] { "Itaú" }, sut.ArgsOf("Vault_PasswordCopiedToast"));
            Assert.Equal(new object[] { "Vault_PasswordCopiedToast", 45 }, sut.ArgsOf("Vault_CopiedClearSuffix"));
        }

        [Fact]
        public async Task TheCopyNoticeDoesNotPromiseClearingWhenItIsOff()
        {
            var sut = new Sut().Load(Box("Itaú"));
            sut.VaultSessionService.Start(new VaultSettings { ClipboardClearEnabled = false });

            var toast = await sut.CopyPasswordToastAsync(sut.Item("Itaú"));

            Assert.Equal("Vault_PasswordCopiedToast", toast);
            Assert.DoesNotContain(sut.LocalizationService.FormatCalls, c => c.Key == "Vault_CopiedClearSuffix");
        }

        [Theory]
        [InlineData("exemplo.com", "maria", "exemplo.com")]
        [InlineData("", "maria", "maria")]
        [InlineData("", "", "?")]
        public async Task TheCopyNoticeNeverLeavesTheNameBlank(string url, string user, string expected)
        {
            var sut = new Sut().Load(new SecretBox { BoxName = string.Empty, Url = url, User = user, Pass = "abc" });

            await sut.CopyPasswordToastAsync(sut.ViewModel.Items[0]);

            Assert.Equal(new object[] { expected }, sut.ArgsOf("Vault_PasswordCopiedToast"));
        }

        [Fact]
        public void ChangingTheLanguageRefreshesTheCardsAndTheNewTexts()
        {
            var sut = new Sut().Load(Box("Banco"));
            var onScreen = new List<string?>();
            var onCard = new List<string?>();
            sut.ViewModel.PropertyChanged += (_, e) => onScreen.Add(e.PropertyName);
            sut.Item("Banco").PropertyChanged += (_, e) => onCard.Add(e.PropertyName);

            sut.LocalizationService.SetLanguage(AppLanguage.En);

            Assert.Contains(string.Empty, onScreen);
            Assert.Contains(nameof(SecretBoxItemViewModel.UserLine), onCard);
        }

        [Fact]
        public async Task OpeningSearchingShowingAndCopyingNeverWriteTheFile()
        {
            var sut = WithLargePassword();

            await sut.CopyPasswordToastAsync(sut.ViewModel.SelectedItem!);
            sut.ViewModel.HideSecrets();
            sut.ViewModel.RequestCloseEditorCommand.Execute(null);
            sut.ViewModel.SearchText = "banco";
            sut.ViewModel.SetFilterFavoritesCommand.Execute(null);

            Assert.Empty(sut.ProfileFileService.SaveCalls);
        }
    }
}
