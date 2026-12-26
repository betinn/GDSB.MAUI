using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;
using GDSB.Domain.Trash;
using GDSB.Infrastructure;
using GDSB.Infrastructure.Backup;
using GDSB.Infrastructure.Encryption.V2;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;
using Published = GDSB.Infrastructure.Tests.Published110;

namespace GDSB.MAUI.Tests
{
    // A Lixeira com criptografia, disco e backups de verdade, inclusive com a versão 1.1.0 e com outro
    // aparelho mexendo no mesmo arquivo.
    public sealed class VaultTrashEndToEndTests : IDisposable
    {
        private const string Code = "t7#Kq9-vRm2xWp4eLz";
        private const string Typed = "Zr8!mQ2-wLp6sDk9tH";

        private readonly string _folder = Directory.CreateTempSubdirectory("gdsb-trash-").FullName;
        private readonly FileSystemVaultBackupStore _backups;
        private readonly ProfileFileService _files;
        private readonly ProfileFileService _otherDevice;
        private readonly Published.ProfileFileService _published =
            new(new Published.AesGcmFileCryptoService(), new LocalFileSystem());

        private readonly FakeNavigationService _navigation = new();
        private readonly FakeFilePickerService _picker = new();
        private readonly FakeAlertService _alerts = new();
        private readonly FakePreferencesService _preferences = new();
        private readonly FakeLocalizationService _localization = new();
        private readonly FakeTimeProvider _time = new();
        private readonly VaultSessionService _session = new();
        private readonly EditorDraftStore _drafts = new();
        private readonly IdleLockService _idleLock;
        private readonly string _path;

        public VaultTrashEndToEndTests()
        {
            _backups = new FileSystemVaultBackupStore(PathOf("backups"), () => Now);
            _files = Files(_backups);
            _otherDevice = Files(new FileSystemVaultBackupStore(PathOf("outro-aparelho")));
            _idleLock = TestServices.IdleLock(_session, _navigation, _time);
            _path = PathOf("cofre.GDSBX");

            var profile = new Profile { Nome = "Cofre da Maria" };
            foreach (var name in new[] { "Banco", "Email", "Spotify" })
                profile.Boxes.Add(new SecretBox { BoxName = name, User = "maria", Pass = $"senha {name}" });
            _files.Save(_path, profile, Code, SaveOptions.NewFile);
        }

        public void Dispose()
        {
            _idleLock.Dispose();
            Directory.Delete(_folder, recursive: true);
        }

        private static ProfileFileService Files(IVaultBackupStore backups) =>
            new(new NoLegacyFiles(), new AesGcmFileCryptoService(), new LocalFileSystem(), backups);

        private string PathOf(string name) => Path.Combine(_folder, name);

        private DateTime Now => _time.GetUtcNow().UtcDateTime;

        // Como o desbloqueio: sessão iniciada e um ViewModel novo.
        private VaultViewModel Open()
        {
            var opened = _files.Open(_path, Code);
            _session.Start(opened.Profile.Settings, new PickedFile(_path, "cofre.GDSBX"));
            var access = new VaultAccess(
                _files, _session, new IncomingVaultFileService(), new ExternalCopyTracker(_preferences));
            var vault = new VaultViewModel(
                new VaultInteractions(
                    new FakeClipboardService(), _alerts, new FakeAppLauncherService(), new FakeUiDispatcher()),
                access,
                _navigation,
                new VaultLifecycle(_session, _idleLock, _drafts),
                _localization,
                new ItemEditorViewModel(new PasswordGeneratorViewModel(_preferences, _localization), _localization),
                new VaultConflictViewModel(
                    access, new LocalFileSystem(), _picker, _alerts, _idleLock, _time, _localization));
            vault.ApplyQueryAttributes(new Dictionary<string, object>
            {
                ["Profile"] = opened.Profile,
                ["Location"] = _path,
                ["Password"] = Code,
                ["Signature"] = opened.Signature,
            });
            return vault;
        }

        private void ThereChanges(Action<Profile> change)
        {
            var opened = _otherDevice.Open(_path, Code);
            change(opened.Profile);
            _otherDevice.Save(_path, opened.Profile, Code, new SaveOptions { ExpectedSignature = opened.Signature });
        }

        private Profile Stored(string? path = null) => _otherDevice.Open(path ?? _path, Code).Profile;

        private static SecretBox Find(Profile profile, string name) => profile.Boxes.Single(b => b.BoxName == name);

        private static string[] Names(IEnumerable<SecretBox> boxes) => boxes.Select(b => b.BoxName).Order().ToArray();

