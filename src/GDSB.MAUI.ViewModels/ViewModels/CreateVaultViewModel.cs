using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;

// VaultPage vive no projeto GDSB.MAUI (host da UI) - este projeto não o referencia (senão viraria
// uma dependência circular), então a rota do Shell é passada como string literal, não nameof(...).
// Precisa continuar batendo com o nome registrado em AppShell.xaml.cs.
namespace GDSB.MAUI.ViewModels
{
    public partial class CreateVaultViewModel : VaultProtectionsFormViewModelBase
    {
        private const int MinPasswordLength = 8;

        private readonly IProfileFileService _profileFileService;
        private readonly IFilePickerService _filePickerService;
        private readonly INavigationService _navigationService;
        private readonly IBiometricUnlockService _biometricUnlockService;
        private readonly IVaultSessionService _vaultSessionService;
        private readonly IAlertService _alertService;
        private readonly ExternalCopyTracker _externalCopies;

        public CreateVaultViewModel(
            VaultAccess vaultAccess,
            IFilePickerService filePickerService,
            INavigationService navigationService,
            IBiometricUnlockService biometricUnlockService,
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
            _alertService = alertService;
            _externalCopies = vaultAccess.ExternalCopies;
            BiometricOptIn = biometricOptIn;
            VaultName = Localization.Get("CreateVault_DefaultVaultName");
        }

        // Exposto pra CreateVaultPage.xaml hospedar a BiometricOptInView (BindingContext="{Binding
        // BiometricOptIn}") - ver GDSB.MAUI.ViewModels.BiometricOptInCoordinator.
        public BiometricOptInCoordinator BiometricOptIn { get; }

        // Valor inicial vem do catálogo (semeado no construtor, ver CreateVault_DefaultVaultName) -
        // não é um rótulo fixo, é só o nome padrão sugerido; se o usuário não trocar, é esse texto
        // (traduzido) que é gravado no arquivo, como qualquer outro nome digitado.
        [ObservableProperty]
        private string vaultName = string.Empty;

        [ObservableProperty]
        private string password = string.Empty;

        [ObservableProperty]
        private string confirmPassword = string.Empty;

        [ObservableProperty]
        private bool isBusy;

        [ObservableProperty]
        private string? errorMessage;

        // Sonar não reconhece leitura de propriedade gerada por [ObservableProperty] como "dado de
        // instância" e sugere static - tornar estático quebraria o binding de XAML.
#pragma warning disable S2325
        public bool HasErrorMessage => !string.IsNullOrEmpty(ErrorMessage);

        public bool CanInteract => !IsBusy;

        public string CreateButtonText => IsBusy ? Localization.Get("CreateVault_ButtonBusyText") : Localization.Get("CreateVault_ButtonIdleText");
#pragma warning restore S2325

        protected override string MasterCandidate => Password;

        [RelayCommand]
        private Task GoBackAsync() => _navigationService.GoBackAsync();

        [RelayCommand(CanExecute = nameof(CanCreate))]
        private async Task CreateVaultAsync()
        {
            ErrorMessage = null;

            if (string.IsNullOrWhiteSpace(VaultName))
            {
                ErrorMessage = Localization.Get("Vault_NameRequiredMessage");
                return;
            }

            if (Password.Length < MinPasswordLength)
            {
                ErrorMessage = Localization.Format("CreateVault_MinPasswordLengthMessage", MinPasswordLength);
                return;
            }

            if (Password != ConfirmPassword)
            {
                ErrorMessage = Localization.Get("Vault_PasswordsDoNotMatchMessage");
                return;
            }

            // Guardada aqui: a senha conferida e confirmada é a que vai para o arquivo.
            var enteredPassword = Password;
            if (!await ConfirmWeakMasterAsync(_alertService, enteredPassword))
                return;

            string? location;
            try
            {
                location = await _filePickerService.PickSaveLocationAsync(VaultFileNaming.For(VaultName));
            }
            catch (Exception)
            {
                ErrorMessage = Localization.Get("Vault_ChoosePathErrorMessage");
                return;
            }

            if (string.IsNullOrEmpty(location))
                return;

            IsBusy = true;
            using var opening = BiometricOptIn.TrackOpening();
            try
            {
                var profile = new Profile
                {
                    Nome = VaultName.Trim(),
                    Settings = new VaultSettings
                    {
                        ClipboardClearEnabled = ClipboardClearEnabled,
                        ClipboardClearSeconds = ClipboardClearSeconds,
                        AutoLockEnabled = AutoLockEnabled,
                        AutoLockMinutes = AutoLockMinutes,
                        BackupRetentionMode = BackupRetentionMode,
                        BackupRetentionCount = BackupRetentionCount,
                        BackupRetentionDays = BackupRetentionDays,
                    },
                };

                var signature = await Task.Run(
                    () => _profileFileService.Save(location, profile, enteredPassword, SaveOptions.NewFile));
                _externalCopies.Forget(location);

                // Um cofre novo nunca deve herdar o atalho de biometria de outro que o usuário
                // tinha aberto antes - sem isso, criar o cofre B com a biometria do cofre A ainda
                // ativa deixava o atalho selado com a senha errada pra qualquer um dos dois. Some
                // com o antigo (se houver) e oferece de novo, já mirando o cofre recém-criado.
                try
                {
                    await _biometricUnlockService.DisableAsync();
                }
                catch (Exception)
                {
                    // Intencional: mesmo se não houver atalho de biometria pra desativar (ou o
                    // Keystore falhar), o cofre novo precisa ser criado do mesmo jeito - a oferta
                    // de biometria abaixo é o caminho normal pra religar, se o usuário quiser.
                }

                BiometricOptIn.ForgetVault();
                BiometricOptIn.RememberVault(location, profile.Nome);
                BiometricOptIn.RecordMasterEntry();
                var file = new PickedFile(location, profile.Nome);

                await BiometricOptIn.OfferBeforeOpeningAsync(enteredPassword, profile.Settings, opening);

                // O cofre está criado, mas não abre sozinho: a tela de senha diz por quê.
                if (opening.ExpiredReason is not null)
                {
                    opening.Discard(file);
                    Password = string.Empty;
                    ConfirmPassword = string.Empty;
                    await _navigationService.GoHomeAsync();
                    return;
                }

                // Só agora: com o convite na tela ainda não há cofre aberto para bloquear.
                _vaultSessionService.Start(profile.Settings, file);

                await _navigationService.NavigateToRootAsync("VaultPage", new Dictionary<string, object>
                {
                    ["Profile"] = profile,
                    ["Location"] = location,
                    ["Password"] = enteredPassword,
                    ["Signature"] = signature,
                });
            }
            catch (Exception)
            {
                ErrorMessage = Localization.Get("CreateVault_SaveErrorMessage");
            }
            finally
            {
                IsBusy = false;
            }
        }

        // Idem: referencia IsBusy (gerado por [ObservableProperty]) e é o CanExecute do
        // [RelayCommand] acima - não pode virar static sem quebrar o CommunityToolkit.Mvvm.
#pragma warning disable S2325
        private bool CanCreate() => !IsBusy;
#pragma warning restore S2325

        partial void OnIsBusyChanged(bool value)
        {
            CreateVaultCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanInteract));
            OnPropertyChanged(nameof(CreateButtonText));
        }

        partial void OnPasswordChanged(string value) => NotifyMasterStrengthChanged();

        partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasErrorMessage));
    }
}
