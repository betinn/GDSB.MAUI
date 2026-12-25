using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Infrastructure.Backup;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;
using System.Security.Cryptography;
using System.Text;

// UnlockPage/VaultPage/CreateVaultPage vivem no projeto GDSB.MAUI (host da UI) - este projeto não
// os referencia (senão viraria uma dependência circular), então as rotas do Shell são passadas
// como string literal, não nameof(...). Precisam continuar batendo com os nomes registrados em
// AppShell.xaml.cs.
namespace GDSB.MAUI.ViewModels
{
    public partial class UnlockViewModel : LocalizedObject
    {
        // Senha errada e arquivo corrompido devem ser indistinguíveis pra quem usa o app -
        // nunca mostrar ex.Message cru, sempre essa mensagem genérica. Deixam de ser const porque
        // passam a vir do catálogo (ILocalizationService), que resolve na cultura vigente a cada
        // leitura.
        private string GenericErrorMessage => Localization.Get("Unlock_GenericErrorMessage");

        // Pelo atalho ninguém digitou senha: falar em "senha incorreta" só desorienta.
        private string BiometricOpenFailedMessage => Localization.Get("Unlock_BiometricOpenFailedMessage");

        private string EmptyUnlockCodeMessage => Localization.Get("Unlock_EmptyPasswordMessage");

        private string FilePickerErrorMessage => Localization.Get("Unlock_FilePickerErrorMessage");

        private string BackupFileAlertTitle => Localization.Get("Unlock_BackupFileAlertTitle");

        private string BackupFileAlertMessage => Localization.Get("Unlock_BackupFileAlertMessage");

        private string BackupFileAlertCancel => Localization.Get("HelpSheet_DismissButton");

        private readonly IProfileFileService _profileFileService;
        private readonly IFilePickerService _filePickerService;
        private readonly INavigationService _navigationService;
        private readonly IBiometricUnlockService _biometricUnlockService;
        private readonly IPreferencesService _preferencesService;
        private readonly IAlertService _alertService;
        private readonly IVaultSessionService _vaultSessionService;
        private readonly IIncomingVaultFileService _incomingVaultFileService;

        // Falso só para arquivo recebido com permissão que não sobrevive ao processo: ele não serve
        // de alvo para o atalho de biometria.
        private bool _isSelectedFilePersistent = true;

        // Falso para arquivo recebido só para leitura: não há como regravá-lo, e ele também não
        // serve de alvo para o atalho.
        private bool _isSelectedFileWritable = true;

        // Cofre aberto por esta tela, até ela voltar a ser mostrada.
        private string? _openVaultLocation;

        // Último arquivo já avisado com um cofre aberto. O aviso tem dois caminhos (a página, na
        // chegada, e o fim da abertura) e cada arquivo recebido só pode ser avisado uma vez.
        private PickedFile? _announcedIncomingFile;

        public UnlockViewModel(
            VaultAccess vaultAccess,
            IFilePickerService filePickerService,
            INavigationService navigationService,
            IBiometricUnlockService biometricUnlockService,
            IPreferencesService preferencesService,
            IAlertService alertService,
            UnlockOverlays overlays)
            : base(overlays.Language.LocalizationService)
        {
            _profileFileService = vaultAccess.ProfileFileService;
            _filePickerService = filePickerService;
            _navigationService = navigationService;
            _biometricUnlockService = biometricUnlockService;
            _preferencesService = preferencesService;
            _alertService = alertService;
            _vaultSessionService = vaultAccess.VaultSessionService;
            _incomingVaultFileService = vaultAccess.IncomingVaultFileService;
            BiometricOptIn = overlays.BiometricOptIn;
            Onboarding = overlays.Onboarding;
            Language = overlays.Language;
        }

        // Exposto pra UnlockPage.xaml hospedar a BiometricOptInView (BindingContext="{Binding
        // BiometricOptIn}") - ver GDSB.MAUI.ViewModels.BiometricOptInCoordinator.
        public BiometricOptInCoordinator BiometricOptIn { get; }

        // Exposto pra UnlockPage.xaml hospedar a OnboardingView (BindingContext="{Binding
        // Onboarding}"), do mesmo jeito que a BiometricOptInView.
        public OnboardingViewModel Onboarding { get; }