        private static SecretBoxItemViewModel Item(VaultViewModel vault, string name) =>
            vault.Items.Single(i => i.BoxName == name);

        private static TrashItemViewModel Trashed(VaultViewModel vault, string name) =>
            vault.TrashItems.Single(i => i.Name == name);

        private static Task DeleteAsync(VaultViewModel vault, string name) =>
            vault.DeleteItemCommand.ExecuteAsync(Item(vault, name));

        private static async Task SetUserAsync(VaultViewModel vault, string item, string user)
        {
            vault.EditItemCommand.Execute(Item(vault, item));
            vault.Editor.User = user;
            await vault.SaveItemCommand.ExecuteAsync(null);
        }

        private static void Type(VaultViewModel vault, string item)
        {
            vault.EditItemCommand.Execute(Item(vault, item));
            vault.Editor.Password = Typed;
        }

        // Os backups que ainda têm o item, na Lixeira ou não.
        private int BackupsWith(string name) => BackedUp().Count(p => p.Boxes.Exists(b => b.BoxName == name));

        private List<Profile> BackedUp()
        {
            var copy = PathOf("conferir.GDSBX");
            return _backups.List().Select(backup =>
            {
                File.WriteAllBytes(copy, _backups.Read(backup));
                return Files(new FakeVaultBackupStore()).Open(copy, Code).Profile;
            }).ToList();
        }

        // Uma edição por dia, até a retenção estar cheia. Devolve o cofre aberto no dia seguinte.
        private async Task<VaultViewModel> OpenWithFullHistoryAsync(int retention)
        {
            ThereChanges(p => p.Settings.BackupRetentionCount = retention);
            for (var day = 0; day <= retention; day++)
            {
                await SetUserAsync(Open(), "Banco", $"dia {day}");
                _time.Jump(TimeSpan.FromDays(1));
            }

            Assert.Equal(retention, _backups.List().Count);
            return Open();
        }

        private int BackupsBefore(DateTime moment) => _backups.List().Count(b => b.CreatedAtUtc < moment);

        private async Task RestoreNewestBackupOverTheVaultAsync()
        {
            _picker.PickSaveLocationResult = _path;
            var recovery = new BackupRecoveryViewModel(
                new VaultAccess(_files, _session, new IncomingVaultFileService(), new ExternalCopyTracker(_preferences)),
                _backups,
                _picker,
                _navigation,
                _idleLock,
                _time,
                _localization);
            recovery.Initialize();
            recovery.BeginRestoreCommand.Execute(recovery.Backups[0]);
            recovery.RestorePassword = Code;
            await recovery.ConfirmRestoreCommand.ExecuteAsync(null);
            Assert.Null(recovery.RestoreErrorMessage);
        }

        // ---- um aparelho -------------------------------------------------------------------------

        [Fact]
        public async Task ADeletedItemCanBeRestoredAfterClosingAndReopeningTheVault()
        {
            await DeleteAsync(Open(), "Spotify");
            Assert.Equal(Now, Find(Stored(), "Spotify").ExcluidoEm);

            var again = Open();
            Assert.DoesNotContain(again.Items, i => i.BoxName == "Spotify");
            await Trashed(again, "Spotify").RestoreCommand.ExecuteAsync(null);

            var last = Open();
            Assert.Equal("senha Spotify", Item(last, "Spotify").Pass);
            Assert.False(last.HasTrash);
        }

        [Fact]
        public async Task AnExpiredItemLeavesOnTheNextSaveAndABackupStillHasIt()
        {
            await DeleteAsync(Open(), "Spotify");
            _time.Jump(TimeSpan.FromDays(31));

            var vault = Open();
            await vault.ToggleFavoriteCommand.ExecuteAsync(Item(vault, "Banco"));
            Assert.Contains("Spotify", Names(Stored().Boxes));

            // Várias gravações seguidas não substituem a cópia feita antes de apagar.
            await SetUserAsync(vault, "Banco", "joana");
            Assert.DoesNotContain("Spotify", Names(Stored().Boxes));
            var kept = BackupsWith("Spotify");
            await SetUserAsync(vault, "Banco", "ana");
            await SetUserAsync(vault, "Email", "bia");

            Assert.True(kept > 0);
            Assert.Equal(kept, BackupsWith("Spotify"));
        }

        [Fact]
        public async Task EmptyingTheTrashLeavesABackupThatStillHasEveryItem()
        {
            var vault = Open();
            await DeleteAsync(vault, "Spotify");
            await DeleteAsync(vault, "Email");
            _alerts.ConfirmResult = true;

            await vault.EmptyTrashCommand.ExecuteAsync(null);

            Assert.Equal(["Banco"], Names(Stored().Boxes));
            Assert.True(BackupsWith("Spotify") > 0);
            Assert.True(BackupsWith("Email") > 0);
        }

