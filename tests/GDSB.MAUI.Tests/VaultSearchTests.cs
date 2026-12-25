using GDSB.Domain.Entities;
using GDSB.MAUI.Services;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class VaultSearchTests
    {
        private static SecretBox Box(string name = "Banco", string user = "maria", string url = "banco.com",
            string pass = "s3nh4-secreta", string obs = "agência do centro") => new()
        {
            BoxName = name,
            User = user,
            Url = url,
            Pass = pass,
            Obs = obs,
        };

        [Theory]
        [InlineData("itau", "Itaú")]
        [InlineData("ITAÚ", "itau")]
        [InlineData("cartao", "Cartão de crédito")]
        [InlineData("AÇÃO", "acao")]
        [InlineData("itaú", "Itau\u0301")]
        public void AccentsAndCapitalsDoNotMatter(string term, string name)
        {
            Assert.Equal(VaultSearchHit.Visible, VaultSearch.Match(Box(name: name), term));
        }

        [Theory]
        [InlineData("banco")]
        [InlineData("mar")]
        [InlineData(".com")]
        public void NameUserAndSiteAreSearched(string term)
        {
            Assert.Equal(VaultSearchHit.Visible, VaultSearch.Match(Box(), term));
        }

        [Fact]
        public void ATermFoundOnlyInTheNotesIsReportedAsSuch()
        {
            Assert.Equal(VaultSearchHit.NotesOnly, VaultSearch.Match(Box(), "AGENCIA"));
        }

        [Fact]
        public void ATermAlsoShownOnTheCardCountsAsVisible()
        {
            Assert.Equal(VaultSearchHit.Visible, VaultSearch.Match(Box(obs: "senha do banco"), "banco"));
        }

        [Theory]
        [InlineData("s3nh4")]
        [InlineData("secreta")]
        public void ThePasswordIsNeverSearched(string term)
        {
            Assert.Equal(VaultSearchHit.None, VaultSearch.Match(Box(), term));
        }

        [Fact]
        public void SpacesAroundTheTermAreIgnored()
        {
            Assert.Equal(VaultSearchHit.Visible, VaultSearch.Match(Box(), "  banco  "));
        }

        [Fact]
        public void FieldsMissingFromAnOldFileDoNotBreakTheSearch()
        {
            var box = Box(name: null!, user: null!, url: null!, pass: null!, obs: null!);

            Assert.Equal(VaultSearchHit.None, VaultSearch.Match(box, "banco"));
        }

        [Fact]
        public void BrokenCharactersDoNotBreakTheSearch()
        {
            Assert.Equal(VaultSearchHit.Visible, VaultSearch.Match(Box(name: "Banco \ud83d"), "banco"));
        }
    }
}
