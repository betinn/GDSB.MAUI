using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;
using System.Security.Cryptography;
using System.Text;

// VaultPage vive no projeto GDSB.MAUI (host da UI) - este projeto não o referencia (senão viraria
// uma dependência circular), então a rota do Shell é passada como string literal, não nameof(...).
// Precisa continuar batendo com o nome registrado em AppShell.xaml.cs.
namespace GDSB.MAUI.ViewModels
{
    public partial class VaultSettingsViewModel : VaultProtectionsFormViewModelBase, IQueryAttributable
    {
        private const int MinPasswordLength = 8;

        // Deixam de ser const porque passam a vir do catálogo (ILocalizationService), que resolve
        // na cultura vigente a cada leitura. Nomes de propósito sem "password": a regra S2068 do
        // Sonar flaga qualquer identificador nesses moldes associado a um valor literal, mesmo
        // sendo só uma mensagem de UI.
        private string GenericSaveErrorMessage => Localization.Get("Vault_GenericSaveErrorMessage");

        private string WrongCurrentCodeMessage => Localization.Get("VaultSettings_WrongCurrentPasswordMessage");

        private string CodesDoNotMatchMessage => Localization.Get("Vault_PasswordsDoNotMatchMessage");

        private string BiometricReseloFailedMessage => Localization.Get("VaultSettings_BiometricResealFailedMessage");

        private readonly IProfileFileService _profileFileService;
        private readonly IFilePickerService _filePickerService;
        private readonly INavigationService _navigationService;
        private readonly IBiometricUnlockService _biometricUnlockService;
        private readonly IVaultSessionService _vaultSessionService;
        private readonly IVaultBackupStore _backupStore;
        private readonly IAlertService _alertService;

        private Profile? _profile;
        private OpenVault? _vault;

        public VaultSettingsViewModel(
            VaultAccess vaultAccess,
            IFilePickerService filePickerService,
            INavigationService navigationService,
            IBiometricUnlockService biometricUnlockService,
            IVaultBackupStore backupStore,
            IAlertService alertService,
            ILocalizationService localizationService,
            BiometricOptInCoordinator biometricOptIn)
            : base(localizationService)
        {
            _profileFileService = vaultAccess.ProfileFileService;
            _filePickerService = filePickerService;
            _navigationService = navigationService;
            _biometricUnlockService = biometricUnlockService;
            _vaultSessionService = vaultAccess.VaultSessionService;
            _backupStore = backupStore;
            _alertService = alertService;
            BiometricOptIn = biometricOptIn;
        }

        public BiometricOptInCoordinator BiometricOptIn { get; }

        /// <summary>
        /// Disparado só quando nome, proteções ou senha são gravados com sucesso - mesmo selo de
        /// confirmação (modo Update) da VaultPage, nunca numa gravação que falhou.
        /// </summary>
        public event EventHandler? SettingsSaved;

        [ObservableProperty]
        private string vaultName = string.Empty;

        [ObservableProperty]
        private string? nameErrorMessage;

        [ObservableProperty]
        private string currentPassword = string.Empty;

        [ObservableProperty]
        private string newPassword = string.Empty;

        [ObservableProperty]
        private string confirmNewPassword = string.Empty;

        [ObservableProperty]
        private bool deleteOldBackups = true;

        [ObservableProperty]
        private string? passwordErrorMessage;

        // Aparece só depois de um save bem-sucedido que mexeu no ponto de desbloqueio (nome ou
        // senha) - nunca por causa das proteções, que gravam no arquivo atual sem prompt nenhum.
        [ObservableProperty]
        private bool showSaveAsNewFileOffer;

        [ObservableProperty]
        private bool isBusy;

        [ObservableProperty]
        private string? errorMessage;

        // S2325 ("make static") é falso positivo aqui: essas quatro propriedades leem estado por
        // instância (via as propriedades geradas pelo [ObservableProperty] acima) e não podem virar
        // static sem quebrar o binding do XAML. O mesmo padrão já existe, sem supressão, em todos
        // os outros ViewModels (CanInteract => !IsBusy, etc.) - só não é reportado ali porque é
        // código antigo, fora da janela de "New Code" do Sonar.
#pragma warning disable S2325
        public bool HasNameErrorMessage => !string.IsNullOrEmpty(NameErrorMessage);

        public bool HasPasswordErrorMessage => !string.IsNullOrEmpty(PasswordErrorMessage);

        public bool HasErrorMessage => !string.IsNullOrEmpty(ErrorMessage);

        public bool CanInteract => !IsBusy;
#pragma warning restore S2325

        public void ApplyQueryAttributes(IDictionary<string, object> query)
        {
            if (query.TryGetValue("Profile", out var profileValue) && profileValue is Profile profile)
            {
                _profile = profile;
                VaultName = profile.Nome;
                ClipboardClearEnabled = profile.Settings.ClipboardClearEnabled;
                ClipboardClearSeconds = profile.Settings.ClipboardClearSeconds;
                AutoLockEnabled = profile.Settings.AutoLockEnabled;
                AutoLockMinutes = profile.Settings.AutoLockMinutes;
                BackupRetentionMode = profile.Settings.BackupRetentionMode;
                BackupRetentionCount = profile.Settings.BackupRetentionCount;
                BackupRetentionDays = profile.Settings.BackupRetentionDays;
            }

            _vault = OpenVault.From(query, _vault);
        }

