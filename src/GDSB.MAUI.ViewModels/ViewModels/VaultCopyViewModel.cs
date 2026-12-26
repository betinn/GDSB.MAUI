using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;
using GDSB.Domain.Trash;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;
using System.Globalization;

namespace GDSB.MAUI.ViewModels
{
    // Cópia do cofre fora do aparelho: estado, aviso, gravar e testar. Hospedado pela tela de
    // configurações, que o liga ao cofre aberto e o faz esperar pelas próprias gravações.
    public partial class VaultCopyViewModel : LocalizedObject
    {
        private readonly IVaultCopyService _copyService;
        private readonly ICopyDestinationDescriber _describer;
        private readonly ExternalCopyTracker _tracker;
        private readonly IFilePickerService _filePickerService;
        private readonly IIdleLockService _idleLockService;
        private readonly TimeProvider _timeProvider;
        private readonly WriteGate _writes = new();

        private Profile? _profile;
        private OpenVault? _vault;
        private ExternalCopyState _state = ExternalCopyState.Empty;
        private string? _testLocation;
        private bool _isLocking;

        public VaultCopyViewModel(
            IVaultCopyService copyService,
            ICopyDestinationDescriber describer,
            ExternalCopyTracker tracker,
            IFilePickerService filePickerService,
            IIdleLockService idleLockService,
            TimeProvider timeProvider,
            ILocalizationService localizationService)
            : base(localizationService)
        {
            _copyService = copyService;
            _describer = describer;
            _tracker = tracker;
            _filePickerService = filePickerService;
            _idleLockService = idleLockService;
            _timeProvider = timeProvider;
        }

        /// <summary>Escolhendo, gravando ou testando: nada do cofre é gravado enquanto isso.</summary>
        [ObservableProperty]
        private bool isBusy;

        [ObservableProperty]
        private bool isSavingCopy;

        [ObservableProperty]
        private string saveResultTitle = string.Empty;

        [ObservableProperty]
        private string saveResultText = string.Empty;

        [ObservableProperty]
        private bool isSaveSuccess;

        [ObservableProperty]
        private bool isTestingCopy;

        [ObservableProperty]
        private string testFileName = string.Empty;

        [ObservableProperty]
        private string testPassword = string.Empty;

        [ObservableProperty]
        private string testResultText = string.Empty;

        [ObservableProperty]
        private bool isTestSuccess;

        // A tela anfitriã está gravando.
        private bool _isHostBusy;

        // S2325 ("make static") é falso positivo: todas leem estado por instância e precisam ser de
        // instância para o binding do XAML.
#pragma warning disable S2325
        public bool CanInteract => !IsBusy && !_isHostBusy;

        // De uma cópia perdida a tela não mostra data, lugar nem conferência: só o aviso.
        public bool HasCopy => _state.CopiedAtUtc is not null && !_state.IsLost;

        public bool IsNeverCopied => _state.CopiedAtUtc is null;

        public string NoCopyText => Localization.Get("Copy_None");

        public string CopyWhenText
        {
            get
            {
                if (!HasCopy || _state.CopiedAtUtc is not { } copiedAt)
                    return string.Empty;

                var local = TimeZoneInfo.ConvertTime(copiedAt, _timeProvider.LocalTimeZone);
                var culture = CultureInfo.GetCultureInfo(Localization.Current.Code);
                return Localization.Format("Copy_WhenFormat", local.ToString("g", culture));
            }
        }

        public string CopyWhereText
        {
            get
            {
                var label = _state.DestinationLabel ?? string.Empty;
                var fileName = _state.FileName ?? string.Empty;

                if (!HasCopy || label.Length == 0)
                    return HasCopy ? fileName : string.Empty;

                return fileName.Length == 0 ? label : Localization.Format("Copy_WhereFormat", label, fileName);
            }
        }

        public bool HasCopyWhere => CopyWhereText.Length > 0;

        public string CopyCheckedText => HasCopy ? Localization.Get("Copy_Checked") : string.Empty;

        public bool IsCopyOnThisDevice => HasCopy && _state.IsOffDevice == false;

        public bool IsCopyPlaceUnknown => HasCopy && _state.IsOffDevice is null;

        public bool CopyUsesOldPassword => HasCopy && _state.UsesOldPassword;

        public string CopyOldPasswordText =>
            CopyUsesOldPassword ? Localization.Get("Copy_OldPasswordNote") : string.Empty;

