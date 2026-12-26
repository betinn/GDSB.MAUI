using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Infrastructure;
using GDSB.Infrastructure.Backup;
using GDSB.Infrastructure.Encryption.V2;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // As telas de quem atualiza da 1.1.0, com arquivo, criptografia e backups de verdade. Ela guardava os
    // backups por endereço, sem dizer de que cofre eram.
    public sealed class UpgradeFromPublishedVersionTests : IDisposable
    {
        private const string CurrentCode = "t7#Kq9-vRm2xWp4eLz";
        private const string NewCode = "Zr8!mQ2-wLp6sDk9tH";
        private const string LostCode = "b4@Nx7_cVf3gJy5aPe";

        private readonly string _folder = Directory.CreateTempSubdirectory("gdsb-upgrade-").FullName;
        private readonly string _vaultPath;
        private readonly FileSystemVaultBackupStore _backups;
        private readonly ProfileFileService _files;
        private readonly FakeNavigationService _navigation = new();
        private readonly FakeFilePickerService _picker = new();
        private readonly FakePreferencesService _preferences = new();
        private readonly FakeLocalizationService _localization = new();
        private readonly FakeAlertService _alerts = new();
        private readonly FakeVaultSessionService _session = new();
        private readonly ExternalCopyTracker _tracker;
        private readonly Dictionary<string, PublishedEntry> _publishedEntries = [];
        private DateTime _now = new(2026, 9, 2, 8, 0, 0, DateTimeKind.Utc);

        public UpgradeFromPublishedVersionTests()
        {
            _vaultPath = Path.Combine(_folder, "cofre.GDSBX");
            _backups = new FileSystemVaultBackupStore(Path.Combine(_folder, "backups"));
            _files = new ProfileFileService(
                new NoLegacyFiles(), new AesGcmFileCryptoService(), new LocalFileSystem(), _backups);
            _tracker = new ExternalCopyTracker(_preferences);
        }

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        private sealed record PublishedList(string OriginLocation, Dictionary<string, PublishedEntry> Entries);

        // Os três campos que a 1.1.0 gravava no meta.json.
        private sealed record PublishedEntry(string VaultName, VaultBackupKind Kind, DateTime CreatedAtUtc);

        private static Profile VaultOf(string owner, int version) => new()
        {
            Nome = "Meu Cofre",
            Boxes =
            [
                new() { BoxName = "Banco", User = owner, Pass = $"banco-{owner}", Obs = $"{owner} {version}" },
                new() { BoxName = "Email", User = owner, Pass = $"email-{owner}" },
            ],
            Settings = new VaultSettings { BackupRetentionCount = 2 },
        };

        private static byte[] Encrypted(Profile profile, string code) =>
            new AesGcmFileCryptoService().Encrypt(JsonSerializer.Serialize(profile), code);

        // Deixa `count` backups do cofre desse dono na lista do endereço, e o arquivo com a versão seguinte.
        private void LiveInThePublishedVersion(string owner, string code, int count)
        {
            var folder = Path.Combine(
                _folder, "backups", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_vaultPath))));
            Directory.CreateDirectory(folder);
            for (var version = 0; version < count; version++)
            {
                _now = _now.AddHours(2);
                var name = VaultBackupNaming.BuildName("Meu Cofre.GDSBX", VaultBackupNaming.RollingSuffix, _now);
                File.WriteAllBytes(Path.Combine(folder, name), Encrypted(VaultOf(owner, version), code));
                _publishedEntries[name] = new PublishedEntry("Meu Cofre", VaultBackupKind.Rolling, _now);
            }

            File.WriteAllText(
                Path.Combine(folder, "meta.json"),
                JsonSerializer.Serialize(new PublishedList(_vaultPath, _publishedEntries)));
            File.WriteAllBytes(_vaultPath, Encrypted(VaultOf(owner, count), code));
        }

        private VaultSettingsViewModel OpenSettings()
        {
            var biometric = new FakeBiometricUnlockService();
            var idleLock = TestServices.IdleLock(_session);
            var settings = new VaultSettingsViewModel(
                new VaultAccess(_files, _session, new IncomingVaultFileService(), _tracker),
                _picker,
                _navigation,
                new VaultProtectionServices(
                    biometric,
                    TestServices.OptIn(biometric, _alerts, _preferences, _localization),
                    new ScreenProtectionService(_preferences, new FakeScreenCaptureBlocker()),
                    new MasterPromptSchedule(_preferences),
                    idleLock,
                    new FakeTimeProvider()),
                TestServices.Backups(_backups, idleLock, _localization),
                _alerts,
                _localization);
            var opened = _files.Open(_vaultPath, CurrentCode);

            // Como a tela do cofre entrega.
            var vault = new OpenVault(_vaultPath, CurrentCode, opened.Signature);
            vault.TrackBaseline(opened.Profile);
            settings.ApplyQueryAttributes(new Dictionary<string, object>
            {
                ["Profile"] = opened.Profile,
                [OpenVault.NavigationKey] = vault,
            });
            return settings;
        }

        private async Task ChangeThePasswordAsync(bool deletesOldBackups, string current = CurrentCode)
        {
            var settings = OpenSettings();
            settings.CurrentPassword = current;
            settings.NewPassword = NewCode;
            settings.ConfirmNewPassword = NewCode;
            settings.DeleteOldBackups = deletesOldBackups;

            await settings.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal(
                current == CurrentCode ? null : "VaultSettings_WrongCurrentPasswordMessage", settings.PasswordErrorMessage);
            Assert.Equal(current == CurrentCode, settings.ShowSaveAsNewFileOffer);
        }

        // A anotação de cada backup que abre com essa senha, da mais velha para a mais nova.
        private List<string> NotesThatOpenWith(string code)
        {
            var notes = new List<string>();
            foreach (var backup in _backups.List().OrderBy(b => b.CreatedAtUtc))
            {
                try
                {
                    notes.Add(_files.Open(backup.Id, code).Profile.Boxes[0].Obs);
                }
                catch (InvalidPasswordOrCorruptFileException)
                {
                    // De outro cofre.
                }
            }

            return notes;
        }

        [Fact]
        public async Task ChangingThePasswordOfTheOnlyVaultDeletesEveryBackupAsAsked()
        {
            LiveInThePublishedVersion("bia", CurrentCode, 3);

            await ChangeThePasswordAsync(deletesOldBackups: true);

            Assert.Equal("bia 3", _files.Open(_vaultPath, NewCode).Profile.Boxes[0].Obs);
            Assert.Empty(_backups.List());
            Assert.Empty(_alerts.Calls);
        }

        // Também com a mesma senha nos dois cofres, que é comum.
        [Theory]
        [InlineData(1, LostCode, "VaultSettings_SomeBackupsKeptOne")]
        [InlineData(2, LostCode, "VaultSettings_SomeBackupsKeptMany")]
        [InlineData(2, CurrentCode, "VaultSettings_SomeBackupsKeptMany")]
        public async Task TheBackupsOfAnotherVaultStayOpenWithItsPasswordAndThePersonIsTold(
            int lost, string lostCode, string message)
        {
            LiveInThePublishedVersion("ana", lostCode, lost);
            LiveInThePublishedVersion("bia", CurrentCode, 3);

            await ChangeThePasswordAsync(deletesOldBackups: true);

            Assert.Equal(lost, _backups.List().Count);
            Assert.Equal(Enumerable.Range(0, lost).Select(i => $"ana {i}"), NotesThatOpenWith(lostCode));
            Assert.Equal(message, Assert.Single(_alerts.Calls).Message);
        }

        [Fact]
        public async Task WithoutAskingToDeleteThemTheBackupsStayAndNothingIsSaid()
        {
            LiveInThePublishedVersion("ana", LostCode, 2);
            LiveInThePublishedVersion("bia", CurrentCode, 0);

            await ChangeThePasswordAsync(deletesOldBackups: false);

            Assert.Equal(["ana 0", "ana 1"], NotesThatOpenWith(LostCode));
            Assert.Equal(["bia 0"], NotesThatOpenWith(CurrentCode));
            Assert.Empty(_alerts.Calls);
        }

        // Um engano na senha atual não pode marcar os backups deste cofre como de outro.
        [Fact]
        public async Task AMistypedPasswordDoesNotSpoilTheNextAttempt()
        {
            LiveInThePublishedVersion("bia", CurrentCode, 2);

            await ChangeThePasswordAsync(deletesOldBackups: true, current: LostCode);
            Assert.Equal(["bia 0", "bia 1"], NotesThatOpenWith(CurrentCode));

            await ChangeThePasswordAsync(deletesOldBackups: true);
            Assert.Empty(_backups.List());
        }

        // A lista não sabe que os da ana são de outro cofre: a tela trata a restauração como sobre o próprio.
        [Theory]
        [InlineData(LostCode)]
        [InlineData(CurrentCode)]
        public async Task RestoringTheLostVaultOverTheOneThatTookItsPlaceDeletesNothing(string lostCode)
        {
            LiveInThePublishedVersion("ana", lostCode, 2);
            LiveInThePublishedVersion("bia", CurrentCode, 2);
            var before = _backups.List().Select(_backups.Read).Append(File.ReadAllBytes(_vaultPath)).ToList();
            var recovery = new BackupRecoveryViewModel(
                new VaultAccess(_files, _session, new IncomingVaultFileService(), _tracker),
                _backups,
                _picker,
                _navigation,
                TestServices.IdleLock(_session),
                new FakeTimeProvider(),
                _localization);
            recovery.Initialize();
            var newestOfTheLost = recovery.Backups.OrderBy(b => b.Info.CreatedAtUtc).ElementAt(1);
            Assert.False(newestOfTheLost.Info.IsForeign);
            recovery.BeginRestoreCommand.Execute(newestOfTheLost);
            recovery.RestorePassword = lostCode;
            _picker.PickSaveLocationResult = _vaultPath;

            await recovery.ConfirmRestoreCommand.ExecuteAsync(null);

            Assert.Null(recovery.RestoreErrorMessage);
            Assert.Equal("ana 1", _files.Open(_vaultPath, lostCode).Profile.Boxes[0].Obs);
            var now = _backups.List().Select(_backups.Read).ToList();
            Assert.All(before, content => Assert.Contains(now, kept => kept.SequenceEqual(content)));
        }

        // A 1.1.0 não registrava o que gravava: a versão dela só existe no arquivo e na memória.
        [Fact]
        public async Task TheVersionThePublishedAppSavedGoesToTheBackupsWhenTheCloudBringsBackAnOlderOne()
        {
            LiveInThePublishedVersion("bia", CurrentCode, 2);
            var settings = OpenSettings();
            var toasts = new List<string>();
            settings.ToastRequested += (_, message) => toasts.Add(message);
            File.WriteAllBytes(_vaultPath, Encrypted(VaultOf("bia", 1), CurrentCode));

            await settings.CheckOutsideChangeAsync();

            Assert.Equal("Conflict_ReloadedKeptToast", Assert.Single(toasts));
            Assert.Equal(["bia 0", "bia 1", "bia 2"], NotesThatOpenWith(CurrentCode));
            Assert.Single(_backups.List(), b => b.IsReplaced);
        }

        private sealed class NoLegacyFiles : IFileDecryptionService
        {
            public string StringDecrypt(string content, string key) => throw new NotSupportedException();

            public Profile GetProfileDecrypted(string encryptedProfile, string key) => throw new NotSupportedException();
        }
    }
}
