using GDSB.Domain.Entities;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class ItemEditorViewModelTests
    {
        private const string Saved = "antiga";

        private static ItemEditorViewModel Editor(FakeLocalizationService? localization = null)
        {
            localization ??= new FakeLocalizationService();
            return new ItemEditorViewModel(
                new PasswordGeneratorViewModel(new FakePreferencesService(), localization), localization);
        }

        private static SecretBox Box() => new()
        {
            BoxName = "Banco",
            Url = "banco.com",
            User = "maria",
            Pass = Saved,
            Obs = "linha um\nlinha dois",
        };

        private static ItemEditorViewModel Editing(SecretBox? box = null)
        {
            var editor = Editor();
            editor.Load(box ?? Box());
            return editor;
        }

        private static string UseSuggestion(ItemEditorViewModel editor)
        {
            editor.ToggleGeneratorCommand.Execute(null);
            var suggestion = editor.Generator.Suggestion;
            editor.UseSuggestionCommand.Execute(null);
            return suggestion;
        }

        [Fact]
        public void AnItemJustOpenedForEditingHasNothingToSave()
        {
            var editor = Editing();

            Assert.False(editor.IsDirty);
            Assert.False(editor.HasPasswordChanged);
            Assert.Equal("ItemEditor_SaveButton", editor.SaveButtonText);
        }

        [Fact]
        public void TheGeneratorRemembersTheSettingsOfTheLastPasswordUsed()
        {
            var preferences = new FakePreferencesService();
            var localization = new FakeLocalizationService();
            ItemEditorViewModel NewEditor() => new(new PasswordGeneratorViewModel(preferences, localization), localization);

            var first = NewEditor();
            first.Load(Box());
            first.ToggleGeneratorCommand.Execute(null);
            first.Generator.Length = 24;
            first.Generator.ToggleSymbolsCommand.Execute(null);
            first.UseSuggestionCommand.Execute(null);

            var second = NewEditor();
            second.Load(Box());
            second.ToggleGeneratorCommand.Execute(null);
            Assert.Equal(24, second.Generator.Suggestion.Length);
            Assert.False(second.Generator.UseSymbols);

            // Uma senha de banco no meio não muda o que fica lembrado.
            second.Generator.ToggleBankPasswordCommand.Execute(null);
            second.UseSuggestionCommand.Execute(null);

            var third = NewEditor();
            third.Load(Box());
            third.ToggleGeneratorCommand.Execute(null);
            Assert.Equal(24, third.Generator.Suggestion.Length);
        }

        [Fact]
        public void SpacesAroundATextAreNotAChangeButSpacesInThePasswordAre()
        {
            var editor = Editing();

            editor.Name = " Banco ";
            editor.Url = "banco.com ";
            editor.User = " maria";
            editor.Obs = "linha um\rlinha dois\n";

            Assert.False(editor.IsDirty);

            editor.Password = Saved + " ";

            Assert.True(editor.IsDirty);
            Assert.True(editor.HasPasswordChanged);
        }

        [Fact]
        public void AnOldItemSavedWithExtraSpacesDoesNotLookChanged()
        {
            var box = Box();
            box.BoxName = " Banco ";
            box.User = null!;

            var editor = Editing(box);

            Assert.False(editor.IsDirty);
        }

        [Fact]
        public void ANewItemHasChangesOnlyAfterSomethingIsFilledIn()
        {
            var editor = Editor();
            editor.Load(null);

            editor.Name = "   ";

            Assert.False(editor.IsDirty);

            editor.Favorito = true;

            Assert.True(editor.IsDirty);
        }

        [Fact]
        public void TheButtonPromisesToCopyOnlyWhenThePasswordChanged()
        {
            var editor = Editing();

            editor.Password = "outra";

            Assert.Equal("ItemEditor_SaveAndCopyButton", editor.SaveButtonText);

            editor.Password = Saved;

            Assert.Equal("ItemEditor_SaveButton", editor.SaveButtonText);
        }

        [Fact]
        public void AnOpenSuggestionChangesNothingUntilItIsUsed()
        {
            var editor = Editing();

            editor.ToggleGeneratorCommand.Execute(null);

            Assert.Equal(Saved, editor.Password);
            Assert.False(editor.IsDirty);
            Assert.False(editor.IsSavePrimary);
            Assert.False(editor.CanUndoSuggestion);

            editor.ToggleGeneratorCommand.Execute(null);

            Assert.True(editor.IsSavePrimary);
        }

        [Fact]
        public void UsingASuggestionPutsItInTheFieldAndClosesThePreview()
        {
            var editor = Editing();

            var suggestion = UseSuggestion(editor);

            Assert.Equal(suggestion, editor.Password);
            Assert.False(editor.Generator.IsOpen);
            Assert.True(editor.CanUndoSuggestion);
            Assert.True(editor.IsDirty);
        }

        [Fact]
        public void UndoBringsBackExactlyWhatWasTypedAfterThePreviewOpened()
        {
            var editor = Editing();
            editor.ToggleGeneratorCommand.Execute(null);
            editor.Password = " digitada à mão ";
            editor.UseSuggestionCommand.Execute(null);

            editor.UndoSuggestionCommand.Execute(null);

            Assert.Equal(" digitada à mão ", editor.Password);
            Assert.False(editor.CanUndoSuggestion);
        }

        [Fact]
        public void UndoAfterTwoSuggestionsInARowBringsBackTheOriginal()
        {
            var editor = Editing();
            UseSuggestion(editor);
            UseSuggestion(editor);

            editor.UndoSuggestionCommand.Execute(null);

            Assert.Equal(Saved, editor.Password);
            Assert.False(editor.IsDirty);
        }

        [Fact]
        public void UndoBringsBackWhatWasTypedBetweenTwoSuggestions()
        {
            var editor = Editing();
            UseSuggestion(editor);
            editor.Password = "feita à mão";
            UseSuggestion(editor);

            editor.UndoSuggestionCommand.Execute(null);

            Assert.Equal("feita à mão", editor.Password);
        }

        [Fact]
        public void TheNextItemCannotUndoIntoThePreviousItemsPassword()
        {
            var editor = Editing();
            UseSuggestion(editor);

            editor.Load(new SecretBox { BoxName = "Email", Pass = "outra" });
            editor.UndoSuggestionCommand.Execute(null);

            Assert.False(editor.CanUndoSuggestion);
            Assert.Equal("outra", editor.Password);
        }

        [Fact]
        public void TheEyeShowsThePasswordAndEveryNewEditStartsMasked()
        {
            var editor = Editing();
            var masked = editor.EyeGlyph;

            editor.TogglePasswordVisibilityCommand.Execute(null);

            Assert.False(editor.IsPasswordHidden);
            Assert.NotEqual(masked, editor.EyeGlyph);

            editor.Load(Box());

            Assert.True(editor.IsPasswordHidden);
        }

        [Fact]
        public void TheStrengthOfTheFieldIsSaidInWordsAndOnlyWhenThereIsSomething()
        {
            var editor = Editing();

            Assert.True(editor.HasStrength);
            Assert.Equal(PasswordStrengthLevel.Weak, editor.StrengthLevel);
            Assert.StartsWith("Strength_Weak", editor.StrengthText);

            editor.Password = string.Empty;

            Assert.False(editor.HasStrength);
            Assert.Equal(string.Empty, editor.StrengthText);
        }

        [Fact]
        public void ChangingTheLanguageRefreshesTheEditorTexts()
        {
            var localization = new FakeLocalizationService();
            var editor = Editor(localization);
            var changed = new List<string?>();
            editor.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            localization.SetLanguage(AppLanguage.En);

            Assert.Contains(string.Empty, changed);
        }
    }
}
