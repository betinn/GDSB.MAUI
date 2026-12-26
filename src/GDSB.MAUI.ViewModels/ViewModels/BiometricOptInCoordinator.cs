using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;
using System.Security.Cryptography;
using System.Text;

namespace GDSB.MAUI.ViewModels
{
    // ViewModel da BiometricOptInView (Views/BiometricOptInView.xaml). O mesmo diálogo de opt-in
    // de biometria é oferecido tanto depois de abrir um cofre existente (UnlockViewModel) quanto
    // depois de criar um novo (CreateVaultViewModel) - por isso vive num lugar só em vez de
    // duplicado nos dois, incluindo as chaves de Preferences que amarram a biometria a um cofre
    // específico (ver RememberVault/ForgetVault).
    public partial class BiometricOptInCoordinator : LocalizedObject
    {
        public const string PromptedPreferenceKey = "gdsb.biometricPrompted";
        public const string LastLocationPreferenceKey = "gdsb.lastVaultLocation";
        public const string LastVaultNamePreferenceKey = "gdsb.lastVaultName";
        public const string InvalidatedPreferenceKey = "gdsb.biometricInvalidated";

        // Deixa de ser const porque passa a vir do catálogo (ILocalizationService), que resolve na
        // cultura vigente a cada leitura.
        private string UnavailableMessage => Localization.Get("BiometricOptIn_UnavailableMessage");

        private readonly IBiometricUnlockService _biometricUnlockService;
        private readonly IAlertService _alertService;
        private readonly IPreferencesService _preferencesService;
        private readonly MasterPromptSchedule _masterPromptSchedule;
        private readonly TimeProvider _timeProvider;
        private readonly IIdleLockService _idleLockService;

        private TaskCompletionSource<bool>? _response;
        private TaskCompletionSource? _intervalChoice;

        public BiometricOptInCoordinator(
            IBiometricUnlockService biometricUnlockService,
            IAlertService alertService,
            IPreferencesService preferencesService,
            ILocalizationService localizationService,
            MasterPromptSchedule masterPromptSchedule,
            TimeProvider timeProvider,
            IIdleLockService idleLockService)
            : base(localizationService)
        {
            _biometricUnlockService = biometricUnlockService;
            _alertService = alertService;
            _preferencesService = preferencesService;
            _masterPromptSchedule = masterPromptSchedule;
            _timeProvider = timeProvider;
            _idleLockService = idleLockService;
        }

        [ObservableProperty]
        private bool isVisible;

        // Segundo passo do convite, depois de a biometria ligar: de quanto em quanto tempo a senha
        // mestra volta a ser pedida.
        [ObservableProperty]
        private bool isChoosingInterval;

        [ObservableProperty]
        private int masterPromptDays;

        public static IReadOnlyList<int> MasterPromptDaysOptions => MasterPromptSchedule.DayOptions;

        /// <summary>A biometria do aparelho mudou e a senha mestra ainda não foi digitada.</summary>
        public bool IsInvalidated => _preferencesService.GetBool(InvalidatedPreferenceKey, false);

        public bool IsMasterPromptDue => _masterPromptSchedule.IsDue(_timeProvider.GetUtcNow());

        public string TargetVaultName => _preferencesService.GetString(LastVaultNamePreferenceKey, null) ?? string.Empty;

        public void RecordMasterEntry() => _masterPromptSchedule.RecordEntry(_timeProvider.GetUtcNow());

        // Mantém o cofre-alvo, para a tela já trazê-lo escolhido; a resposta antiga ao convite deixa
        // de valer, para a biometria ser oferecida de novo.
        public async Task MarkInvalidatedAsync()
        {
            _preferencesService.SetBool(InvalidatedPreferenceKey, true);
            _preferencesService.Remove(PromptedPreferenceKey);
            await DisableQuietlyAsync();
        }

        // Desligada por escolha: não se convida de novo. A falha sobe, para a tela não dizer que
        // desligou o que continua valendo.
        public async Task TurnOffAsync()
        {
            MarkOffered();
            _preferencesService.Remove(InvalidatedPreferenceKey);
            await _biometricUnlockService.DisableAsync();
        }

        // O convite volta a valer: aparece na próxima senha mestra digitada.
        public void OfferAgain() => _preferencesService.Remove(PromptedPreferenceKey);

        public void MarkOffered() => _preferencesService.SetBool(PromptedPreferenceKey, true);

        /// <summary>Sela a senha atrás da biometria; o sistema pede a digital aqui.</summary>
        public async Task<bool> StoreAsync(string password)
        {
            var secret = Encoding.UTF8.GetBytes(password);
            try
            {
                return await _biometricUnlockService.StoreKeyAsync(secret);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }
        }