        // Exposto pra UnlockPage.xaml hospedar a pílula de idioma (Language.Options/Selected),
        // no mesmo padrão de BiometricOptIn e Onboarding.
        public LanguageSelectorViewModel Language { get; }

        [ObservableProperty]
        private string? selectedVaultLocation;

        [ObservableProperty]
        private string? selectedVaultFileName;

        // Sonar não reconhece leitura/escrita de propriedade gerada por [ObservableProperty] como
        // "dado de instância" e sugere static - tornar estático quebraria o binding de XAML.
#pragma warning disable S2325
        public bool HasSelectedVault => !string.IsNullOrEmpty(SelectedVaultLocation);

        [ObservableProperty]
        private string password = string.Empty;

        [ObservableProperty]
        private bool isPasswordHidden = true;

        [ObservableProperty]
        private bool isBusy;

        [ObservableProperty]
        private string? errorMessage;

        [ObservableProperty]
        private bool canUseBiometric;

        [ObservableProperty]
        private string biometricVaultName = string.Empty;

        // A tela está com um arquivo que chegou por "Abrir com": ele manda até ser trocado.
        [ObservableProperty]
        private bool isUsingIncomingFile;

        public bool HasErrorMessage => !string.IsNullOrEmpty(ErrorMessage);

        public bool CanInteract => !IsBusy;
#pragma warning restore S2325

        // Com biometria ativa, o campo de senha some e a única forma de abrir um cofre é o mesmo
        // que ela mira (ou trocar de cofre, que a desativa) - ver ChangeVaultAsync: sem isso, dava
        // pra abrir manualmente um cofre B com uma biometria ainda selada com a senha do cofre A,
        // e a próxima tentativa por biometria tentava abrir B com a senha de A. A exceção é o
        // arquivo recebido de fora: ele pede a própria senha, sem tocar no atalho do outro cofre.
        // Idem justificativa de S2325 acima.
#pragma warning disable S2325
        public bool ShowManualUnlock => !CanUseBiometric || IsUsingIncomingFile;

        public bool ShowBiometricUnlock => CanUseBiometric && !IsUsingIncomingFile;

        public string UnlockButtonText => IsBusy ? Localization.Get("Unlock_ButtonBusyText") : Localization.Get("Unlock_ButtonIdleText");

        public string EyeGlyph => IsPasswordHidden ? "👁" : "🙈";
#pragma warning restore S2325

        [RelayCommand]
        private void ToggleShowPassword() => IsPasswordHidden = !IsPasswordHidden;

        // O link "Como funciona?" no topo da tela. Reabre o tutorial a qualquer momento, sem olhar
        // a preferência de "já vi": quem pediu pra rever quer rever.
        [RelayCommand]
        private void ShowOnboarding() => Onboarding.ShowFromStart();

        [RelayCommand]
        private Task GoToCreateVaultAsync() => _navigationService.NavigateToAsync("CreateVaultPage");

        [RelayCommand]
        private Task GoToBackupRecoveryAsync() => _navigationService.NavigateToAsync("BackupRecoveryPage");

        // Idem justificativa de S2325 acima - escreve em propriedades geradas por
        // [ObservableProperty], que o Sonar não reconhece como estado de instância.
#pragma warning disable S2325
        public void ClearPassword()
        {
            Password = string.Empty;
            ErrorMessage = null;
            IsPasswordHidden = true;
            SelectedVaultLocation = null;
            SelectedVaultFileName = null;
            IsUsingIncomingFile = false;
            _isSelectedFilePersistent = true;
            _isSelectedFileWritable = true;
        }
#pragma warning restore S2325

        // "Trocar arquivo": some do lugar do nome escolhido e volta ao estado inicial - mesmo
        // efeito de reabrir a UnlockPage do zero.
        [RelayCommand]
        private void ClearSelectedVault() => ClearPassword();

        [RelayCommand]
        private async Task PickVaultAsync()
        {
            ErrorMessage = null;

            PickedFile? picked;
            try
            {
                picked = await _filePickerService.PickFileNameAsync();
            }
            catch (Exception)
            {
                ErrorMessage = FilePickerErrorMessage;
                return;
            }

            if (picked is null)
                return;

            // A escolha feita à mão é a intenção mais recente, mesmo que um arquivo tenha chegado
            // de fora enquanto o seletor estava aberto.
            IsUsingIncomingFile = false;
            await SelectVaultFileAsync(picked);
            await ReceiveIncomingFileAsync();
        }

