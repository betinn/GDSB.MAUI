using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;
using System.ComponentModel;
using System.Text.Json;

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

        private string FollowUpFailedMessage => Localization.Get("VaultSettings_PasswordChangedFollowUpFailedMessage");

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
        private readonly ExternalCopyTracker _externalCopies;
        private readonly WriteGate _writes = new();

        private bool _isLocking;
        private bool _isCheckingOutside;

        // O cofre cujas recargas esta tela está acompanhando.
        private OpenVault? _followedVault;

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
            VaultBackups backups,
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
            _externalCopies = vaultAccess.ExternalCopies;
            _backupStore = backups.Store;
            Copy = backups.Copy;
            Copy.PropertyChanged += OnCopyPropertyChanged;
            _alertService = alertService;
            BiometricOptIn = protections.BiometricOptIn;
            blockScreenCapture = _screenProtectionService.IsEnabled;
        }

        public BiometricOptInCoordinator BiometricOptIn { get; }

        /// <summary>Cópia do cofre fora do aparelho.</summary>
        public VaultCopyViewModel Copy { get; }

        /// <summary>
        /// Disparado só quando nome, proteções ou senha são gravados com sucesso - mesmo selo de
        /// confirmação (modo Update) da VaultPage, nunca numa gravação que falhou.
        /// </summary>
        public event EventHandler? SettingsSaved;

        /// <summary>Aviso discreto de que o cofre foi recarregado ao voltar para o app.</summary>
        public event EventHandler<string>? ToastRequested;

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
        private bool deleteOldBackups;

        [ObservableProperty]
        private string? passwordErrorMessage;

        // Aparece só depois de um save bem-sucedido que mexeu no ponto de desbloqueio (nome ou
        // senha) - nunca por causa das proteções, que gravam no arquivo atual sem prompt nenhum.
        [ObservableProperty]
        private bool showSaveAsNewFileOffer;

        [ObservableProperty]
        private bool isBusy;

        /// <summary>Conferindo de quem é cada backup, o que pode levar um minuto.</summary>
        [ObservableProperty]
        private bool isCheckingBackups;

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

        public bool CanInteract => !IsBusy && !Copy.IsBusy;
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
            _followedVault = _vault;
            _followedVault!.Reloaded += OnVaultReloaded;
        }

        private void StopFollowingSession()
        {
            _idleLockService.Locking -= OnLocking;
            _vaultSessionService.Changed -= OnSessionChanged;
            if (_followedVault is not null)
                _followedVault.Reloaded -= OnVaultReloaded;
        }

        private void OnSessionChanged(object? sender, EventArgs e)
        {
            if (!_vaultSessionService.IsOpen)
                StopFollowingSession();
        }

        private void OnLocking(object? sender, LockingEventArgs e)
        {
            _isLocking = true;
            _vault?.Freeze();
            BiometricPassword = string.Empty;
            if (_isChoosingNewFile || Copy.IsChoosingDestination)
                e.ReportSaveAsInterrupted();

            Copy.Lock();
            e.Defer(_writes.Pending);
            e.Defer(Copy.Pending);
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

            _vault = OpenVault.From(query, _vault, _timeProvider);

            if (_vault is null)
                return;

            if (_profile is not null)
                Copy.Attach(_profile, _vault);

            FollowSession();
            BiometricRefresh = RefreshBiometricQuietlyAsync();
        }

        // O cofre ou a cópia dele sendo gravados: nem voltar nem fechar a janela agora.
        public bool IsSaving => IsBusy || Copy.IsSavingCopy;

        protected override string MasterCandidate => NewPassword;

        /// <summary>
        /// A View chama ao voltar o foco e quando a página reaparece. Um arquivo mudado por fora é
        /// recarregado; o que foi digitado e não salvo fica. Qualquer falha é silenciosa.
        /// </summary>
        public async Task CheckOutsideChangeAsync()
        {
            if (_isCheckingOutside || !CanInteract || _profile is not { } profile || _vault is not { } vault)
                return;

            _isCheckingOutside = true;
            try
            {
                if (await vault.CheckAsync(profile, _profileFileService) is { } read)
                    ToastRequested?.Invoke(this, Localization.Get(read.ReloadedToastKey));
            }
            catch (Exception)
            {
                // Intencional, ver o comentário do método.
            }
            finally
            {
                _isCheckingOutside = false;
            }
        }

        // Os campos que a pessoa não mexeu acompanham o arquivo, qualquer que seja a tela que o recarregou.
        private void OnVaultReloaded(object? sender, VaultReloadedEventArgs e)
        {
            if (_profile is not { } profile)
                return;

            var previous = e.PreviousSettings;
            var current = profile.Settings;
            VaultName = Follow(VaultName, e.PreviousName, profile.Nome);
            ClipboardClearEnabled = Follow(ClipboardClearEnabled, previous.ClipboardClearEnabled, current.ClipboardClearEnabled);
            ClipboardClearSeconds = Follow(ClipboardClearSeconds, previous.ClipboardClearSeconds, current.ClipboardClearSeconds);
            AutoLockEnabled = Follow(AutoLockEnabled, previous.AutoLockEnabled, current.AutoLockEnabled);
            AutoLockMinutes = Follow(AutoLockMinutes, previous.AutoLockMinutes, current.AutoLockMinutes);
            BackupRetentionMode = Follow(BackupRetentionMode, previous.BackupRetentionMode, current.BackupRetentionMode);
            BackupRetentionCount = Follow(BackupRetentionCount, previous.BackupRetentionCount, current.BackupRetentionCount);
            BackupRetentionDays = Follow(BackupRetentionDays, previous.BackupRetentionDays, current.BackupRetentionDays);
            Copy.Refresh();

            // Só quando mudaram: iniciar a sessão de novo recomeça a contagem de inatividade.
            if (_vaultSessionService.IsOpen
                && JsonSerializer.Serialize(_vaultSessionService.Settings) != JsonSerializer.Serialize(current))
                _vaultSessionService.Start(current, _vaultSessionService.File);
        }

        private static T Follow<T>(T field, T previous, T current) =>
            EqualityComparer<T>.Default.Equals(field, previous) ? current : field;

        // Nada foi gravado. Recarrega e devolve o que dizer à pessoa.
        private async Task<string> ReloadRefusedAsync(OpenVault vault, VaultEdit edit)
        {
            try
            {
                if (await vault.ReloadAsync(_profile!, _profileFileService, edit) is not { } read)
                    return Localization.Get("Conflict_SettingsUnreadableMessage");

                // A mensagem do campo não fala do backup.
                if (read.KeptMine)
                    ToastRequested?.Invoke(this, Localization.Get(read.ReloadedToastKey));

                return Localization.Get("Conflict_SettingsReloadedMessage");
            }
            catch (Exception ex)
            {
                return Localization.Get(OpenVault.CannotBeOpened(ex)
                    ? "Conflict_SettingsUnopenableMessage"
                    : "Conflict_SettingsUnreadableMessage");
            }
        }

        // A senha digitada não abriu o arquivo: se ele mudou e nem a senha atual o abre, o problema
        // não é o que a pessoa digitou.
        private async Task<string> DescribeRefusedCodeAsync(OpenVault vault)
        {
            try
            {
                // O arquivo ficou pela metade numa gravação daqui: nenhuma senha o abre.
                if (await Task.Run(() => _profileFileService.InspectOwnWrite(vault.Location)) == OwnWriteState.Partial)
                    return GenericSaveErrorMessage;

                await Task.Run(() => vault.ReadOutsideChange(_profileFileService));
            }
            catch (Exception ex) when (OpenVault.CannotBeOpened(ex))
            {
                return Localization.Get("Conflict_SettingsUnopenableMessage");
            }
            catch (Exception)
            {
                // Não dá para saber: vale a mensagem de sempre.
            }

            return WrongCurrentCodeMessage;
        }

        [RelayCommand]
        private Task GoBackAsync()
        {
            // Durante a gravação, um erro apareceria numa tela que a pessoa já deixou.
            if (IsSaving)
                return Task.CompletedTask;

            Copy.ClearSecrets();
            return _navigationService.GoBackAsync();
        }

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

            using var edit = _vault.BeginChange();
            IsBusy = true;
            try
            {
                _profile.Nome = newName;
                using (_writes.Enter())
                {
                    await SaveCurrentAsync(_vault, _profile, () =>
                    {
                        if (newName != previousName)
                            _externalCopies.RecordChange(location);
                    });
                    Copy.Refresh();

                    await RenameShortcutAsync(location, newName);
                }

                if (_isLocking)
                    return;

                SettingsSaved?.Invoke(this, EventArgs.Empty);
                ShowSaveAsNewFileOffer = true;
            }
            catch (VaultChangedOutsideException)
            {
                _profile.Nome = previousName;
                NameErrorMessage = await ReloadRefusedAsync(_vault, edit);
            }
            catch (Exception)
            {
                // Um nome que não foi gravado não pode ir junto na próxima gravação.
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

            ErrorMessage = null;
            using var edit = _vault.BeginChange();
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
                    await SaveCurrentAsync(_vault, _profile);
                    saved = true;
                    _vaultSessionService.Start(_profile.Settings, _vaultSessionService.File);
                }

                if (!_isLocking)
                    SettingsSaved?.Invoke(this, EventArgs.Empty);
            }
            catch (VaultChangedOutsideException)
            {
                _profile.Settings = previousSettings;
                ErrorMessage = await ReloadRefusedAsync(_vault, edit);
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

            // Guardadas aqui: a atual que prova os backups é a que abriu o arquivo, e a nova que vai para
            // ele é a conferida e confirmada.
            var enteredCurrentPassword = CurrentPassword;
            var enteredNewPassword = NewPassword;

            using var edit = vault.BeginChange();
            IsBusy = true;
            try
            {
                // Nunca confiar só na senha em memória - reabre o arquivo com a senha atual
                // informada pelo usuário.
                try
                {
                    await Task.Run(() => _profileFileService.Open(vault.Location, enteredCurrentPassword));
                }
                catch (Exception)
                {
                    PasswordErrorMessage = await DescribeRefusedCodeAsync(vault);
                    return;
                }

                if (!await ConfirmWeakMasterAsync(_alertService, enteredNewPassword) || _isLocking)
                    return;

                // A sessão passa a valer com a nova assim que o arquivo é regravado, antes dos
                // passos abaixo: uma falha neles não pode deixar a senha antiga em uso.
                bool? retired;
                using (_writes.Enter())
                {
                    await ProveOldBackupsAsync(vault.Location, profile, enteredCurrentPassword);
                    await Task.Run(() => vault.Rekey(
                        enteredNewPassword,
                        profile,
                        (secret, options) =>
                        {
                            var signature = _profileFileService.Save(vault.Location, profile, secret, options);
                            _externalCopies.RecordMasterPasswordChange(vault.Location);
                            return signature;
                        }));

                    // Ainda no portão: um bloqueio não pode deixar o atalho selado com a senha antiga.
                    retired = await RetireShortcutAsync(vault.Location);
                }

                Copy.Refresh();

                // Cada etapa vale por si: não apagar os backups não pode deixar o atalho com a
                // senha antiga.
                var (backupsProblem, keptBackups) = await DeleteOldBackupsAsync(vault.Location, enteredNewPassword);
                var shortcutHandled = await TryRenewShortcutAsync(enteredNewPassword, retired);

                ClearPasswordFields();

                if (backupsProblem is not null || !shortcutHandled)
                {
                    PasswordErrorMessage = backupsProblem ?? FollowUpFailedMessage;
                }
                else if (!_isLocking)
                {
                    SettingsSaved?.Invoke(this, EventArgs.Empty);
                    ShowSaveAsNewFileOffer = true;
                }

                // Por último: o aviso fica na tela até a pessoa responder.
                await TellAboutKeptBackupsAsync(keptBackups);
            }
            catch (VaultChangedOutsideException)
            {
                PasswordErrorMessage = await ReloadRefusedAsync(vault, edit);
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

        // Os guardados por versões anteriores do app só saem com prova de que são deste cofre, e depois da
        // troca eles já não abrem com a senha em uso. Sem a prova, só ficam backups a mais.
        private async Task ProveOldBackupsAsync(string location, Profile profile, string enteredCurrentPassword)
        {
            if (!DeleteOldBackups)
                return;

            IsCheckingBackups = true;
            try
            {
                await Task.Run(() => _profileFileService.ProveBackups(location, profile, enteredCurrentPassword));
            }
            catch (Exception)
            {
                // Intencional: ver acima.
            }
            finally
            {
                IsCheckingBackups = false;
            }
        }

        // Problem é o que dizer à pessoa quando não deu para apagar, e Kept, quantos ficaram depois de
        // apagar (null quando não deu para conferir). A gravação pode não ter acusado erro e o cofre não
        // abrir: aí os backups são a única versão que resta.
        private async Task<(string? Problem, int? Kept)> DeleteOldBackupsAsync(string location, string enteredNewPassword)
        {
            if (!DeleteOldBackups)
                return (null, 0);

            try
            {
                await Task.Run(() => _profileFileService.Open(location, enteredNewPassword));
            }
            catch (Exception)
            {
                return (Localization.Get("VaultSettings_OldBackupsKeptMessage"), 0);
            }

            try
            {
                await Task.Run(() => _backupStore.DeleteAllFor(location));
            }
            catch (Exception)
            {
                return (FollowUpFailedMessage, 0);
            }

            return (null, await CountBackupsAsync(location));
        }

        private async Task<int?> CountBackupsAsync(string location)
        {
            try
            {
                return await Task.Run(() => _backupStore.List().Count(b => b.OriginLocation == location));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private async Task TellAboutKeptBackupsAsync(int? kept)
        {
            if (kept == 0 || _isLocking)
                return;

            var message = kept switch
            {
                null => Localization.Get("VaultSettings_BackupsNotChecked"),
                1 => Localization.Get("VaultSettings_SomeBackupsKeptOne"),
                { } many => Localization.Format("VaultSettings_SomeBackupsKeptMany", many),
            };

            try
            {
                await _alertService.DisplayAlertAsync(null, message, Localization.Get("Common_Ok"));
            }
            catch (Exception)
            {
                // A senha já foi trocada: um aviso que não aparece não pode virar erro de gravação.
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
            DeleteOldBackups = false;
        }
#pragma warning restore S2325

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task AcceptSaveAsNewFileAsync()
        {
            if (_profile is null || _vault is null || _isLocking || !CanInteract)
                return;

            string? location;
            _isChoosingNewFile = true;
            try
            {
                // Escolher a pasta pode demorar, e os toques no seletor não chegam ao app.
                using (_idleLockService.PauseIdleCount())
                    location = await _filePickerService.PickSaveLocationAsync(VaultFileNaming.For(_profile.Nome));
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

            if (!CanInteract)
                return;

            using var edit = _vault.BeginChange();
            IsBusy = true;
            try
            {
                // Escolher o próprio cofre aberto é regravá-lo, sem as concessões de um arquivo novo.
                using (_writes.Enter())
                {
                    var vault = _vault;
                    if (await Task.Run(() => vault.IsStoredAt(location, _profileFileService)))
                        await SaveCurrentAsync(_vault, _profile);
                    else
                        await SaveToAnotherFileAsync(_vault, _profile, location);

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
            catch (VaultChangedOutsideException)
            {
                ErrorMessage = await ReloadRefusedAsync(_vault, edit);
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

        // Grava no cofre aberto, conferindo que ele não mudou por fora.
        private Task SaveCurrentAsync(OpenVault vault, Profile profile, Action? onSaved = null) =>
            Task.Run(() => vault.Write(profile, SaveBackup.Default, (secret, options) =>
            {
                var signature = _profileFileService.Save(vault.Location, profile, secret, options);
                onSaved?.Invoke();
                return signature;
            }));

        // Um arquivo recém-escolhido no seletor não tem o que conferir.
        private Task SaveToAnotherFileAsync(OpenVault vault, Profile profile, string location) =>
            Task.Run(() => vault.Use(secret =>
            {
                _profileFileService.Save(location, profile, secret, SaveOptions.NewFile);
                _externalCopies.StartFrom(vault.Location, location);
            }));

        private void OnCopyPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(VaultCopyViewModel.IsBusy))
                NotifyCanInteract();
        }

        private void NotifyCanInteract()
        {
            SaveNameCommand.NotifyCanExecuteChanged();
            SaveProtectionsCommand.NotifyCanExecuteChanged();
            ConfirmBiometricCommand.NotifyCanExecuteChanged();
            ChangePasswordCommand.NotifyCanExecuteChanged();
            AcceptSaveAsNewFileCommand.NotifyCanExecuteChanged();
            DeclineSaveAsNewFileCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanInteract));
        }

        partial void OnIsBusyChanged(bool value)
        {
            Copy.SetHostBusy(value);
            NotifyCanInteract();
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