        [Fact]
        public async Task TheVersionRightBeforeTheFirstDeleteStaysInTheBackupsAndOpensInThe110()
        {
            var vault = Open();
            await SetUserAsync(vault, "Banco", "joana");
            await SetUserAsync(vault, "Banco", "ana");
            await DeleteAsync(vault, "Spotify");
            await SetUserAsync(vault, "Banco", "bia");
            await SetUserAsync(vault, "Banco", "lia");

            var copy = PathOf("backup.GDSBX");
            var before = Assert.Single(_backups.List(), backup =>
            {
                File.WriteAllBytes(copy, _backups.Read(backup));
                var boxes = Stored(copy).Boxes;
                return boxes.TrueForAll(b => b.ExcluidoEm is null) && boxes.Exists(b => b.User == "ana");
            });

            File.WriteAllBytes(copy, _backups.Read(before));
            var old = _published.Open(copy, Code);
            Assert.Equal(["Banco", "Email", "Spotify"], old.Boxes.Select(b => b.BoxName));
            Assert.Equal("ana", old.Boxes[0].User);
        }

        // Saem três dos dias anteriores: um pelo backup próprio e dois pelo começo e pelo fim da rajada.
        // Sem reaproveitar o backup próprio, cada exclusão levaria mais um.
        [Theory]
        [InlineData(5)]
        [InlineData(10)]
        public async Task ErasingTenItemsOneByOneKeepsTheBackupsOfTheOtherDays(int retention)
        {
            var names = Enumerable.Range(0, 10).Select(i => $"Antigo {i}").ToList();
            ThereChanges(p => p.Boxes.AddRange(names.Select(name =>
                new SecretBox { BoxName = name, Pass = $"senha {name}", ExcluidoEm = Now })));
            var vault = await OpenWithFullHistoryAsync(retention);
            var today = Now;
            _alerts.ConfirmResult = true;

            foreach (var name in names)
            {
                await Trashed(vault, name).DeleteForeverCommand.ExecuteAsync(null);
                _time.Jump(TimeSpan.FromMinutes(1));
            }

            Assert.Equal(["Banco", "Email", "Spotify"], Names(Stored().Boxes));
            Assert.Equal(retention - 3, BackupsBefore(today));
            Assert.All(names, name => Assert.True(BackedUp().Exists(p =>
                p.Settings.BackupRetentionCount == retention && p.Boxes.Exists(b => b.Pass == $"senha {name}"))));
        }

        [Theory]
        [InlineData(5)]
        [InlineData(10)]
        public async Task DeletingAndUndoingTenTimesKeepsTheBackupsOfTheOtherDays(int retention)
        {
            var vault = await OpenWithFullHistoryAsync(retention);
            var today = Now;

            for (var i = 0; i < 10; i++)
            {
                await DeleteAsync(vault, "Spotify");
                await vault.TrashNotice.UndoCommand.ExecuteAsync(null);
                _time.Jump(TimeSpan.FromMinutes(1));
            }

            Assert.False(vault.HasTrash);
            Assert.Equal(retention - 3, BackupsBefore(today));
        }

        // Marca de um aparelho com o relógio atrasado: a Lixeira ainda não existia naquele dia.
        [Fact]
        public async Task ADateFromBeforeTheTrashExistedNeverErasesTheItem()
        {
            ThereChanges(p => Find(p, "Spotify").ExcluidoEm = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc));

            await SetUserAsync(Open(), "Banco", "joana");

            Assert.Equal(["Spotify"], Names(VaultTrash.Trashed(Stored().Boxes)));
        }

        [Fact]
        public async Task WhatWasExpiredInARestoredBackupGetsTheWholePeriodAgain()
        {
            await DeleteAsync(Open(), "Spotify");
            _time.Jump(TimeSpan.FromDays(20));
            await DeleteAsync(Open(), "Email");
            var emailDeletedAt = Now;
            _time.Jump(TimeSpan.FromDays(15));
            await SetUserAsync(Open(), "Banco", "joana");
            Assert.DoesNotContain("Spotify", Names(Stored().Boxes));

            await RestoreNewestBackupOverTheVaultAsync();
            await SetUserAsync(Open(), "Banco", "ana");

            Assert.Equal(["Email", "Spotify"], Names(VaultTrash.Trashed(Stored().Boxes)));
            Assert.Equal(Now, Find(Stored(), "Spotify").ExcluidoEm);
            Assert.Equal(emailDeletedAt, Find(Stored(), "Email").ExcluidoEm);
        }