        // Liga o atalho a este cofre depois de a senha mestra ter sido conferida.
        public void Bind(string location, string vaultName)
        {
            RememberVault(location, vaultName);
            MarkOffered();
            RecordMasterEntry();
        }

        private async Task DisableQuietlyAsync()
        {
            try
            {
                await _biometricUnlockService.DisableAsync();
            }
            catch (Exception)
            {
                // A plataforma não conseguiu apagar o que já não abre ou não será mais pedido.
            }
        }

        // Grava qual cofre a biometria deve mirar da próxima vez - chamado a cada Open/CreateVault
        // bem-sucedido, esteja a biometria ativa ou não (é só o "candidato" a próximo alvo).
        public void RememberVault(string location, string vaultName)
        {
            _preferencesService.SetString(LastLocationPreferenceKey, location);
            _preferencesService.SetString(LastVaultNamePreferenceKey, vaultName);
            _preferencesService.Remove(InvalidatedPreferenceKey);
        }

        // O atalho mira um cofre só: este é o arquivo lembrado como alvo?
        public bool IsTarget(string location) =>
            _preferencesService.GetString(LastLocationPreferenceKey, null) == location;

        // Atalho ligado e mirando outro arquivo: quem está com este aberto não pode trocar o alvo,
        // o segredo selado nem a preferência - eles pertencem ao outro cofre.
        public async Task<bool> IsUsedByAnotherVaultAsync(string location) =>
            !string.IsNullOrEmpty(_preferencesService.GetString(LastLocationPreferenceKey, null))
            && !IsTarget(location)
            && await _biometricUnlockService.IsEnabledAsync();

        // Esquece o cofre-alvo e a resposta já dada ao opt-in - usado ao trocar de cofre (manual
        // ou criando um novo), pra que o próximo Open/CreateVault bem-sucedido ofereça o opt-in de
        // novo, já mirando o cofre certo. Não mexe no segredo selado em si - quem chama isso é
        // responsável por também chamar IBiometricUnlockService.DisableAsync.
        public void ForgetVault()
        {
            _preferencesService.Remove(LastLocationPreferenceKey);
            _preferencesService.Remove(LastVaultNamePreferenceKey);
            _preferencesService.Remove(PromptedPreferenceKey);
            _preferencesService.Remove(InvalidatedPreferenceKey);
        }

        public IPendingOpening TrackOpening() => _idleLockService.TrackOpening();

        /// <summary>
        /// O convite feito entre a senha aceita e o cofre aberto. Quem chama confere depois se a
        /// abertura ainda vale: a tela pode ter apagado, ou o prazo de parado passado, na espera.
        /// </summary>
        public Task OfferBeforeOpeningAsync(string password, VaultSettings settings, IPendingOpening opening)
        {
            // Já não vai abrir: o convite fica para a próxima vez.
            if (opening.ExpiredReason is not null)
                return Task.CompletedTask;

            opening.StartIdleCount(settings);
            return MaybeOfferAsync(password);
        }

        // Só pergunta uma vez na vida do app (por dispositivo) - nem repete a pergunta se o
        // usuário recusar (ver PromptedPreferenceKey). Chamado só depois de um Open/CreateVault
        // bem-sucedido, nunca a partir do próprio atalho de biometria.
        public async Task MaybeOfferAsync(string password)
        {
            if (_preferencesService.GetBool(PromptedPreferenceKey, false))
                return;

            if (!await _biometricUnlockService.IsAvailableAsync() || await _biometricUnlockService.IsEnabledAsync())
                return;

            _preferencesService.SetBool(PromptedPreferenceKey, true);

            _response = new TaskCompletionSource<bool>();
            IsVisible = true;
            var accepted = await _response.Task;

            if (!accepted)
                return;

            if (!await StoreAsync(password))
            {
                await _alertService.DisplayAlertAsync(null, UnavailableMessage, Localization.Get("Common_Ok"));
                return;
            }

            RecordMasterEntry();
            MasterPromptDays = _masterPromptSchedule.Days;
            _intervalChoice = new TaskCompletionSource();
            IsChoosingInterval = true;
            await _intervalChoice.Task;
        }

        [RelayCommand]
        private void SelectMasterPromptDays(string days) => MasterPromptDays = int.Parse(days);

        [RelayCommand]
        private void ConfirmInterval()
        {
            if (!IsChoosingInterval)
                return;

            _masterPromptSchedule.SetDays(MasterPromptDays, _timeProvider.GetUtcNow());
            IsChoosingInterval = false;
            _intervalChoice?.TrySetResult();
        }

        [RelayCommand]
        private void Accept()
        {
            IsVisible = false;
            _response?.TrySetResult(true);
        }

        [RelayCommand]
        private void Decline()
        {
            IsVisible = false;
            _response?.TrySetResult(false);
        }
    }
}
