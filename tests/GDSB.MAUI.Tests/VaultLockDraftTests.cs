using GDSB.Domain.Entities;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // Bloquear com o editor aberto: nada do que se digitava pode se perder, nem sair da memória.
    public sealed class VaultLockDraftTests
    {
        private const string Location = "content://fake-vault";
        private const string Typed = "t7#Kq9-vRm2xWp4eLz";

        private readonly FakeTimeProvider _time = new();
        private readonly FakeNavigationService _navigation = new();
        private readonly FakeProfileFileService _files = new();
        private readonly FakeAlertService _alerts = new();
        private readonly FakeClipboardService _clipboard = new();
        private readonly FakePreferencesService _preferences = new();
        private readonly VaultSessionService _session = new();
        private readonly EditorDraftStore _drafts = new();
        private readonly IdleLockService _idleLock;
        private readonly Profile _profile = new() { Nome = "Cofre" };

        public VaultLockDraftTests()
        {
            _idleLock = TestServices.IdleLock(_session, _navigation, _time);
            _profile.Boxes.Add(new SecretBox { BoxName = "Banco", User = "maria", Pass = "antiga" });
        }

        // Como o desbloqueio: sessão iniciada e um ViewModel novo, que é o que a página transient recebe.
        private VaultViewModel Open(string location = Location)
        {
            _session.Start(new VaultSettings { AutoLockMinutes = 2 });
            var localization = new FakeLocalizationService();
            var access = TestServices.Access(_files);
            var viewModel = new VaultViewModel(
                new VaultInteractions(_clipboard, _alerts, new FakeAppLauncherService(), new FakeUiDispatcher()),
                access,
                _navigation,
                new VaultLifecycle(_session, _idleLock, _drafts),
                localization,
                new ItemEditorViewModel(new PasswordGeneratorViewModel(_preferences, localization), localization), TestServices.Conflict(access, localization));
            viewModel.ApplyQueryAttributes(new Dictionary<string, object>
            {
                ["Profile"] = _profile,
                ["Location"] = location,
                ["Password"] = "senha-do-cofre-123",
            });
            return viewModel;
        }

        private static VaultViewModel Editing(VaultViewModel viewModel)
        {
            viewModel.EditItemCommand.Execute(viewModel.Items.Single(i => i.BoxName == "Banco"));
            viewModel.Editor.User = "joana";
            viewModel.Editor.Password = Typed;
            return viewModel;
        }

        private void Lock() => _time.Advance(TimeSpan.FromMinutes(2));

        [Fact]
        public void AnEditInterruptedByTheLockComesBackWithANotice()
        {
            Editing(Open());
            Lock();
            Assert.False(_session.IsOpen);

            var again = Open();

            Assert.True(again.IsEditingItem);
            Assert.True(again.IsEditorOpen);
            Assert.True(again.IsDraftRecovered);
            Assert.Equal("Banco", again.SelectedItem?.BoxName);
            Assert.Equal(("joana", Typed), (again.Editor.User, again.Editor.Password));
            Assert.True(again.Editor.IsDirty);
            Assert.Equal("maria", _profile.Boxes.Single().User);
        }

        [Fact]
        public async Task AnEditInterruptedByARecreatedWindowComesBackAndTheOldSessionIsOver()
        {
            var old = Editing(Open());

            await _idleLock.OnWindowCreatedAsync();

            Assert.False(_session.IsOpen);
            Assert.Equal(0, _navigation.GoHomeCallCount);
            var again = Open();
            Assert.True(again.IsDraftRecovered);
            Assert.Equal(("joana", Typed), (again.Editor.User, again.Editor.Password));

            await old.SaveItemCommand.ExecuteAsync(null);
            Assert.Empty(_files.SaveCalls);
        }

        [Fact]
        public void ANewItemBeingTypedComesBackAsANewItem()
        {
            var vault = Open();
            vault.AddNewItemCommand.Execute(null);
            vault.Editor.Name = "Loja";
            Lock();

            var again = Open();

            Assert.True(again.IsEditingItem);
            Assert.Null(again.SelectedItem);
            Assert.Equal("Loja", again.Editor.Name);
        }

        [Fact]
        public async Task AnItemThatChangedOutsideComesBackAsANewOneInsteadOfBeingLost()
        {
            Editing(Open());
            Lock();
            _profile.Boxes.Single().Pass = "trocada em outro aparelho";

            var again = Open();
            Assert.Null(again.SelectedItem);
            await again.SaveItemCommand.ExecuteAsync(null);

            Assert.Equal(2, _profile.Boxes.Count);
        }

        [Fact]
        public void TheDraftOnlyReturnsToTheVaultWhereItWasTypedAndOnlyOnce()
        {
            Editing(Open());
            Lock();

            var other = Open("content://outro");
            Assert.False(other.IsEditingItem);
            other.GoBackCommand.Execute(null);

            var again = Open();
            Assert.True(again.IsDraftRecovered);
            again.RequestCloseEditorCommand.Execute(null);
            again.DiscardAndCloseCommand.Execute(null);
            again.GoBackCommand.Execute(null);
            again.GoBackCommand.Execute(null);

            Assert.False(Open().IsEditingItem);
        }

        [Fact]
        public void AnEditorWithNothingPendingLeavesNoDraft()
        {
            var vault = Open();
            vault.EditItemCommand.Execute(vault.Items.Single());
            Lock();

            Assert.Null(_drafts.Take(Location));
        }

        [Fact]
        public void TypingCountsAsActivity()
        {
            var vault = Editing(Open());

            _time.Advance(TimeSpan.FromSeconds(90));
            vault.Editor.Obs = "a";
            _time.Advance(TimeSpan.FromSeconds(90));
            vault.SearchText = "ban";
            _time.Advance(TimeSpan.FromSeconds(90));

            Assert.True(_session.IsOpen);
        }

        [Fact]
        public void NothingTypedIsWrittenToPreferences()
        {
            Editing(Open());
            Lock();

            Assert.DoesNotContain(_preferences.Values, v => v.ToString()!.Contains(Typed));
            Assert.Empty(_files.SaveCalls);
        }

        [Fact]
        public async Task TheLockWaitsForASaveInProgressAndThenLeavesNoDraft()
        {
            using var release = new ManualResetEventSlim();
            var vault = Editing(Open());
            _files.OnSave = _ => release.Wait();
            var save = vault.SaveItemCommand.ExecuteAsync(null);

            _idleLock.OnSleep();
            _time.Jump(TimeSpan.FromMinutes(10));
            var locking = _idleLock.OnResumeAsync();

            Assert.False(locking.IsCompleted);
            Assert.True(_session.IsOpen);
            release.Set();
            await Task.WhenAll(save, locking);

            Assert.False(_session.IsOpen);
            Assert.Single(_files.SaveCalls);
            Assert.Null(_drafts.Take(Location));
            Assert.Empty(_clipboard.Calls);
        }

        [Fact]
        public async Task ASaveThatFailsWhileLockingKeepsTheTextAndShowsNoAlertInTheWay()
        {
            using var release = new ManualResetEventSlim();
            var vault = Editing(Open());
            _files.OnSave = _ => release.Wait();
            _files.SaveException = new IOException("nuvem fora do ar");
            var save = vault.SaveItemCommand.ExecuteAsync(null);

            _idleLock.OnSleep();
            _time.Jump(TimeSpan.FromMinutes(10));
            var locking = _idleLock.OnResumeAsync();
            release.Set();
            await Task.WhenAll(save, locking);

            Assert.False(_session.IsOpen);
            Assert.Empty(_alerts.Calls);
            Assert.Equal(Typed, _drafts.Take(Location)?.Password);
        }

        [Fact]
        public void AVaultAlreadyClosedNoLongerAnswersToTheNextLock()
        {
            var first = Editing(Open());
            _session.Clear();

            Open();
            Lock();

            Assert.True(first.Editor.IsDirty);
            Assert.Null(_drafts.Take(Location));
        }

        [Fact]
        public async Task ACopiedPasswordIsSensitiveAndACopiedUserIsNot()
        {
            var vault = Open();

            await vault.CopyUserCommand.ExecuteAsync(vault.Items.Single());
            await vault.CopyPasswordCommand.ExecuteAsync(vault.Items.Single());

            Assert.Equal([false, true], _clipboard.SensitiveCalls);
        }
    }

}
