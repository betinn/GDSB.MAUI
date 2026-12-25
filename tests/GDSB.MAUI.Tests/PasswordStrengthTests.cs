using GDSB.MAUI.Services;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class PasswordStrengthTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void Evaluate_EmptyFieldShowsNothing(string? value)
        {
            var result = PasswordStrength.Evaluate(value);

            Assert.Equal(PasswordStrengthLevel.None, result.Level);
            Assert.Equal(string.Empty, result.TextKey);
        }

        [Theory]
        [InlineData("maria1234", PasswordStrengthLevel.Weak, "Strength_WeakShortPredictable")]
        [InlineData("t7#Kq9-vRm2xWp4eLz", PasswordStrengthLevel.Strong, "Strength_StrongLongVaried")]
        [InlineData("cavalo bateria grampo correto", PasswordStrengthLevel.Strong, "Strength_StrongLong")]
        [InlineData("Senha@2024", PasswordStrengthLevel.Weak, "Strength_WeakPredictable")]
        [InlineData("S3nh@2024", PasswordStrengthLevel.Weak, "Strength_WeakShortPredictable")]
        [InlineData("1234567890123456", PasswordStrengthLevel.Weak, "Strength_WeakPredictable")]
        [InlineData("aaaaaaaaaaaaaaaaaaaa", PasswordStrengthLevel.Weak, "Strength_WeakPredictable")]
        [InlineData("abababababababab", PasswordStrengthLevel.Weak, "Strength_WeakPredictable")]
        [InlineData("qwertyuiop", PasswordStrengthLevel.Weak, "Strength_WeakPredictable")]
        [InlineData("kz7Q", PasswordStrengthLevel.Weak, "Strength_WeakShort")]
        [InlineData("8302947561", PasswordStrengthLevel.Weak, "Strength_WeakSimple")]
        [InlineData("x7#Kq9!v", PasswordStrengthLevel.Fair, "Strength_FairLonger")]
        [InlineData("83029475618205", PasswordStrengthLevel.Fair, "Strength_FairVaried")]
        public void Evaluate_DescribesThePassword(string value, PasswordStrengthLevel level, string textKey)
        {
            var result = PasswordStrength.Evaluate(value);

            Assert.Equal(level, result.Level);
            Assert.Equal(textKey, result.TextKey);
        }

        [Theory]
        [InlineData("Password123!")]
        [InlineData("Flamengo#1987")]
        [InlineData("P@ssw0rd")]
        [InlineData("iloveyou2025")]
        [InlineData("senhasenhasenha")]
        [InlineData("Brasil@7391")]
        public void Evaluate_DressedUpCommonWordsStayWeak(string value) =>
            Assert.Equal(PasswordStrengthLevel.Weak, PasswordStrength.Evaluate(value).Level);

        [Theory]
        [InlineData("15/03/1985")]
        [InlineData("15-03-85")]
        [InlineData("15031985")]
        [InlineData("1985-03-15")]
        [InlineData("Maria15/03/1985")]
        [InlineData("Ana15.03.1985")]
        [InlineData("1q2w3e4r5t")]
        [InlineData("1qaz2wsx3edc")]
        [InlineData("Qwerty1q2w3e4r")]
        public void Evaluate_BirthDatesAndKeyboardWalksAreWeak(string value) =>
            Assert.Equal(PasswordStrengthLevel.Weak, PasswordStrength.Evaluate(value).Level);

        [Theory]
        [InlineData("cavalo bateria grampo correto")]
        [InlineData("amor deus jesus love")]
        public void Evaluate_FourWordPhraseIsNotWeak(string value) =>
            Assert.NotEqual(PasswordStrengthLevel.Weak, PasswordStrength.Evaluate(value).Level);

        [Theory]
        [InlineData("🔑")]
        [InlineData("🔑🔑🔑🔑🔑🔑🔑🔑🔑🔑🔑🔑")]
        public void Evaluate_EmojiCountsAsOneCharacterEach(string value) =>
            Assert.Equal(PasswordStrengthLevel.Weak, PasswordStrength.Evaluate(value).Level);

        [Fact]
        public void Evaluate_HandlesVeryLongText()
        {
            var random = new Random(1);
            var mixed = new string(Enumerable.Range(0, 10_000).Select(_ => (char)random.Next('!', '~')).ToArray());

            Assert.Equal(PasswordStrengthLevel.Strong, PasswordStrength.Evaluate(mixed).Level);
            Assert.Equal(PasswordStrengthLevel.Weak, PasswordStrength.Evaluate(new string('a', 10_000)).Level);
        }
    }
}