        // Liga o aviso amarelo: sem a última cópia, o cofre inteiro está sem cópia, mesmo sem alteração.
        public bool HasPendingChanges => _state.IsLost || _state.ChangesSinceCopy > 0;

        public string PendingChangesText => _state switch
        {
            { IsLost: true } => Localization.Get("Copy_LostTitle"),
            { ChangesSinceCopy: <= 0 } => string.Empty,
            { ChangesSinceCopy: 1 } => Localization.Get("Copy_PendingOne"),
            var state => Localization.Format("Copy_PendingFormat", state.ChangesSinceCopy),
        };

        public string PendingChangesHint => Localization.Get(_state switch
        {
            { IsLost: true } => "Copy_LostHint",
            { ChangesSinceCopy: 1 } => "Copy_PendingHintOne",
            _ => "Copy_PendingHint",
        });

        // Numa cópia que ficou no aparelho a contagem não começa nela: "depois dela" seria mentira.
        public bool IsCopyOutdated => HasCopy && !IsCopyOnThisDevice && HasPendingChanges;

        public string CopyOutdatedText
        {
            get
            {
                if (!IsCopyOutdated)
                    return string.Empty;

                return _state.ChangesSinceCopy == 1
                    ? Localization.Get("Copy_OutdatedOne")
                    : Localization.Format("Copy_OutdatedFormat", _state.ChangesSinceCopy);
            }
        }

        public string ProgressText => Localization.Get("Copy_Progress");

        public bool HasSaveResult => SaveResultText.Length > 0;

        public bool HasSaveResultTitle => SaveResultTitle.Length > 0;

        public string TestPromptText => IsTestingCopy
            ? Localization.Format("Copy_TestPrompt", TestFileName)
            : string.Empty;

        public bool HasTestResult => TestResultText.Length > 0;
#pragma warning restore S2325

        internal Task Pending => _writes.Pending;

        // Bloqueando agora, a cópia não sai, e o seletor pode ter deixado um arquivo vazio.
        internal bool IsChoosingDestination { get; private set; }

        internal void Attach(Profile profile, OpenVault vault)
        {
            _profile = profile;
            _vault = vault;
            Refresh();
        }

        internal void Refresh()
        {
            _state = _vault is null ? ExternalCopyState.Empty : _tracker.Get(_vault.Location);
            OnPropertyChanged(string.Empty);
        }

        internal void SetHostBusy(bool value)
        {
            _isHostBusy = value;
            NotifyCanInteract();
        }

        internal void Lock()
        {
            _isLocking = true;
            ClearSecrets();
        }

        /// <summary>A View chama ao sair da tela: a senha digitada não fica no campo.</summary>
#pragma warning disable S2325 // falso positivo: TestPassword é de instância, gerada pelo [ObservableProperty]
        public void ClearSecrets() => TestPassword = string.Empty;
#pragma warning restore S2325

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task SaveCopyAsync()
        {
            if (_profile is null || _vault is null || _isLocking || !CanInteract)
                return;

            var vault = _vault;
            var profile = _profile;
            IsBusy = true;
            try
            {
                var destination = await PickDestinationAsync(profile.Nome);
                if (string.IsNullOrEmpty(destination))
                {
                    IsChoosingDestination = false;
                    return;
                }

                // A tela pode ter apagado com o seletor aberto sem o bloqueio ter rodado ainda. A marca
                // fica, para ele avisar que a cópia não saiu.
                if (IsLockingOrDue)
                    return;

                IsChoosingDestination = false;

                ShowSaveResult(string.Empty, string.Empty, success: false);
                using (_writes.Enter())
                {
                    IsSavingCopy = true;
                    var (result, staysOnDevice) = await Task.Run(() => CopyAndRecord(vault, profile, destination));
                    Refresh();
                    ShowCopy(result, staysOnDevice);
                }
            }
            catch (Exception)
            {
                ShowSaveResult(string.Empty, Localization.Get("Copy_WriteFailed"), success: false);
            }
            finally
            {
                IsSavingCopy = false;
                IsBusy = false;
            }
        }

