using GDSB.Domain.Entities;
using GDSB.MAUI.Services;
using GDSB.MAUI.ViewModels;
using Xunit;

namespace GDSB.MAUI.Tests
{
    // A tela do cofre e a das configurações sobre o mesmo cofre: a conferência de uma nunca passa por
    // cima do que a outra acabou de alterar.
    public sealed partial class OutsideChangeEndToEndTests
    {
        [Theory]
        [InlineData("add")]
        [InlineData("edit")]
        [InlineData("delete")]
        public async Task AChangeInTheVaultSurvivesACheckStartedInTheSettings(string change)
        {
            var vault = Open();
            var settings = await OpenSettingsAsync(vault);
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            using var reading = HoldNextRead();
            var check = settings.CheckOutsideChangeAsync();
            reading.WaitUntilHeld();

            var save = change switch
            {
                "add" => AddAsync(vault, "Nubank"),
                "edit" => SetPasswordAsync(vault, "Banco", "daqui"),
                _ => vault.ConfirmDeleteCommand.ExecuteAsync(Item(vault, "Banco")),
            };
            reading.Release();
            await Task.WhenAll(check, save).WaitAsync(Patience);

            Assert.True(vault.Conflict.IsOpen);
            Assert.Empty(_clipboard.Calls);

            await vault.Conflict.MergeCommand.ExecuteAsync(null);

            var stored = Stored();
            string[] expected = change switch
            {
                "add" => ["Banco", "Email", "Mercado", "Nubank"],
                "edit" => ["Banco", "Email", "Mercado"],
                _ => ["Email", "Mercado"],
            };
            Assert.Equal(expected, Names(stored));
            Assert.Equal(expected, vault.Items.Select(i => i.BoxName));
            if (change == "edit")
                Assert.Equal("daqui", Find(stored, "Banco").Pass);
        }

        [Theory]
        [InlineData("name")]
        [InlineData("protections")]
        [InlineData("retention")]
        [InlineData("password")]
        public async Task AChangeInTheSettingsSurvivesACheckStartedInTheVault(string change)
        {
            var vault = Open();
            var settings = await OpenSettingsAsync(vault);
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            var theirs = Bytes();
            using var reading = HoldNextRead();
            var check = vault.CheckOutsideChangeAsync();
            reading.WaitUntilHeld();

            var save = ChangeSettingsAsync(settings, change);
            reading.Release();
            await Task.WhenAll(check, save).WaitAsync(Patience);

            Assert.Equal(theirs, Bytes());
            Assert.Equal(
                "Conflict_SettingsReloadedMessage",
                settings.NameErrorMessage ?? settings.ErrorMessage ?? settings.PasswordErrorMessage);

            await ChangeSettingsAsync(settings, change);

            var stored = Stored(code: change == "password" ? SecondCode : FirstCode);
            Assert.Equal(["Banco", "Email", "Mercado"], Names(stored));
            Assert.Equal(change == "name" ? "Meu cofre" : "Cofre da Maria", stored.Nome);
            Assert.Equal(change == "protections" ? 5 : 2, stored.Settings.AutoLockMinutes);
            Assert.Equal(change == "retention" ? 3 : 10, stored.Settings.BackupRetentionCount);
        }

        // Com a gravação de uma tela pela metade no arquivo, a outra nem o lê.
        [Theory]
        [InlineData("add")]
        [InlineData("delete")]
        [InlineData("star")]
        [InlineData("name")]
        [InlineData("protections")]
        [InlineData("password")]
        [InlineData("same-file")]
        public async Task NoScreenChecksTheFileWhileTheOtherOneIsSaving(string change)
        {
            var vault = Open();
            var settings = await OpenSettingsAsync(vault);
            settings.ToastRequested += (_, message) => _toasts.Add(message);
            var writing = new HeldRead();
            _fileSystem.HalfwayThroughNextWrite = writing.Wait;
            _picker.PickSaveLocationResult = _path;

            var save = change switch
            {
                "add" => AddAsync(vault, "Nubank"),
                "delete" => vault.ConfirmDeleteCommand.ExecuteAsync(Item(vault, "Banco")),
                "star" => vault.ToggleFavoriteCommand.ExecuteAsync(Item(vault, "Banco")),
                "same-file" => settings.AcceptSaveAsNewFileCommand.ExecuteAsync(null),
                _ => ChangeSettingsAsync(settings, change),
            };
            writing.WaitUntilHeld();
            var reads = _fileSystem.ReadCount;
            var checks = Task.WhenAll(vault.CheckOutsideChangeAsync(), settings.CheckOutsideChangeAsync());

            Assert.True(checks.IsCompletedSuccessfully);
            Assert.Equal(reads, _fileSystem.ReadCount);

            writing.Release();
            await save.WaitAsync(Patience);

            Assert.DoesNotContain(_toasts, t => t.StartsWith("Conflict_", StringComparison.Ordinal));
            Assert.False(vault.Conflict.IsOpen);
            Assert.False(settings.HasNameErrorMessage || settings.HasErrorMessage || settings.HasPasswordErrorMessage);
        }

        [Fact]
        public async Task AReadingNeverSeesOneOfOurWritesHalfway()
        {
            var opened = _files.Open(_path, FirstCode);
            var vault = new OpenVault(_path, FirstCode, opened.Signature);
            vault.TrackBaseline(opened.Profile);
            var writing = new HeldRead();
            _fileSystem.HalfwayThroughNextWrite = writing.Wait;
            var write = Task.Run(() => vault.Write(opened.Profile, SaveBackup.Default,
                (secret, options) => _files.Save(_path, opened.Profile, secret, options)));
            writing.WaitUntilHeld();

            var read = Task.Run(() => vault.ReadOutsideChange(_files));
            Assert.NotSame(read, await Task.WhenAny(read, Task.Delay(300)));
            writing.Release();

            await write.WaitAsync(Patience);
            Assert.Null(await read.WaitAsync(Patience));
        }

