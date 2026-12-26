using GDSB.Domain.Entities;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class SecretBoxItemViewModelTests
    {
        private static VaultViewModel CreateOwner()
        {
            var localization = new FakeLocalizationService();

            var access = TestServices.Access(new FakeProfileFileService());

            return new VaultViewModel(
                new VaultInteractions(new FakeClipboardService(), new FakeAlertService(), new FakeAppLauncherService(), new FakeUiDispatcher()),
                access,
                new FakeNavigationService(),
                TestServices.Lifecycle(new FakeVaultSessionService()),
                localization,
                new ItemEditorViewModel(new PasswordGeneratorViewModel(new FakePreferencesService(), localization), localization), TestServices.Conflict(access, localization));
        }

        [Fact]
        public void Initial_ReturnsFirstLetterUppercase()
        {
            var vm = new SecretBoxItemViewModel(new SecretBox { BoxName = "netflix" }, CreateOwner());

            Assert.Equal("N", vm.Initial);
        }

        [Fact]
        public void Initial_EmptyName_ReturnsQuestionMark()
        {
            var vm = new SecretBoxItemViewModel(new SecretBox { BoxName = string.Empty }, CreateOwner());

            Assert.Equal("?", vm.Initial);
        }

        [Theory]
        [InlineData("", false)]
        [InlineData("obs", true)]
        public void HasObs_ReflectsBoxObs(string obs, bool expected)
        {
            var vm = new SecretBoxItemViewModel(new SecretBox { Obs = obs }, CreateOwner());

            Assert.Equal(expected, vm.HasObs);
        }

        [Fact]
        public void TheCardShowsTheUserName()
        {
            var vm = new SecretBoxItemViewModel(new SecretBox { User = "maria" }, CreateOwner());

            Assert.Equal("maria", vm.UserLine);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        public void TheCardSaysThereIsNoUserWhenThereIsNone(string? user)
        {
            var vm = new SecretBoxItemViewModel(new SecretBox { User = user! }, CreateOwner());

            Assert.Equal("Vault_NoUserLine", vm.UserLine);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheCardKnowsWhetherItWasFoundInTheNotes(bool foundInNotes)
        {
            var vm = new SecretBoxItemViewModel(new SecretBox(), CreateOwner(), foundInNotes);

            Assert.Equal(foundInNotes, vm.IsFoundInNotes);
        }
    }
}
