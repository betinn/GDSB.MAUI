using GDSB.MAUI.Services;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class PasswordBlocksTests
    {
        private static string[] BlockTexts(string password) =>
            PasswordBlocks.Split(password).Select(block => string.Concat(block.Select(run => run.Text))).ToArray();

        [Fact]
        public void ThePasswordIsShownInBlocksOfFour()
        {
            Assert.Equal(new[] { "abcd", "efgh", "ij" }, BlockTexts("abcdefghij"));
        }

        [Fact]
        public void LettersNumbersAndSymbolsAreToldApart()
        {
            var block = Assert.Single(PasswordBlocks.Split("á1#$"));

            Assert.Equal(
                new[]
                {
                    new PasswordRun("á", PasswordCharKind.Letter),
                    new PasswordRun("1", PasswordCharKind.Digit),
                    new PasswordRun("#$", PasswordCharKind.Symbol),
                },
                block);
        }

        [Theory]
        [InlineData("a\tb")]
        [InlineData("a\u00A0b")]
        public void PastedInvisibleCharactersAreDrawnToo(string password)
        {
            var text = string.Concat(PasswordBlocks.Split(password).SelectMany(b => b).Select(r => r.Text));

            Assert.Equal("a\u2423b", text);
            Assert.True(PasswordBlocks.HasWhiteSpace(password));
        }

        [Fact]
        public void ASpaceIsDrawnSoItCanBeSeen()
        {
            var block = Assert.Single(PasswordBlocks.Split("ab c"));

            Assert.Equal(
                new[]
                {
                    new PasswordRun("ab", PasswordCharKind.Letter),
                    new PasswordRun("\u2423", PasswordCharKind.Symbol),
                    new PasswordRun("c", PasswordCharKind.Letter),
                },
                block);
        }

        [Fact]
        public void EmojiAndCombinedAccentsAreNeverCutInHalf()
        {
            Assert.Equal(new[] { "abc\U0001F511", "e\u0301fgh" }, BlockTexts("abc\U0001F511e\u0301fgh"));
        }

        [Theory]
        [InlineData("")]
        [InlineData(null)]
        public void NoPasswordMeansNoBlocks(string? password)
        {
            Assert.Empty(PasswordBlocks.Split(password!));
        }
    }
}
