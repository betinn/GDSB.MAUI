using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Domain.Trash;
using GDSB.Infrastructure;
using GDSB.Infrastructure.Encryption.V2;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // Trocar a senha mestra e continuar usando o cofre, com o arquivo e a criptografia de verdade:
    // nada do que se grava depois pode voltar a usar a senha anterior.
    public sealed class ChangedMasterPasswordTests : IDisposable
    {
        private const string FirstCode = "t7#Kq9-vRm2xWp4eLz";
        private const string SecondCode = "Zr8!mQ2-wLp6sDk9tH";
        private const string ThirdCode = "b4@Nx7_cVf3gJy5aPe";

        private readonly string _folder = Directory.CreateTempSubdirectory("gdsb-rekey-").FullName;
        private readonly FlakyFileSystem _fileSystem = new();
        private readonly ProfileFileService _files;
        private readonly FakeNavigationService _navigation = new();
        private readonly FakeVaultBackupStore _backups = new();
        private readonly FakeLocalizationService _localization = new();
        private readonly string _location;
        private readonly Dictionary<string, object> _arrival;
        private readonly VaultViewModel _vault;

        public ChangedMasterPasswordTests()
        {
            _files = new ProfileFileService(new NoLegacyFiles(), new AesGcmFileCryptoService(), _fileSystem, _backups);
            _location = Path.Combine(_folder, "cofre.GDSBX");

            var profile = new Profile { Nome = "Cofre" };
            profile.Boxes.Add(new SecretBox { BoxName = "Banco", User = "maria", Pass = "antiga" });
            profile.Boxes.Add(new SecretBox { BoxName = "Email", User = "maria", Pass = "antiga" });
            _files.Save(_location, profile, FirstCode);

            var generator = new PasswordGeneratorViewModel(new FakePreferencesService(), _localization);
            var access = TestServices.Access(_files);
            _vault = new VaultViewModel(
                new VaultInteractions(new FakeClipboardService(), new FakeAlertService(), new FakeAppLauncherService(), new FakeUiDispatcher()),
                access,
                _navigation,
                TestServices.Lifecycle(new FakeVaultSessionService()),
                _localization,
                new ItemEditorViewModel(generator, _localization), TestServices.Conflict(access, _localization));

            // Como o desbloqueio entrega o cofre.
            var opened = _files.Open(_location, FirstCode);
            _arrival = new Dictionary<string, object>
            {
                ["Profile"] = opened.Profile,
                ["Signature"] = opened.Signature,
                ["Location"] = _location,
                ["Password"] = FirstCode,
            };
            _vault.ApplyQueryAttributes(_arrival);
        }

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        // A tela de configurações recebe exatamente o que o cofre entrega na navegação.
        private async Task<VaultSettingsViewModel> OpenSettingsAsync()
        {
            await _vault.OpenVaultSettingsCommand.ExecuteAsync(null);

            var preferences = new FakePreferencesService();
            var biometric = new FakeBiometricUnlockService();
            var alerts = new FakeAlertService();
            var settings = new VaultSettingsViewModel(
                new VaultAccess(_files, new FakeVaultSessionService(), new IncomingVaultFileService(), TestServices.Copies()),
                new FakeFilePickerService(),
                _navigation,
                new VaultProtectionServices(
                    biometric,
                    TestServices.OptIn(biometric, alerts, preferences, _localization),
                    new ScreenProtectionService(preferences, new FakeScreenCaptureBlocker()),
                    new MasterPromptSchedule(preferences),
                    TestServices.IdleLock(new FakeVaultSessionService()),
                    new FakeTimeProvider()),
                TestServices.Backups(_backups, TestServices.IdleLock(new FakeVaultSessionService()), _localization),
                alerts,
                _localization);
            settings.ApplyQueryAttributes(_navigation.NavigateToCalls[^1].Parameters!);
            return settings;
        }

        private static async Task ChangeAsync(VaultSettingsViewModel settings, string from, string to)
        {
            settings.CurrentPassword = from;
            settings.NewPassword = to;
            settings.ConfirmNewPassword = to;
            await settings.ChangePasswordCommand.ExecuteAsync(null);
        }

        private async Task EditAndSaveAsync(string user)
        {
            var item = _vault.Items.Single(i => i.BoxName == "Banco");
            _vault.EditItemCommand.Execute(item);
            _vault.Editor.User = user;
            await _vault.SaveItemCommand.ExecuteAsync(null);
        }

        private Profile AssertOpensOnlyWith(string code, params string[] retired)
        {
            foreach (var old in retired)
                Assert.Throws<InvalidPasswordOrCorruptFileException>(() => _files.Open(_location, old));

            return _files.Open(_location, code).Profile;
        }

        private static SecretBox Banco(Profile profile) => profile.Boxes.Single(b => b.BoxName == "Banco");

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task EditingAfterChangingTheMasterPasswordKeepsTheNewOne(bool shellHandsTheArrivalAgain)
        {
            var settings = await OpenSettingsAsync();
            await ChangeAsync(settings, FirstCode, SecondCode);

            // Ao voltar, o Shell pode reaplicar os parâmetros com que o cofre foi aberto.
            if (shellHandsTheArrivalAgain)
                _vault.ApplyQueryAttributes(_arrival);
            await EditAndSaveAsync("joana");

            var stored = AssertOpensOnlyWith(SecondCode, FirstCode);
            Assert.Equal("joana", Banco(stored).User);
        }

        [Fact]
        public async Task StarringAndDeletingAfterTheChangeKeepTheNewPassword()
        {
            var settings = await OpenSettingsAsync();
            await ChangeAsync(settings, FirstCode, SecondCode);

            await _vault.ToggleFavoriteCommand.ExecuteAsync(_vault.Items.Single(i => i.BoxName == "Banco"));

            Assert.True(Banco(AssertOpensOnlyWith(SecondCode, FirstCode)).Favorito);

            await _vault.DeleteItemCommand.ExecuteAsync(_vault.Items.Single(i => i.BoxName == "Email"));

            Assert.Single(VaultTrash.Live(AssertOpensOnlyWith(SecondCode, FirstCode).Boxes));
        }

        [Fact]
        public async Task ChangingTwiceInARowLeavesOnlyTheLastOne()
        {
            var settings = await OpenSettingsAsync();
            await ChangeAsync(settings, FirstCode, SecondCode);
            await ChangeAsync(settings, SecondCode, ThirdCode);

            await EditAndSaveAsync("joana");

            Assert.Equal("joana", Banco(AssertOpensOnlyWith(ThirdCode, FirstCode, SecondCode)).User);
        }

        [Fact]
        public async Task SettingsOpenedAgainAfterTheChangeKeepTheNewPassword()
        {
            var first = await OpenSettingsAsync();
            await ChangeAsync(first, FirstCode, SecondCode);

            var again = await OpenSettingsAsync();
            again.VaultName = "Outro nome";
            await again.SaveNameCommand.ExecuteAsync(null);

            Assert.Equal("Outro nome", AssertOpensOnlyWith(SecondCode, FirstCode).Nome);
        }

        [Fact]
        public async Task AChangeThatFailsToWriteKeepsTheOldPasswordValid()
        {
            var settings = await OpenSettingsAsync();
            _fileSystem.FailWrites = true;

            await ChangeAsync(settings, FirstCode, SecondCode);

            Assert.Equal("Vault_GenericSaveErrorMessage", settings.PasswordErrorMessage);
            Assert.Equal((FirstCode, SecondCode), (settings.CurrentPassword, settings.NewPassword));
            _fileSystem.FailWrites = false;
            await EditAndSaveAsync("joana");

            Assert.Equal("joana", Banco(AssertOpensOnlyWith(FirstCode, SecondCode)).User);
        }

        [Fact]
        public async Task AFailureAfterTheFileWasRewrittenStillKeepsTheNewPassword()
        {
            var settings = await OpenSettingsAsync();
            _backups.DeleteAllForException = new IOException("cópia em uso");

            await ChangeAsync(settings, FirstCode, SecondCode);
            await EditAndSaveAsync("joana");

            Assert.Equal("joana", Banco(AssertOpensOnlyWith(SecondCode, FirstCode)).User);
        }

        private sealed class FlakyFileSystem : IVaultFileSystem
        {
            public long? ReportedSize(string location) => _inner.ReportedSize(location);

            public DateTime? GetLastModifiedUtc(string location) => null;

            private readonly LocalFileSystem _inner = new();

            public bool FailWrites { get; set; }

            public bool Exists(string location) => _inner.Exists(location);

            public byte[] ReadAllBytes(string location) => _inner.ReadAllBytes(location);

            public byte[] ReadPrefix(string location, int maxBytes) => _inner.ReadPrefix(location, maxBytes);

            public void WriteAllBytes(string location, byte[] data)
            {
                if (FailWrites)
                    throw new IOException("disco cheio");

                _inner.WriteAllBytes(location, data);
            }
        }

        private sealed class NoLegacyFiles : IFileDecryptionService
        {
            public Profile GetProfileDecrypted(string content, string password) =>
                throw new InvalidOperationException("Os cofres deste teste já nascem no formato atual.");
        }
    }
}
