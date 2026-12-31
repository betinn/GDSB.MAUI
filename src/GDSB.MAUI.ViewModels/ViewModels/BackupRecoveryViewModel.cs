using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;
using GDSB.Domain.Trash;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;

namespace GDSB.MAUI.ViewModels
{
    // Tela de recuperação: lista os backups do IVaultBackupStore (sempre fora da pasta do cofre,
    // ver FileSystemVaultBackupStore), restaura um deles pra um arquivo novo escolhido pelo usuário
    // (nunca sobrescreve o cofre original) ou exclui backups, um por vez ou todos de uma vez.
    public partial class BackupRecoveryViewModel : LocalizedObject
    {
        // Deixam de ser const porque passam a vir do catálogo (ILocalizationService), que resolve
        // na cultura vigente a cada leitura. Nome de propósito sem "password": a regra S2068 do
        // Sonar ("Hard-coded credentials") flaga qualquer identificador nesses moldes atribuído a
        // um valor literal, mesmo sendo só uma mensagem de UI.
        private string GenericRestoreErrorMessage => Localization.Get("BackupRecovery_GenericErrorMessage");

        private string EmptyCodeMessage => Localization.Get("BackupRecovery_EmptyPasswordMessage");

        private string FilePickerErrorMessage => Localization.Get("Vault_ChoosePathErrorMessage");

        private string GenericSaveErrorMessage => Localization.Get("Vault_SaveToLocationErrorMessage");

        private readonly IVaultBackupStore _backupStore;
        private readonly IProfileFileService _profileFileService;
        private readonly IFilePickerService _filePickerService;
        private readonly INavigationService _navigationService;
        private readonly IVaultSessionService _vaultSessionService;
        private readonly IIdleLockService _idleLockService;
        private readonly ExternalCopyTracker _externalCopies;
        private readonly TimeProvider _clock;

        public BackupRecoveryViewModel(
            VaultAccess vaultAccess,
            IVaultBackupStore backupStore,
            IFilePickerService filePickerService,
            INavigationService navigationService,
            IIdleLockService idleLockService,
            TimeProvider timeProvider,
            ILocalizationService localizationService)
            : base(localizationService)
        {
            _backupStore = backupStore;
            _profileFileService = vaultAccess.ProfileFileService;
            _filePickerService = filePickerService;
            _navigationService = navigationService;
            _vaultSessionService = vaultAccess.VaultSessionService;
            _idleLockService = idleLockService;
            _externalCopies = vaultAccess.ExternalCopies;
            _clock = timeProvider;

            // LocalizedObject só reemite OnPropertyChanged("") na troca de idioma - suficiente para
            // propriedades calculadas, mas não para os itens já materializados em Backups: cada
            // BackupItemViewModel não é ObservableObject (ver comentário na classe), então a
            // CollectionView não percebe que CreatedAtDisplay/SizeDisplay/KindLabel mudaram sem a
            // coleção ser reconstruída. Assina LanguageChanged direto, além do que a base já faz.
            Localization.LanguageChanged += OnLanguageChangedRefresh;
        }

        private void OnLanguageChangedRefresh(object? sender, EventArgs e)
        {
            if (Backups.Count > 0)
                Refresh();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Localization.LanguageChanged -= OnLanguageChangedRefresh;

            base.Dispose(disposing);
        }

        /// <summary>
        /// Disparado só quando um backup foi realmente apagado do IVaultBackupStore (nunca antes
        /// de confirmar) - a view usa isso pra tocar a mesma animação de "selo estilhaçado" da
        /// exclusão de item em VaultPage, deixando visível que aquele backup foi destruído.
        /// </summary>
        public event EventHandler? BackupDeleted;

        /// <summary>Disparado quando "excluir todos" apagou pelo menos um backup.</summary>
        public event EventHandler? AllBackupsDeleted;

        public ObservableCollection<BackupItemViewModel> Backups { get; } = new();

        [ObservableProperty]
        private bool isBusy;

        /// <summary>Conferindo de quem é cada backup, o que pode levar um minuto.</summary>
        [ObservableProperty]
        private bool isCheckingBackups;

        [ObservableProperty]
        private string? errorMessage;

        // Item sendo restaurado ou excluído no momento - controla qual painel de confirmação
        // aparece na UI (só um por vez).
        [ObservableProperty]
        private BackupItemViewModel? pendingRestoreItem;

        [ObservableProperty]
        private BackupItemViewModel? pendingDeleteItem;

        [ObservableProperty]
        private bool isConfirmingDeleteAll;

        [ObservableProperty]
        private string restorePassword = string.Empty;