        // Quem recarrega depois de uma recusa também pode encontrar a outra tela gravando.
        [Theory]
        [InlineData("star")]
        [InlineData("nothing")]
        [InlineData("merge")]
        [InlineData("discard")]
        [InlineData("elsewhere")]
        public async Task ARenameIsNeverSaidToBeSavedWithoutBeingWhileTheVaultReloads(string reload)
        {
            var vault = Open();
            var settings = await OpenSettingsAsync(vault);
            ThereChanges(p => p.Boxes.Add(Box("Mercado")));
            if (reload is "merge" or "discard" or "elsewhere")
                await AddAsync(vault, "Nubank");
            else if (reload == "nothing")
                vault.EditItemCommand.Execute(Item(vault, "Banco"));

            var reading = new HeldRead();
            var pastTheRefusal = reload is "star" or "nothing";
            _fileSystem.AfterNextRead = pastTheRefusal ? () => _fileSystem.AfterNextRead = reading.Wait : reading.Wait;
            var reloading = reload switch
            {
                "star" => vault.ToggleFavoriteCommand.ExecuteAsync(Item(vault, "Banco")),
                "nothing" => vault.SaveItemCommand.ExecuteAsync(null),
                _ => AnswerAsync(vault, reload),
            };
            reading.WaitUntilHeld();
            var rename = ChangeSettingsAsync(settings, "name");
            reading.Release();
            await Task.WhenAll(reloading, rename).WaitAsync(Patience);

            Assert.True(settings.HasNameErrorMessage);
            Assert.Equal("Cofre da Maria", Stored().Nome);

            // As duas podem ter impedido a troca uma da outra: quem recarrega então é a próxima volta.
            await vault.CheckOutsideChangeAsync();
            await ChangeSettingsAsync(settings, "name");

            Assert.False(settings.HasNameErrorMessage);
            Assert.Equal("Meu cofre", Stored().Nome);
            string[] expected = reload == "merge"
                ? ["Banco", "Email", "Mercado", "Nubank"]
                : ["Banco", "Email", "Mercado"];
            Assert.Equal(expected, Names(Stored()));
            Assert.Equal(expected, vault.Items.Select(i => i.BoxName));
        }

        [Fact]
        public async Task TheScreenNeverWaitsForASlowReadingAndBothScreensShareIt()
        {
            var vault = Open();
            var settings = await OpenSettingsAsync(vault);
            var settingsToasts = new List<string>();
            settings.ToastRequested += (_, message) => settingsToasts.Add(message);
            ThereChanges(p => p.Settings.ClipboardClearSeconds = 45);
            using var reading = HoldNextRead();
            var before = _fileSystem.ReadCount;
            var first = vault.CheckOutsideChangeAsync();
            reading.WaitUntilHeld();

            var second = settings.CheckOutsideChangeAsync();
            await Task.Run(() => Show(_navigation.NavigateToCalls[^1].Parameters!)).WaitAsync(TimeSpan.FromSeconds(5));
            reading.Release();
            await Task.WhenAll(first, second).WaitAsync(Patience);

            // A assinatura e a abertura, uma vez cada.
            Assert.Equal(before + 2, _fileSystem.ReadCount);
            Assert.Equal(45, settings.ClipboardClearSeconds);
            Assert.Equal(45, _session.Settings.ClipboardClearSeconds);
            Assert.Single(_toasts);
            Assert.Single(settingsToasts);
        }

        [Fact]
        public async Task TheSettingsFollowAReloadMadeByTheVaultScreen()
        {
            var vault = Open();
            var settings = await OpenSettingsAsync(vault);
            settings.AutoLockMinutes = 5;
            ThereChanges(p =>
            {
                p.Nome = "Cofre de lá";
                p.Settings.AutoLockMinutes = 9;
            });

            await vault.CheckOutsideChangeAsync();

            Assert.Equal("Cofre de lá", settings.VaultName);
            Assert.Equal(5, settings.AutoLockMinutes);
        }

        // ---- apoio --------------------------------------------------------------------------------

        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

        private static Task ChangeSettingsAsync(VaultSettingsViewModel settings, string change)
        {
            switch (change)
            {
                case "name":
                    settings.VaultName = "Meu cofre";
                    return settings.SaveNameCommand.ExecuteAsync(null);
                case "protections":
                    settings.AutoLockMinutes = 5;
                    return settings.SaveProtectionsCommand.ExecuteAsync(null);
                case "retention":
                    settings.BackupRetentionMode = BackupRetentionMode.Count;
                    settings.BackupRetentionCount = 3;
                    return settings.SaveProtectionsCommand.ExecuteAsync(null);
                default:
                    settings.CurrentPassword = FirstCode;
                    settings.NewPassword = SecondCode;
                    settings.ConfirmNewPassword = SecondCode;
                    return settings.ChangePasswordCommand.ExecuteAsync(null);
            }
        }

        private HeldRead HoldNextRead()
        {
            var held = new HeldRead();
            _fileSystem.AfterNextRead = held.Wait;
            return held;
        }

        // Uma leitura demorada, que só termina quando o teste deixa.
        private sealed class HeldRead : IDisposable
        {
            private readonly ManualResetEventSlim _held = new();
            private readonly ManualResetEventSlim _released = new();

            public void Wait()
            {
                _held.Set();
                _released.Wait(Patience);
            }

            public void WaitUntilHeld() => Assert.True(_held.Wait(Patience));

            public void Release() => _released.Set();

            // Os dois eventos não são descartados: a leitura ainda pode estar saindo deles.
            public void Dispose() => Release();
        }
    }
}