        private async Task<string?> PickDestinationAsync(string vaultName)
        {
            try
            {
                IsChoosingDestination = true;

                // Escolher a pasta pode demorar, e os toques no seletor não chegam ao app.
                using (_idleLockService.PauseIdleCount())
                {
                    return await _filePickerService.PickSaveLocationAsync(
                        VaultFileNaming.ForCopy(vaultName, _timeProvider.GetLocalNow()));
                }
            }
            catch (Exception)
            {
                ShowSaveResult(string.Empty, Localization.Get("Vault_ChoosePathErrorMessage"), success: false);
                return null;
            }
        }

        private bool IsLockingOrDue => _isLocking || _idleLockService.IsLockPending;

        // Dentro do Use: nenhuma gravação do cofre acontece enquanto ele é copiado, e a contagem é
        // zerada antes que a próxima possa somar.
        private (VaultCopyResult Result, bool StaysOnDevice) CopyAndRecord(
            OpenVault vault, Profile profile, string destination)
        {
            VaultCopyResult? result = null;
            var staysOnDevice = false;
            vault.Use(secret =>
            {
                result = _copyService.Copy(vault.Location, destination, secret, profile);
                if (result.Destination == VaultCopyDestinationState.Incomplete)
                    _tracker.LoseCopyAt(destination);

                if (!result.Succeeded)
                    return;

                var place = Describe(destination);
                staysOnDevice = place.IsOffDevice == false;
                _tracker.RecordCopy(vault.Location, destination, place, _timeProvider.GetUtcNow());
            });

            return (result!, staysOnDevice);
        }

        private CopyDestination Describe(string destination)
        {
            try
            {
                return _describer.Describe(destination);
            }
            catch (Exception)
            {
                return new CopyDestination(string.Empty, null, null);
            }
        }

        // staysOnDevice é da cópia de agora: o estado pode continuar sendo o de uma anterior, de fora.
        private void ShowCopy(VaultCopyResult result, bool staysOnDevice)
        {
            var message = Localization.Get(result.Status switch
            {
                // Numa cópia que ficou neste aparelho não há nuvem para conferir.
                VaultCopyStatus.Copied => staysOnDevice ? "Copy_Checked" : "Copy_CloudNote",
                VaultCopyStatus.AlreadyUpToDate => "Copy_AlreadyUpToDate",
                VaultCopyStatus.MayBeTheVaultItself => "Copy_MayBeTheVaultItself",
                VaultCopyStatus.SameAsSource => "Copy_SameAsSource",
                VaultCopyStatus.SourceUnreadable or VaultCopyStatus.SourceNotOpened => "Copy_SourceFailed",
                VaultCopyStatus.SourceChanged => "Copy_SourceChanged",
                VaultCopyStatus.DestinationUnreadable => "Copy_DestinationUnreadable",
                VaultCopyStatus.BackupFailed => "Copy_BackupFailed",
                VaultCopyStatus.VerificationFailed => "Copy_VerificationFailed",
                _ => "Copy_WriteFailed",
            });

            if (staysOnDevice)
                message = $"{message}\n{Localization.Get("Copy_OnThisDevice")}";

            if (result.Destination == VaultCopyDestinationState.Incomplete)
                message = $"{message} {Localization.Get("Copy_DestinationIncomplete")}";

            ShowSaveResult(
                result.Succeeded ? Localization.Get("Copy_DoneTitle") : string.Empty,
                message,
                result.Succeeded);
        }

        // S2325 é falso positivo: a propriedade é de instância, gerada pelo [ObservableProperty], que o Sonar não vê.
#pragma warning disable S2325
        private void ShowSaveResult(string title, string message, bool success)
        {
            SaveResultTitle = title;
            IsSaveSuccess = success;
            SaveResultText = message;
        }
#pragma warning restore S2325

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task PickCopyToTestAsync()
        {
            if (_isLocking || !CanInteract)
                return;

            IsBusy = true;
            try
            {
                PickedFile? picked;
                using (_idleLockService.PauseIdleCount())
                    picked = await _filePickerService.PickFileNameAsync();

                if (picked is null || IsLockingOrDue)
                    return;

                CancelTest();
                if (IsTheOpenVault(picked.Location))
                {
                    ShowTestResult(Localization.Get("Copy_TestIsTheVault"), success: false);
                    return;
                }

                _testLocation = picked.Location;
                TestFileName = picked.DisplayName;
                IsTestingCopy = true;
            }
            catch (Exception)
            {
                ShowTestResult(Localization.Get("Unlock_FilePickerErrorMessage"), success: false);
            }
            finally
            {
                IsBusy = false;
            }
        }