        // Caminho único do seletor e do arquivo recebido. Quem decide se o arquivo serve é o
        // conteúdo: nome, extensão e MIME não são confiáveis (o Google Drive já rotulou um cofre
        // válido como vídeo).
        private async Task SelectVaultFileAsync(PickedFile file)
        {
            VaultFileKind kind;
            IsBusy = true;
            try
            {
                kind = await Task.Run(() => _profileFileService.Inspect(file.Location));
            }
            catch (Exception)
            {
                RejectFile(DescribeReadFailure(file.DisplayName));
                return;
            }
            finally
            {
                IsBusy = false;
            }

            if (kind is not (VaultFileKind.CurrentV2 or VaultFileKind.LegacyV1))
            {
                RejectFile(DescribeIncompatibility(kind, file.DisplayName));
                return;
            }

            _isSelectedFilePersistent = file.IsPersistent;
            _isSelectedFileWritable = file.CanWrite;
            SelectedVaultLocation = file.Location;
            SelectedVaultFileName = file.DisplayName;

            // Um backup também é um cofre válido - o aviso é só informativo, nunca bloqueia.
            if (VaultBackupNaming.IsBackupName(file.DisplayName))
                await _alertService.DisplayAlertAsync(BackupFileAlertTitle, BackupFileAlertMessage, BackupFileAlertCancel);

            if (!file.CanWrite)
                await _alertService.DisplayAlertAsync(
                    Localization.Get("Unlock_ReadOnlyFileTitle"),
                    Localization.Format("Unlock_ReadOnlyFileMessage", file.DisplayName),
                    Localization.Get("Common_Ok"));
        }

        // Sem arquivo escolhido não há o que manter em modo "recebido": a tela volta ao normal, e a
        // mensagem fica.
        // Idem justificativa de S2325 acima - escreve em propriedades geradas por [ObservableProperty].
#pragma warning disable S2325
        private void RejectFile(string message)
        {
            IsUsingIncomingFile = false;
            ErrorMessage = message;
        }
#pragma warning restore S2325

        private string DescribeReadFailure(string fileName) =>
            Localization.Format("Unlock_FileReadErrorMessage", fileName);

        private string DescribeIncompatibility(VaultFileKind kind, string fileName)
        {
            var key = kind switch
            {
                VaultFileKind.NewerVersion => "Unlock_FileNewerVersionMessage",
                VaultFileKind.Truncated => "Unlock_FileTruncatedMessage",
                VaultFileKind.Empty => "Unlock_FileEmptyMessage",
                _ => "Unlock_FileNotAVaultMessage",
            };

            return Localization.Format(key, fileName);
        }

        // Retira da caixa o arquivo recebido de fora, se houver. Verdadeiro quando é ele que a tela
        // passa a tratar, e o fluxo normal (biometria automática, tutorial) não deve rodar.
        private async Task<bool> ReceiveIncomingFileAsync()
        {
            if (_incomingVaultFileService.Pending is not { } pending)
                return false;

            // Uma abertura ou leitura em andamento é dona da tela: o arquivo espera na caixa e é
            // retirado quando ela terminar.
            if (IsBusy)
                return true;

            var isBiometricTarget = await IsBiometricTargetAsync(pending.Location);

            // Durante a espera, outra chamada pode ter retirado este arquivo ou chegado um mais novo.
            if (IsBusy || !ReferenceEquals(_incomingVaultFileService.Pending, pending))
                return await ReceiveIncomingFileAsync();

            _incomingVaultFileService.Take();

            // É o próprio cofre do atalho: a biometria já sabe abri-lo, segue o fluxo de sempre.
            if (isBiometricTarget)
            {
                if (IsUsingIncomingFile)
                    ClearPassword();

                return false;
            }

            ClearPassword();
            IsUsingIncomingFile = true;
            await SelectVaultFileAsync(pending);
            await RefreshBiometricAvailabilityAsync();

            // Outro arquivo pode ter chegado durante a leitura: o mais recente vence.
            await ReceiveIncomingFileAsync();
            return true;
        }

