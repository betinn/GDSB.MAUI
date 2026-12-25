using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class PasswordGeneratorViewModelTests
    {
        private const string SettingsKey = "gdsb.passwordGenerator";

        private readonly FakePreferencesService _preferences = new();

        private PasswordGeneratorViewModel CreateViewModel() => new(_preferences, new FakeLocalizationService());

        private PasswordGeneratorViewModel CreateOpenViewModel()
        {
            var viewModel = CreateViewModel();
            viewModel.Open();
            return viewModel;
        }

        private static void AssertDefaultSettings(PasswordGeneratorViewModel viewModel)
        {
            Assert.Equal(18, viewModel.Length);
            Assert.True(viewModel.UseLetters);
            Assert.True(viewModel.UseDigits);
            Assert.True(viewModel.UseSymbols);
            Assert.True(viewModel.AvoidLookalikes);
            Assert.False(viewModel.LowercaseOnly);
            Assert.False(viewModel.IsBankPassword);
        }

        [Fact]
        public void StartsClosedWithNothingSuggested()
        {
            var viewModel = CreateViewModel();

            Assert.False(viewModel.IsOpen);
            Assert.Empty(viewModel.Suggestion);
            Assert.Empty(viewModel.StrengthText);
            Assert.Equal(PasswordStrengthLevel.None, viewModel.StrengthLevel);
            AssertDefaultSettings(viewModel);
        }

        [Fact]
        public void Open_SuggestsAStrongPasswordWithItsStrength()
        {
            var viewModel = CreateOpenViewModel();

            Assert.True(viewModel.IsOpen);
            Assert.Equal(18, viewModel.Suggestion.Length);
            Assert.Equal(PasswordStrengthLevel.Strong, viewModel.StrengthLevel);
            Assert.StartsWith("Strength_Strong", viewModel.StrengthText);
        }

        [Fact]
        public void Close_DoesNotKeepTheSuggestion()
        {
            var viewModel = CreateOpenViewModel();

            viewModel.Close();
            viewModel.Length = 30;
            viewModel.ToggleSymbolsCommand.Execute(null);
            viewModel.RegenerateCommand.Execute(null);

            Assert.False(viewModel.IsOpen);
            Assert.Empty(viewModel.Suggestion);
        }

        [Fact]
        public void Regenerate_SuggestsAnotherPasswordAndTellsTheScreen()
        {
            var viewModel = CreateOpenViewModel();
            var first = viewModel.Suggestion;
            var changed = new List<string?>();
            viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            viewModel.RegenerateCommand.Execute(null);

            Assert.NotEqual(first, viewModel.Suggestion);
            Assert.Contains(nameof(viewModel.Suggestion), changed);
            Assert.Contains(nameof(viewModel.StrengthText), changed);
        }

        [Fact]
        public void ChangingTheLength_SuggestsAPasswordOfThatLength()
        {
            var viewModel = CreateOpenViewModel();

            viewModel.Length = 24;
            Assert.Equal(24, viewModel.Suggestion.Length);

            viewModel.IncreaseLengthCommand.Execute(null);
            Assert.Equal(25, viewModel.Suggestion.Length);

            viewModel.DecreaseLengthCommand.Execute(null);
            Assert.Equal(24, viewModel.Suggestion.Length);
        }

        [Fact]
        public void Length_StopsAtTheLimits()
        {
            var viewModel = CreateOpenViewModel();

            viewModel.Length = 1000;
            viewModel.IncreaseLengthCommand.Execute(null);
            Assert.Equal(PasswordGenerator.MaxLength, viewModel.Length);

            viewModel.Length = 0;
            viewModel.DecreaseLengthCommand.Execute(null);
            Assert.Equal(PasswordGenerator.MinLength, viewModel.Length);
            Assert.Equal(PasswordGenerator.MinLength, viewModel.Suggestion.Length);
        }

        [Fact]
        public void TurningClassesOff_LeavesThemOutOfTheSuggestion()
        {
            var viewModel = CreateOpenViewModel();

            viewModel.ToggleLettersCommand.Execute(null);
            viewModel.ToggleSymbolsCommand.Execute(null);

            Assert.All(viewModel.Suggestion, c => Assert.True(char.IsAsciiDigit(c)));
        }

        [Theory]
        [InlineData("letters")]
        [InlineData("digits")]
        [InlineData("symbols")]
        public void TheLastClassCannotBeTurnedOff(string survivor)
        {
            var viewModel = CreateOpenViewModel();
            var toggles = new Dictionary<string, System.Windows.Input.ICommand>
            {
                ["letters"] = viewModel.ToggleLettersCommand,
                ["digits"] = viewModel.ToggleDigitsCommand,
                ["symbols"] = viewModel.ToggleSymbolsCommand
            };
            foreach (var toggle in toggles.Where(t => t.Key != survivor))
                toggle.Value.Execute(null);

            toggles[survivor].Execute(null);

            Assert.Equal(survivor == "letters", viewModel.UseLetters);
            Assert.Equal(survivor == "digits", viewModel.UseDigits);
            Assert.Equal(survivor == "symbols", viewModel.UseSymbols);
            Assert.Equal(18, viewModel.Suggestion.Length);
        }

        [Fact]
        public void LowercaseOnly_TurnsLettersOnAndTurningLettersOffClearsIt()
        {
            var viewModel = CreateOpenViewModel();
            viewModel.ToggleLettersCommand.Execute(null);

            viewModel.ToggleLowercaseOnlyCommand.Execute(null);

            Assert.True(viewModel.UseLetters);
            Assert.True(viewModel.LowercaseOnly);
            Assert.DoesNotContain(viewModel.Suggestion, char.IsUpper);

            viewModel.ToggleLettersCommand.Execute(null);

            Assert.False(viewModel.UseLetters);
            Assert.False(viewModel.LowercaseOnly);
        }

        [Fact]
        public void BankShortcut_SuggestsSixDigitsAndAllowsAnotherLength()
        {
            var viewModel = CreateOpenViewModel();

            viewModel.ToggleBankPasswordCommand.Execute(null);

            Assert.True(viewModel.IsBankPassword);
            Assert.False(viewModel.UseLetters);
            Assert.False(viewModel.UseSymbols);
            Assert.Equal(6, viewModel.Suggestion.Length);
            Assert.All(viewModel.Suggestion, c => Assert.True(char.IsAsciiDigit(c)));

            viewModel.IncreaseLengthCommand.Execute(null);
            viewModel.ToggleDigitsCommand.Execute(null);

            Assert.True(viewModel.IsBankPassword);
            Assert.Equal(7, viewModel.Suggestion.Length);
        }

        [Fact]
        public void BankShortcutAgain_ReturnsToThePreviousSettings()
        {
            var viewModel = CreateOpenViewModel();
            viewModel.Length = 30;
            viewModel.ToggleSymbolsCommand.Execute(null);

            viewModel.ToggleBankPasswordCommand.Execute(null);
            viewModel.Length = 8;
            viewModel.ToggleBankPasswordCommand.Execute(null);

            Assert.False(viewModel.IsBankPassword);
            Assert.Equal(30, viewModel.Length);
            Assert.True(viewModel.UseLetters);
            Assert.False(viewModel.UseSymbols);
            Assert.True(viewModel.AvoidLookalikes);
            Assert.Equal(30, viewModel.Suggestion.Length);
        }

        [Fact]
        public void ChoosingAClassInBankMode_GoesBackToTheSettingsFromBefore()
        {
            var viewModel = CreateOpenViewModel();
            viewModel.ToggleBankPasswordCommand.Execute(null);

            viewModel.ToggleLettersCommand.Execute(null);

            Assert.False(viewModel.IsBankPassword);
            Assert.True(viewModel.UseLetters);
            Assert.True(viewModel.UseDigits);
            Assert.True(viewModel.UseSymbols);
            Assert.True(viewModel.AvoidLookalikes);
            Assert.Equal(18, viewModel.Suggestion.Length);

            viewModel.Remember();
            AssertDefaultSettings(CreateViewModel());
        }

        [Fact]
        public void BankSettings_AreNotRemembered()
        {
            var viewModel = CreateOpenViewModel();
            viewModel.ToggleBankPasswordCommand.Execute(null);

            viewModel.Remember();

            AssertDefaultSettings(CreateViewModel());
        }

        [Fact]
        public void ReopeningAfterTheBankShortcut_StartsFromTheRememberedSettings()
        {
            var viewModel = CreateOpenViewModel();
            viewModel.ToggleBankPasswordCommand.Execute(null);
            viewModel.Remember();
            viewModel.Close();

            viewModel.Open();

            AssertDefaultSettings(viewModel);
            Assert.Equal(18, viewModel.Suggestion.Length);
        }

        [Fact]
        public void SettingsOfAUsedSuggestion_AreRememberedNextTime()
        {
            var viewModel = CreateOpenViewModel();
            viewModel.Length = 24;
            viewModel.ToggleSymbolsCommand.Execute(null);
            viewModel.ToggleAvoidLookalikesCommand.Execute(null);
            viewModel.ToggleLowercaseOnlyCommand.Execute(null);

            viewModel.Remember();
            var next = CreateViewModel();

            Assert.Equal(24, next.Length);
            Assert.True(next.UseLetters);
            Assert.True(next.UseDigits);
            Assert.False(next.UseSymbols);
            Assert.False(next.AvoidLookalikes);
            Assert.True(next.LowercaseOnly);
        }

        [Fact]
        public void SettingsChangedWithoutUsing_AreForgotten()
        {
            var viewModel = CreateOpenViewModel();
            viewModel.Length = 40;
            viewModel.Close();

            viewModel.Open();

            Assert.Equal(18, viewModel.Length);
        }

        [Theory]
        [InlineData("isto não é JSON")]
        [InlineData("null")]
        [InlineData("{}")]
        [InlineData("[1,2]")]
        [InlineData("{\"Length\":\"dez\"}")]
        [InlineData("{\"Length\":9999,\"Letters\":true}")]
        [InlineData("{\"Length\":20,\"Letters\":false,\"Digits\":false,\"Symbols\":false}")]
        [InlineData("{\"Length\":20,\"Digits\":true,\"LowercaseOnly\":true}")]
        public void UnreadableSavedSettings_FallBackToTheDefault(string saved)
        {
            _preferences.SetString(SettingsKey, saved);

            var viewModel = CreateOpenViewModel();

            AssertDefaultSettings(viewModel);
            Assert.Equal(18, viewModel.Suggestion.Length);
        }
    }
}