        // Quem ainda usa a 1.1.0 abre e grava o mesmo arquivo: pode perder a Lixeira, nunca um item vivo.
        [Fact]
        public async Task TheVersion110OpensAndSavesTheVaultWithoutLosingALiveItem()
        {
            await DeleteAsync(Open(), "Spotify");

            var old = _published.Open(_path, Code);
            Assert.Equal(["Banco", "Email", "Spotify"], old.Boxes.Select(b => b.BoxName));
            old.Boxes.Single(b => b.BoxName == "Banco").User = "joana";
            _published.Save(_path, old, Code);

            var again = Open();
            Assert.Equal("joana", Item(again, "Banco").User);
            Assert.Equal("senha Email", Item(again, "Email").Pass);
            Assert.Equal("senha Spotify", Item(again, "Spotify").Pass);
        }

        // ---- dois aparelhos ----------------------------------------------------------------------

        [Fact]
        public async Task DeletingAfterTheFileChangedOutsideAsksAndMergingKeepsTheUndo()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(new SecretBox { BoxName = "Mercado", Pass = "x" }));

            await DeleteAsync(vault, "Spotify");

            Assert.True(vault.Conflict.IsOpen);
            Assert.False(vault.TrashNotice.IsVisible);
            Assert.Equal(new ConflictChange("Spotify", "Trash_ChangeMoved"), Assert.Single(vault.Conflict.Changes));

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Equal(["Spotify"], Names(VaultTrash.Trashed(Stored().Boxes)));
            Assert.Contains(vault.Items, i => i.BoxName == "Mercado");
            Assert.True(vault.TrashNotice.IsVisible);

            await vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            Assert.Equal(["Banco", "Email", "Mercado", "Spotify"], Names(VaultTrash.Live(Stored().Boxes)));
        }

        [Fact]
        public async Task MergingADeleteMadeInTheEditorClosesItAndTheUndoBringsBackWhatWasTyped()
        {
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(new SecretBox { BoxName = "Mercado", Pass = "x" }));
            Type(vault, "Spotify");
            await vault.DeleteItemCommand.ExecuteAsync(null);

            await vault.Conflict.MergeCommand.ExecuteAsync(null);
            Assert.False(vault.IsEditingItem);

            await vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            Assert.True(vault.IsEditingItem);
            Assert.Equal(Typed, vault.Editor.Password);
        }

        [Fact]
        public async Task ADeleteTheMergeRefusedOffersNoUndoAndKeepsTheEditorOpen()
        {
            var vault = Open();
            ThereChanges(p => Find(p, "Spotify").User = "de lá");
            Type(vault, "Spotify");
            await vault.DeleteItemCommand.ExecuteAsync(null);

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.False(VaultTrash.IsInTrash(Find(Stored(), "Spotify")));
            Assert.False(vault.TrashNotice.IsVisible);
            Assert.True(vault.IsEditingItem);
            Assert.Equal(Typed, vault.Editor.Password);
        }

        [Fact]
        public async Task AnUndoRefusedByAChangedFileIsMergedAndKeepsWhatWasTyped()
        {
            var vault = Open();
            Type(vault, "Spotify");
            await vault.DeleteItemCommand.ExecuteAsync(null);
            ThereChanges(p => p.Boxes.Add(new SecretBox { BoxName = "Mercado", Pass = "x" }));

            await vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            Assert.Equal(new ConflictChange("Spotify", "Trash_ChangeRestored"), Assert.Single(vault.Conflict.Changes));
            Assert.False(vault.TrashNotice.IsVisible);

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Equal(["Banco", "Email", "Mercado", "Spotify"], Names(VaultTrash.Live(Stored().Boxes)));
            Assert.True(vault.IsEditingItem);
            await vault.SaveItemCommand.ExecuteAsync(null);
            Assert.Equal(Typed, Find(Stored(), "Spotify").Pass);
            Assert.Equal(4, Stored().Boxes.Count);
        }

        [Fact]
        public async Task LockingWithARefusedUndoOpenLosesNeitherTheItemNorWhatWasTyped()
        {
            var vault = Open();
            Type(vault, "Spotify");
            await vault.DeleteItemCommand.ExecuteAsync(null);
            ThereChanges(p => p.Boxes.Add(new SecretBox { BoxName = "Mercado", Pass = "x" }));
            await vault.TrashNotice.UndoCommand.ExecuteAsync(null);

            await _idleLock.OnWindowCreatedAsync();
            var again = Open();
            await again.ConflictRestore;
            Assert.True(again.Conflict.IsOpen);
            await again.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.False(VaultTrash.IsInTrash(Find(Stored(), "Spotify")));
            Assert.Equal(Typed, again.Editor.Password);
            await again.SaveItemCommand.ExecuteAsync(null);
            Assert.Equal(Typed, Find(Stored(), "Spotify").Pass);
        }

        // O que venceu não foi pedido: não aparece no aviso nem sai ao juntar.
        [Fact]
        public async Task DeletingForeverOverAChangedFileSaysSoAndLeavesTheExpiredOnesForLater()
        {
            ThereChanges(p =>
            {
                p.Boxes.Add(new SecretBox { BoxName = "Orkut", Pass = "x", ExcluidoEm = Now.AddDays(-40) });
                Find(p, "Spotify").ExcluidoEm = Now;
            });
            var vault = Open();
            ThereChanges(p => p.Boxes.Add(new SecretBox { BoxName = "Mercado", Pass = "x" }));
            _alerts.ConfirmResult = true;

            await Trashed(vault, "Spotify").DeleteForeverCommand.ExecuteAsync(null);

            Assert.Equal(new ConflictChange("Spotify", "Trash_ChangeDeletedForever"), Assert.Single(vault.Conflict.Changes));
            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.Equal(["Banco", "Email", "Mercado", "Orkut"], Names(Stored().Boxes));
            Assert.True(BackupsWith("Spotify") > 0);
        }

        [Fact]
        public async Task KeepingMineInAnotherFileTakesTheTrashAlong()
        {
            var vault = Open();
            await DeleteAsync(vault, "Email");
            ThereChanges(p => p.Boxes.Add(new SecretBox { BoxName = "Mercado", Pass = "x" }));
            await DeleteAsync(vault, "Spotify");
            _picker.PickSaveLocationResult = PathOf("meu.GDSBX");

            await vault.Conflict.SaveElsewhereCommand.ExecuteAsync(null);

            var mine = Stored(PathOf("meu.GDSBX")).Boxes;
            Assert.Equal(["Banco"], Names(VaultTrash.Live(mine)));
            Assert.Equal(["Email", "Spotify"], Names(VaultTrash.Trashed(mine)));
            Assert.Contains(vault.Items, i => i.BoxName == "Spotify");
        }

        [Fact]
        public async Task AnItemDeletedOnTheOtherDeviceLeavesTheScreenButNotWhatWasBeingTyped()
        {
            var vault = Open();
            vault.OpenEditorCommand.Execute(Item(vault, "Email"));
            ThereChanges(p => Find(p, "Email").ExcluidoEm = Now);
            await vault.CheckOutsideChangeAsync();
            Assert.False(vault.ShowItemEditor);

            Type(vault, "Spotify");
            ThereChanges(p => Find(p, "Spotify").ExcluidoEm = Now);
            await vault.CheckOutsideChangeAsync();

            Assert.Equal(2, vault.TrashCount);
            Assert.True(vault.IsEditingItem);
            Assert.False(vault.ShowItemActions);
            await vault.SaveItemCommand.ExecuteAsync(null);
            Assert.Equal(Typed, Find(Stored(), "SpotifyConflict_ThisDeviceSuffix").Pass);
            Assert.Equal("senha Spotify", Find(Stored(), "Spotify").Pass);
        }

        // Vencido lá, a próxima gravação o apagaria: a versão daqui vai antes para os backups.
        [Theory]
        [InlineData(29, "Conflict_ReloadedToast")]
        [InlineData(30, "Conflict_ReloadedKeptToast")]
        public async Task AnItemAliveHereAndExpiredThereCountsAsALoss(int daysAgo, string toast)
        {
            var vault = Open();
            var toasts = new List<string>();
            vault.ToastRequested += (_, message) => toasts.Add(message);
            ThereChanges(p => Find(p, "Spotify").ExcluidoEm = Now.AddDays(-daysAgo));

            await vault.CheckOutsideChangeAsync();

            Assert.Equal(toast, Assert.Single(toasts));
            Assert.Equal(daysAgo == 30, BackedUp().Exists(p => !VaultTrash.IsInTrash(Find(p, "Spotify"))));
        }

        private sealed class NoLegacyFiles : IFileDecryptionService
        {
            public Profile GetProfileDecrypted(string content, string password) =>
                throw new InvalidOperationException("Os cofres deste teste já nascem no formato atual.");
        }
    }
}