        // Testar o próprio cofre diria que há uma cópia boa onde não há nenhuma.
        private bool IsTheOpenVault(string location) =>
            string.Equals(location, _vault?.Location, StringComparison.OrdinalIgnoreCase);

        [RelayCommand]
        private void CancelTest()
        {
            _testLocation = null;
            IsTestingCopy = false;
            TestFileName = string.Empty;
            TestPassword = string.Empty;
            ShowTestResult(string.Empty, success: false);
        }

        // Só lê: nem o cofre nem o estado das cópias mudam.
        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task RunTestAsync()
        {
            if (_testLocation is not { } location || _isLocking || !CanInteract)
                return;

            var entered = TestPassword;
            if (string.IsNullOrEmpty(entered))
            {
                ShowTestResult(Localization.Get("Unlock_EmptyPasswordMessage"), success: false);
                return;
            }

            ShowTestResult(string.Empty, success: false);
            IsBusy = true;
            try
            {
                var openVault = _vault?.Location;
                var result = await Task.Run(() => _copyService.Test(location, entered, openVault));

                // Desistiu ou trocou de arquivo enquanto abria.
                if (_testLocation != location || _isLocking)
                    return;

                ShowTest(result);
            }
            catch (Exception)
            {
                ShowTestResult(Localization.Get("Copy_TestUnreadable"), success: false);
            }
            finally
            {
                TestPassword = string.Empty;
                IsBusy = false;
            }
        }

        private void ShowTest(VaultCopyTestResult result)
        {
            var opened = result.Status == VaultCopyTestStatus.Opened;
            var message = result.Status switch
            {
                VaultCopyTestStatus.Opened when result.MayBeTheVaultItself => Localization.Get("Copy_TestMayBeTheVault"),
                VaultCopyTestStatus.Opened => DescribeOpened(result),
                VaultCopyTestStatus.IncompatibleFile when result.Kind is { } kind =>
                    Localization.Format(VaultFileKindMessages.KeyFor(kind), TestFileName),
                VaultCopyTestStatus.WrongPasswordOrCorrupt => Localization.Get("Copy_TestWrongPassword"),
                _ => Localization.Get("Copy_TestUnreadable"),
            };

            // Falhou: o campo continua ali, para tentar a senha antiga.
            if (opened)
                IsTestingCopy = false;

            // Abrir não basta para parecer sucesso: pode não haver cópia nenhuma.
            ShowTestResult(message, opened && !result.MayBeTheVaultItself);
        }

        private string DescribeOpened(VaultCopyTestResult result)
        {
            var name = result.VaultName ?? string.Empty;
            var message = result.ItemCount == 1
                ? Localization.Format("Copy_TestOpenedOneFormat", name)
                : Localization.Format("Copy_TestOpenedFormat", name, result.ItemCount);

            var current = VaultTrash.Live(_profile?.Boxes ?? []).Count;
            if (result.ItemCount >= current)
                return message;

            var fewer = result.ItemCount == 1
                ? Localization.Format("Copy_TestFewerItemsOneFormat", current)
                : Localization.Format("Copy_TestFewerItemsFormat", result.ItemCount, current);
            return $"{message} {fewer}";
        }

#pragma warning disable S2325 // falso positivo, como em ShowSaveResult
        private void ShowTestResult(string message, bool success)
        {
            IsTestSuccess = success;
            TestResultText = message;
        }
#pragma warning restore S2325

        private void NotifyCanInteract()
        {
            SaveCopyCommand.NotifyCanExecuteChanged();
            PickCopyToTestCommand.NotifyCanExecuteChanged();
            RunTestCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanInteract));
        }

        partial void OnIsBusyChanged(bool value) => NotifyCanInteract();

        partial void OnSaveResultTitleChanged(string value) => OnPropertyChanged(nameof(HasSaveResultTitle));

        partial void OnSaveResultTextChanged(string value) => OnPropertyChanged(nameof(HasSaveResult));

        partial void OnIsTestingCopyChanged(bool value) => OnPropertyChanged(nameof(TestPromptText));

        partial void OnTestFileNameChanged(string value) => OnPropertyChanged(nameof(TestPromptText));

        partial void OnTestResultTextChanged(string value) => OnPropertyChanged(nameof(HasTestResult));

        // O teclado virtual do Android não passa pelos toques da janela: digitar conta aqui.
        partial void OnTestPasswordChanged(string value) => _idleLockService.NotifyActivity();
    }
}
