using GDSB.MAUI.Services;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class CopyDestinationRulesTests
    {
        private const string OneDrive = @"C:\Users\maria\OneDrive";

        private static CopyDestination Describe(
            string path, DriveType type = DriveType.Fixed, bool external = false, string? label = null) =>
            CopyDestinationRules.ForWindowsPath(path, type, external, label, [OneDrive, null, ""], "PC-DA-MARIA");

        [Theory]
        [InlineData(@"C:\Users\maria\Documents\cofre.GDSBX")]
        [InlineData(@"C:\Users\maria\OneDrive2\cofre.GDSBX")]
        [InlineData(@"C:\Users\maria\Dropbox.GDSBX")]
        [InlineData(@"\\localhost\pasta\cofre.GDSBX")]
        [InlineData(@"\\pc-da-maria\pasta\cofre.GDSBX")]
        public void ACopyInsideThisComputerIsNotCalledOffDevice(string path) =>
            Assert.Equal(new CopyDestination(string.Empty, false, path[(path.LastIndexOf('\\') + 1)..]), Describe(path));

        [Fact]
        public void APenDriveAndAnExternalDiskAreOffDevice()
        {
            var expected = new CopyDestination(@"E:\", true, "cofre.GDSBX");

            Assert.Equal(expected, Describe(@"E:\cofre.GDSBX", DriveType.Removable));
            Assert.Equal(expected, Describe(@"E:\cofre.GDSBX", DriveType.Fixed, external: true));
        }

        [Fact]
        public void AnotherComputerOnTheNetworkIsOffDevice()
        {
            Assert.Equal(new CopyDestination("servidor", true, "cofre.GDSBX"), Describe(@"\\servidor\casa\cofre.GDSBX", DriveType.Unknown));
            Assert.Equal(new CopyDestination(@"Z:\", true, "cofre.GDSBX"), Describe(@"Z:\cofre.GDSBX", DriveType.Network));
        }

        // A pasta espelhada não prova que o arquivo já subiu: nem "fora", nem "só aqui".
        [Theory]
        [InlineData(@"c:\users\MARIA\onedrive\cofre.GDSBX", "OneDrive")]
        [InlineData(@"C:\Users\maria\Dropbox\senhas\cofre.GDSBX", "Dropbox")]
        [InlineData(@"C:\Users\maria\Meu Drive\cofre.GDSBX", "Google Drive")]
        public void ASyncedFolderNamesTheServiceWithoutPromisingItWasUploaded(string path, string service) =>
            Assert.Equal(new CopyDestination(service, null, "cofre.GDSBX"), Describe(path));

        [Fact]
        public void TheGoogleDriveDiskIsRecognizedByItsLabel() =>
            Assert.Equal(new CopyDestination("Google Drive", null, "cofre.GDSBX"), Describe(@"G:\cofre.GDSBX", label: "Google Drive"));

        [Fact]
        public void AnUnknownDiskIsNotGuessed() =>
            Assert.Null(Describe(@"Q:\cofre.GDSBX", DriveType.Unknown).IsOffDevice);
    }
}
