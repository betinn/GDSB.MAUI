using GDSB.Domain.Entities;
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
    // Dois aparelhos no mesmo arquivo, com criptografia, disco e backups de verdade: nada do que um
    // fez pode ser descartado em silêncio pelo outro.
    public sealed partial class OutsideChangeEndToEndTests : IDisposable
    {
        private const string FirstCode = "t7#Kq9-vRm2xWp4eLz";
        private const string SecondCode = "Zr8!mQ2-wLp6sDk9tH";

        private readonly string _folder = Directory.CreateTempSubdirectory("gdsb-outside-").FullName;
        private readonly HookedFileSystem _fileSystem = new();
        private readonly ProfileFileService _otherDevice;
        private readonly FakeNavigationService _navigation = new();
        private readonly FakeFilePickerService _picker = new();
        private readonly FakeAlertService _alerts = new();
        private readonly FakeClipboardService _clipboard = new();
        private readonly FakePreferencesService _preferences = new();
        private readonly FakeLocalizationService _localization = new();
        private readonly FakeTimeProvider _time = new();
        private readonly VaultSessionService _session = new();
        private readonly IncomingVaultFileService _incoming = new();
        private readonly EditorDraftStore _drafts = new();
        private readonly ExternalCopyTracker _tracker;
        private readonly IdleLockService _idleLock;
        private readonly List<string> _toasts = [];
        private readonly string _path;
        private FileSystemVaultBackupStore _backups;
        private ProfileFileService _files;

        public OutsideChangeEndToEndTests()
        {
            (_backups, _files) = StartServices();
            _otherDevice = new ProfileFileService(
                new NoLegacyFiles(),
                new AesGcmFileCryptoService(),
                new LocalFileSystem(),
                new FileSystemVaultBackupStore(Path.Combine(_folder, "outro-aparelho")));
            _tracker = new ExternalCopyTracker(_preferences);
            _idleLock = TestServices.IdleLock(_session, _navigation, _time);
            _path = PathOf("cofre.GDSBX");

            var profile = new Profile { Nome = "Cofre da Maria" };
            profile.Boxes.Add(new SecretBox { BoxName = "Banco", User = "maria", Pass = "um" });
            profile.Boxes.Add(new SecretBox { BoxName = "Email", User = "maria", Pass = "dois" });
            _files.Save(_path, profile, FirstCode, SaveOptions.NewFile);
        }

        public void Dispose()
        {
            _idleLock.Dispose();
            Directory.Delete(_folder, recursive: true);
        }

        // ---- juntar -------------------------------------------------------------------------

        [Fact]
        public async Task ANewItemHereAndAnotherThereEndUpBothInTheVault()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var theirs = Bytes();

            await AddAsync(vault, "Nubank");

            Assert.True(vault.Conflict.IsOpen);
            Assert.Equal(theirs, Bytes());
            Assert.DoesNotContain(vault.Items, i => i.BoxName == "Nubank");
            var change = Assert.Single(vault.Conflict.Changes);
            Assert.Equal(new ConflictChange("Nubank", "Conflict_ChangeNewItem"), change);

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.False(vault.Conflict.IsOpen);
            Assert.False(vault.IsEditingItem);
            Assert.Equal(["Banco", "Email", "Mercado", "Nubank"], Names(Stored()));
            Assert.Equal(["Banco", "Email", "Mercado", "Nubank"], vault.Items.Select(i => i.BoxName));
            Assert.Contains("Conflict_MergedToast", _toasts);
            Assert.Equal(1, _tracker.Get(_path).ChangesSinceCopy);
            Assert.Contains(_backups.List(), b => _backups.Read(b).SequenceEqual(theirs));
            Assert.Null(_drafts.Pending(_path));
        }

        [Fact]
        public async Task TheSameItemChangedOnBothSidesKeepsBothAndSaysSo()
        {
            var vault = Open();
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");

            await SetPasswordAsync(vault, "Banco", "daqui");
            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            var stored = Stored();
            Assert.Equal("de lá", Find(stored, "Banco").Pass);
            Assert.Equal("daqui", Find(stored, "BancoConflict_ThisDeviceSuffix").Pass);
            var alert = Assert.Single(_alerts.Calls);
            Assert.Equal("Conflict_NotesTitle", alert.Title);
            Assert.Contains("Conflict_NoteEditedOnBothSides", alert.Message);
            Assert.Contains(_localization.FormatCalls, c => c.Key == "Conflict_NoteEditedOnBothSides" && c.Args.Contains("Banco"));
        }

        [Fact]
        public async Task DeletingHereWhatWasEditedThereKeepsTheirsAndWarns()
        {
            var vault = Open();
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");

            await vault.DeleteItemCommand.ExecuteAsync(Item(vault, "Banco"));

            Assert.Equal("Trash_ChangeMoved", Assert.Single(vault.Conflict.Changes).Description);
            Assert.Contains(vault.Items, i => i.BoxName == "Banco");

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Equal("de lá", Find(Stored(), "Banco").Pass);
            Assert.Contains("Conflict_NoteRemovalChangedOutside", Assert.Single(_alerts.Calls).Message);
            Assert.Equal(0, _tracker.Get(_path).ChangesSinceCopy);
        }

        [Fact]
        public async Task AFileThatChangesAgainWhileMergingIsMergedWithTheNewestVersion()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");

            _fileSystem.AfterNextRead = () => ThereChanges(p => p.Boxes.Add(Box("Padaria")));
            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(["Banco", "Email", "Mercado", "Nubank", "Padaria"], Names(Stored()));
        }

        [Fact]
        public async Task AFileThatKeepsChangingLeavesTheDialogOpenAndOverwritesNothing()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");

            var round = 0;
            _fileSystem.AfterEveryRead = () => ThereChanges(p => p.Boxes.Add(Box($"Novo {++round}")));
            await vault.Conflict.MergeCommand.ExecuteAsync(null);
            _fileSystem.AfterEveryRead = null;

            Assert.True(vault.Conflict.IsOpen);
            Assert.Equal("Conflict_StillChangingMessage", vault.Conflict.ErrorMessage);
            Assert.DoesNotContain("Nubank", Names(Stored()));

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Contains("Nubank", Names(Stored()));
        }

        [Fact]
        public async Task AMergeThatCannotBeWrittenKeepsTheDialogAndThePendingChange()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var theirs = Bytes();
            await AddAsync(vault, "Nubank");

            _fileSystem.FailWrites = true;
            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.True(vault.Conflict.IsOpen);
            Assert.Equal("Vault_GenericSaveErrorMessage", vault.Conflict.ErrorMessage);
            Assert.Equal(theirs, Bytes());
            Assert.Single(vault.Conflict.Changes);
        }

        // ---- descartar e guardar em outro arquivo ---------------------------------------------

        [Fact]
        public async Task DiscardingAsksFirstAndNeverTouchesTheFile()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var theirs = Bytes();
            await AddAsync(vault, "Nubank");

            await vault.Conflict.DiscardCommand.ExecuteAsync(null);

            Assert.True(vault.Conflict.IsOpen);
            var question = Assert.Single(_alerts.Confirmations);
            Assert.Equal("Conflict_DiscardConfirmStay", question.Cancel);

            _alerts.ConfirmResult = true;
            await vault.Conflict.DiscardCommand.ExecuteAsync(null);

            Assert.False(vault.Conflict.IsOpen);
            Assert.False(vault.IsEditingItem);
            Assert.Equal(theirs, Bytes());
            Assert.Equal(["Banco", "Email", "Mercado"], vault.Items.Select(i => i.BoxName));
            Assert.Null(_drafts.Pending(_path));
        }

        [Fact]
        public async Task SavingMineElsewhereLeavesBothFilesRight()
        {
            var vault = Open();
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");
            var theirs = Bytes();
            await SetPasswordAsync(vault, "Banco", "daqui");
            _picker.PickSaveLocationResult = PathOf("meu.GDSBX");

            await vault.Conflict.SaveElsewhereCommand.ExecuteAsync(null);

            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(theirs, Bytes());
            var mine = Stored(PathOf("meu.GDSBX"));
            Assert.Equal(["Banco", "Email"], Names(mine));
            Assert.Equal("daqui", Find(mine, "Banco").Pass);
            Assert.Equal("de lá", Item(vault, "Banco").Pass);
            Assert.Contains("Conflict_SavedElsewhereToast", _toasts);

            // O app segue no original recarregado: a próxima gravação não conflita.
            await SetPasswordAsync(vault, "Email", "três");
            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal("três", Find(Stored(), "Email").Pass);
        }

        [Fact]
        public async Task CancellingOrFailingToSaveElsewhereKeepsTheDialog()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var theirs = Bytes();
            await AddAsync(vault, "Nubank");

            _picker.PickSaveLocationResult = null;
            await vault.Conflict.SaveElsewhereCommand.ExecuteAsync(null);
            Assert.True(vault.Conflict.IsOpen);
            Assert.False(vault.Conflict.HasErrorMessage);

            _picker.PickSaveLocationResult = _path;
            await vault.Conflict.SaveElsewhereCommand.ExecuteAsync(null);
            Assert.True(vault.Conflict.IsOpen);
            Assert.Equal("Conflict_SameFileMessage", vault.Conflict.ErrorMessage);

            _picker.PickSaveLocationResult = PathOf("meu.GDSBX");
            _fileSystem.FailWrites = true;
            await vault.Conflict.SaveElsewhereCommand.ExecuteAsync(null);
            Assert.True(vault.Conflict.IsOpen);
            Assert.Equal("Vault_SaveToLocationErrorMessage", vault.Conflict.ErrorMessage);
            Assert.Equal(theirs, Bytes());
            Assert.Equal("cofre.GDSBX", Path.GetFileName(_path));
            Assert.Equal("Cofre da Maria.GDSBX", _picker.SuggestedNames[0]);
        }

        // O Android pode devolver o mesmo arquivo com outro endereço.
        [Fact]
        public async Task SavingMineOverTheSameFileUnderAnotherAddressIsRefused()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var theirs = Bytes();
            await AddAsync(vault, "Nubank");
            _picker.PickSaveLocationResult = PathOf(Path.Combine(".", Path.GetFileName(_path)));

            await vault.Conflict.SaveElsewhereCommand.ExecuteAsync(null);

            Assert.NotEqual(_path, _picker.PickSaveLocationResult);
            Assert.Equal("Conflict_SameFileMessage", vault.Conflict.ErrorMessage);
            Assert.Equal(theirs, Bytes());
        }

        [Fact]
        public async Task WithTheVaultDeliveredEmptyMineStillGoesToANewEmptyFile()
        {
            var vault = Open();
            File.WriteAllBytes(_path, []);
            await AddAsync(vault, "Nubank");
            Assert.True(vault.Conflict.IsOpen);
            var chosen = PathOf("meu.GDSBX");
            File.WriteAllBytes(chosen, []);
            _picker.PickSaveLocationResult = chosen;

            await vault.Conflict.SaveElsewhereCommand.ExecuteAsync(null);

            Assert.Equal(["Banco", "Email", "Nubank"], Names(Stored(chosen)).Order());
            Assert.Empty(Bytes());
        }

        // ---- o arquivo de fora não abre -------------------------------------------------------

        [Fact]
        public async Task AFileWhosePasswordChangedCannotBeMergedAndSaysWhy()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")), newCode: SecondCode);
            var theirs = Bytes();

            await AddAsync(vault, "Nubank");

            Assert.True(vault.Conflict.IsOpen);
            Assert.False(vault.Conflict.CanMerge);
            Assert.Equal("Conflict_MergeUnavailableText", vault.Conflict.MergeUnavailableText);
            await vault.Conflict.MergeCommand.ExecuteAsync(null);
            Assert.Equal(theirs, Bytes());

            _alerts.ConfirmResult = true;
            await vault.Conflict.DiscardCommand.ExecuteAsync(null);

            Assert.False(_session.IsOpen);
            Assert.Equal(1, _navigation.GoHomeCallCount);
            Assert.Equal(_path, _incoming.Pending?.Location);
            Assert.True(_incoming.Pending?.RequiresPassword);
            Assert.Equal(theirs, Bytes());
        }

        [Fact]
        public async Task SavingMineElsewhereStillWorksWhenTheirFileCannotBeOpened()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")), newCode: SecondCode);
            var theirs = Bytes();
            await AddAsync(vault, "Nubank");
            _picker.PickSaveLocationResult = PathOf("meu.GDSBX");

            await vault.Conflict.SaveElsewhereCommand.ExecuteAsync(null);

            Assert.Equal(["Banco", "Email", "Nubank"], Names(Stored(PathOf("meu.GDSBX"))));
            Assert.Equal(theirs, Bytes());
            Assert.True(_incoming.Pending?.RequiresPassword);
        }

        // ---- enquanto o aviso está aberto ----------------------------------------------------

        [Fact]
        public async Task TheDialogOnlyLeavesByItsThreeAnswers()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var closes = 0;
            vault.CloseAppRequested += (_, _) => closes++;
            await AddAsync(vault, "Nubank");
            var theirs = Bytes();

            await vault.GoBackCommand.ExecuteAsync(null);
            await vault.RequestCloseEditorCommand.ExecuteAsync(null);
            await vault.AddNewItemCommand.ExecuteAsync(null);
            await vault.ToggleFavoriteCommand.ExecuteAsync(Item(vault, "Banco"));
            await vault.DeleteItemCommand.ExecuteAsync(Item(vault, "Email"));
            await vault.SaveItemCommand.ExecuteAsync(null);
            await vault.OpenVaultSettingsCommand.ExecuteAsync(null);
            await vault.CheckOutsideChangeAsync();

            Assert.False(vault.CanCloseApp());
            Assert.True(vault.Conflict.IsOpen);
            Assert.True(vault.IsEditingItem);
            Assert.Empty(_navigation.NavigateToCalls);
            Assert.Equal(0, _navigation.GoHomeCallCount);
            Assert.Equal(0, closes);
            Assert.Equal(theirs, Bytes());
        }

        [Fact]
        public async Task SaveAndCopyPasswordOnlyCopiesAfterMerging()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));

            await SetPasswordAsync(vault, "Banco", "daqui");
            Assert.Empty(_clipboard.Calls);

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Equal("daqui", Assert.Single(_clipboard.Calls));
        }

        [Fact]
        public async Task SaveAndLeaveOnlyLeavesAfterMerging()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var closes = 0;
            vault.CloseAppRequested += (_, _) => closes++;
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            vault.Editor.User = "joana";
            Assert.False(vault.CanCloseApp());

            await vault.SaveAndCloseCommand.ExecuteAsync(null);

            Assert.Equal(0, closes);
            Assert.False(vault.CanCloseApp());

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Equal(1, closes);
            Assert.True(vault.CanCloseApp());
        }

        [Fact]
        public async Task LockingWithTheDialogOpenBringsItBackWhenTheVaultIsReopened()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");

            _time.Advance(TimeSpan.FromMinutes(2));
            await WaitUntilAsync(() => !_session.IsOpen);

            Assert.False(vault.Conflict.IsOpen);

            var again = Open();
            await again.ConflictRestore;

            Assert.True(again.Conflict.IsOpen);
            Assert.False(again.IsEditingItem);
            Assert.Equal("Nubank", Assert.Single(again.Conflict.Changes).Name);

            await again.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Equal(["Banco", "Email", "Mercado", "Nubank"], Names(Stored()));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ChoosingWhereToKeepMineCanTakeLongAndTheScreenGoingOffLosesNothing(bool screenGoesOff)
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");
            _picker.OpenSavePicker = new TaskCompletionSource<string>();
            var saving = vault.Conflict.SaveElsewhereCommand.ExecuteAsync(null);

            _time.Advance(TimeSpan.FromMinutes(10));
            Assert.True(_session.IsOpen);
            if (screenGoesOff)
            {
                _idleLock.OnSleep();
                _idleLock.NotifyScreenOff();
                _time.Advance(TimeSpan.FromSeconds(45));
                await _idleLock.NotifyScreenOnAsync();
                await _idleLock.OnResumeAsync();
            }

            _picker.OpenSavePicker.SetResult(PathOf("meu.GDSBX"));
            await saving;

            Assert.Equal(!screenGoesOff, File.Exists(PathOf("meu.GDSBX")));
            Assert.Equal(!screenGoesOff, _session.IsOpen);
            Assert.Equal(screenGoesOff, _drafts.Has(_path));
            Assert.Equal(screenGoesOff, _idleLock.TakeNotice()?.SaveAsInterrupted ?? false);
        }

        [Fact]
        public async Task ALockThatFindsTheSaveRefusedKeepsTheChangeForLater()
        {
            using var reading = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            _fileSystem.AfterNextRead = () =>
            {
                reading.Set();
                release.Wait();
            };
            var save = AddAsync(vault, "Nubank");
            reading.Wait();

            _time.Advance(TimeSpan.FromMinutes(2));
            release.Set();
            await save;
            await WaitUntilAsync(() => !_session.IsOpen);

            var again = Open();
            await again.ConflictRestore;

            Assert.True(again.Conflict.IsOpen);
            Assert.False(again.IsEditingItem);
            Assert.Single(again.Conflict.Changes);
            Assert.Empty(_alerts.Calls);
        }

        // ---- voltar ao app ---------------------------------------------------------------------

        [Fact]
        public async Task ComingBackReloadsAChangedVaultAndSaysSo()
        {
            var vault = Open();
            vault.SearchText = "maria";
            vault.OpenEditorCommand.Execute(Item(vault, "Email"));
            ThereChanges(p =>
            {
                p.Nome = "Cofre novo";
                p.Settings.ClipboardClearSeconds = 45;
                p.Boxes.Add(new SecretBox { BoxName = "Mercado", User = "maria", Pass = "x" });
            });

            await vault.CheckOutsideChangeAsync();

            Assert.Equal("Cofre novo", vault.VaultName);
            Assert.Equal(["Banco", "Email", "Mercado"], vault.Items.Select(i => i.BoxName));
            Assert.Equal("maria", vault.SearchText);
            Assert.Equal("Email", vault.SelectedItem?.BoxName);
            Assert.True(vault.IsEditorOpen);
            Assert.Equal(45, _session.Settings.ClipboardClearSeconds);
            Assert.Equal("Conflict_ReloadedKeptToast", Assert.Single(_toasts));
            Assert.Empty(_alerts.Calls);
        }

        [Fact]
        public async Task ComingBackClosesAnOpenItemThatChangedThere()
        {
            var vault = Open();
            vault.OpenEditorCommand.Execute(Item(vault, "Email"));
            ThereChanges(p => Find(p, "Email").Pass = "de lá");

            await vault.CheckOutsideChangeAsync();

            Assert.Null(vault.SelectedItem);
            Assert.False(vault.IsEditorOpen);
        }

        [Fact]
        public async Task ComingBackToTheSameFileChangesNothing()
        {
            var vault = Open();
            var before = Item(vault, "Banco");

            await vault.CheckOutsideChangeAsync();

            Assert.Same(before, Item(vault, "Banco"));
            Assert.Empty(_toasts);
        }

        [Fact]
        public async Task AHalfSyncedFileIsIgnoredAndTheNextSaveStillRefusesToOverwriteIt()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var whole = Bytes();
            var half = whole[..40];
            File.WriteAllBytes(_path, half);

            await vault.CheckOutsideChangeAsync();

            Assert.Empty(_toasts);
            Assert.Empty(_alerts.Calls);
            Assert.Equal(2, vault.Items.Count);

            await AddAsync(vault, "Nubank");

            Assert.True(vault.Conflict.IsOpen);
            Assert.False(vault.Conflict.CanMerge);
            Assert.Equal(half, Bytes());

            // A sincronização terminou com o aviso ainda aberto: juntar passa a funcionar.
            File.WriteAllBytes(_path, whole);
            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(4, vault.Items.Count);
            Assert.Contains(vault.Items, i => i.Box.BoxName == "Mercado");
            Assert.Contains(vault.Items, i => i.Box.BoxName == "Nubank");
        }

        [Fact]
        public async Task ADraftSurvivesTheReloadAndSavesOnTopOfTheirChanges()
        {
            var vault = Open();
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            vault.Editor.User = "joana";
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));

            await vault.CheckOutsideChangeAsync();

            Assert.True(vault.IsEditingItem);
            Assert.Equal("joana", vault.Editor.User);
            Assert.Equal("Banco", vault.SelectedItem?.BoxName);

            await vault.SaveItemCommand.ExecuteAsync(null);

            Assert.False(vault.Conflict.IsOpen);
            var stored = Stored();
            Assert.Equal("joana", Find(stored, "Banco").User);
            Assert.Equal(["Banco", "Email", "Mercado"], Names(stored));
            Assert.Empty(_alerts.Calls);
        }

        [Fact]
        public async Task ADraftOfAnItemThatChangedThereSavesAsBothAndSaysSo()
        {
            var vault = Open();
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            vault.Editor.User = "joana";
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");
            var theirs = Bytes();

            await vault.CheckOutsideChangeAsync();

            Assert.True(vault.IsEditingItem);
            Assert.Equal("joana", vault.Editor.User);
            Assert.Equal("Banco", vault.EditorHeaderTitle);

            await vault.SaveItemCommand.ExecuteAsync(null);

            var stored = Stored();
            Assert.Equal("de lá", Find(stored, "Banco").Pass);
            Assert.Equal("joana", Find(stored, "BancoConflict_ThisDeviceSuffix").User);
            Assert.Contains("Conflict_NoteEditedOnBothSides", Assert.Single(_alerts.Calls).Message);
            Assert.Contains(_backups.List(), b => _backups.Read(b).SequenceEqual(theirs));
        }

        [Fact]
        public async Task SavingWithoutHavingChangedAnythingJustReloads()
        {
            var vault = Open();
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var theirs = Bytes();

            await vault.SaveItemCommand.ExecuteAsync(null);

            Assert.False(vault.Conflict.IsOpen);
            Assert.False(vault.IsEditingItem);
            Assert.Equal(theirs, Bytes());
            Assert.Equal(3, vault.Items.Count);
        }

        // ---- favorito --------------------------------------------------------------------------

        [Fact]
        public async Task StarringAChangedVaultReappliesTheStarWithoutADialog()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));

            await vault.ToggleFavoriteCommand.ExecuteAsync(Item(vault, "Banco"));

            Assert.False(vault.Conflict.IsOpen);
            var stored = Stored();
            Assert.True(Find(stored, "Banco").Favorito);
            Assert.Equal(["Banco", "Email", "Mercado"], Names(stored));
            Assert.True(Item(vault, "Banco").Favorito);
            Assert.Empty(_alerts.Calls);
        }

        [Fact]
        public async Task StarringAnItemThatChangedThereOnlySaysItWasNotSaved()
        {
            var vault = Open();
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");
            var theirs = Bytes();

            await vault.ToggleFavoriteCommand.ExecuteAsync(Item(vault, "Banco"));

            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(theirs, Bytes());
            Assert.False(Item(vault, "Banco").Favorito);
            Assert.Equal("de lá", Item(vault, "Banco").Pass);
            Assert.Equal("Conflict_FavoriteNotSavedKeptToast", Assert.Single(_toasts));
        }

        [Fact]
        public async Task ChangingOnlyTheStarInTheEditorBehavesLikeStarring()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            vault.Editor.Favorito = true;

            await vault.SaveItemCommand.ExecuteAsync(null);

            Assert.False(vault.Conflict.IsOpen);
            Assert.False(vault.IsEditingItem);
            Assert.True(Find(Stored(), "Banco").Favorito);
        }

        // ---- configurações ----------------------------------------------------------------------

        [Fact]
        public async Task RenamingAChangedVaultWritesNothingAndTheSecondTryWorks()
        {
            var vault = Open();
            var settings = await OpenSettingsAsync(vault);
            ThereChanges(p =>
            {
                p.Boxes.Add(Box("Mercado"));
                p.Settings.ClipboardClearSeconds = 45;
                p.Settings.AutoLockMinutes = 9;
            });
            var theirs = Bytes();
            settings.VaultName = "Meu cofre";
            settings.AutoLockMinutes = 5;

            await settings.SaveNameCommand.ExecuteAsync(null);

            Assert.Equal(theirs, Bytes());
            Assert.Equal("Conflict_SettingsReloadedMessage", settings.NameErrorMessage);
            Assert.Equal("Meu cofre", settings.VaultName);
            Assert.Equal(5, settings.AutoLockMinutes);
            Assert.Equal(45, settings.ClipboardClearSeconds);

            await settings.SaveNameCommand.ExecuteAsync(null);

            var stored = Stored();
            Assert.Equal("Meu cofre", stored.Nome);
            Assert.Equal(45, stored.Settings.ClipboardClearSeconds);
            Assert.Contains("Mercado", Names(stored));

            // A tela do cofre, que ficou embaixo, já mostra o que chegou.
            Assert.Contains(vault.Items, i => i.BoxName == "Mercado");
        }

        [Fact]
        public async Task SavingProtectionsOnAChangedVaultWritesNothingAndKeepsWhatWasChosen()
        {
            var settings = await OpenSettingsAsync(Open());
            ThereChanges(p => p.Nome = "Cofre de lá");
            var theirs = Bytes();
            settings.AutoLockMinutes = 5;

            await settings.SaveProtectionsCommand.ExecuteAsync(null);

            Assert.Equal(theirs, Bytes());
            Assert.Equal("Conflict_SettingsReloadedMessage", settings.ErrorMessage);
            Assert.Equal("Cofre de lá", settings.VaultName);
            Assert.Equal(5, settings.AutoLockMinutes);

            await settings.SaveProtectionsCommand.ExecuteAsync(null);

            Assert.False(settings.HasErrorMessage);
            Assert.Equal(5, Stored().Settings.AutoLockMinutes);
            Assert.Equal("Cofre de lá", Stored().Nome);
        }

        [Fact]
        public async Task ChangingTheMasterPasswordOnAChangedVaultKeepsTheCurrentOne()
        {
            var vault = Open();
            var settings = await OpenSettingsAsync(vault);
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var theirs = Bytes();
            settings.CurrentPassword = FirstCode;
            settings.NewPassword = SecondCode;
            settings.ConfirmNewPassword = SecondCode;

            await settings.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal(theirs, Bytes());
            Assert.Equal("Conflict_SettingsReloadedMessage", settings.PasswordErrorMessage);
            Assert.Equal(SecondCode, settings.NewPassword);

            await settings.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Contains("Mercado", Names(Stored(code: SecondCode)));
        }

        [Theory]
        [InlineData("name")]
        [InlineData("protections")]
        [InlineData("password")]
        [InlineData("same-file")]
        public async Task SettingsNeverOverwriteAFileTheyCannotOpen(string action)
        {
            var settings = await OpenSettingsAsync(Open());
            ThereChanges(p => p.Boxes.Add(Box("Mercado")), newCode: SecondCode);
            var theirs = Bytes();

            switch (action)
            {
                case "name":
                    settings.VaultName = "Meu cofre";
                    await settings.SaveNameCommand.ExecuteAsync(null);
                    Assert.Equal("Conflict_SettingsUnopenableMessage", settings.NameErrorMessage);
                    break;
                case "protections":
                    settings.AutoLockMinutes = 5;
                    await settings.SaveProtectionsCommand.ExecuteAsync(null);
                    Assert.Equal("Conflict_SettingsUnopenableMessage", settings.ErrorMessage);
                    break;
                case "password":
                    settings.CurrentPassword = FirstCode;
                    settings.NewPassword = "outra-senha-bem-longa-7!";
                    settings.ConfirmNewPassword = "outra-senha-bem-longa-7!";
                    await settings.ChangePasswordCommand.ExecuteAsync(null);
                    Assert.Equal("Conflict_SettingsUnopenableMessage", settings.PasswordErrorMessage);
                    break;
                default:
                    _picker.PickSaveLocationResult = _path;
                    await settings.AcceptSaveAsNewFileCommand.ExecuteAsync(null);
                    Assert.Equal("Conflict_SettingsUnopenableMessage", settings.ErrorMessage);
                    break;
            }

            Assert.Equal(theirs, Bytes());
        }

        [Fact]
        public async Task ComingBackToTheSettingsFollowsOnlyTheUntouchedFields()
        {
            var settings = await OpenSettingsAsync(Open());
            var toasts = new List<string>();
            settings.ToastRequested += (_, message) => toasts.Add(message);
            settings.VaultName = "Digitado";
            ThereChanges(p =>
            {
                p.Nome = "Cofre de lá";
                p.Settings.ClipboardClearSeconds = 45;
            });

            await settings.CheckOutsideChangeAsync();

            Assert.Equal("Digitado", settings.VaultName);
            Assert.Equal(45, settings.ClipboardClearSeconds);
            Assert.Equal(45, _session.Settings.ClipboardClearSeconds);
            Assert.Equal("Conflict_ReloadedKeptToast", Assert.Single(toasts));
        }

        // ---- o item em edição deixou de existir como era ---------------------------------------------

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public async Task ANewPasswordIsSavedWhenTheStarPutThereIsTakenOffBeforeSaving(bool lockedMeanwhile, bool firstTryFails)
        {
            var vault = Open();
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            vault.Editor.Password = "daqui";
            if (lockedMeanwhile)
                _time.Advance(TimeSpan.FromMinutes(2));

            ThereChanges(p => Find(p, "Banco").Favorito = true);
            if (lockedMeanwhile)
                vault = Open();
            else
                await vault.CheckOutsideChangeAsync();

            Assert.True(vault.IsEditingItem);
            Assert.Equal("daqui", vault.Editor.Password);
            await vault.ToggleFavoriteCommand.ExecuteAsync(Item(vault, "Banco"));

            if (firstTryFails)
            {
                _fileSystem.FailWrites = true;
                await vault.SaveItemCommand.ExecuteAsync(null);
                _fileSystem.FailWrites = false;
                Assert.Equal("daqui", vault.Editor.Password);
                Assert.Equal("um", Item(vault, "Banco").Pass);
            }

            await vault.SaveItemCommand.ExecuteAsync(null);

            Assert.False(vault.IsEditingItem);
            Assert.Equal("daqui", Find(Stored(), "Banco").Pass);
            Assert.Equal(["Banco", "Email"], Names(Stored()));
        }

        [Fact]
        public async Task AStarOnAnItemThatChangedThereIsNotSaidToBeSavedWithoutBeing()
        {
            var vault = Open();
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            vault.Editor.Favorito = true;
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");
            await vault.CheckOutsideChangeAsync();

            await vault.SaveItemCommand.ExecuteAsync(null);

            var stored = Stored();
            Assert.Equal("de lá", Find(stored, "Banco").Pass);
            Assert.True(Find(stored, "BancoConflict_ThisDeviceSuffix").Favorito);
            Assert.Contains("Conflict_NoteEditedUnsure", Assert.Single(_alerts.Calls).Message);
        }

        // ---- a gravação daqui parou no meio -----------------------------------------------------------

        [Theory]
        [InlineData("merge")]
        [InlineData("elsewhere")]
        [InlineData("discard")]
        public async Task AMergeThatStopsHalfwayLosesNoVersionWhateverIsChosenNext(string answer)
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");
            _fileSystem.NextWriteLeaves = Half;

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.True(vault.Conflict.IsOpen);
            Assert.True(vault.Conflict.CanMerge);
            Assert.Equal("Conflict_WriteInterruptedMessage", vault.Conflict.ErrorMessage);

            await AnswerAsync(vault, answer);

            Assert.False(vault.Conflict.IsOpen);
            Assert.True(_session.IsOpen);
            string[] theirs = ["Banco", "Email", "Mercado"];
            string[] expected = answer == "merge" ? [.. theirs, "Nubank"] : theirs;
            Assert.Equal(expected, Names(Stored()));
            Assert.Equal(expected, vault.Items.Select(i => i.BoxName));
            if (answer == "elsewhere")
                Assert.Equal(["Banco", "Email", "Nubank"], Names(Stored(PathOf("meu.GDSBX"))));
        }

        [Theory]
        [InlineData("merge")]
        [InlineData("discard")]
        public async Task AVersionThatCannotBePutBackYetKeepsTheDialogAndCanBeRetried(string answer)
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");
            _fileSystem.NextWriteLeaves = Half;
            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            _fileSystem.NextWriteLeaves = _ => [];
            await AnswerAsync(vault, answer);

            Assert.True(vault.Conflict.IsOpen);
            Assert.True(vault.Conflict.CanMerge);
            Assert.Equal("Conflict_WriteInterruptedMessage", vault.Conflict.ErrorMessage);
            Assert.Single(vault.Conflict.Changes);

            await AnswerAsync(vault, answer);

            Assert.False(vault.Conflict.IsOpen);
            Assert.Contains("Mercado", Names(Stored()));
        }

        [Fact]
        public async Task AMergeThatReportsAnErrorAfterWritingEverythingIsNotAppliedTwice()
        {
            var vault = Open();
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");
            await SetPasswordAsync(vault, "Banco", "daqui");
            _fileSystem.NextWriteLeaves = Whole;

            await vault.Conflict.MergeCommand.ExecuteAsync(null);
            Assert.Equal("Vault_GenericSaveErrorMessage", vault.Conflict.ErrorMessage);
            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(["Banco", "BancoConflict_ThisDeviceSuffix", "Email"], Names(Stored()));
        }

        [Fact]
        public async Task DiscardingAfterAMergeThatWroteEverythingWithAnErrorLeavesOnlyTheirs()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");
            _fileSystem.NextWriteLeaves = Whole;
            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            await AnswerAsync(vault, "discard");

            Assert.Equal(["Banco", "Email", "Mercado"], Names(Stored()));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ASaveThatFailedHereIsNotTakenForAnotherDevice(bool wroteEverything)
        {
            var vault = Open();
            _fileSystem.NextWriteLeaves = wroteEverything ? Whole : Half;
            await AddAsync(vault, "Nubank");
            Assert.Equal("Vault_GenericSaveErrorMessage", Assert.Single(_alerts.Calls).Message);

            await vault.CheckOutsideChangeAsync();

            Assert.Empty(_toasts);
            Assert.False(vault.Conflict.IsOpen);
            Assert.True(vault.IsEditingItem);
            Assert.Equal(["Banco", "Email"], vault.Items.Select(i => i.BoxName));

            await vault.SaveItemCommand.ExecuteAsync(null);

            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(["Banco", "Email", "Nubank"], Names(Stored()));
            Assert.Single(_alerts.Calls);
        }

        [Fact]
        public async Task ChangingThePasswordOverAHalfWrittenVaultDoesNotBlameTheTypedOne()
        {
            var settings = await OpenSettingsAsync(Open());
            settings.VaultName = "Meu cofre";
            _fileSystem.NextWriteLeaves = Half;
            await settings.SaveNameCommand.ExecuteAsync(null);
            settings.CurrentPassword = FirstCode;
            settings.NewPassword = SecondCode;
            settings.ConfirmNewPassword = SecondCode;

            await settings.ChangePasswordCommand.ExecuteAsync(null);

            Assert.Equal("Vault_GenericSaveErrorMessage", settings.PasswordErrorMessage);
        }

        // ---- a versão deste aparelho não some calada ----------------------------------------------------

        [Theory]
        [InlineData("vault")]
        [InlineData("settings")]
        [InlineData("settings-save")]
        public async Task WhenTheCloudBringsBackAnOldVersionTheNewerOneOpensFromABackup(string screen)
        {
            var vault = Open();
            var old = Bytes();
            await SetPasswordAsync(vault, "Banco", "daqui");
            var settings = screen == "vault" ? null : await OpenSettingsAsync(vault);
            if (settings is not null)
                settings.ToastRequested += (_, message) => _toasts.Add(message);

            _toasts.Clear();
            File.WriteAllBytes(_path, old);
            switch (screen)
            {
                case "vault":
                    await vault.CheckOutsideChangeAsync();
                    break;
                case "settings":
                    await settings!.CheckOutsideChangeAsync();
                    break;
                default:
                    await settings!.SaveNameCommand.ExecuteAsync(null);
                    Assert.Equal("Conflict_SettingsReloadedMessage", settings.NameErrorMessage);
                    break;
            }

            Assert.Equal("um", Item(vault, "Banco").Pass);
            Assert.Equal("Conflict_ReloadedKeptToast", Assert.Single(_toasts));
            var kept = Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "daqui");
            Assert.Equal("Cofre da Maria", kept.Nome);
            Assert.Equal(["Banco", "Email"], Names(kept));
        }

        [Fact]
        public async Task StarringAfterTheCloudBringsBackAnOldVersionKeepsTheNewerOneToo()
        {
            var vault = Open();
            var old = Bytes();
            await SetPasswordAsync(vault, "Banco", "daqui");
            _toasts.Clear();
            File.WriteAllBytes(_path, old);

            await vault.ToggleFavoriteCommand.ExecuteAsync(Item(vault, "Email"));

            Assert.True(Find(Stored(), "Email").Favorito);
            Assert.Equal("Conflict_ReloadedKeptToast", Assert.Single(_toasts));
            Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "daqui");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AFileThatStillHasEverythingFromHereMakesNoExtraBackup(bool onlyStarred)
        {
            var vault = Open();
            await SetPasswordAsync(vault, "Banco", "daqui");
            _toasts.Clear();
            var before = _backups.List().Count;
            ThereChanges(p =>
            {
                if (onlyStarred)
                    Find(p, "Banco").Favorito = true;
                else
                    p.Boxes.Add(Box("Mercado"));
            });

            await vault.CheckOutsideChangeAsync();

            Assert.Equal("Conflict_ReloadedToast", Assert.Single(_toasts));
            Assert.Equal(before, _backups.List().Count);
        }

        [Fact]
        public async Task WhenTheFileFromOutsideDoesNotOpenTheVersionFromHereIsAlreadyInABackup()
        {
            var vault = Open();
            await SetPasswordAsync(vault, "Banco", "daqui");
            File.WriteAllBytes(_path, Half(Bytes()));

            // Sem nada pendente: depois disto um bloqueio pode levar a memória embora.
            await vault.CheckOutsideChangeAsync();
            await vault.CheckOutsideChangeAsync();

            Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "daqui");
        }

        [Fact]
        public async Task AfterAnInterruptedMergeTheirVersionIsAlreadyInABackup()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            await AddAsync(vault, "Nubank");
            _fileSystem.NextWriteLeaves = Half;

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Contains(BackedUp(), p => p.Boxes.Exists(b => b.BoxName == "Mercado"));
            Assert.Single(_drafts.Pending(_path)!);
        }

        [Fact]
        public async Task WithoutRoomForTheBackupTheReloadWaitsForTheNextReturn()
        {
            var vault = Open();
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");
            BlockBackups();

            await vault.CheckOutsideChangeAsync();

            Assert.Empty(_toasts);
            Assert.Equal("um", Item(vault, "Banco").Pass);

            UnblockBackups();
            await vault.CheckOutsideChangeAsync();

            Assert.Equal("Conflict_ReloadedKeptToast", Assert.Single(_toasts));
            Assert.Equal("de lá", Item(vault, "Banco").Pass);
            Assert.Equal("um", Find(Assert.Single(BackedUp()), "Banco").Pass);
        }

        [Fact]
        public async Task TryingToMergeSeveralTimesKeepsTheVersionFromHereOnlyOnce()
        {
            var vault = Open();
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");
            await AddAsync(vault, "Nubank");
            _fileSystem.FailWrites = true;

            await vault.Conflict.MergeCommand.ExecuteAsync(null);
            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "um");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(40)]
        public async Task DiscardingWithAFileThatDoesNotOpenKeepsTheVaultAsItWasInABackup(int bytesLeft)
        {
            var vault = Open();
            await SetPasswordAsync(vault, "Banco", "daqui");
            var broken = Bytes()[..bytesLeft];
            File.WriteAllBytes(_path, broken);
            await AddAsync(vault, "Nubank");
            _alerts.ConfirmResult = true;

            await vault.Conflict.DiscardCommand.ExecuteAsync(null);

            Assert.Equal("Conflict_DiscardUnopenableOne", Assert.Single(_alerts.Confirmations).Message);
            Assert.False(_session.IsOpen);
            Assert.Equal(1, _navigation.GoHomeCallCount);
            Assert.Equal(broken, Bytes());
            var kept = Assert.Single(BackedUp(), p => Find(p, "Banco").Pass == "daqui");
            Assert.Equal(["Banco", "Email"], Names(kept));
        }

        [Fact]
        public async Task DiscardingWaitsUntilTheVaultAsItWasCanBeKept()
        {
            var vault = Open();
            BlockBackups();
            File.WriteAllBytes(_path, []);
            await AddAsync(vault, "Nubank");
            _alerts.ConfirmResult = true;

            await vault.Conflict.DiscardCommand.ExecuteAsync(null);

            Assert.True(vault.Conflict.IsOpen);
            Assert.Equal("Vault_GenericSaveErrorMessage", vault.Conflict.ErrorMessage);
            Assert.True(_session.IsOpen);
            Assert.NotNull(_drafts.Pending(_path));

            UnblockBackups();
            await vault.Conflict.DiscardCommand.ExecuteAsync(null);

            Assert.False(_session.IsOpen);
            Assert.Equal(["Banco", "Email"], Names(Assert.Single(BackedUp())));
        }

        // ---- notas -----------------------------------------------------------------------------------------

        [Theory]
        [InlineData(false, "Conflict_NoteEditedUnsure", 1)]
        [InlineData(true, "Conflict_NoteRemovalUnsure", 0)]
        public async Task WithTwoItemsOfTheSameNameThereTheNoteDoesNotGuessWhichOneItWas(bool deletes, string note, int changes)
        {
            var vault = Open();
            ThereChanges(p =>
            {
                Find(p, "Banco").Pass = "de lá";
                p.Boxes.Add(Box("Banco"));
            });

            if (deletes)
                await vault.DeleteItemCommand.ExecuteAsync(Item(vault, "Banco"));
            else
                await SetPasswordAsync(vault, "Banco", "daqui");

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Equal(note, Assert.Single(_alerts.Calls).Message);
            Assert.Contains(_localization.FormatCalls, c => c.Key == note && c.Args.Contains("Banco"));
            Assert.Equal(changes, _tracker.Get(_path).ChangesSinceCopy);
        }

        [Theory]
        [InlineData("merge")]
        [InlineData("elsewhere")]
        [InlineData("orphan")]
        public async Task NotesTheLockDidNotLetAppearAreShownOnceWhenTheVaultIsReopened(string path)
        {
            var vault = Open();
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            vault.Editor.Password = "daqui";
            ThereChanges(p => Find(p, "Banco").Pass = "de lá");
            if (path == "orphan")
                await vault.CheckOutsideChangeAsync();
            else
                await vault.SaveItemCommand.ExecuteAsync(null);

            if (path == "elsewhere")
            {
                // Reaberto, o cofre já é o de lá: é aí que guardar em outro arquivo tem o que notar.
                _time.Advance(TimeSpan.FromMinutes(2));
                vault = Open();
                await vault.ConflictRestore;
            }

            _fileSystem.BeforeNextWrite = () => _time.Advance(TimeSpan.FromMinutes(2));
            await (path == "orphan" ? vault.SaveItemCommand.ExecuteAsync(null) : AnswerAsync(vault, path));
            await WaitUntilAsync(() => !_session.IsOpen);
            Assert.Empty(_alerts.Calls);
            Assert.False(_drafts.HasAny);

            await Open().NotesRestore;

            var alert = Assert.Single(_alerts.Calls);
            Assert.Equal("Conflict_NotesTitle", alert.Title);
            Assert.Equal("Conflict_NoteEditedOnBothSides", alert.Message);

            await Open().NotesRestore;

            Assert.Single(_alerts.Calls);
        }

        // ---- salvar sem mudar nada --------------------------------------------------------------------------

        [Theory]
        [InlineData(true, "Conflict_SettingsUnopenableMessage")]
        [InlineData(false, "Conflict_SettingsUnreadableMessage")]
        public async Task SavingWithoutChangesSaysWhenTheirFileCouldNotBeLoaded(bool isCut, string message)
        {
            var vault = Open();
            vault.EditItemCommand.Execute(Item(vault, "Banco"));
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            if (isCut)
                File.WriteAllBytes(_path, Bytes()[..40]);
            else
                _fileSystem.AfterNextRead = () => _fileSystem.FailReads = true;

            var theirs = Bytes();

            await vault.SaveItemCommand.ExecuteAsync(null);

            Assert.Equal(message, Assert.Single(_toasts));
            Assert.False(vault.Conflict.IsOpen);
            Assert.Equal(theirs, Bytes());
            Assert.Equal(2, vault.Items.Count);
        }

        // ---- apoio --------------------------------------------------------------------------------

        private string PathOf(string name) => Path.Combine(_folder, name);

        // O que o app aberto agora sabe dos arquivos: outro começa só com o que ficou no disco.
        private (FileSystemVaultBackupStore Backups, ProfileFileService Files) StartServices()
        {
            var backups = new FileSystemVaultBackupStore(PathOf("backups"));
            return (backups, new ProfileFileService(new NoLegacyFiles(), new AesGcmFileCryptoService(), _fileSystem, backups));
        }

        private byte[] Bytes() => File.ReadAllBytes(_path);

        // Como o desbloqueio: sessão iniciada e um ViewModel novo.
        private VaultViewModel Open()
        {
            var opened = _files.Open(_path, FirstCode);
            _session.Start(opened.Profile.Settings, new PickedFile(_path, "cofre.GDSBX"));
            return Show(new Dictionary<string, object>
            {
                ["Profile"] = opened.Profile,
                ["Location"] = _path,
                ["Password"] = FirstCode,
                ["Signature"] = opened.Signature,
            });
        }

        private VaultViewModel Show(IDictionary<string, object> parameters)
        {
            var access = new VaultAccess(_files, _session, _incoming, _tracker);
            var vault = new VaultViewModel(
                new VaultInteractions(_clipboard, _alerts, new FakeAppLauncherService(), new FakeUiDispatcher()),
                access,
                _navigation,
                new VaultLifecycle(_session, _idleLock, _drafts),
                _localization,
                new ItemEditorViewModel(new PasswordGeneratorViewModel(_preferences, _localization), _localization),
                new VaultConflictViewModel(access, _fileSystem, _picker, _alerts, _idleLock, _time, _localization));
            vault.ToastRequested += (_, message) => _toasts.Add(message);
            vault.ApplyQueryAttributes(parameters);

            // O aviso de cópia sai pelo mesmo evento e não é o que se mede aqui.
            _toasts.Clear();
            return vault;
        }

        private async Task<VaultSettingsViewModel> OpenSettingsAsync(VaultViewModel vault)
        {
            await vault.OpenVaultSettingsCommand.ExecuteAsync(null);

            var biometric = new FakeBiometricUnlockService();
            var settings = new VaultSettingsViewModel(
                new VaultAccess(_files, _session, _incoming, _tracker),
                _picker,
                _navigation,
                new VaultProtectionServices(
                    biometric,
                    TestServices.OptIn(biometric, _alerts, _preferences, _localization),
                    new ScreenProtectionService(_preferences, new FakeScreenCaptureBlocker()),
                    new MasterPromptSchedule(_preferences),
                    _idleLock,
                    _time),
                TestServices.Backups(_backups, _idleLock, _localization),
                _alerts,
                _localization);
            settings.ApplyQueryAttributes(_navigation.NavigateToCalls[^1].Parameters!);
            return settings;
        }

        private void ThereChanges(Action<Profile> change, string? newCode = null)
        {
            var opened = _otherDevice.Open(_path, FirstCode);
            change(opened.Profile);
            _otherDevice.Save(_path, opened.Profile, newCode ?? FirstCode,
                new SaveOptions { ExpectedSignature = opened.Signature });
        }

        private Profile Stored(string? path = null, string code = FirstCode) => _otherDevice.Open(path ?? _path, code).Profile;

        private static byte[] Half(byte[] data) => data[..(data.Length / 2)];

        private static byte[] Whole(byte[] data) => data;

        private async Task AnswerAsync(VaultViewModel vault, string answer)
        {
            _alerts.ConfirmResult = true;
            _picker.PickSaveLocationResult = PathOf("meu.GDSBX");
            await (answer switch
            {
                "merge" => vault.Conflict.MergeCommand,
                "elsewhere" => vault.Conflict.SaveElsewhereCommand,
                _ => vault.Conflict.DiscardCommand,
            }).ExecuteAsync(null);
        }

        // Os backups abertos como cofres, com a senha de sempre.
        private List<Profile> BackedUp() => _backups.List().Select(b => _otherDevice.Open(b.Id, FirstCode).Profile).ToList();

        // Um arquivo no lugar da pasta: nenhum backup entra.
        private void BlockBackups()
        {
            if (Directory.Exists(PathOf("backups")))
                Directory.Move(PathOf("backups"), PathOf("backups-guardados"));

            File.WriteAllText(PathOf("backups"), string.Empty);
        }

        private void UnblockBackups()
        {
            File.Delete(PathOf("backups"));
            if (Directory.Exists(PathOf("backups-guardados")))
                Directory.Move(PathOf("backups-guardados"), PathOf("backups"));
        }

        private static SecretBox Box(string name) => new() { BoxName = name, Pass = "x" };

        private static SecretBox Find(Profile profile, string name) => profile.Boxes.Single(b => b.BoxName == name);

        private static IEnumerable<string> Names(Profile profile) => profile.Boxes.Select(b => b.BoxName).Order();

        private static SecretBoxItemViewModel Item(VaultViewModel vault, string name) =>
            vault.Items.Single(i => i.BoxName == name);

        private static async Task AddAsync(VaultViewModel vault, string name)
        {
            vault.AddNewItemCommand.Execute(null);
            vault.Editor.Name = name;
            vault.Editor.Password = "senha-nova";
            await vault.SaveItemCommand.ExecuteAsync(null);
        }

        private static async Task SetPasswordAsync(VaultViewModel vault, string item, string password)
        {
            vault.EditItemCommand.Execute(Item(vault, item));
            vault.Editor.Password = password;
            await vault.SaveItemCommand.ExecuteAsync(null);
        }

        private static async Task WaitUntilAsync(Func<bool> condition)
        {
            for (var i = 0; i < 500 && !condition(); i++)
                await Task.Delay(10);

            Assert.True(condition());
        }

        // Disco de verdade, com um gancho depois da leitura (o outro aparelho gravando no meio).
        private sealed class HookedFileSystem : IVaultFileSystem
        {
            private readonly LocalFileSystem _inner = new();

            public Action? AfterNextRead { get; set; }

            public Action? AfterEveryRead { get; set; }

            public bool FailWrites { get; set; }

            public bool FailReads { get; set; }

            // Só este arquivo não se deixa ler.
            public string? UnreadableFile { get; set; }

            // NextWriteLeaves só vale para este arquivo; null é qualquer um.
            public string? InterruptedFile { get; set; }

            public int ReadCount { get; private set; }

            public Action? BeforeNextWrite { get; set; }

            // O que a próxima gravação deixa no arquivo antes de dar erro.
            public Func<byte[], byte[]>? NextWriteLeaves { get; set; }

            // Roda com a próxima gravação pela metade no arquivo.
            public Action? HalfwayThroughNextWrite { get; set; }

            // Vale para qualquer endereço, inclusive a pasta do cofre.
            public Func<string, bool>? ExistsWhenUnreadable { get; set; }

            public bool Exists(string location) => ExistsWhenUnreadable?.Invoke(location) ?? _inner.Exists(location);

            public long? ReportedSize(string location) => _inner.ReportedSize(location);

            public DateTime? GetLastModifiedUtc(string location) => _inner.GetLastModifiedUtc(location);

            public byte[] ReadAllBytes(string location)
            {
                ReadCount++;
                if (FailReads || location == UnreadableFile)
                    throw new IOException("nuvem fora do ar");

                var bytes = _inner.ReadAllBytes(location);
                var once = AfterNextRead;
                AfterNextRead = null;
                once?.Invoke();
                AfterEveryRead?.Invoke();
                return bytes;
            }

            public byte[] ReadPrefix(string location, int maxBytes) => _inner.ReadPrefix(location, maxBytes);

            public void WriteAllBytes(string location, byte[] data)
            {
                if (FailWrites)
                    throw new IOException("disco cheio");

                var before = BeforeNextWrite;
                BeforeNextWrite = null;
                before?.Invoke();

                if (HalfwayThroughNextWrite is { } halfway)
                {
                    HalfwayThroughNextWrite = null;
                    _inner.WriteAllBytes(location, Half(data));
                    halfway();
                }

                if (NextWriteLeaves is { } leaves && (InterruptedFile is null || InterruptedFile == location))
                {
                    NextWriteLeaves = null;
                    _inner.WriteAllBytes(location, leaves(data));
                    throw new IOException("a gravação parou no meio");
                }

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
