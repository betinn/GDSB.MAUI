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
    // Cofre, configurações e cópia externa com arquivo, criptografia e backups de verdade, em pasta
    // temporária.
    public sealed class ExternalCopyEndToEndTests : IDisposable
    {
        private const string FirstCode = "t7#Kq9-vRm2xWp4eLz";
        private const string SecondCode = "Zr8!mQ2-wLp6sDk9tH";
        private const string WrongCode = "senha-errada-123";

        private readonly string _folder = Directory.CreateTempSubdirectory("gdsb-copy-").FullName;
        private readonly TroubledDisk _disk = new();
        private readonly FileSystemVaultBackupStore _backups;
        private readonly ProfileFileService _files;
        private readonly FakeNavigationService _navigation = new();
        private readonly FakeFilePickerService _picker = new();
        private readonly FakePreferencesService _preferences = new();
        private readonly FakeLocalizationService _localization = new();
        private readonly FakeCopyDestinationDescriber _describer = new();
        private readonly FakeTimeProvider _time = new();
        private readonly ExternalCopyTracker _tracker;
        private readonly string _vaultPath;
        private readonly VaultViewModel _vault;

        public ExternalCopyEndToEndTests()
        {
            _backups = new FileSystemVaultBackupStore(Path.Combine(_folder, "backups"));
            _files = new ProfileFileService(new NoLegacyFiles(), new AesGcmFileCryptoService(), _disk, _backups);
            _tracker = new ExternalCopyTracker(_preferences);
            _vaultPath = PathOf("cofre.GDSBX");

            var profile = new Profile { Nome = "Cofre da Maria" };
            profile.Boxes.Add(new SecretBox { BoxName = "Banco", User = "maria", Pass = "um" });
            profile.Boxes.Add(new SecretBox { BoxName = "Email", User = "maria", Pass = "dois" });
            _files.Save(_vaultPath, profile, FirstCode, SaveOptions.NewFile);

            var generator = new PasswordGeneratorViewModel(_preferences, _localization);
            var access = TestServices.Access(_files, _tracker);
            _vault = new VaultViewModel(
                new VaultInteractions(new FakeClipboardService(), new FakeAlertService(), new FakeAppLauncherService(), new FakeUiDispatcher()),
                access,
                _navigation,
                TestServices.Lifecycle(new FakeVaultSessionService()),
                _localization,
                new ItemEditorViewModel(generator, _localization),
                TestServices.Conflict(access, _localization));
            var opened = _files.Open(_vaultPath, FirstCode);
            _vault.ApplyQueryAttributes(new Dictionary<string, object>
            {
                ["Profile"] = opened.Profile,
                ["Signature"] = opened.Signature,
                ["Location"] = _vaultPath,
                ["Password"] = FirstCode,
            });
        }

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        private string PathOf(string name) => Path.Combine(_folder, name);

        private async Task<VaultSettingsViewModel> OpenSettingsAsync()
        {
            await _vault.OpenVaultSettingsCommand.ExecuteAsync(null);
            return NewSettings(_navigation.NavigateToCalls[^1].Parameters!);
        }

        // Outro cofre do mesmo aparelho, já com um arquivo próprio.
        private VaultSettingsViewModel OpenSettingsOfAnotherVault()
        {
            var otherPath = PathOf("trabalho.GDSBX");
            _files.Save(otherPath, new Profile { Nome = "Trabalho" }, SecondCode, SaveOptions.NewFile);
            return NewSettings(new Dictionary<string, object>
            {
                ["Profile"] = _files.Open(otherPath, SecondCode).Profile,
                ["Location"] = otherPath,
                ["Password"] = SecondCode,
            });
        }

        private VaultSettingsViewModel NewSettings(IDictionary<string, object> parameters)
        {
            var biometric = new FakeBiometricUnlockService();
            var alerts = new FakeAlertService();
            var idleLock = TestServices.IdleLock(new FakeVaultSessionService());
            var copy = new VaultCopyViewModel(
                new VaultCopyService(new NoLegacyFiles(), new AesGcmFileCryptoService(), _disk, _backups),
                _describer,
                _tracker,
                _picker,
                idleLock,
                _time,
                _localization);
            var settings = new VaultSettingsViewModel(
                new VaultAccess(_files, new FakeVaultSessionService(), new IncomingVaultFileService(), _tracker),
                _picker,
                _navigation,
                new VaultProtectionServices(
                    biometric,
                    TestServices.OptIn(biometric, alerts, _preferences, _localization),
                    new ScreenProtectionService(_preferences, new FakeScreenCaptureBlocker()),
                    new MasterPromptSchedule(_preferences),
                    idleLock,
                    _time),
                new VaultBackups(_backups, copy),
                alerts,
                _localization);
            settings.ApplyQueryAttributes(parameters);
            return settings;
        }

        private async Task SaveCopyToAsync(VaultSettingsViewModel settings, string path)
        {
            _picker.PickSaveLocationResult = path;
            await settings.Copy.SaveCopyCommand.ExecuteAsync(null);
        }

        private async Task TestCopyAsync(VaultSettingsViewModel settings, string path, string code)
        {
            _picker.PickFileNameResult = new PickedFile(path, Path.GetFileName(path));
            await settings.Copy.PickCopyToTestCommand.ExecuteAsync(null);
            settings.Copy.TestPassword = code;
            await settings.Copy.RunTestCommand.ExecuteAsync(null);
        }

        private async Task EditBankAsync(string user)
        {
            _vault.EditItemCommand.Execute(_vault.Items.Single(i => i.BoxName == "Banco"));
            _vault.Editor.User = user;
            await _vault.SaveItemCommand.ExecuteAsync(null);
        }

        private static Task ChangeMasterPasswordAsync(VaultSettingsViewModel settings)
        {
            settings.CurrentPassword = FirstCode;
            settings.NewPassword = SecondCode;
            settings.ConfirmNewPassword = SecondCode;
            return settings.ChangePasswordCommand.ExecuteAsync(null);
        }

        // Null quando o backup não abre com essa senha.
        private string? BankUserIn(VaultBackupInfo backup, string code)
        {
            try
            {
                return _files.Open(backup.Id, code).Profile.Boxes.Single(b => b.BoxName == "Banco").User;
            }
            catch (InvalidPasswordOrCorruptFileException)
            {
                return null;
            }
        }

        private int Changes => _tracker.Get(_vaultPath).ChangesSinceCopy;

        [Fact]
        public async Task ThePersonCopiesChangesSeesTheCountAndCopiesAgain()
        {
            var copyPath = PathOf("copia.GDSBX");
            var settings = await OpenSettingsAsync();
            Assert.False(settings.Copy.HasCopy);
            Assert.False(settings.Copy.HasPendingChanges);
            Assert.Equal("Copy_None", settings.Copy.NoCopyText);

            await SaveCopyToAsync(settings, copyPath);

            Assert.True(settings.Copy.IsSaveSuccess);
            Assert.Equal("Copy_DoneTitle", settings.Copy.SaveResultTitle);
            Assert.Equal("Copy_CloudNote", settings.Copy.SaveResultText);
            Assert.True(settings.Copy.HasCopy);
            Assert.Equal("Copy_Checked", settings.Copy.CopyCheckedText);
            Assert.Equal("Copy_WhereFormat", settings.Copy.CopyWhereText);
            Assert.Contains(_localization.FormatCalls, c => c.Key == "Copy_WhereFormat"
                && c.Args.SequenceEqual(new object[] { "Google Drive", "copia.GDSBX" }));
            Assert.Equal(File.ReadAllBytes(_vaultPath), File.ReadAllBytes(copyPath));
            Assert.Equal("Cofre da Maria 2030-01-15.GDSBX", _picker.SuggestedNames[^1]);

            await EditBankAsync("joana");
            _vault.AddNewItemCommand.Execute(null);
            _vault.Editor.Name = "Loja";
            _vault.Editor.Password = "tres";
            await _vault.SaveItemCommand.ExecuteAsync(null);
            await _vault.DeleteItemCommand.ExecuteAsync(_vault.Items.Single(i => i.BoxName == "Email"));

            settings = await OpenSettingsAsync();
            Assert.Equal(3, Changes);
            Assert.True(settings.Copy.HasPendingChanges);
            Assert.Equal("Copy_PendingFormat", settings.Copy.PendingChangesText);
            Assert.True(settings.Copy.IsCopyOutdated);

            await SaveCopyToAsync(settings, copyPath);

            Assert.Equal(0, Changes);
            Assert.False(settings.Copy.HasPendingChanges);
            Assert.Equal(File.ReadAllBytes(_vaultPath), File.ReadAllBytes(copyPath));
        }

        [Fact]
        public async Task OneChangeHasItsOwnSentence()
        {
            await EditBankAsync("joana");

            var settings = await OpenSettingsAsync();

            Assert.Equal("Copy_PendingOne", settings.Copy.PendingChangesText);
        }

        [Fact]
        public async Task StarringNeitherCountsNorLeavesABackup()
        {
            var bank = _vault.Items.Single(i => i.BoxName == "Banco");

            await _vault.ToggleFavoriteCommand.ExecuteAsync(bank);

            Assert.True(_files.Open(_vaultPath, FirstCode).Profile.Boxes.Single(b => b.BoxName == "Banco").Favorito);
            Assert.Equal(0, Changes);
            Assert.Empty(_backups.List());
        }

        [Fact]
        public async Task ChangingOnlyTheStarInTheEditorIsStarringToo()
        {
            _vault.EditItemCommand.Execute(_vault.Items.Single(i => i.BoxName == "Banco"));
            _vault.Editor.Favorito = true;

            await _vault.SaveItemCommand.ExecuteAsync(null);

            Assert.Equal(0, Changes);
            Assert.Empty(_backups.List());
        }

        [Fact]
        public async Task SavingAnItemWithoutChangingAnythingDoesNotCount()
        {
            _vault.EditItemCommand.Execute(_vault.Items.Single(i => i.BoxName == "Banco"));

            await _vault.SaveItemCommand.ExecuteAsync(null);

            Assert.Equal(0, Changes);
        }

        [Fact]
        public async Task ASaveThatFailsDoesNotCount()
        {
            File.SetAttributes(_vaultPath, FileAttributes.ReadOnly);
            try
            {
                await EditBankAsync("joana");
            }
            finally
            {
                File.SetAttributes(_vaultPath, FileAttributes.Normal);
            }

            Assert.Equal(0, Changes);
        }

        [Fact]
        public async Task RenamingCountsAndProtectionsDoNot()
        {
            var settings = await OpenSettingsAsync();

            settings.ClipboardClearEnabled = false;
            await settings.SaveProtectionsCommand.ExecuteAsync(null);
            await settings.SaveNameCommand.ExecuteAsync(null);
            Assert.Equal(0, Changes);

            settings.VaultName = "Cofre novo";
            await settings.SaveNameCommand.ExecuteAsync(null);

            Assert.Equal(1, Changes);
            Assert.Equal("Copy_PendingOne", settings.Copy.PendingChangesText);
        }

        [Fact]
        public async Task ACopyKeptOnThisDeviceSaysSoAndKeepsTheCount()
        {
            _describer.IsOffDevice = false;
            await EditBankAsync("joana");
            var settings = await OpenSettingsAsync();

            await SaveCopyToAsync(settings, PathOf("copia.GDSBX"));

            Assert.True(settings.Copy.HasCopy);
            Assert.True(settings.Copy.IsCopyOnThisDevice);
            Assert.False(settings.Copy.IsCopyOutdated);
            Assert.Equal(1, Changes);
        }

        [Fact]
        public async Task WhenThePlatformDoesNotKnowTheDestinationTheCopyStillCounts()
        {
            _describer.IsOffDevice = null;
            _describer.Label = string.Empty;
            await EditBankAsync("joana");
            var settings = await OpenSettingsAsync();

            await SaveCopyToAsync(settings, PathOf("copia.GDSBX"));

            Assert.Equal(0, Changes);
            Assert.False(settings.Copy.IsCopyOnThisDevice);
            Assert.Equal("copia.GDSBX", settings.Copy.CopyWhereText);
        }

        [Fact]
        public async Task CancellingThePickerChangesNothing()
        {
            await EditBankAsync("joana");
            var settings = await OpenSettingsAsync();

            await SaveCopyToAsync(settings, string.Empty);

            Assert.False(settings.Copy.HasCopy);
            Assert.False(settings.Copy.HasSaveResult);
            Assert.Equal(1, Changes);
        }

        private static void AssertSaysTheCopyIsLost(VaultCopyViewModel copy)
        {
            Assert.True(copy.HasPendingChanges);
            Assert.Equal("Copy_LostTitle", copy.PendingChangesText);
            Assert.Equal("Copy_LostHint", copy.PendingChangesHint);
            Assert.False(copy.HasCopy);
            Assert.False(copy.IsNeverCopied);
            Assert.Empty(copy.CopyWhenText);
            Assert.Empty(copy.CopyWhereText);
            Assert.Empty(copy.CopyCheckedText);
            Assert.False(copy.IsCopyOutdated);
        }

        [Fact]
        public async Task ACopyThatRuinsTheLastOneIsNoLongerShownAsGoodUntilAnotherIsMade()
        {
            var copyPath = PathOf("copia.GDSBX");
            var settings = await OpenSettingsAsync();
            await SaveCopyToAsync(settings, copyPath);
            await EditBankAsync("joana");
            _disk.CutsWritesTo = copyPath;

            await SaveCopyToAsync(settings, copyPath);

            Assert.Equal("Copy_WriteFailed Copy_DestinationIncomplete", settings.Copy.SaveResultText);
            Assert.ThrowsAny<Exception>(() => _files.Open(copyPath, FirstCode));
            AssertSaysTheCopyIsLost(settings.Copy);
            Assert.Equal(1, Changes);

            _disk.CutsWritesTo = null;
            await SaveCopyToAsync(settings, copyPath);

            Assert.True(settings.Copy.HasCopy);
            Assert.False(settings.Copy.HasPendingChanges);
        }

        [Fact]
        public async Task CopyingAnotherVaultOverTheCopyOfThisOneWarnsHereEvenWithoutChanges()
        {
            var copyPath = PathOf("copia.GDSBX");
            await SaveCopyToAsync(await OpenSettingsAsync(), copyPath);
            var other = OpenSettingsOfAnotherVault();

            await SaveCopyToAsync(other, copyPath);

            Assert.True(other.Copy.HasCopy);
            Assert.False(other.Copy.HasPendingChanges);
            Assert.Equal(0, Changes);
            AssertSaysTheCopyIsLost((await OpenSettingsAsync()).Copy);
        }

        [Fact]
        public async Task SavingAnotherVaultAsANewFileOverTheCopyOfThisOneWarnsHere()
        {
            var copyPath = PathOf("copia.GDSBX");
            await SaveCopyToAsync(await OpenSettingsAsync(), copyPath);
            var other = OpenSettingsOfAnotherVault();
            _picker.PickSaveLocationResult = copyPath;

            await other.AcceptSaveAsNewFileCommand.ExecuteAsync(null);

            Assert.Equal("Trabalho", _files.Open(copyPath, SecondCode).Profile.Nome);
            AssertSaysTheCopyIsLost((await OpenSettingsAsync()).Copy);
        }

        [Fact]
        public async Task AFileIdenticalToTheVaultThatTheAppDidNotWriteIsNotCountedAsACopy()
        {
            var twinPath = PathOf("igual.GDSBX");
            await EditBankAsync("joana");
            File.Copy(_vaultPath, twinPath);
            var settings = await OpenSettingsAsync();

            await SaveCopyToAsync(settings, twinPath);

            Assert.Equal("Copy_MayBeTheVaultItself", settings.Copy.SaveResultText);
            Assert.False(settings.Copy.HasSaveResultTitle);
            Assert.False(settings.Copy.IsSaveSuccess);
            Assert.False(settings.Copy.HasCopy);
            Assert.Equal(1, Changes);
        }

        [Fact]
        public async Task WhenTheNewPasswordDoesNotOpenTheVaultTheOldBackupsAreNotDeleted()
        {
            var settings = await OpenSettingsAsync();
            settings.DeleteOldBackups = true;
            _disk.GarblesWritesTo = _vaultPath;

            await ChangeMasterPasswordAsync(settings);

            Assert.ThrowsAny<Exception>(() => _files.Open(_vaultPath, SecondCode));
            Assert.Contains(_backups.List(), b => BankUserIn(b, FirstCode) == "maria");
            Assert.Equal("VaultSettings_OldBackupsKeptMessage", settings.PasswordErrorMessage);
        }

        [Fact]
        public async Task WhenTheNewPasswordOpensTheVaultTheOldBackupsAreDeletedAsAsked()
        {
            var settings = await OpenSettingsAsync();
            settings.DeleteOldBackups = true;

            await ChangeMasterPasswordAsync(settings);

            Assert.Null(settings.PasswordErrorMessage);
            Assert.Empty(_backups.List());
        }

        // Como a sincronização faz: grava no mesmo endereço sem passar por esta execução do app.
        private void ReplaceTheVaultFromAnotherDevice(Profile profile, string code = FirstCode, string? path = null)
        {
            var elsewhere = new ProfileFileService(
                new NoLegacyFiles(),
                new AesGcmFileCryptoService(),
                new LocalFileSystem(),
                new FileSystemVaultBackupStore(PathOf("backups-do-outro-aparelho")));
            elsewhere.Save(path ?? _vaultPath, profile, code, SaveOptions.NewFile);
        }

        private static Profile VaultOfAnotherPerson()
        {
            var profile = new Profile { Nome = "Cofre do João" };
            profile.Boxes.Add(new SecretBox { BoxName = "Banco", User = "joao", Pass = "seis" });
            return profile;
        }

        [Fact]
        public async Task AVaultReplacedByAnotherDeviceIsNotCopiedInPlaceOfTheOneOnTheScreen()
        {
            var copyPath = PathOf("copia.GDSBX");
            var settings = await OpenSettingsAsync();
            await SaveCopyToAsync(settings, copyPath);
            await EditBankAsync("joana");
            settings = await OpenSettingsAsync();
            var copied = File.ReadAllBytes(copyPath);
            var state = _tracker.Get(_vaultPath);
            ReplaceTheVaultFromAnotherDevice(VaultOfAnotherPerson());

            await SaveCopyToAsync(settings, copyPath);

            Assert.Equal("Copy_SourceChanged", settings.Copy.SaveResultText);
            Assert.False(settings.Copy.IsSaveSuccess);
            Assert.Equal(copied, File.ReadAllBytes(copyPath));
            Assert.Equal(state, _tracker.Get(_vaultPath));
            Assert.Equal(1, Changes);
        }

        [Fact]
        public async Task TestingTheOpenVaultAsIfItWereTheCopyIsRefused()
        {
            var settings = await OpenSettingsAsync();

            await TestCopyAsync(settings, _vaultPath.ToUpperInvariant(), FirstCode);

            Assert.Equal("Copy_TestIsTheVault", settings.Copy.TestResultText);
            Assert.False(settings.Copy.IsTestSuccess);
            Assert.False(settings.Copy.IsTestingCopy);
        }

        [Fact]
        public async Task ChoosingTheOpenVaultItselfIsExplainedAndItStaysAsItWas()
        {
            var before = File.ReadAllBytes(_vaultPath);
            var settings = await OpenSettingsAsync();

            await SaveCopyToAsync(settings, _vaultPath);

            Assert.Equal("Copy_SameAsSource", settings.Copy.SaveResultText);
            Assert.False(settings.Copy.IsSaveSuccess);
            Assert.False(settings.Copy.HasCopy);
            Assert.Equal(before, File.ReadAllBytes(_vaultPath));
        }

        [Fact]
        public async Task CopyingOverAnotherVaultKeepsThatOneInTheBackups()
        {
            var otherPath = PathOf("outro.GDSBX");
            _files.Save(otherPath, new Profile { Nome = "Trabalho" }, SecondCode, SaveOptions.NewFile);
            var other = File.ReadAllBytes(otherPath);
            var before = File.ReadAllBytes(_vaultPath);
            var settings = await OpenSettingsAsync();

            await SaveCopyToAsync(settings, otherPath);

            Assert.True(settings.Copy.IsSaveSuccess);
            Assert.Equal(before, File.ReadAllBytes(_vaultPath));
            var backup = Assert.Single(_backups.List(), b => b.OriginLocation == otherPath);
            Assert.Equal(other, _backups.Read(backup));
        }

        // O seletor do sistema pode dar outro endereço para o mesmo arquivo.
        [Fact]
        public async Task TestingTheOpenVaultReachedByAnotherPathDoesNotSayThereIsAGoodCopy()
        {
            var settings = await OpenSettingsAsync();
            var samePlace = Path.Combine(Path.GetDirectoryName(_vaultPath)!, ".", Path.GetFileName(_vaultPath));

            await TestCopyAsync(settings, samePlace, FirstCode);

            Assert.Equal("Copy_TestMayBeTheVault", settings.Copy.TestResultText);
            Assert.False(settings.Copy.IsTestSuccess);
            Assert.False(settings.Copy.IsTestingCopy);
        }

        [Fact]
        public async Task TestingTheCopyWithTheRightPasswordSaysItOpensAndChangesNothing()
        {
            var copyPath = PathOf("copia.GDSBX");
            var settings = await OpenSettingsAsync();
            await SaveCopyToAsync(settings, copyPath);
            var bytes = File.ReadAllBytes(copyPath);
            var state = _tracker.Get(_vaultPath);

            await TestCopyAsync(settings, copyPath, FirstCode);

            Assert.True(settings.Copy.IsTestSuccess);
            Assert.Equal("Copy_TestOpenedFormat", settings.Copy.TestResultText);
            Assert.Contains(_localization.FormatCalls, c => c.Key == "Copy_TestOpenedFormat"
                && c.Args.SequenceEqual(new object[] { "Cofre da Maria", 2 }));
            Assert.False(settings.Copy.IsTestingCopy);
            Assert.Empty(settings.Copy.TestPassword);
            Assert.Equal(bytes, File.ReadAllBytes(copyPath));
            Assert.Equal(state, _tracker.Get(_vaultPath));
        }

        [Fact]
        public async Task TestingTheCopyWithAWrongPasswordKeepsTheFieldOpenAndEmpty()
        {
            var copyPath = PathOf("copia.GDSBX");
            var settings = await OpenSettingsAsync();
            await SaveCopyToAsync(settings, copyPath);

            await TestCopyAsync(settings, copyPath, WrongCode);

            Assert.False(settings.Copy.IsTestSuccess);
            Assert.Equal("Copy_TestWrongPassword", settings.Copy.TestResultText);
            Assert.True(settings.Copy.IsTestingCopy);
            Assert.Empty(settings.Copy.TestPassword);
        }

        [Fact]
        public async Task AfterChangingTheMasterPasswordTheCopyOpensWithTheOldOneUntilTheNextCopy()
        {
            var copyPath = PathOf("copia.GDSBX");
            var settings = await OpenSettingsAsync();
            await SaveCopyToAsync(settings, copyPath);

            await ChangeMasterPasswordAsync(settings);

            Assert.True(settings.Copy.CopyUsesOldPassword);
            Assert.Equal("Copy_OldPasswordNote", settings.Copy.CopyOldPasswordText);
            Assert.Equal(1, Changes);
            Assert.NotEmpty(_backups.List());
            await TestCopyAsync(settings, copyPath, SecondCode);
            Assert.False(settings.Copy.IsTestSuccess);
            await TestCopyAsync(settings, copyPath, FirstCode);
            Assert.True(settings.Copy.IsTestSuccess);

            await SaveCopyToAsync(settings, copyPath);

            Assert.False(settings.Copy.CopyUsesOldPassword);
            Assert.Equal(0, Changes);
            await TestCopyAsync(settings, copyPath, SecondCode);
            Assert.True(settings.Copy.IsTestSuccess);
            Assert.DoesNotContain(_preferences.Values, v =>
                v.ToString()!.Contains(FirstCode) || v.ToString()!.Contains(SecondCode) || v.ToString()!.Contains("Banco"));
        }

        [Fact]
        public async Task TheLastEditBeforeAPasswordChangeStaysInABackupThatOpensWithTheOldPassword()
        {
            await EditBankAsync("joana");
            await ChangeMasterPasswordAsync(await OpenSettingsAsync());
            await EditBankAsync("clara");

            Assert.Equal("clara", _files.Open(_vaultPath, SecondCode).Profile.Boxes.Single(b => b.BoxName == "Banco").User);
            Assert.Contains(_backups.List(), b => BankUserIn(b, FirstCode) == "joana");
        }

        [Fact]
        public async Task AnOlderCopyWithFewerItemsIsPointedOut()
        {
            var copyPath = PathOf("copia.GDSBX");
            var settings = await OpenSettingsAsync();
            await SaveCopyToAsync(settings, copyPath);
            _vault.AddNewItemCommand.Execute(null);
            _vault.Editor.Name = "Loja";
            _vault.Editor.Password = "tres";
            await _vault.SaveItemCommand.ExecuteAsync(null);
            settings = await OpenSettingsAsync();

            await TestCopyAsync(settings, copyPath, FirstCode);

            Assert.True(settings.Copy.IsTestSuccess);
            Assert.Equal("Copy_TestOpenedFormat Copy_TestFewerItemsFormat", settings.Copy.TestResultText);
            Assert.Contains(_localization.FormatCalls, c => c.Key == "Copy_TestFewerItemsFormat"
                && c.Args.SequenceEqual(new object[] { 2, 3 }));
        }

        // Os dois lados contam só o que não está na Lixeira.
        [Fact]
        public async Task ACopyIsNotCalledSmallerBecauseOfWhatIsInTheTrash()
        {
            var copyPath = PathOf("copia.GDSBX");
            await _vault.DeleteItemCommand.ExecuteAsync(_vault.Items.Single(i => i.BoxName == "Email"));
            var settings = await OpenSettingsAsync();
            await SaveCopyToAsync(settings, copyPath);

            await TestCopyAsync(settings, copyPath, FirstCode);

            Assert.Equal("Copy_TestOpenedOneFormat", settings.Copy.TestResultText);
        }

        [Fact]
        public async Task TestingAFileThatIsNotAVaultSaysWhatItIs()
        {
            var path = PathOf("vazio.GDSBX");
            File.WriteAllBytes(path, []);
            var settings = await OpenSettingsAsync();

            await TestCopyAsync(settings, path, FirstCode);

            Assert.Equal("Unlock_FileEmptyMessage", settings.Copy.TestResultText);
        }

        [Fact]
        public async Task TestingAFileThatCannotBeReadSaysSo()
        {
            var settings = await OpenSettingsAsync();

            await TestCopyAsync(settings, PathOf("sumiu.GDSBX"), FirstCode);

            Assert.Equal("Copy_TestUnreadable", settings.Copy.TestResultText);
        }

        [Fact]
        public async Task SavingAsANewFileStartsThatFileWithoutAnyCopy()
        {
            var newPath = PathOf("novo.GDSBX");
            _tracker.RecordCopy(newPath, PathOf("antigo.GDSBX"), new CopyDestination("Drive", true, "antigo.GDSBX"), _time.GetUtcNow());
            var settings = await OpenSettingsAsync();
            _picker.PickSaveLocationResult = newPath;

            await settings.AcceptSaveAsNewFileCommand.ExecuteAsync(null);

            Assert.True(File.Exists(newPath));
            Assert.Null(_tracker.Get(newPath).CopiedAtUtc);
        }

        [Fact]
        public async Task TheChangesWithoutACopyFollowTheVaultToTheNewFile()
        {
            var newPath = PathOf("novo.GDSBX");
            await SaveCopyToAsync(await OpenSettingsAsync(), PathOf("copia.GDSBX"));
            await EditBankAsync("joana");
            await EditBankAsync("clara");
            var settings = await OpenSettingsAsync();
            _picker.PickSaveLocationResult = newPath;

            await settings.AcceptSaveAsNewFileCommand.ExecuteAsync(null);

            var opened = NewSettings(new Dictionary<string, object>
            {
                ["Profile"] = _files.Open(newPath, FirstCode).Profile,
                ["Location"] = newPath,
                ["Password"] = FirstCode,
            });
            Assert.Equal(ExternalCopyState.Empty with { ChangesSinceCopy = 2 }, _tracker.Get(newPath));
            Assert.True(opened.Copy.IsNeverCopied);
            Assert.True(opened.Copy.HasPendingChanges);
            Assert.Equal("Copy_PendingFormat", opened.Copy.PendingChangesText);
            Assert.False(opened.Copy.IsCopyOutdated);
            Assert.Equal(2, Changes);
            Assert.NotNull(_tracker.Get(_vaultPath).CopiedAtUtc);
        }

        [Fact]
        public async Task SavingAsANewFileWorksOverTheEmptyFileThePickerCreated()
        {
            var newPath = PathOf("novo.GDSBX");
            File.WriteAllBytes(newPath, []);
            var settings = await OpenSettingsAsync();
            _picker.PickSaveLocationResult = newPath;

            await settings.AcceptSaveAsNewFileCommand.ExecuteAsync(null);

            Assert.Null(settings.ErrorMessage);
            Assert.Equal(2, _files.Open(newPath, FirstCode).Profile.Boxes.Count);
        }

        [Fact]
        public async Task RestoringABackupWorksOverTheEmptyFileThePickerCreated()
        {
            await EditBankAsync("joana");
            var restoredPath = PathOf("restaurado.GDSBX");
            File.WriteAllBytes(restoredPath, []);

            await RestoreTheOnlyBackupToAsync(restoredPath);

            Assert.Equal("maria", _files.Open(restoredPath, FirstCode).Profile.Boxes.Single(b => b.BoxName == "Banco").User);
        }

        [Fact]
        public async Task RestoringOverTheVaultItselfKeepsTheReplacedVersionAmongItsOwnBackups()
        {
            await EditBankAsync("joana");

            await RestoreTheOnlyBackupToAsync(_vaultPath);

            Assert.Equal("maria", _files.Open(_vaultPath, FirstCode).Profile.Boxes.Single(b => b.BoxName == "Banco").User);
            var replaced = Assert.Single(_backups.List(), b => BankUserIn(b, FirstCode) == "joana");
            Assert.False(replaced.IsForeign);
        }

        [Fact]
        public async Task RestoringWhereAnotherVaultNowLivesKeepsThatOneAndEveryBackup()
        {
            await EditBankAsync("joana");
            var before = _backups.List().Select(_backups.Read).ToList();
            ReplaceTheVaultFromAnotherDevice(VaultOfAnotherPerson());
            var replaced = File.ReadAllBytes(_vaultPath);

            await RestoreTheOnlyBackupToAsync(_vaultPath);

            Assert.Equal("maria", _files.Open(_vaultPath, FirstCode).Profile.Boxes.Single(b => b.BoxName == "Banco").User);
            var now = _backups.List();
            Assert.All(before, content => Assert.Contains(now, b => _backups.Read(b).SequenceEqual(content)));
            var other = Assert.Single(now, b => _backups.Read(b).SequenceEqual(replaced));
            Assert.True(other.IsForeign);
            Assert.Equal("joao", BankUserIn(other, FirstCode));

            // Olhar o que estava no lugar não pode mudar o dono dos backups que já eram deste cofre.
            Assert.All(now.Where(b => BankUserIn(b, FirstCode) == "maria"), b => Assert.False(b.IsForeign));
        }

        // O cofre tem uma cópia no Drive e um backup, e o arquivo dele ainda vai mudar.
        private async Task HaveACopyAndABackupAsync()
        {
            await SaveCopyToAsync(await OpenSettingsAsync(), PathOf("copia.GDSBX"));
            await EditBankAsync("joana");
        }

        private void AssertTheCopyIsStillOnRecordWithOneMoreChange(string path, int before)
        {
            var state = _tracker.Get(path);
            Assert.Equal("copia.GDSBX", state.FileName);
            Assert.NotNull(state.CopiedAtUtc);
            Assert.False(state.IsLost);
            Assert.Equal(before + 1, state.ChangesSinceCopy);
        }

        [Fact]
        public async Task RestoringOverAnotherVersionOfTheVaultKeepsItsCopyOnRecord()
        {
            await HaveACopyAndABackupAsync();

            await RestoreTheOnlyBackupToAsync(_vaultPath);

            AssertTheCopyIsStillOnRecordWithOneMoreChange(_vaultPath, before: 1);
        }

        [Theory]
        [InlineData("ausente")]
        [InlineData("vazio")]
        [InlineData("cortado no cabeçalho")]
        [InlineData("não é um cofre")]
        public async Task RestoringADamagedVaultKeepsItsCopyOnRecord(string damage)
        {
            await HaveACopyAndABackupAsync();
            var content = File.ReadAllBytes(_vaultPath);
            File.Delete(_vaultPath);
            if (damage != "ausente")
            {
                File.WriteAllBytes(_vaultPath, damage switch
                {
                    "vazio" => [],
                    "cortado no cabeçalho" => content[..20],
                    _ => "<html>entre na sua conta</html>"u8.ToArray(),
                });
            }

            await RestoreTheOnlyBackupToAsync(_vaultPath);

            AssertTheCopyIsStillOnRecordWithOneMoreChange(_vaultPath, before: 1);
        }

        // O item tem o mesmo nome nos dois cofres: só o nome não basta.
        [Theory]
        [InlineData(FirstCode)]
        [InlineData(SecondCode)]
        public async Task RestoringWhereAnotherVaultLivesDoesNotShowItsCopyAsOfThisOne(string otherCode)
        {
            await HaveACopyAndABackupAsync();
            ReplaceTheVaultFromAnotherDevice(VaultOfAnotherPerson(), otherCode);

            await RestoreTheOnlyBackupToAsync(_vaultPath);

            Assert.Equal(ExternalCopyState.Empty, _tracker.Get(_vaultPath));
        }

        // Com o cabeçalho inteiro, um corte e uma senha errada são a mesma coisa para o app.
        [Fact]
        public async Task RestoringOverAVaultCutAfterTheHeaderForgetsTheCopy()
        {
            await HaveACopyAndABackupAsync();
            File.WriteAllBytes(_vaultPath, File.ReadAllBytes(_vaultPath)[..^10]);

            await RestoreTheOnlyBackupToAsync(_vaultPath);

            Assert.Equal(ExternalCopyState.Empty, _tracker.Get(_vaultPath));
        }

        [Fact]
        public async Task RestoringWhenTheFileThereCannotBeReadForgetsTheCopy()
        {
            await HaveACopyAndABackupAsync();
            _disk.FailsNextInspectionOf = _vaultPath;

            await RestoreTheOnlyBackupToAsync(_vaultPath);

            Assert.Null(_disk.FailsNextInspectionOf);
            Assert.Equal(ExternalCopyState.Empty, _tracker.Get(_vaultPath));
        }

        [Theory]
        [InlineData("Viagem", true)]
        [InlineData("Trabalho", false)]
        public async Task BetweenVaultsWithoutItemsOnlyTheNameTellsWhetherTheCopyIsOfThisOne(string nameThere, bool isKept)
        {
            var path = PathOf("sem-itens.GDSBX");
            _files.Save(path, new Profile { Nome = "Viagem" }, FirstCode, SaveOptions.NewFile);
            _files.Save(path, new Profile { Nome = "Viagem" }, FirstCode, SaveOptions.Keep);
            _tracker.RecordCopy(
                path, PathOf("copia.GDSBX"), new CopyDestination("Google Drive", true, "copia.GDSBX"), _time.GetUtcNow());
            ReplaceTheVaultFromAnotherDevice(new Profile { Nome = nameThere }, path: path);

            await RestoreTheOnlyBackupToAsync(path);

            if (isKept)
                AssertTheCopyIsStillOnRecordWithOneMoreChange(path, before: 0);
            else
                Assert.Equal(ExternalCopyState.Empty, _tracker.Get(path));
        }

        private async Task RestoreTheOnlyBackupToAsync(string path)
        {
            _picker.PickSaveLocationResult = path;
            var session = new FakeVaultSessionService();
            var recovery = new BackupRecoveryViewModel(
                new VaultAccess(_files, session, new IncomingVaultFileService(), _tracker),
                _backups,
                _picker,
                _navigation,
                TestServices.IdleLock(session),
                _time,
                _localization);
            recovery.Initialize();
            recovery.BeginRestoreCommand.Execute(Assert.Single(recovery.Backups));
            recovery.RestorePassword = FirstCode;

            await recovery.ConfirmRestoreCommand.ExecuteAsync(null);

            Assert.Null(recovery.RestoreErrorMessage);
        }

        // Disco de verdade com as falhas que ele não produz a pedido.
        private sealed class TroubledDisk : IVaultFileSystem
        {
            private readonly LocalFileSystem _real = new();

            /// <summary>Para neste arquivo no meio da gravação e acusa o erro.</summary>
            public string? CutsWritesTo { get; set; }

            /// <summary>Grava outra coisa neste arquivo, sem acusar erro.</summary>
            public string? GarblesWritesTo { get; set; }

            public bool Exists(string location) => _real.Exists(location);

            public long? ReportedSize(string location) => _real.ReportedSize(location);

            public DateTime? GetLastModifiedUtc(string location) => _real.GetLastModifiedUtc(location);

            public byte[] ReadAllBytes(string location) => _real.ReadAllBytes(location);

            /// <summary>Falha uma vez ao olhar este arquivo; as leituras seguintes dão certo.</summary>
            public string? FailsNextInspectionOf { get; set; }

            public byte[] ReadPrefix(string location, int maxBytes)
            {
                if (location != FailsNextInspectionOf)
                    return _real.ReadPrefix(location, maxBytes);

                FailsNextInspectionOf = null;
                throw new IOException("rede fora");
            }

            public void WriteAllBytes(string location, byte[] data)
            {
                if (location == CutsWritesTo)
                {
                    _real.WriteAllBytes(location, data[..(data.Length / 2)]);
                    throw new IOException("sem espaço");
                }

                if (location == GarblesWritesTo)
                    data = [.. data.Select(b => (byte)(b ^ 0x5A))];

                _real.WriteAllBytes(location, data);
            }
        }

        private sealed class NoLegacyFiles : IFileDecryptionService
        {
            public string StringDecrypt(string content, string key) => throw new NotSupportedException();

            public Profile GetProfileDecrypted(string encryptedProfile, string key) => throw new NotSupportedException();
        }
    }
}