        [ObservableProperty]
        private string? restoreErrorMessage;

        // Bloco de propriedades computadas somente leitura, derivadas de propriedades geradas por
        // [ObservableProperty] - o Sonar não reconhece esse acesso como "dado de instância" e
        // sugere static (S2325); tornar qualquer uma delas estática quebraria o binding de XAML.
#pragma warning disable S2325
        public bool HasBackups => Backups.Count > 0;

        public bool HasErrorMessage => !string.IsNullOrEmpty(ErrorMessage);

        public bool IsRestoring => PendingRestoreItem is not null;

        public bool IsConfirmingDelete => PendingDeleteItem is not null;

        public bool HasRestoreErrorMessage => !string.IsNullOrEmpty(RestoreErrorMessage);

        public bool CanInteract => !IsBusy;
#pragma warning restore S2325

        public void Initialize() => Refresh();

        private void Refresh()
        {
            Backups.Clear();
            foreach (var info in _backupStore.List().OrderByDescending(i => i.CreatedAtUtc))
                Backups.Add(new BackupItemViewModel(info, Localization, this));

            OnPropertyChanged(nameof(HasBackups));
        }

        [RelayCommand]
        private Task GoBackAsync() => _navigationService.GoBackAsync();

        [RelayCommand]
        private void BeginRestore(BackupItemViewModel item)
        {
            PendingRestoreItem = item;
            RestorePassword = string.Empty;
            RestoreErrorMessage = null;
        }

        [RelayCommand]
        private void CancelRestore()
        {
            PendingRestoreItem = null;
            RestorePassword = string.Empty;
            RestoreErrorMessage = null;
        }

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task ConfirmRestoreAsync()
        {
            if (PendingRestoreItem is not { } item)
                return;

            RestoreErrorMessage = null;

            if (string.IsNullOrEmpty(RestorePassword))
            {
                RestoreErrorMessage = EmptyCodeMessage;
                return;
            }

            var password = RestorePassword;

            IsBusy = true;

            // O backup é aberto antes do seletor: com a tela apagada nesse meio, ele não vira cofre aberto.
            using var opening = _idleLockService.TrackOpening();
            try
            {
                ProfileOpenResult result;
                try
                {
                    result = await Task.Run(() => _profileFileService.Open(item.Info.Id, password));
                }
                catch (Exception)
                {
                    // Cobre tanto senha errada quanto um backup corrompido - a mensagem pro
                    // usuário é sempre a mesma, de propósito (mesma regra do UnlockViewModel).
                    RestoreErrorMessage = GenericRestoreErrorMessage;
                    return;
                }

                string? location;
                try
                {
                    location = await _filePickerService.PickSaveLocationAsync(VaultFileNaming.For(item.VaultName));
                }
                catch (Exception)
                {
                    RestoreErrorMessage = FilePickerErrorMessage;
                    return;
                }

                if (string.IsNullOrEmpty(location))
                    return;

                if (opening.ExpiredReason is not null)
                {
                    RestorePassword = string.Empty;
                    RestoreErrorMessage = Localization.Get("Unlock_SaveAsInterruptedMessage");
                    return;
                }

                RenewExpired(result.Profile);
                var isOverItself = item.Info.OriginLocation == location && !item.Info.IsForeign;
                var signature = await RestoreToAsync(location, result.Profile, password, isOverItself);

                PendingRestoreItem = null;
                RestorePassword = string.Empty;

                // O arquivo está restaurado, mas não abre sozinho: a tela de senha diz por quê.
                var file = new PickedFile(location, result.Profile.Nome);
                if (opening.ExpiredReason is not null)
                {
                    opening.Discard(file);
                    await _navigationService.GoHomeAsync();
                    return;
                }

                _vaultSessionService.Start(result.Profile.Settings, file);

                await _navigationService.NavigateToRootAsync("VaultPage", new Dictionary<string, object>
                {
                    ["Profile"] = result.Profile,
                    ["Location"] = location,
                    ["Password"] = password,
                    ["Signature"] = signature,
                });
            }
            catch (Exception)
            {
                RestoreErrorMessage = GenericSaveErrorMessage;
            }
            finally
            {
                IsBusy = false;
            }
        }