        private async Task<bool> IsBiometricTargetAsync(string location) =>
            BiometricOptIn.IsTarget(location)
            && await _biometricUnlockService.IsAvailableAsync()
            && await _biometricUnlockService.IsEnabledAsync();

        // Chamado pela página quando um arquivo chega com um cofre já aberto, e ao fim de uma
        // abertura durante a qual ele chegou. O arquivo fica na caixa e aparece escolhido quando a
        // tela inicial voltar, a não ser que seja o próprio cofre aberto: aí não há o que avisar.
        public async Task NotifyIncomingWhileVaultOpenAsync()
        {
            if (_incomingVaultFileService.Pending is not { } pending)
                return;

            if (pending.Location == _openVaultLocation)
            {
                _incomingVaultFileService.Take();
                return;
            }

            if (ReferenceEquals(pending, _announcedIncomingFile))
                return;

            _announcedIncomingFile = pending;

            await _alertService.DisplayAlertAsync(
                Localization.Get("Unlock_IncomingWhileOpenTitle"),
                Localization.Format("Unlock_IncomingWhileOpenMessage", pending.DisplayName),
                Localization.Get("Common_Ok"));
        }

        // Chamado sempre que a UnlockPage passa a ser a tela mostrada - no OnAppearing (abrir o
        // app, voltar de outra tela) e também a cada Window.Resumed (o app volta de background,
        // com ou sem a página ter saído de "appeared" nesse meio-tempo). Atualiza se o atalho de
        // biometria deve aparecer e, se sim, já dispara o desbloqueio sozinho - o usuário não
        // precisa tocar em nada. O botão "Desbloquear com biometria" continua visível mesmo assim
        // (ver UnlockPage.xaml), pra quando o usuário cancelar o prompt do sistema sem querer (ou
        // ele falhar por qualquer motivo) e precisar tentar de novo manualmente. O guard CanUnlock()
        // evita disparar de novo por cima de uma tentativa já em andamento (ex.: OnAppearing e um
        // Window.Resumed quase simultâneo na abertura do app).
        public async Task InitializeAsync()
        {
            // A tela inicial voltou. Durante uma abertura, a chamada é só a chegada de um arquivo.
            if (!IsBusy)
                _openVaultLocation = null;

            // Um arquivo recebido vem antes de tudo, e enquanto ele estiver na tela um novo
            // Window.Resumed não pode disparar a biometria de outro cofre por cima.
            if (await ReceiveIncomingFileAsync() || IsUsingIncomingFile)
                return;

            await RefreshBiometricAvailabilityAsync();

            // O arquivo pode ter chegado durante a consulta acima, tratado por outra chamada.
            if (IsUsingIncomingFile)
                return;

            // O tutorial não pode brigar com a biometria: com ela armada, este mesmo método já
            // dispara o prompt do sistema logo abaixo, e os dois por cima um do outro deixariam o
            // usuário sem saber em qual responder. No primeiro acesso de verdade isso nunca
            // acontece (não há cofre lembrado em Preferences), mas a guarda precisa existir para
            // quem já usa o app e ainda não viu os slides.
            if (!CanUseBiometric)
            {
                Onboarding.MaybeShowOnFirstRun();
                return;
            }

            if (CanUnlockWithBiometric())
                await UnlockWithBiometricAsync();
        }

        // Só reavalia o estado (disponível/habilitado + nome do cofre-alvo) - não dispara
        // biometria sozinha. Usado tanto pelo InitializeAsync quanto depois de uma tentativa que
        // falhou, pra não entrar em loop disparando o sensor de novo sozinha.
        private async Task RefreshBiometricAvailabilityAsync()
        {
            var lastLocation = _preferencesService.GetString(BiometricOptInCoordinator.LastLocationPreferenceKey, null);
            if (string.IsNullOrEmpty(lastLocation))
            {
                CanUseBiometric = false;
                return;
            }

            CanUseBiometric = await _biometricUnlockService.IsAvailableAsync()
                && await _biometricUnlockService.IsEnabledAsync();

            if (CanUseBiometric)
                BiometricVaultName = _preferencesService.GetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, string.Empty) ?? string.Empty;
        }