        protected override string MasterCandidate => NewPassword;

        [RelayCommand]
        private Task GoBackAsync() =>
            // Durante a gravação, um erro apareceria numa tela que a pessoa já deixou.
            IsBusy ? Task.CompletedTask : _navigationService.GoBackAsync();

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task SaveNameAsync()
        {
            NameErrorMessage = null;

            if (_profile is null || _vault is null)
                return;

            if (string.IsNullOrWhiteSpace(VaultName))
            {
                NameErrorMessage = Localization.Get("Vault_NameRequiredMessage");
                return;
            }

            var newName = VaultName.Trim();
            var previousName = _profile.Nome;
            var location = _vault.Location;

            IsBusy = true;
            try
            {
                _profile.Nome = newName;
                await SaveCurrentAsync(_vault, _profile, location);

                // O nome já está no arquivo: uma falha aqui só deixa o antigo na tela inicial.
                _ = await SucceedsAsync(async () =>
                {
                    // Renomear um cofre não pode levar para ele o atalho que abre outro.
                    if (!await BiometricOptIn.IsUsedByAnotherVaultAsync(location))
                        BiometricOptIn.RememberVault(location, newName);
                });

                SettingsSaved?.Invoke(this, EventArgs.Empty);
                ShowSaveAsNewFileOffer = true;
            }
            catch (Exception)
            {
                // Sem desfazer, a próxima gravação levaria o que a tela disse não ter salvo.
                _profile.Nome = previousName;
                NameErrorMessage = GenericSaveErrorMessage;
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task SaveProtectionsAsync()
        {
            if (_profile is null || _vault is null)
                return;

            var previousSettings = _profile.Settings;
            var saved = false;

            IsBusy = true;
            try
            {
                _profile.Settings = new VaultSettings
                {
                    ClipboardClearEnabled = ClipboardClearEnabled,
                    ClipboardClearSeconds = ClipboardClearSeconds,
                    AutoLockEnabled = AutoLockEnabled,
                    AutoLockMinutes = AutoLockMinutes,
                    BackupRetentionMode = BackupRetentionMode,
                    BackupRetentionCount = BackupRetentionCount,
                    BackupRetentionDays = BackupRetentionDays,
                };

                await SaveCurrentAsync(_vault, _profile, _vault.Location);
                saved = true;
                _vaultSessionService.Start(_profile.Settings);
                SettingsSaved?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception)
            {
                // A retenção de backups está aqui: gravada depois, apagaria versões por um ajuste que
                // a tela disse não ter salvo.
                if (!saved)
                    _profile.Settings = previousSettings;

                ErrorMessage = GenericSaveErrorMessage;
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task ChangePasswordAsync()
        {
            PasswordErrorMessage = null;

            if (_profile is null || _vault is null)
                return;

            var vault = _vault;
            var profile = _profile;

            if (NewPassword.Length < MinPasswordLength)
            {
                PasswordErrorMessage = Localization.Format("VaultSettings_MinNewPasswordLengthMessage", MinPasswordLength);
                return;
            }

            if (NewPassword != ConfirmNewPassword)
            {
                PasswordErrorMessage = CodesDoNotMatchMessage;
                return;
            }

            // Guardada aqui: a senha conferida e confirmada é a que vai para o arquivo.
            var enteredNewPassword = NewPassword;

            IsBusy = true;
            try
            {
                // Nunca confiar só na senha em memória - reabre o arquivo com a senha atual
                // informada pelo usuário.
                try
                {
                    await Task.Run(() => _profileFileService.Open(vault.Location, CurrentPassword));
                }
                catch (Exception)
                {
                    PasswordErrorMessage = WrongCurrentCodeMessage;
                    return;
                }

                if (!await ConfirmWeakMasterAsync(_alertService, enteredNewPassword))
                    return;

                // A sessão passa a valer com a nova assim que o arquivo é regravado, antes dos
                // passos abaixo: uma falha neles não pode deixar a senha antiga em uso.
                await Task.Run(() => vault.Rekey(
                    enteredNewPassword,
                    secret => _profileFileService.Save(vault.Location, profile, secret)));

                // Daqui em diante uma falha não é "não salvou": o arquivo já está com a senha nova.
                // Uma etapa que falha não pode impedir a outra.
                var renewed = await SucceedsAsync(() => RenewBiometricAsync(vault.Location, enteredNewPassword));
                var cleaned = await SucceedsAsync(() =>
                {
                    if (DeleteOldBackups)
                        _backupStore.DeleteAllFor(vault.Location);

                    return Task.CompletedTask;
                });

                ClearPasswordFields();

                if (!renewed || !cleaned)
                {
                    PasswordErrorMessage = Localization.Get("VaultSettings_PasswordChangedFollowUpFailedMessage");
                    return;
                }

                SettingsSaved?.Invoke(this, EventArgs.Empty);
                ShowSaveAsNewFileOffer = true;
            }
            catch (Exception)
            {
                PasswordErrorMessage = GenericSaveErrorMessage;
            }
            finally
            {
                IsBusy = false;
            }
        }

        private static async Task<bool> SucceedsAsync(Func<Task> step)
        {
            try
            {
                await step();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private async Task RenewBiometricAsync(string location, string password)
        {
            // Só o cofre-alvo tem segredo selado a renovar: resselar com a senha de outro quebraria o
            // atalho dele.
            if (!BiometricOptIn.IsTarget(location) || !await _biometricUnlockService.IsEnabledAsync())
                return;

            await _biometricUnlockService.DisableAsync();

            var secret = Encoding.UTF8.GetBytes(password);
            try
            {
                if (!await _biometricUnlockService.StoreKeyAsync(secret))
                    await _alertService.DisplayAlertAsync(null, BiometricReseloFailedMessage, Localization.Get("Common_Ok"));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }
        }

        // S2325: o Sonar não reconhece a escrita e a leitura das propriedades geradas por
        // [ObservableProperty] como estado de instância.
#pragma warning disable S2325
        private void ClearPasswordFields()
        {
            CurrentPassword = string.Empty;
            NewPassword = string.Empty;
            ConfirmNewPassword = string.Empty;
        }
#pragma warning restore S2325

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task AcceptSaveAsNewFileAsync()
        {
            if (_profile is null || _vault is null)
                return;

            string? location;
            try
            {
                location = await _filePickerService.PickSaveLocationAsync($"{_profile.Nome}.GDSBX");
            }
            catch (Exception)
            {
                ErrorMessage = Localization.Get("Vault_ChoosePathErrorMessage");
                return;
            }

            if (string.IsNullOrEmpty(location))
                return;

            IsBusy = true;
            try
            {
                await SaveCurrentAsync(_vault, _profile, location);

                // A partir daqui existem dois arquivos válidos com o mesmo conteúdo (o original
                // e o novo) - continuar editando nesta tela gravaria no arquivo errado sem o
                // usuário perceber (foi exatamente o bug relatado: renomear pro "arquivo B" e
                // toda mudança seguinte ainda ia pro "arquivo A"). Em vez de adivinhar qual dos
                // dois o usuário quer usar, encerra a sessão - a biometria mira um único arquivo
                // por vez, então também não faz sentido mantê-la selada aqui - e volta pra home:
                // o próximo desbloqueio escolhe o arquivo (A ou B) de forma explícita. Um atalho
                // que abre um terceiro cofre não tem nada com isso e fica como está.
                if (!await BiometricOptIn.IsUsedByAnotherVaultAsync(_vault.Location))
                    await DropBiometricShortcutAsync();

                _vaultSessionService.Clear();
                ShowSaveAsNewFileOffer = false;

                await _navigationService.GoHomeAsync();
            }
            catch (Exception)
            {
                ErrorMessage = Localization.Get("Vault_SaveToLocationErrorMessage");
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task DropBiometricShortcutAsync()
        {
            try
            {
                await _biometricUnlockService.DisableAsync();
            }
            catch (Exception)
            {
                // Sem ação a tomar aqui: ForgetVault abaixo tira o atalho de biometria do
                // Preferences mesmo que DisableAsync falhe em limpar o lado da plataforma.
            }

            BiometricOptIn.ForgetVault();
        }

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private Task DeclineSaveAsNewFileAsync()
        {
            ShowSaveAsNewFileOffer = false;
            return ReturnToVaultAsync();
        }

        private Task ReturnToVaultAsync()
        {
            if (_profile is null || _vault is null)
                return _navigationService.GoHomeAsync();

            return _navigationService.NavigateToRootAsync("VaultPage", new Dictionary<string, object>
            {
                ["Profile"] = _profile,
                [OpenVault.NavigationKey] = _vault,
            });
        }

        private Task SaveCurrentAsync(OpenVault vault, Profile profile, string location) =>
            Task.Run(() => vault.Write(secret => _profileFileService.Save(location, profile, secret)));

        partial void OnIsBusyChanged(bool value)
        {
            SaveNameCommand.NotifyCanExecuteChanged();
            SaveProtectionsCommand.NotifyCanExecuteChanged();
            ChangePasswordCommand.NotifyCanExecuteChanged();
            AcceptSaveAsNewFileCommand.NotifyCanExecuteChanged();
            DeclineSaveAsNewFileCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanInteract));
        }

        partial void OnNewPasswordChanged(string value) => NotifyMasterStrengthChanged();

        partial void OnNameErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasNameErrorMessage));

        partial void OnPasswordErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasPasswordErrorMessage));

        partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasErrorMessage));
    }
}
