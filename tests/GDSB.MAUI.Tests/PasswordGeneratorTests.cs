using GDSB.MAUI.Services;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class PasswordGeneratorTests
    {
        private const string Lookalikes = "0Oo1lI|";
        private const string Punctuation = "!@#$%&*?-_+=.";

        private static IEnumerable<string> Samples(PasswordGeneratorOptions options, int count) =>
            Enumerable.Range(0, count).Select(_ => PasswordGenerator.Generate(options));

        private static bool IsAsciiLower(char c) => c is >= 'a' and <= 'z';

        private static bool IsAsciiUpper(char c) => c is >= 'A' and <= 'Z';

        [Theory]
        [InlineData(PasswordGenerator.MinLength)]
        [InlineData(18)]
        [InlineData(PasswordGenerator.MaxLength)]
        public void Generate_HasTheChosenLengthAndOnlyKnownCharacters(int length)
        {
            var options = PasswordGeneratorOptions.Default with { Length = length };

            Assert.All(Samples(options, 500), suggestion =>
            {
                Assert.Equal(length, suggestion.Length);
                Assert.All(suggestion, c => Assert.True(
                    IsAsciiLower(c) || IsAsciiUpper(c) || char.IsAsciiDigit(c) || Punctuation.Contains(c)));
            });
        }

        [Fact]
        public void Generate_EveryChosenClassShowsUpEvenInTheShortestPassword()
        {
            var options = PasswordGeneratorOptions.Default with { Length = PasswordGenerator.MinLength };

            Assert.All(Samples(options, 1000), suggestion =>
            {
                Assert.Contains(suggestion, IsAsciiLower);
                Assert.Contains(suggestion, IsAsciiUpper);
                Assert.Contains(suggestion, char.IsAsciiDigit);
                Assert.Contains(suggestion, c => Punctuation.Contains(c));
            });
        }

        [Fact]
        public void Generate_NeverUsesLookalikesWhenAskedToAvoidThem()
        {
            var options = PasswordGeneratorOptions.Default with { Length = PasswordGenerator.MaxLength };

            Assert.All(Samples(options, 500), suggestion =>
                Assert.DoesNotContain(suggestion, c => Lookalikes.Contains(c)));
        }

        [Fact]
        public void Generate_UsesLookalikesWhenNotAskedToAvoidThem()
        {
            var options = PasswordGeneratorOptions.Default with
            {
                Length = PasswordGenerator.MaxLength,
                AvoidLookalikes = false
            };

            var drawn = string.Concat(Samples(options, 500));

            // O "|" não faz parte dos símbolos oferecidos, então não aparece nem assim.
            Assert.All("0Oo1lI", c => Assert.Contains(c, drawn));
        }

        [Theory]
        [InlineData(true, 69)]
        [InlineData(false, 75)]
        public void Generate_DrawsEveryCharacterOfTheAlphabetAboutEquallyOften(bool avoidLookalikes, int alphabetSize)
        {
            var options = PasswordGeneratorOptions.Default with
            {
                Length = PasswordGenerator.MaxLength,
                AvoidLookalikes = avoidLookalikes
            };

            var counts = string.Concat(Samples(options, 2000))
                .GroupBy(c => c)
                .ToDictionary(group => group.Key, group => group.Count());

            Assert.Equal(alphabetSize, counts.Count);

            // Folga de 50% para cada lado: dezenas de desvios-padrão, não falha por azar.
            var expected = 2000.0 * PasswordGenerator.MaxLength / alphabetSize;
            Assert.All(counts.Values, count => Assert.InRange(count, expected * 0.5, expected * 1.5));
        }

        [Fact]
        public void Generate_LowercaseOnlyHasNoUppercaseLetters()
        {
            var options = new PasswordGeneratorOptions(30, true, false, false, true, true);

            Assert.All(Samples(options, 500), suggestion => Assert.All(suggestion, c => Assert.True(IsAsciiLower(c))));
        }

        [Fact]
        public void Generate_DoesNotRepeatSuggestions()
        {
            var suggestions = Samples(PasswordGeneratorOptions.Default, 1000).ToList();

            Assert.Equal(suggestions.Count, suggestions.Distinct().Count());
        }

        [Theory]
        [InlineData(PasswordGenerator.MinLength - 1)]
        [InlineData(PasswordGenerator.MaxLength + 1)]
        public void Generate_RefusesLengthOutsideTheLimits(int length)
        {
            var options = PasswordGeneratorOptions.Default with { Length = length };

            Assert.Throws<ArgumentOutOfRangeException>(() => PasswordGenerator.Generate(options));
        }

        [Fact]
        public void Generate_RefusesOptionsWithoutAnyClass()
        {
            var options = new PasswordGeneratorOptions(18, false, false, false, true, false);

            Assert.Throws<ArgumentException>(() => PasswordGenerator.Generate(options));
        }
    }
}