        [RelayCommand(CanExecute = nameof(CanUnlock))]
        private async Task UnlockAsync()
        {
            ErrorMessage = null;

            if (string.IsNullOrEmpty(Password))
            {
                ErrorMessage = EmptyUnlockCodeMessage;
                return;
            }

            if (SelectedVaultLocation is not { } selectedLocation)
                return;

            await OpenAndNavigateAsync(
                new OpenRequest(selectedLocation, SelectedVaultFileName ?? string.Empty, _isSelectedFilePersistent, _isSelectedFileWritable, FromShortcut: false),
                Password);
        }

        [RelayCommand(CanExecute = nameof(CanUnlockWithBiometric))]
        private async Task UnlockWithBiometricAsync()
        {
            var lastLocation = _preferencesService.GetString(BiometricOptInCoordinator.LastLocationPreferenceKey, null);
            if (string.IsNullOrEmpty(lastLocation))
                return;

            IsBusy = true;
            byte[]? secret;
            try
            {
                secret = await _biometricUnlockService.TryUnlockAsync();
            }
            catch (Exception)
            {
                secret = null;
            }
            finally
            {
                IsBusy = false;
            }

            if (secret is null)
            {
                // Cancelado pelo usuário, sensor indisponível ou chave invalidada (ex.: nova
                // digital cadastrada) - cai de volta pro campo de senha sem alarde nenhum.
                await RefreshBiometricAvailabilityAsync();
                await ReceiveIncomingFileAsync();
                return;
            }

            // Um arquivo que chegou com o prompt aberto é a intenção mais recente: abrir o cofre do
            // atalho agora faria a pessoa achar que está vendo o arquivo que acabou de tocar.
            if (_incomingVaultFileService.Pending is { } pending)
            {
                if (pending.Location != lastLocation)
                {
                    CryptographicOperations.ZeroMemory(secret);
                    await ReceiveIncomingFileAsync();
                    return;
                }

                // É o próprio cofre do atalho: a abertura abaixo já o atende.
                _incomingVaultFileService.Take();
            }

            string recoveredPassword;
            try
            {
                recoveredPassword = Encoding.UTF8.GetString(secret);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }

            var vaultName = _preferencesService.GetString(BiometricOptInCoordinator.LastVaultNamePreferenceKey, null) ?? string.Empty;

            await OpenAndNavigateAsync(
                new OpenRequest(lastLocation, vaultName, IsPersistent: true, CanWrite: true, FromShortcut: true),
                recoveredPassword);
        }

        // Name é o que as mensagens de erro mostram: o nome do arquivo escolhido ou, pela
        // biometria, o do cofre lembrado.
        private sealed record OpenRequest(string Location, string Name, bool IsPersistent, bool CanWrite, bool FromShortcut);