        // Devolve a assinatura do que foi gravado.
        private async Task<string> RestoreToAsync(string location, Profile profile, string password, bool isOverItself)
        {
            // Antes de tudo: depois da gravação já não há o que comparar.
            var keepsCopyState = isOverItself
                && await Task.Run(() => MayReplaceVersionOf(profile, location, password));

            // A lista de uma versão anterior do app pode misturar dois cofres, e os backups do outro
            // ocupariam as vagas da retenção deste. Se a prova lançar, nada é gravado nem apagado.
            if (isOverItself)
                await ProveBackupsAsync(location, profile, password);

            return await Task.Run(() =>
            {
                var signature = _profileFileService.Save(
                    location, profile, password, isOverItself ? SaveOptions.RestoreOverItself : SaveOptions.NewFile);

                RecordRestore(location, keepsCopyState);
                return signature;
            });
        }

        private async Task ProveBackupsAsync(string location, Profile profile, string password)
        {
            IsCheckingBackups = true;
            try
            {
                await Task.Run(() => _profileFileService.ProveBackups(location, profile, password));
            }
            finally
            {
                IsCheckingBackups = false;
            }
        }

        // Se o que se sabe das cópias deste endereço vale para o cofre restaurado. Um arquivo ausente ou
        // danificado é o motivo comum de restaurar o próprio cofre. Um cofre que não abre, ou que não tem
        // nada deste, pode ser outro: a cópia dele não pode aparecer como deste, e pedir uma cópia nova
        // custa pouco. Um corte depois do cabeçalho cai aqui, porque não se distingue de senha errada.
        private bool MayReplaceVersionOf(Profile restored, string location, string password)
        {
            try
            {
                return _profileFileService.Inspect(location)
                        is VaultFileKind.Empty or VaultFileKind.Truncated or VaultFileKind.NotAVault
                    || IsSameVault(_profileFileService.Peek(location, password).Profile, restored);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Num content:// do Android, "não encontrado" também é falta de permissão ou de rede.
                return Path.IsPathFullyQualified(location);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsSameVault(Profile current, Profile restored)
        {
            static HashSet<(string, string, string)> ItemsOf(Profile profile) =>
                (profile.Boxes ?? []).Select(b => (b.BoxName ?? "", b.User ?? "", b.Pass ?? "")).ToHashSet();

            var items = ItemsOf(current);
            var restoredItems = ItemsOf(restored);
            return items.Count == 0 && restoredItems.Count == 0
                ? (current.Nome ?? "") == (restored.Nome ?? "")
                : items.Overlaps(restoredItems);
        }

        // O prazo venceu com o item parado no backup: sem renovar, a primeira edição apagaria de novo o que
        // a pessoa acabou de recuperar.
        private void RenewExpired(Profile profile)
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            foreach (var box in VaultTrash.Expired(profile.Boxes, now))
                box.ExcluidoEm = now;
        }

        // Sobre o próprio cofre, a cópia externa dele continua existindo e ficou para trás. A de outro
        // cofre, que ocupou o lugar depois, não vale para este.
        private void RecordRestore(string location, bool keepsCopyState)
        {
            if (!keepsCopyState)
            {
                _externalCopies.Forget(location);
                return;
            }

            _externalCopies.RecordChange(location);

            // O endereço pode ser o da cópia de um cofre, e o backup, uma versão anterior dela.
            _externalCopies.LoseCopyAt(location);
        }

        [RelayCommand]
        private void PromptDelete(BackupItemViewModel item) => PendingDeleteItem = item;

        [RelayCommand]
        private void CancelDelete() => PendingDeleteItem = null;

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private void ConfirmDelete()
        {
            if (PendingDeleteItem is not { } item)
                return;

            _backupStore.Delete(item.Info);
            PendingDeleteItem = null;
            Refresh();
            BackupDeleted?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private void PromptDeleteAll() => IsConfirmingDeleteAll = true;

        [RelayCommand]
        private void CancelDeleteAll() => IsConfirmingDeleteAll = false;

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private void ConfirmDeleteAll()
        {
            var deletedAny = Backups.Count > 0;

            foreach (var item in Backups.ToList())
                _backupStore.Delete(item.Info);

            IsConfirmingDeleteAll = false;
            Refresh();

            if (deletedAny)
                AllBackupsDeleted?.Invoke(this, EventArgs.Empty);
        }

        partial void OnIsBusyChanged(bool value)
        {
            ConfirmRestoreCommand.NotifyCanExecuteChanged();
            ConfirmDeleteCommand.NotifyCanExecuteChanged();
            ConfirmDeleteAllCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanInteract));
        }

        partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasErrorMessage));

        partial void OnRestoreErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasRestoreErrorMessage));

        partial void OnPendingRestoreItemChanged(BackupItemViewModel? value) => OnPropertyChanged(nameof(IsRestoring));

        partial void OnPendingDeleteItemChanged(BackupItemViewModel? value) => OnPropertyChanged(nameof(IsConfirmingDelete));
    }
}
