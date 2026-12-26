using System.Globalization;
using GDSB.MAUI.Services;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class VaultFileNamingTests
    {
        private static readonly DateTimeOffset Day = new(2026, 12, 3, 23, 30, 0, TimeSpan.FromHours(-3));

        [Theory]
        [InlineData("Cofre da Maria", "Cofre da Maria.GDSBX")]
        [InlineData("Casa/Trabalho: 2?", "Casa_Trabalho_ 2_.GDSBX")]
        [InlineData("cofre.gdsbx", "cofre.GDSBX")]
        [InlineData("  ..  ", "cofre.GDSBX")]
        [InlineData("CON", "_CON.GDSBX")]
        public void TheSuggestedNameIsAlwaysAValidFileName(string vaultName, string expected) =>
            Assert.Equal(expected, VaultFileNaming.For(vaultName));

        [Fact]
        public void TheCopyNameCarriesTheDateTheSameWayInAnyLanguage()
        {
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            try
            {
                Assert.Equal("Cofre 2026-12-03.GDSBX", VaultFileNaming.ForCopy("Cofre", Day));
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }

        [Fact]
        public void AVeryLongNameIsCutToFitTheFileSystem()
        {
            var name = VaultFileNaming.ForCopy(new string('é', 500), Day);

            Assert.True(System.Text.Encoding.UTF8.GetByteCount(name) < 240);
            Assert.EndsWith(" 2026-12-03.GDSBX", name);
        }
    }
}
