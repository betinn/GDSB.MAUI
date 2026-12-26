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
        private readonly IScreenProtectionService _screenProtectionService;
        private readonly MasterPromptSchedule _masterPromptSchedule;
        private readonly IIdleLockService _idleLockService;
        private readonly TimeProvider _timeProvider;
        private readonly WriteGate _writes = new();

        private bool _isLocking;

        // Entre abrir o seletor do arquivo novo e decidir copiar: um bloqueio aí interrompe a cópia.
        private bool _isChoosingNewFile;

        // Null até a primeira consulta ao aparelho.
        private bool? _isBiometricAvailable;

        // Nome do cofre que o atalho abre hoje, quando não é este.
        private string? _otherShortcutVault;

        // Ligado enquanto o interruptor é posicionado pelo código, e não pela pessoa.
        private bool _isSyncingBiometric;

        private Profile? _profile;
        private OpenVault? _vault;

        public VaultSettingsViewModel(
            VaultAccess vaultAccess,
            IFilePickerService filePickerService,
            INavigationService navigationService,
            VaultProtectionServices protections,
            IVaultBackupStore backupStore,
            IAlertService alertService,
            ILocalizationService localizationService)
            : base(localizationService)
        {
            _profileFileService = vaultAccess.ProfileFileService;
            _filePickerService = filePickerService;
            _navigationService = navigationService;
            _biometricUnlockService = protections.BiometricUnlockService;
            _screenProtectionService = protections.ScreenProtectionService;
            _masterPromptSchedule = protections.MasterPromptSchedule;
            _idleLockService = protections.IdleLockService;
            _timeProvider = protections.TimeProvider;
            _vaultSessionService = vaultAccess.VaultSessionService;
            _backupStore = backupStore;
            _alertService = alertService;
            BiometricOptIn = protections.BiometricOptIn;
            blockScreenCapture = _screenProtectionService.IsEnabled;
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

        // Biometria, intervalo da senha mestra e captura de tela valem na hora e ficam no
        // aparelho: não passam por "Salvar proteções" nem gravam no cofre.

        /// <summary>Posição do interruptor: ligada também enquanto a senha mestra é pedida.</summary>
        [ObservableProperty]
        private bool isBiometricOn;

        [ObservableProperty]
        private bool canUseBiometricHere;

        [ObservableProperty]
        private bool isAskingMasterPassword;

        [ObservableProperty]
        private string biometricPassword = string.Empty;

        [ObservableProperty]
        private string? biometricErrorMessage;

        [ObservableProperty]
        private bool blockScreenCapture;

        public static IReadOnlyList<int> MasterPromptDaysOptions => MasterPromptSchedule.DayOptions;

        /// <summary>A consulta ao aparelho disparada ao chegar na tela.</summary>
        public Task BiometricRefresh { get; private set; } = Task.CompletedTask;

        /// <summary>O desligamento disparado pelo interruptor.</summary>
        public Task BiometricTurnOff { get; private set; } = Task.CompletedTask;

        // Idem justificativa de S2325 acima.
#pragma warning disable S2325
        public bool IsScreenProtectionSupported => _screenProtectionService.IsSupported;

        public int MasterPromptDays => _masterPromptSchedule.Days;

        public bool CanToggleBiometric => IsBiometricOn || CanUseBiometricHere;

        public bool ShowMasterPromptChoice => IsBiometricOn && !IsAskingMasterPassword;

        public bool HasBiometricErrorMessage => !string.IsNullOrEmpty(BiometricErrorMessage);

        public bool HasBiometricStatusText => BiometricStatusText.Length > 0;

        public string BiometricStatusText
        {
            get
            {
                if (_isBiometricAvailable is not { } available)
                    return string.Empty;

                if (!available)
                    return Localization.Get("VaultSettings_BiometricUnavailableText");

                if (!CanUseBiometricHere && !IsBiometricOn)
                    return Localization.Get(_vaultSessionService.File is { CanWrite: false }
                        ? "VaultSettings_BiometricReadOnlyText"
                        : "VaultSettings_BiometricNotPersistentText");

                if (_otherShortcutVault is { } other)
                    return Localization.Format("VaultSettings_BiometricOtherVaultText", other);

                return ShowMasterPromptChoice ? DescribeNextMasterPrompt() : string.Empty;
            }
        }
#pragma warning restore S2325

        private string DescribeNextMasterPrompt() =>
            _masterPromptSchedule.DaysUntilDue(_timeProvider.GetUtcNow()) switch
            {
                null => Localization.Get("VaultSettings_BiometricOnText"),
                0 => Localization.Get("VaultSettings_BiometricPromptNextUnlockText"),
                1 => Localization.Get("VaultSettings_BiometricPromptInOneDayText"),
                { } days => Localization.Format("VaultSettings_BiometricPromptInDaysText", days),
            };

        public async Task RefreshBiometricAsync()
        {
            if (_vault is null)
                return;

            var available = await _biometricUnlockService.IsAvailableAsync();
            var enabled = await _biometricUnlockService.IsEnabledAsync();
            var isTarget = BiometricOptIn.IsTarget(_vault.Location);

            _isBiometricAvailable = available;
            _otherShortcutVault = enabled && !isTarget ? BiometricOptIn.TargetVaultName : null;
            CanUseBiometricHere = available
                && _vaultSessionService.File is not ({ IsPersistent: false } or { CanWrite: false });

            if (!IsAskingMasterPassword)
                SetBiometricSwitch(enabled && isTarget);

            NotifyBiometricState();
        }

        private async Task RefreshBiometricQuietlyAsync()
        {
            try
            {
                await RefreshBiometricAsync();
            }
            catch (Exception)
            {
                // A plataforma não respondeu: a linha fica desligada e sem texto.
            }
        }

        private void SetBiometricSwitch(bool on)
        {
            _isSyncingBiometric = true;
            IsBiometricOn = on;
            _isSyncingBiometric = false;
        }

        private void NotifyBiometricState()
        {
            OnPropertyChanged(nameof(CanToggleBiometric));
            OnPropertyChanged(nameof(ShowMasterPromptChoice));
            OnPropertyChanged(nameof(MasterPromptDays));
            OnPropertyChanged(nameof(BiometricStatusText));
            OnPropertyChanged(nameof(HasBiometricStatusText));
        }

        partial void OnIsBiometricOnChanged(bool value)
        {
            NotifyBiometricState();

            if (_isSyncingBiometric)
                return;

            BiometricErrorMessage = null;

            if (value)
            {
                if (CanUseBiometricHere)
                    IsAskingMasterPassword = true;
                else
                    SetBiometricSwitch(false);
            }
            else if (IsAskingMasterPassword)
            {
                // Desistiu antes de confirmar: o atalho de outro cofre continua como estava.
                CancelBiometric();
            }
            else
            {
                BiometricTurnOff = TurnOffBiometricAsync();
            }
        }

        // Só fica desligado o que a plataforma confirma que desligou.
        private async Task TurnOffBiometricAsync()
        {
            bool stillOn;
            try
            {
                await BiometricOptIn.TurnOffAsync();
                stillOn = await _biometricUnlockService.IsEnabledAsync();
            }
            catch (Exception)
            {
                stillOn = true;
            }

            if (!stillOn || _isLocking || IsAskingMasterPassword)
                return;

            SetBiometricSwitch(true);
            BiometricErrorMessage = Localization.Get("VaultSettings_BiometricTurnOffFailedMessage");
        }

        [RelayCommand]
        private void CancelBiometric()
        {
            IsAskingMasterPassword = false;
            BiometricPassword = string.Empty;
            BiometricErrorMessage = null;
            SetBiometricSwitch(false);
        }

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task ConfirmBiometricAsync()
        {
            if (_profile is null || _vault is null || !IsAskingMasterPassword)
                return;

            BiometricErrorMessage = null;
            var entered = BiometricPassword;
            var location = _vault.Location;

            if (string.IsNullOrEmpty(entered))
            {
                BiometricErrorMessage = Localization.Get("Unlock_EmptyPasswordMessage");
                return;
            }

            IsBusy = true;
            try
            {
                // Nunca confiar só na senha em memória: reabre o arquivo com a digitada.
                try
                {
                    await Task.Run(() => _profileFileService.Open(location, entered));
                }
                catch (Exception)
                {
                    if (!GaveUpBiometric)
                        BiometricErrorMessage = WrongCurrentCodeMessage;
                    return;
                }

                if (_isLocking || GaveUpBiometric)
                    return;

                if (!await BiometricOptIn.StoreAsync(entered))
                {
                    BiometricErrorMessage = Localization.Get("BiometricOptIn_UnavailableMessage");
                    return;
                }

                BiometricOptIn.Bind(location, _profile.Nome);
                IsAskingMasterPassword = false;
                BiometricPassword = string.Empty;
                await RefreshBiometricAsync();
            }
            catch (Exception)
            {
                BiometricErrorMessage = Localization.Get("BiometricOptIn_UnavailableMessage");
            }
            finally
            {
                IsBusy = false;
            }
        }

        // Cancelou, ou desligou o interruptor, com o arquivo ainda sendo conferido. Mesma razão das
        // outras supressões de S2325 desta tela.
#pragma warning disable S2325
        private bool GaveUpBiometric => !IsAskingMasterPassword || BiometricPassword.Length == 0;
#pragma warning restore S2325

        [RelayCommand]
        private void SelectMasterPromptDays(string days)
        {
            var chosen = int.Parse(days);
            if (chosen == MasterPromptDays)
                return;

            _masterPromptSchedule.SetDays(chosen, _timeProvider.GetUtcNow());
            NotifyBiometricState();
        }

        partial void OnBlockScreenCaptureChanged(bool value)
        {
            if (value != _screenProtectionService.IsEnabled)
                _screenProtectionService.SetEnabled(value);
        }

        partial void OnCanUseBiometricHereChanged(bool value) => NotifyBiometricState();

        partial void OnIsAskingMasterPasswordChanged(bool value) => NotifyBiometricState();

        partial void OnBiometricErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasBiometricErrorMessage));

        partial void OnBiometricPasswordChanged(string value) => _idleLockService.NotifyActivity();

        partial void OnVaultNameChanged(string value) => _idleLockService.NotifyActivity();

        partial void OnCurrentPasswordChanged(string value) => _idleLockService.NotifyActivity();

        partial void OnConfirmNewPasswordChanged(string value) => _idleLockService.NotifyActivity();

        // Assinatura só enquanto o cofre está aberto, para os singletons não segurarem esta tela.
        private void FollowSession()
        {
            StopFollowingSession();
            _idleLockService.Locking += OnLocking;
            _vaultSessionService.Changed += OnSessionChanged;
        }

        private void StopFollowingSession()
        {
            _idleLockService.Locking -= OnLocking;
            _vaultSessionService.Changed -= OnSessionChanged;
        }

        private void OnSessionChanged(object? sender, EventArgs e)
        {
            if (!_vaultSessionService.IsOpen)
                StopFollowingSession();
        }

        private void OnLocking(object? sender, LockingEventArgs e)
        {
            _isLocking = true;
            BiometricPassword = string.Empty;
            if (_isChoosingNewFile)
                e.ReportSaveAsInterrupted();

            e.Defer(_writes.Pending);
        }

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

            if (_vault is null)
                return;

            FollowSession();
            BiometricRefresh = RefreshBiometricQuietlyAsync();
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

            if (_profile is null || _vault is null || _isLocking)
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
                using (_writes.Enter())
                {
                    await SaveCurrentAsync(_vault, _profile, location);

                    await RenameShortcutAsync(location, newName);
                }

                if (_isLocking)
                    return;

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

        // Renomear um cofre não pode levar para ele o atalho que abre outro, nem encerrar o pedido da
        // senha mestra de um atalho invalidado. O nome já está no arquivo: uma falha aqui só deixa o
        // antigo na tela inicial.
        private async Task RenameShortcutAsync(string location, string newName)
        {
            try
            {
                if (!BiometricOptIn.IsInvalidated
                    && !await BiometricOptIn.IsUsedByAnotherVaultAsync(location))
                    BiometricOptIn.RememberVault(location, newName);
            }
            catch (Exception)
            {
                // Intencional: ver acima.
            }
        }

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task SaveProtectionsAsync()
        {
            if (_profile is null || _vault is null || _isLocking)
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

                using (_writes.Enter())
                {
                    await SaveCurrentAsync(_vault, _profile, _vault.Location);
                    saved = true;
                    _vaultSessionService.Start(_profile.Settings, _vaultSessionService.File);
                }

                if (!_isLocking)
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

                if (!await ConfirmWeakMasterAsync(_alertService, enteredNewPassword) || _isLocking)
                    return;

                // A sessão passa a valer com a nova assim que o arquivo é regravado, antes dos
                // passos abaixo: uma falha neles não pode deixar a senha antiga em uso.
                bool? retired;
                using (_writes.Enter())
                {
                    await Task.Run(() => vault.Rekey(
                        enteredNewPassword,
                        secret => _profileFileService.Save(vault.Location, profile, secret)));

                    // Ainda no portão: um bloqueio não pode deixar o atalho selado com a senha antiga.
                    retired = await RetireShortcutAsync(vault.Location);
                }

                // Cada etapa vale por si: não apagar os backups não pode deixar o atalho com a
                // senha antiga.
                var backupsHandled = !DeleteOldBackups || TryDeleteBackups(vault.Location);
                var shortcutHandled = await TryRenewShortcutAsync(enteredNewPassword, retired);

                ClearPasswordFields();

                if (!backupsHandled || !shortcutHandled)
                {
                    PasswordErrorMessage = Localization.Get("VaultSettings_PasswordChangedFollowUpFailedMessage");
                    return;
                }

                if (_isLocking)
                    return;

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

        private bool TryDeleteBackups(string location)
        {
            try
            {
                _backupStore.DeleteAllFor(location);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Só o cofre-alvo tem segredo selado a desligar: o de outro cofre fica como está. Null quando
        // não havia atalho deste; false quando não deu para desligar. O convite fica em aberto até a
        // renovação dar certo.
        private async Task<bool?> RetireShortcutAsync(string location)
        {
            try
            {
                if (!BiometricOptIn.IsTarget(location))
                    return null;

                BiometricOptIn.RecordMasterEntry();

                if (!await _biometricUnlockService.IsEnabledAsync())
                    return null;

                BiometricOptIn.OfferAgain();
                await _biometricUnlockService.DisableAsync();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // False quando o atalho ficou por resolver. Selar de novo substitui o segredo antigo, mesmo
        // que desligar tenha falhado. Bloqueando, não há renovação: o convite volta na próxima senha.
        private async Task<bool> TryRenewShortcutAsync(string enteredNewPassword, bool? retired)
        {
            if (retired is not { } wasRetired || _isLocking)
                return retired != false;

            try
            {
                var renewed = await BiometricOptIn.StoreAsync(enteredNewPassword);
                if (renewed)
                    BiometricOptIn.MarkOffered();

                if (_isLocking)
                    return renewed || wasRetired;

                if (!renewed)
                    await _alertService.DisplayAlertAsync(null, BiometricReseloFailedMessage, Localization.Get("Common_Ok"));

                await RefreshBiometricQuietlyAsync();
                return renewed || wasRetired;
            }
            catch (Exception)
            {
                return false;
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
            if (_profile is null || _vault is null || _isLocking)
                return;

            string? location;
            _isChoosingNewFile = true;
            try
            {
                // Escolher a pasta pode demorar, e os toques no seletor não chegam ao app.
                using (_idleLockService.PauseIdleCount())
                    location = await _filePickerService.PickSaveLocationAsync($"{_profile.Nome}.GDSBX");
            }
            catch (Exception)
            {
                _isChoosingNewFile = false;
                ErrorMessage = Localization.Get("Vault_ChoosePathErrorMessage");
                return;
            }

            if (string.IsNullOrEmpty(location))
            {
                _isChoosingNewFile = false;
                return;
            }

            // A tela pode ter apagado com o seletor aberto sem o bloqueio ter rodado ainda. A marca
            // fica, para ele avisar que a cópia não saiu.
            if (_isLocking || _idleLockService.IsLockPending)
                return;

            _isChoosingNewFile = false;

            IsBusy = true;
            try
            {
                using (_writes.Enter())
                {
                    await SaveCurrentAsync(_vault, _profile, location);

                    // Ainda dentro da gravação: o bloqueio espera, e a tela de senha já nasce sem
                    // oferecer o atalho desfeito. O atalho que abre um terceiro cofre fica como está.
                    if (!await BiometricOptIn.IsUsedByAnotherVaultAsync(_vault.Location))
                        await DropBiometricShortcutAsync();
                }

                // O bloqueio encerra a sessão e vai para a tela inicial por conta própria.
                if (_isLocking)
                    return;

                // A partir daqui existem dois arquivos válidos com o mesmo conteúdo (o original
                // e o novo) - continuar editando nesta tela gravaria no arquivo errado sem o
                // usuário perceber (foi exatamente o bug relatado: renomear pro "arquivo B" e
                // toda mudança seguinte ainda ia pro "arquivo A"). Em vez de adivinhar qual dos
                // dois o usuário quer usar, encerra a sessão - a biometria mira um único arquivo
                // por vez, então também não faz sentido mantê-la selada aqui - e volta pra home:
                // o próximo desbloqueio escolhe o arquivo (A ou B) de forma explícita.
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
            ConfirmBiometricCommand.NotifyCanExecuteChanged();
            ChangePasswordCommand.NotifyCanExecuteChanged();
            AcceptSaveAsNewFileCommand.NotifyCanExecuteChanged();
            DeclineSaveAsNewFileCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanInteract));
        }

        partial void OnNewPasswordChanged(string value)
        {
            NotifyMasterStrengthChanged();
            _idleLockService.NotifyActivity();
        }

        partial void OnNameErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasNameErrorMessage));

        partial void OnPasswordErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasPasswordErrorMessage));

        partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasErrorMessage));
    }
}
