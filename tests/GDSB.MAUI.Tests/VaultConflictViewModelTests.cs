using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Merge;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // O que o aviso de arquivo mudado por fora diz, e quando a conferência não roda.
    public class VaultConflictViewModelTests
    {
        private const string Location = "content://fake-vault";

        private sealed class Sut
        {
            public FakeProfileFileService Files { get; } = new();
            public FakeVaultFileSystem FileSystem { get; } = new();
            public FakeAlertService Alerts { get; } = new();
            public FakeNavigationService Navigation { get; } = new();
            public FakeTimeProvider Time { get; } = new();

            // À parte: adiantar o relógio do aviso não pode bloquear o cofre.
            public FakeTimeProvider LockTime { get; } = new();
            public FakeLocalizationService Localization { get; } = new();
            public EditorDraftStore Drafts { get; } = new();
            public VaultSessionService Session { get; } = new();
            public IdleLockService IdleLock { get; }
            public VaultViewModel Vault { get; }
            public int SignatureReads { get; private set; }

            private readonly Profile _profile = new()
            {
                Nome = "Cofre",
                Boxes =
                [
                    new SecretBox { BoxName = "Banco", Url = "banco.com", User = "maria", Pass = "segredo-um", Obs = "agência 12" },
                ],
            };

            public Sut()
            {
                IdleLock = TestServices.IdleLock(Session, Navigation, LockTime);
                Files.OpenHandler = (_, _) => new ProfileOpenResult(Stored(), false, "de-fora");
                Files.ReadSignatureHandler = _ =>
                {
                    SignatureReads++;
                    return "de-fora";
                };

                var access = TestServices.Access(Files);
                var preferences = new FakePreferencesService();
                Vault = new VaultViewModel(
                    new VaultInteractions(new FakeClipboardService(), Alerts, new FakeAppLauncherService(), new FakeUiDispatcher()),
                    access,
                    Navigation,
                    new VaultLifecycle(Session, IdleLock, Drafts),
                    Localization,
                    new ItemEditorViewModel(new PasswordGeneratorViewModel(preferences, Localization), Localization),
                    new VaultConflictViewModel(access, FileSystem, new FakeFilePickerService(), Alerts, IdleLock, Time, Localization));
            }

            public VaultConflictViewModel Conflict => Vault.Conflict;

            public Sut Open()
            {
                Session.Start(new VaultSettings());
                Vault.ApplyQueryAttributes(new Dictionary<string, object>
                {
                    ["Profile"] = _profile,
                    ["Location"] = Location,
                    ["Password"] = "senha-do-cofre-123",
                    ["Signature"] = "lida",
                });
                return this;
            }

            // Editar e salvar com o arquivo mudado por fora.
            public async Task RefusedSaveAsync()
            {
                Files.SaveException = new VaultChangedOutsideException(Location);
                Vault.EditItemCommand.Execute(Vault.Items.Single(i => i.BoxName == "Banco"));
                Vault.Editor.User = "joana";
                await Vault.SaveItemCommand.ExecuteAsync(null);
                Files.SaveException = null;
            }

            public async Task RestoreAsync(params VaultChange[] changes)
            {
                Drafts.KeepPending(Location, changes);
                Open();
                await Vault.ConflictRestore;
            }

            public object[] ArgsOf(string key) => Localization.FormatCalls.Last(c => c.Key == key).Args;

            private static Profile Stored() => new()
            {
                Nome = "Cofre",
                Boxes = [new SecretBox { BoxName = "Banco", User = "outra", Pass = "de-fora" }],
            };
        }

        private static SecretBox Original() =>
            new() { BoxName = "Banco", Url = "banco.com", User = "maria", Pass = "segredo-um", Obs = "agência 12" };

        [Theory]
        [InlineData(30, "Conflict_SavedJustNow", null)]
        [InlineData(60, "Conflict_SavedMinuteAgo", null)]
        [InlineData(8 * 60, "Conflict_SavedMinutesAgo", 8)]
        [InlineData(60 * 60, "Conflict_SavedHourAgo", null)]
        [InlineData(5 * 60 * 60, "Conflict_SavedHoursAgo", 5)]
        [InlineData(24 * 60 * 60, "Conflict_SavedDayAgo", null)]
        [InlineData(48 * 60 * 60, "Conflict_SavedDaysAgo", 2)]
        public async Task TheMessageSaysHowLongAgoTheFileWasSaved(int seconds, string key, int? amount)
        {
            var sut = new Sut().Open();
            sut.Time.Advance(TimeSpan.FromDays(3));
            sut.FileSystem.LastModifiedUtc = sut.Time.GetUtcNow().UtcDateTime - TimeSpan.FromSeconds(seconds);

            await sut.RefusedSaveAsync();

            Assert.Equal($"{key} Conflict_PendingOne", sut.Conflict.MessageText);
            if (amount is { } expected)
                Assert.Equal(expected, Assert.Single(sut.ArgsOf(key)));
        }

        [Theory]
        [InlineData(null)]
        [InlineData(1)]
        [InlineData(-4 * 24 * 60)]
        public async Task ATimeThatCannotBeTrustedIsLeftOut(int? minutesFromNow)
        {
            var sut = new Sut().Open();
            sut.Time.Advance(TimeSpan.FromDays(3));
            sut.FileSystem.LastModifiedUtc = minutesFromNow is { } minutes
                ? sut.Time.GetUtcNow().UtcDateTime.AddMinutes(minutes)
                : null;

            await sut.RefusedSaveAsync();

            Assert.Equal("Conflict_SavedUnknownTime Conflict_PendingOne", sut.Conflict.MessageText);
        }

        [Fact]
        public async Task OneChangeHasItsOwnSentences()
        {
            var sut = new Sut().Open();

            await sut.RefusedSaveAsync();

            Assert.Equal("Conflict_Title", sut.Conflict.Title);
            Assert.Equal("Conflict_MergeSubtitleOne", sut.Conflict.MergeSubtitle);
            Assert.Equal("Conflict_DiscardButtonOne", sut.Conflict.DiscardText);

            await sut.Conflict.DiscardCommand.ExecuteAsync(null);

            Assert.Equal("Conflict_DiscardConfirmOne", Assert.Single(sut.Alerts.Confirmations).Message);
        }

        [Fact]
        public async Task SeveralChangesAreCounted()
        {
            var sut = new Sut();

            await sut.RestoreAsync(
                new VaultChange(null, new SecretBox { BoxName = "Mercado Livre", Pass = "x" }),
                new VaultChange(Original(), null));

            Assert.EndsWith("Conflict_PendingMany", sut.Conflict.MessageText);
            Assert.Equal("Conflict_MergeSubtitleMany", sut.Conflict.MergeSubtitle);
            Assert.Equal("Conflict_DiscardButtonMany", sut.Conflict.DiscardText);
            Assert.Equal(2, Assert.Single(sut.ArgsOf("Conflict_DiscardButtonMany")));
            Assert.Equal(
                [new ConflictChange("Mercado Livre", "Conflict_ChangeNewItem"), new ConflictChange("Banco", "Trash_ChangeDeletedForever")],
                sut.Conflict.Changes);
        }

        [Theory]
        [InlineData("pass", "Conflict_ChangePassword")]
        [InlineData("user", "Conflict_ChangeUser")]
        [InlineData("name", "Conflict_ChangeName")]
        [InlineData("url", "Conflict_ChangeUrl")]
        [InlineData("obs", "Conflict_ChangeNotes")]
        [InlineData("all", "Conflict_ChangePassword, Conflict_ChangeUser, Conflict_ChangeFavorite")]
        public async Task TheListSaysWhatChangedAndNeverTheValue(string field, string expected)
        {
            const string NewValue = "valor-que-não-aparece";
            var after = Original();
            switch (field)
            {
                case "pass": after.Pass = NewValue; break;
                case "user": after.User = NewValue; break;
                case "name": after.BoxName = "Outro nome"; break;
                case "url": after.Url = NewValue; break;
                case "obs": after.Obs = NewValue; break;
                default:
                    after.Pass = NewValue;
                    after.User = NewValue;
                    after.Favorito = true;
                    break;
            }

            var sut = new Sut();
            await sut.RestoreAsync(new VaultChange(Original(), after));

            var change = Assert.Single(sut.Conflict.Changes);
            Assert.Equal("Banco", change.Name);
            Assert.Equal(expected, change.Description);
            var shown = $"{sut.Conflict.MessageText} {change}";
            Assert.All(
                new[] { NewValue, "segredo-um", "maria", "banco.com", "agência" },
                value => Assert.DoesNotContain(value, shown));
        }

        [Fact]
        public async Task DiscardingWhileTheFileCannotBeReadStillDiscards()
        {
            var sut = new Sut().Open();
            await sut.RefusedSaveAsync();
            sut.Files.OpenHandler = (_, _) => throw new IOException("nuvem fora do ar");
            sut.Alerts.ConfirmResult = true;

            await sut.Conflict.DiscardCommand.ExecuteAsync(null);

            Assert.False(sut.Conflict.IsOpen);
            Assert.Equal("maria", Assert.Single(sut.Vault.Items).User);
            Assert.Equal(0, sut.Navigation.GoHomeCallCount);
            Assert.Null(sut.Drafts.Pending(Location));
        }

        [Fact]
        public async Task MergingWhileTheFileCannotBeReadKeepsTheDialogAndCanBeRetried()
        {
            var sut = new Sut().Open();
            await sut.RefusedSaveAsync();
            sut.Files.OpenHandler = (_, _) => throw new IOException("nuvem fora do ar");

            await sut.Conflict.MergeCommand.ExecuteAsync(null);

            Assert.True(sut.Conflict.IsOpen);
            Assert.True(sut.Conflict.CanMerge);
            Assert.Equal("Conflict_ReadFailedMessage", sut.Conflict.ErrorMessage);
            Assert.Empty(sut.Files.SaveCalls);
        }

        [Fact]
        public async Task TheReturnCheckDoesNotRunDuringASaveOrWithTheDialogOpen()
        {
            using var release = new ManualResetEventSlim();
            var sut = new Sut().Open();
            sut.Files.OnSave = _ => release.Wait();
            var save = sut.Vault.ToggleFavoriteCommand.ExecuteAsync(sut.Vault.Items.Single());

            await sut.Vault.CheckOutsideChangeAsync();
            Assert.Equal(0, sut.SignatureReads);

            release.Set();
            await save;
            sut.Files.OnSave = null;
            await sut.RefusedSaveAsync();
            await sut.Vault.CheckOutsideChangeAsync();

            Assert.True(sut.Conflict.IsOpen);
            Assert.Equal(0, sut.SignatureReads);
        }

        [Fact]
        public async Task OnlyOneReturnCheckRunsAtATime()
        {
            using var release = new ManualResetEventSlim();
            var sut = new Sut().Open();
            var reads = 0;
            sut.Files.ReadSignatureHandler = _ =>
            {
                Interlocked.Increment(ref reads);
                release.Wait();
                return "lida";
            };

            var first = sut.Vault.CheckOutsideChangeAsync();
            var second = sut.Vault.CheckOutsideChangeAsync();
            release.Set();
            await Task.WhenAll(first, second);

            Assert.Equal(1, reads);
        }

        [Fact]
        public async Task AReturnCheckThatEndsAfterTheLockChangesNothing()
        {
            using var reading = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var sut = new Sut();
            sut.Files.ReadSignatureHandler = _ =>
            {
                reading.Set();
                release.Wait();
                return "de-fora";
            };
            sut.Open();
            var toasts = 0;
            sut.Vault.ToastRequested += (_, _) => toasts++;

            var check = sut.Vault.CheckOutsideChangeAsync();
            reading.Wait();
            sut.IdleLock.OnSleep();
            sut.LockTime.Jump(TimeSpan.FromMinutes(10));
            await sut.IdleLock.OnResumeAsync();
            release.Set();
            await check;

            Assert.False(sut.Session.IsOpen);
            Assert.Equal(0, toasts);
            Assert.Equal("maria", Assert.Single(sut.Vault.Items).User);
        }

        [Fact]
        public async Task AReloadThatKeepsTheProtectionsDoesNotRestartTheSession()
        {
            var sut = new Sut().Open();
            var restarts = 0;
            sut.Session.Changed += (_, _) => restarts++;

            await sut.Vault.CheckOutsideChangeAsync();

            Assert.Equal("outra", Assert.Single(sut.Vault.Items).User);
            Assert.Equal(0, restarts);
        }
    }
}