        private async Task OpenAndNavigateAsync(OpenRequest request, string enteredPassword)
        {
            var location = request.Location;
            var opened = false;
            IsBusy = true;
            try
            {
                var result = await Task.Run(() => _profileFileService.Open(location, enteredPassword));

                // Só para leitura nem tenta: a pessoa já foi avisada ao escolher o arquivo.
                if (result.WasLegacyFormat && request.CanWrite)
                    await MigrateAsync(location, result.Profile, enteredPassword);

                _vaultSessionService.Start(result.Profile.Settings);

                // Um cofre só de leitura no atalho repetiria a cada digital uma migração fadada a falhar.
                if (request.IsPersistent && request.CanWrite && !await BiometricOptIn.IsUsedByAnotherVaultAsync(location))
                {
                    BiometricOptIn.RememberVault(location, result.Profile.Nome);

                    // Quem chegou pelo atalho já o tem ligado.
                    if (!request.FromShortcut)
                        await BiometricOptIn.MaybeOfferAsync(enteredPassword);
                }

                ClearPassword();
                _openVaultLocation = location;

                await _navigationService.NavigateToRootAsync("VaultPage", new Dictionary<string, object>
                {
                    ["Profile"] = result.Profile,
                    ["Location"] = location,
                    ["Password"] = enteredPassword,
                });
                opened = true;
            }
            catch (IncompatibleVaultFileException ex)
            {
                // Visível sem senha nenhuma: não há segredo a proteger, a tela diz o que houve.
                ErrorMessage = DescribeIncompatibility(ex.Kind, request.Name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Arquivo movido, nuvem fora do ar ou permissão revogada.
                ErrorMessage = DescribeReadFailure(request.Name);
            }
            catch (Exception)
            {
                // Cobre tanto InvalidPasswordOrCorruptFileException (v2) quanto as exceções do
                // leitor legado (v1) - senha errada e arquivo corrompido não se distinguem, de
                // propósito.
                ErrorMessage = request.FromShortcut ? BiometricOpenFailedMessage : GenericErrorMessage;
            }
            finally
            {
                IsBusy = false;
            }

            // Um arquivo pode ter chegado no meio do caminho. Depois de uma falha a tela continua
            // aqui e já o mostra.
            if (opened)
            {
                // Sem o aviso, a pessoa poderia achar que o que está na tela é o arquivo recebido.
                await NotifyIncomingWhileVaultOpenAsync();
            }
            else
            {
                _openVaultLocation = null;
                await ReceiveIncomingFileAsync();
            }
        }

        // O perfil já foi lido: não conseguir regravar no formato novo (arquivo só de leitura, nuvem
        // fora do ar) não pode impedir a consulta, muito menos parecer senha errada.
        private async Task MigrateAsync(string location, Profile profile, string enteredPassword)
        {
            try
            {
                await Task.Run(() => _profileFileService.Save(location, profile, enteredPassword));
            }
            catch (Exception)
            {
                await _alertService.DisplayAlertAsync(
                    null,
                    Localization.Get("Unlock_MigrationFailedMessage"),
                    Localization.Get("Common_Ok"));
            }
        }

        // "Trocar cofre": a biometria só faz sentido presa a um cofre por vez (é uma senha selada,
        // não uma chave universal), então trocar de cofre precisa apagar o atalho atual por
        // completo - incluindo o "já perguntei" - pra que o próximo Open bem-sucedido (de
        // qualquer cofre, o mesmo ou outro) ofereça o opt-in de novo, agora mirando o cofre certo.
        [RelayCommand]
        private async Task ChangeVaultAsync()
        {
            try
            {
                await _biometricUnlockService.DisableAsync();
            }
            catch (Exception)
            {
                // Intencional: mesmo se não houver atalho pra desativar (ou o Keystore falhar), a
                // troca de cofre precisa seguir em frente - ForgetVault abaixo já limpa o estado
                // relevante de qualquer forma.
            }

            BiometricOptIn.ForgetVault();

            CanUseBiometric = false;
            BiometricVaultName = string.Empty;
        }

        // UnlockCommand exige um arquivo escolhido; UnlockWithBiometricCommand não - a biometria
        // mira sempre o cofre lembrado em Preferences (LastLocationPreferenceKey), sem depender de
        // nenhuma seleção manual feita nesta tela.
        // Idem justificativa de S2325 acima - CanExecute de [RelayCommand], não pode virar static
        // sem quebrar o CommunityToolkit.Mvvm.
#pragma warning disable S2325
        private bool CanUnlock() => !IsBusy && HasSelectedVault;

        private bool CanUnlockWithBiometric() => !IsBusy;
#pragma warning restore S2325

        partial void OnIsBusyChanged(bool value)
        {
            UnlockCommand.NotifyCanExecuteChanged();
            UnlockWithBiometricCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanInteract));
            OnPropertyChanged(nameof(UnlockButtonText));
        }

        partial void OnSelectedVaultLocationChanged(string? value)
        {
            OnPropertyChanged(nameof(HasSelectedVault));
            UnlockCommand.NotifyCanExecuteChanged();
        }

        partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasErrorMessage));

        partial void OnIsPasswordHiddenChanged(bool value) => OnPropertyChanged(nameof(EyeGlyph));

        partial void OnCanUseBiometricChanged(bool value) => NotifyUnlockModeChanged();

        partial void OnIsUsingIncomingFileChanged(bool value) => NotifyUnlockModeChanged();

        private void NotifyUnlockModeChanged()
        {
            OnPropertyChanged(nameof(ShowManualUnlock));
            OnPropertyChanged(nameof(ShowBiometricUnlock));
        }
    }
}
