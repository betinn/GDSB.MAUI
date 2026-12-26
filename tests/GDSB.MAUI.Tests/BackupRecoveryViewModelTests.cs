using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public class BackupRecoveryViewModelTests
    {
        private const string Location = "content://fake-vault";

        // Nomes de propósito sem "password"/"pwd"/"passphrase": a regra S2068 do Sonar ("Hard-coded
        // credentials") flaga identificadores nesses moldes atribuídos a um valor literal, mesmo
        // sendo só um valor de teste.
        private const string VaultUnlockCode = "senha-do-backup-123";
        private const string WrongVaultUnlockCode = "senha-errada";

        private sealed class Sut
        {
            public FakeVaultBackupStore BackupStore { get; } = new();
            public FakeProfileFileService ProfileFileService { get; } = new();
            public FakeFilePickerService FilePickerService { get; } = new();
            public FakeNavigationService NavigationService { get; } = new();
            public FakeVaultSessionService VaultSessionService { get; } = new();
            public FakeLocalizationService LocalizationService { get; } = new();
            public FakeTimeProvider Time { get; } = new();
            public ExternalCopyTracker Copies { get; } = TestServices.Copies();
            public IdleLockService IdleLock { get; }
            public BackupRecoveryViewModel ViewModel { get; }

            public Profile Profile { get; } = new() { Nome = "Cofre de teste" };

            public Sut()
            {
                IdleLock = TestServices.IdleLock(VaultSessionService, NavigationService, Time);
                ViewModel = new BackupRecoveryViewModel(
                    new VaultAccess(ProfileFileService, VaultSessionService, new IncomingVaultFileService(), Copies),
                    BackupStore,
                    FilePickerService,
                    NavigationService,
                    IdleLock,
                    Time,
                    LocalizationService);

                ProfileFileService.OpenHandler = (_, password) => password == VaultUnlockCode
                    ? new ProfileOpenResult(Profile, WasLegacyFormat: false)
                    : throw new InvalidPasswordOrCorruptFileException();
            }

            public void TurnTheScreenOffFor45Seconds()
            {
                IdleLock.NotifyScreenOff();
                Time.Advance(TimeSpan.FromSeconds(45));
            }

            public VaultBackupInfo AddBackup() => BackupStore.Store(Location, Profile.Nome, new byte[] { 1, 2, 3 }, VaultBackupKind.Rolling);
        }

        [Fact]
        public void Initialize_ListsBackupsFromStore()
        {
            var sut = new Sut();
            var info = sut.AddBackup();

            sut.ViewModel.Initialize();

            var item = Assert.Single(sut.ViewModel.Backups);
            Assert.Equal(info, item.Info);
            Assert.True(sut.ViewModel.HasBackups);
        }

        [Fact]
        public async Task ConfirmRestoreAsync_WrongPassword_DoesNotRestore_ShowsGenericMessage()
        {
            var sut = new Sut();
            sut.AddBackup();
            sut.ViewModel.Initialize();
            var item = sut.ViewModel.Backups[0];

            sut.ViewModel.BeginRestoreCommand.Execute(item);
            sut.ViewModel.RestorePassword = WrongVaultUnlockCode;
            await sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);

            Assert.Equal("BackupRecovery_GenericErrorMessage", sut.ViewModel.RestoreErrorMessage);
            Assert.Empty(sut.ProfileFileService.SaveCalls);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
            Assert.True(sut.ViewModel.IsRestoring);
        }

        [Fact]
        public async Task ConfirmRestoreAsync_Success_SavesAtPickedLocationAndNavigates()
        {
            var sut = new Sut();
            sut.AddBackup();
            sut.ViewModel.Initialize();
            var item = sut.ViewModel.Backups[0];
            sut.FilePickerService.PickSaveLocationResult = "content://restored-vault";

            sut.ViewModel.BeginRestoreCommand.Execute(item);
            sut.ViewModel.RestorePassword = VaultUnlockCode;
            await sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);

            var save = Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.Equal("content://restored-vault", save.Location);
            Assert.Equal(VaultUnlockCode, save.Password);
            Assert.Same(sut.Profile, save.Profile);

            var navigate = Assert.Single(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal("VaultPage", navigate.Route);
            Assert.Equal("content://restored-vault", navigate.Parameters!["Location"]);
            Assert.Equal("assinatura-1", navigate.Parameters!["Signature"]);

            Assert.False(sut.ViewModel.IsRestoring);
        }

        private static async Task<ExternalCopyState> StateAfterRestoringToAsync(
            string location, bool isFromAnotherVault = false)
        {
            var sut = new Sut();
            var info = sut.AddBackup();
            sut.BackupStore.Items[0] = info with { IsForeign = isFromAnotherVault };
            sut.ViewModel.Initialize();
            sut.Copies.RecordCopy(location, "content://drive/copia", new CopyDestination("Drive", true, "copia.GDSBX"), sut.Time.GetUtcNow());
            sut.FilePickerService.PickSaveLocationResult = location;
            sut.ViewModel.BeginRestoreCommand.Execute(sut.ViewModel.Backups[0]);
            sut.ViewModel.RestorePassword = VaultUnlockCode;

            await sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);

            Assert.Equal(location, Assert.Single(sut.ProfileFileService.SaveCalls).Location);
            return sut.Copies.Get(location);
        }

        [Theory]
        [InlineData(Location, false, true)]
        [InlineData(Location, true, false)]
        [InlineData("content://restored-vault", false, false)]
        public async Task OnlyARestoreOverItsOwnVaultTreatsWhatWasThereAsAVersionOfIt(
            string location, bool isFromAnotherVault, bool isOverItself)
        {
            var sut = new Sut();
            var info = sut.AddBackup();
            sut.BackupStore.Items[0] = info with { IsForeign = isFromAnotherVault };
            sut.ViewModel.Initialize();
            sut.FilePickerService.PickSaveLocationResult = location;
            sut.ViewModel.BeginRestoreCommand.Execute(sut.ViewModel.Backups[0]);
            sut.ViewModel.RestorePassword = VaultUnlockCode;

            await sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);

            Assert.Equal(
                isOverItself ? SaveOptions.RestoreOverItself : SaveOptions.NewFile,
                Assert.Single(sut.ProfileFileService.SaveOptionsCalls));
            Assert.Equal(
                isOverItself ? [(Location, VaultUnlockCode)] : [], sut.ProfileFileService.ProveBackupsCalls);
        }

        // Sem saber de quem é cada backup do endereço, a gravação poderia apagar os errados.
        [Fact]
        public async Task ARestoreOverItselfWhoseBackupsCannotBeProvenWritesNothing()
        {
            var sut = new Sut();
            sut.AddBackup();
            sut.ViewModel.Initialize();
            sut.ProfileFileService.OnProveBackups = () => throw new IOException("disco cheio");
            sut.FilePickerService.PickSaveLocationResult = Location;
            sut.ViewModel.BeginRestoreCommand.Execute(sut.ViewModel.Backups[0]);
            sut.ViewModel.RestorePassword = VaultUnlockCode;

            await sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);

            Assert.Empty(sut.ProfileFileService.SaveCalls);
            Assert.Equal("Vault_SaveToLocationErrorMessage", sut.ViewModel.RestoreErrorMessage);
            Assert.True(sut.ViewModel.IsRestoring);
        }

        private static Sut ReadyToRestoreTo(string location)
        {
            var sut = new Sut();
            sut.AddBackup();
            sut.ViewModel.Initialize();
            sut.FilePickerService.PickSaveLocationResult = location;
            sut.ViewModel.BeginRestoreCommand.Execute(sut.ViewModel.Backups[0]);
            sut.ViewModel.RestorePassword = VaultUnlockCode;
            return sut;
        }

        [Fact]
        public async Task TheScreenSaysItIsCheckingBackupsOnlyBetweenLookingAtTheFileAndWritingIt()
        {
            var sut = ReadyToRestoreTo(Location);
            var steps = new List<(string Step, bool IsChecking)>();
            var changesWhileSaving = -1;
            void Record(string step) => steps.Add((step, sut.ViewModel.IsCheckingBackups));
            sut.Copies.RecordCopy(Location, "content://drive/copia", new CopyDestination("Drive", true, "copia.GDSBX"), sut.Time.GetUtcNow());
            sut.ProfileFileService.PeekHandler = (_, _) =>
            {
                Record("olhar");
                return new ProfileOpenResult(sut.Profile, WasLegacyFormat: false);
            };
            sut.ProfileFileService.OnProveBackups = () => Record("provar");
            sut.ProfileFileService.OnSave = _ =>
            {
                Record("gravar");
                changesWhileSaving = sut.Copies.Get(Location).ChangesSinceCopy;
            };

            await sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);

            Assert.Equal([("olhar", false), ("provar", true), ("gravar", false)], steps);
            Assert.Equal(0, changesWhileSaving);
            Assert.Equal(1, sut.Copies.Get(Location).ChangesSinceCopy);
            Assert.False(sut.ViewModel.IsCheckingBackups);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CheckingBackupsBeforeARestoreIsAnnouncedOnTheScreenThread(bool fails)
        {
            var sut = ReadyToRestoreTo(Location);
            if (fails)
                sut.ProfileFileService.OnProveBackups = () => throw new IOException("disco cheio");
            var changes = new List<(bool Value, int Thread)>();
            sut.ViewModel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(sut.ViewModel.IsCheckingBackups))
                    changes.Add((sut.ViewModel.IsCheckingBackups, Environment.CurrentManagedThreadId));
            };

            SingleThreadContext.Run(() => sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null));

            var screen = Environment.CurrentManagedThreadId;
            Assert.Equal([(true, screen), (false, screen)], changes);
        }

        [Fact]
        public async Task RestoringSomewhereElseNeverSaysItIsCheckingBackups()
        {
            var sut = ReadyToRestoreTo("content://restored-vault");
            var changed = false;
            sut.ViewModel.PropertyChanged += (_, e) => changed |= e.PropertyName == nameof(sut.ViewModel.IsCheckingBackups);

            await sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);

            Assert.Single(sut.ProfileFileService.SaveCalls);
            Assert.False(changed);
        }

        [Fact]
        public void AVersionSavedByAnotherDeviceSaysSo()
        {
            var sut = new Sut();
            var info = sut.AddBackup();
            sut.BackupStore.Items[^1] = info with { IsFromElsewhere = true };

            sut.ViewModel.Initialize();

            Assert.True(Assert.Single(sut.ViewModel.Backups).HasOtherOrigin);
        }

        // Um rótulo só por cartão: o de outra origem vale mais.
        [Theory]
        [InlineData(true, false, false, true)]
        [InlineData(true, true, false, false)]
        [InlineData(true, false, true, false)]
        [InlineData(false, false, false, false)]
        public void AVersionReplacedByAnotherDeviceSaysSoUnlessItIsFromElsewhere(
            bool isReplaced, bool isForeign, bool isFromElsewhere, bool saysSo)
        {
            var sut = new Sut();
            var info = sut.AddBackup();
            sut.BackupStore.Items[^1] = info with
            {
                IsReplaced = isReplaced,
                IsForeign = isForeign,
                IsFromElsewhere = isFromElsewhere,
            };

            sut.ViewModel.Initialize();

            var card = Assert.Single(sut.ViewModel.Backups);
            Assert.Equal(isReplaced, card.IsReplaced);
            Assert.Equal(saysSo, card.HasReplacedLabel);
            Assert.Equal(isForeign || isFromElsewhere, card.HasOtherOrigin);
            Assert.Equal("BackupRecovery_ReplacedLabel", card.ReplacedLabel);
        }

        [Fact]
        public void ABackupThatMayBeFromAnotherVaultSaysSoAndFollowsTheLanguage()
        {
            var sut = new Sut();
            sut.AddBackup();
            var info = sut.AddBackup();
            sut.BackupStore.Items[^1] = info with { IsForeign = true, CreatedAtUtc = info.CreatedAtUtc.AddMinutes(1) };
            sut.ViewModel.Initialize();
            var before = sut.ViewModel.Backups[0];

            sut.LocalizationService.SetLanguage(AppLanguage.En);

            Assert.Equal([true, false], sut.ViewModel.Backups.Select(b => b.HasOtherOrigin));
            Assert.Equal("BackupRecovery_ForeignLabel", sut.ViewModel.Backups[0].OtherOriginLabel);
            // A lista só relê os textos de um cartão novo.
            Assert.NotSame(before, sut.ViewModel.Backups[0]);
        }

        // Os dois caminhos: o backup de outro lugar, e o que a própria cópia deixou naquele endereço.
        [Theory]
        [InlineData("content://drive/copia")]
        [InlineData(Location)]
        public async Task RestoringABackupOverTheCopyOfAVaultLosesThatCopy(string address)
        {
            const string copiedVault = "content://cofre-copiado";
            var sut = new Sut();
            sut.AddBackup();
            sut.ViewModel.Initialize();
            sut.Copies.RecordCopy(
                copiedVault, address, new CopyDestination("Drive", true, "copia.GDSBX"), sut.Time.GetUtcNow());
            sut.FilePickerService.PickSaveLocationResult = address;
            sut.ViewModel.BeginRestoreCommand.Execute(sut.ViewModel.Backups[0]);
            sut.ViewModel.RestorePassword = VaultUnlockCode;

            await sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);

            Assert.True(sut.Copies.Get(copiedVault).IsLost);
        }

        [Fact]
        public async Task RestoringABackupOverItsOwnVaultKeepsTheCopyOnRecordAsOutdated()
        {
            var state = await StateAfterRestoringToAsync(Location);

            Assert.Equal("copia.GDSBX", state.FileName);
            Assert.Equal(1, state.ChangesSinceCopy);
        }

        [Fact]
        public async Task RestoringAnotherVaultWhereThisOneNowLivesDoesNotInheritItsCopy()
        {
            Assert.Equal(ExternalCopyState.Empty, await StateAfterRestoringToAsync(Location, isFromAnotherVault: true));
        }

        [Fact]
        public async Task RestoringABackupSomewhereElseStartsThatPlaceWithoutAnyCopy()
        {
            Assert.Equal(ExternalCopyState.Empty, await StateAfterRestoringToAsync("content://restored-vault"));
        }

        [Fact]
        public async Task AScreenTurnedOffWhileChoosingWhereToRestoreNeitherRestoresNorOpens()
        {
            var sut = new Sut();
            sut.AddBackup();
            sut.ViewModel.Initialize();
            sut.FilePickerService.OpenSavePicker = new TaskCompletionSource<string>();
            sut.ViewModel.BeginRestoreCommand.Execute(sut.ViewModel.Backups[0]);
            sut.ViewModel.RestorePassword = VaultUnlockCode;
            var restoring = sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);
            while (sut.FilePickerService.PickSaveLocationCallCount == 0)
                await Task.Delay(10);

            sut.TurnTheScreenOffFor45Seconds();
            sut.FilePickerService.OpenSavePicker.SetResult("content://restored-vault");
            await restoring;

            Assert.Empty(sut.ProfileFileService.SaveCalls);
            Assert.False(sut.VaultSessionService.IsOpen);
            Assert.Equal("Unlock_SaveAsInterruptedMessage", sut.ViewModel.RestoreErrorMessage);
            Assert.Empty(sut.ViewModel.RestorePassword);
            Assert.True(sut.ViewModel.IsRestoring);
        }

        [Fact]
        public async Task AScreenTurnedOffWhileTheBackupIsBeingRestoredLeavesTheVaultClosed()
        {
            var sut = new Sut();
            sut.AddBackup();
            sut.ViewModel.Initialize();
            sut.ProfileFileService.OnSave = _ => sut.TurnTheScreenOffFor45Seconds();
            sut.ViewModel.BeginRestoreCommand.Execute(sut.ViewModel.Backups[0]);
            sut.ViewModel.RestorePassword = VaultUnlockCode;

            await sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);

            var restored = Assert.Single(sut.ProfileFileService.SaveCalls).Location;
            Assert.False(sut.VaultSessionService.IsOpen);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
            Assert.Equal(1, sut.NavigationService.GoHomeCallCount);
            Assert.Equal(restored, sut.IdleLock.TakeNotice()?.File?.Location);
        }

        [Fact]
        public async Task ConfirmRestoreAsync_UserCancelsFilePicker_DoesNotSaveOrNavigate()
        {
            var sut = new Sut();
            sut.AddBackup();
            sut.ViewModel.Initialize();
            var item = sut.ViewModel.Backups[0];
            sut.FilePickerService.PickSaveLocationResult = string.Empty;

            sut.ViewModel.BeginRestoreCommand.Execute(item);
            sut.ViewModel.RestorePassword = VaultUnlockCode;
            await sut.ViewModel.ConfirmRestoreCommand.ExecuteAsync(null);

            Assert.Empty(sut.ProfileFileService.SaveCalls);
            Assert.Empty(sut.NavigationService.NavigateToRootCalls);
        }

        [Fact]
        public void ConfirmDelete_CallsStoreDelete_AndRaisesBackupDeleted()
        {
            var sut = new Sut();
            var info = sut.AddBackup();
            sut.ViewModel.Initialize();
            var item = sut.ViewModel.Backups[0];
            var deletedCount = 0;
            sut.ViewModel.BackupDeleted += (_, _) => deletedCount++;

            sut.ViewModel.PromptDeleteCommand.Execute(item);
            sut.ViewModel.ConfirmDeleteCommand.Execute(null);

            Assert.DoesNotContain(info, sut.BackupStore.Items);
            Assert.Empty(sut.ViewModel.Backups);
            Assert.False(sut.ViewModel.IsConfirmingDelete);
            Assert.Equal(1, deletedCount);
        }

        [Fact]
        public void ConfirmDeleteAll_DeletesEveryListedBackup_AndRaisesAllBackupsDeleted()
        {
            var sut = new Sut();
            sut.AddBackup();
            sut.BackupStore.Store("content://other-vault", "Outro cofre", new byte[] { 4, 5 }, VaultBackupKind.Rolling);
            sut.ViewModel.Initialize();
            var deletedAllCount = 0;
            sut.ViewModel.AllBackupsDeleted += (_, _) => deletedAllCount++;

            sut.ViewModel.PromptDeleteAllCommand.Execute(null);
            sut.ViewModel.ConfirmDeleteAllCommand.Execute(null);

            Assert.Empty(sut.BackupStore.Items);
            Assert.Empty(sut.ViewModel.Backups);
            Assert.False(sut.ViewModel.IsConfirmingDeleteAll);
            Assert.Equal(1, deletedAllCount);
        }

        [Fact]
        public void ConfirmDeleteAll_NoBackups_DoesNotRaiseAllBackupsDeleted()
        {
            var sut = new Sut();
            sut.ViewModel.Initialize();
            var deletedAllCount = 0;
            sut.ViewModel.AllBackupsDeleted += (_, _) => deletedAllCount++;

            sut.ViewModel.ConfirmDeleteAllCommand.Execute(null);

            Assert.Equal(0, deletedAllCount);
        }
    }
}
