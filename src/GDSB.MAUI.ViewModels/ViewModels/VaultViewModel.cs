using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;
using GDSB.MAUI.Constants;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;

namespace GDSB.MAUI.ViewModels
{
    public partial class VaultViewModel : LocalizedObject, IQueryAttributable
    {
        private readonly IClipboardService _clipboardService;
        private readonly IAlertService _alertService;
        private readonly IProfileFileService _profileFileService;
        private readonly INavigationService _navigationService;
        private readonly IAppLauncherService _appLauncherService;
        private readonly IVaultSessionService _vaultSessionService;

        private Profile? _profile;
        private string? _location;
        private string? _password;

        public VaultViewModel(
            IClipboardService clipboardService,
            IAlertService alertService,
            IProfileFileService profileFileService,
            INavigationService navigationService,
            IAppLauncherService appLauncherService,
            IVaultSessionService vaultSessionService,
            ILocalizationService localizationService)
            : base(localizationService)
        {
            _clipboardService = clipboardService;
            _alertService = alertService;
            _profileFileService = profileFileService;
            _navigationService = navigationService;
            _appLauncherService = appLauncherService;
            _vaultSessionService = vaultSessionService;
        }

        // A View anima um toast quando isso dispara - decidido por evento (não por uma propriedade
        // IsVisible) porque a duração/fade é responsabilidade de apresentação, não de estado.
        public event EventHandler<string>? ToastRequested;

        /// <summary>
        /// Disparado só quando um item NOVO acabou de ser gravado no arquivo com sucesso -
        /// nunca em edição de item existente, e nunca se o Save falhou. A view usa isso para
        /// a animação de cadeado fechando; comemorar uma gravação que não aconteceu seria
        /// pior do que não ter animação nenhuma.
        /// </summary>
        public event EventHandler? SecretCreated;

        /// <summary>
        /// Disparado quando um item EXISTENTE foi alterado e gravado com sucesso. Mesma regra
        /// do SecretCreated: nada de animar uma gravação que falhou.
        /// </summary>
        public event EventHandler? SecretUpdated;

        /// <summary>
        /// Disparado quando um item foi removido e o cofre gravado com sucesso.
        /// </summary>
        public event EventHandler? SecretDeleted;

        /// <summary>Pedido para a View levar o foco ao campo de busca (Ctrl+F).</summary>
        public event EventHandler? FocusSearchRequested;

        public ObservableCollection<SecretBoxItemViewModel> Items { get; } = new();

        [ObservableProperty]
        private string vaultName = string.Empty;

        [ObservableProperty]
        private string searchText = string.Empty;

        [ObservableProperty]
        private bool filterFavoritesOnly;

        [ObservableProperty]
        private SecretBoxItemViewModel? selectedItem;

        [ObservableProperty]
        private bool isEditorOpen;

        [ObservableProperty]
        private bool isEditingItem;

        [ObservableProperty]
        private bool isPasswordLarge;

        [ObservableProperty]
        private bool isWideLayout;

        [ObservableProperty]
        private bool isConfirmingDelete;

        [ObservableProperty]
        private bool isBusy;

        [ObservableProperty]
        private string editBoxName = string.Empty;

        [ObservableProperty]
        private string editUrl = string.Empty;

        [ObservableProperty]
        private string editUser = string.Empty;

        [ObservableProperty]
        private string editPassword = string.Empty;

        [ObservableProperty]
        private string editObs = string.Empty;

        [ObservableProperty]
        private bool editFavorito;

        [ObservableProperty]
        private string? validationError;

        // Bloco de propriedades computadas somente leitura, todas derivadas de propriedades
        // geradas por [ObservableProperty] - o Sonar não reconhece esse acesso como "dado de
        // instância" e sugere static (S2325); tornar qualquer uma delas estática quebraria o
        // binding de XAML que as consome.
#pragma warning disable S2325
        // No campo a senha segue sempre mascarada; quem a mostra é o "Mostrar grande".
        // Item sem senha só vem de arquivo antigo: mascarar o vazio faria parecer que há uma.
        public string PasswordDisplay => SelectedItem switch
        {
            null => string.Empty,
            { HasPass: true } => "••••••••••",
            _ => Localization.Get("ItemEditor_NoPassword"),
        };

        // Calculada a cada leitura, sem campo de apoio: com o painel fechado nada aqui retém a senha.
        public IReadOnlyList<IReadOnlyList<PasswordRun>> PasswordLargeBlocks =>
            IsPasswordLarge && SelectedItem is not null ? PasswordBlocks.Split(SelectedItem.Pass) : [];

        public bool HasSpaceInLargePassword =>
            IsPasswordLarge && PasswordBlocks.HasWhiteSpace(SelectedItem?.Pass);

        public bool HasSearchResultCount => _profile is not null && IsSearching;

        public string SearchResultCountText
        {
            get
            {
                if (!HasSearchResultCount)
                    return string.Empty;

                return Items.Count == 1
                    ? Localization.Get("Vault_SearchResultCountOne")
                    : Localization.Format("Vault_SearchResultCountMany", Items.Count);
            }
        }

        public bool IsListEmpty => _profile is not null && Items.Count == 0;

        public string EmptyListTitle => EmptyReason switch
        {
            EmptyListReason.EmptyVault => Localization.Get("Vault_EmptyVaultTitle"),
            EmptyListReason.NoSearchResult => Localization.Format("Vault_EmptySearchTitle", SearchText.Trim()),
            EmptyListReason.NoFavorites => Localization.Get("Vault_EmptyFavoritesTitle"),
            _ => string.Empty,
        };

        public string EmptyListMessage => EmptyReason switch
        {
            EmptyListReason.EmptyVault => Localization.Get("Vault_EmptyVaultMessage"),
            EmptyListReason.NoSearchResult => Localization.Get(FilterFavoritesOnly
                ? "Vault_EmptySearchInFavoritesMessage"
                : "Vault_EmptySearchMessage"),
            EmptyListReason.NoFavorites => Localization.Get("Vault_EmptyFavoritesMessage"),
            _ => string.Empty,
        };

        internal string NoUserLine => Localization.Get("Vault_NoUserLine");

        internal string FavoriteDescriptionFor(bool isFavorite) =>
            Localization.Get(isFavorite ? "Vault_UnfavoriteDescription" : "Vault_FavoriteDescription");

        private bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

        // A ordem importa: cofre sem item vale mais que busca ou filtro - não há onde procurar.
        private EmptyListReason EmptyReason
        {
            get
            {
                if (!IsListEmpty)
                    return EmptyListReason.None;

                if (_profile!.Boxes.Count == 0)
                    return EmptyListReason.EmptyVault;

                if (IsSearching)
                    return EmptyListReason.NoSearchResult;

                return FilterFavoritesOnly ? EmptyListReason.NoFavorites : EmptyListReason.None;
            }
        }

        public bool ShowItemActions => !IsConfirmingDelete && IsViewingItem;

        public string ConfirmDeleteMessage => SelectedItem is null
            ? string.Empty
            : Localization.Format("Vault_ConfirmDeleteMessage", SelectedItem.BoxName);

        public bool IsCompactLayout => !IsWideLayout;

        // O bottom-sheet do editor só existe no layout compacto (celular): no layout largo (tablet)
        // o mesmo editor já aparece no painel lateral, indexado por ShowItemEditor.
        public bool IsCompactEditorOpen => IsEditorOpen && IsCompactLayout;

        public bool IsAllFilterSelected => !FilterFavoritesOnly;

        public bool HasSelectedItem => SelectedItem is not null;

        public bool HasNoSelection => SelectedItem is null;

        public bool IsViewingItem => !IsEditingItem;

        public bool HasValidationError => !string.IsNullOrEmpty(ValidationError);

        public bool CanInteract => !IsBusy;

        // No layout largo o painel lateral mostra o editor tanto pra um item selecionado quanto
        // pra um item novo sendo criado (que ainda não tem SelectedItem) - por isso não dá pra usar
        // só HasSelectedItem aqui, senão "Novo item" cairia direto na mensagem de "nada selecionado".
        public bool ShowItemEditor => HasSelectedItem || IsEditingItem;

        public bool ShowEmptyState => !ShowItemEditor;

        public string EditorHeaderTitle => SelectedItem is null ? Localization.Get("Vault_NewItemTitle") : SelectedItem.BoxName;

        public string EditorHeaderInitial => SelectedItem?.Initial ?? "+";

        public bool HasSearchText => !string.IsNullOrEmpty(SearchText);
#pragma warning restore S2325

        public void ApplyQueryAttributes(IDictionary<string, object> query)
        {
            if (query.TryGetValue("Profile", out var profileValue) && profileValue is Profile profile)
            {
                _profile = profile;
                VaultName = profile.Nome;
                RefreshItems();
            }

            if (query.TryGetValue("Location", out var locationValue) && locationValue is string location)
                _location = location;

            if (query.TryGetValue("Password", out var passwordValue) && passwordValue is string password)
                _password = password;
        }

        // Idem justificativa de S2325 acima - escreve em IsWideLayout ([ObservableProperty]).
#pragma warning disable S2325
        public void OnSizeChanged(double width) => IsWideLayout = width >= ResponsiveBreakpoints.TabletMinWidth;

        /// <summary>A View chama quando a página some ou o app sai do primeiro plano.</summary>
        public void HideSecrets() => IsPasswordLarge = false;
#pragma warning restore S2325

        // Os itens são objetos à parte e não ouvem a troca de idioma: o "tudo mudou" que o
        // LocalizedObject emite aqui precisa ser repassado a eles.
        protected override void OnPropertyChanged(PropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);

            if (!string.IsNullOrEmpty(e.PropertyName))
                return;

            foreach (var item in Items)
                item.RefreshLocalizedText();

            OnPropertyChanged(nameof(PasswordDisplay));
        }

        partial void OnSearchTextChanged(string value)
        {
            OnPropertyChanged(nameof(HasSearchText));
            RefreshItems();
        }

        [RelayCommand]
        private void ClearSearch() => SearchText = string.Empty;

        partial void OnFilterFavoritesOnlyChanged(bool value)
        {
            OnPropertyChanged(nameof(IsAllFilterSelected));
            RefreshItems();
        }

        partial void OnIsWideLayoutChanged(bool value)
        {
            OnPropertyChanged(nameof(IsCompactLayout));
            OnPropertyChanged(nameof(IsCompactEditorOpen));
        }

        partial void OnIsEditorOpenChanged(bool value) => OnPropertyChanged(nameof(IsCompactEditorOpen));

        partial void OnIsEditingItemChanged(bool value)
        {
            if (value)
                HideSecrets();

            OnPropertyChanged(nameof(IsViewingItem));
            OnPropertyChanged(nameof(ShowItemActions));
            OnPropertyChanged(nameof(ShowItemEditor));
            OnPropertyChanged(nameof(ShowEmptyState));
        }

        partial void OnSelectedItemChanged(SecretBoxItemViewModel? oldValue, SecretBoxItemViewModel? newValue)
        {
            // Compara o SecretBox, não o VM: o RefreshItems recria os itens e reaponta a seleção
            // para o mesmo segredo, e isso não deve fechar o "Mostrar grande".
            if (oldValue?.Box != newValue?.Box)
                HideSecrets();

            OnPropertyChanged(nameof(PasswordDisplay));
            OnPropertyChanged(nameof(PasswordLargeBlocks));
            OnPropertyChanged(nameof(HasSpaceInLargePassword));
            OnPropertyChanged(nameof(ConfirmDeleteMessage));
            OnPropertyChanged(nameof(HasSelectedItem));
            OnPropertyChanged(nameof(HasNoSelection));
            OnPropertyChanged(nameof(ShowItemEditor));
            OnPropertyChanged(nameof(ShowEmptyState));
            OnPropertyChanged(nameof(EditorHeaderTitle));
            OnPropertyChanged(nameof(EditorHeaderInitial));
        }

        partial void OnIsPasswordLargeChanged(bool value)
        {
            OnPropertyChanged(nameof(PasswordLargeBlocks));
            OnPropertyChanged(nameof(HasSpaceInLargePassword));
        }

        partial void OnIsConfirmingDeleteChanged(bool value) => OnPropertyChanged(nameof(ShowItemActions));

        partial void OnValidationErrorChanged(string? value) => OnPropertyChanged(nameof(HasValidationError));

        partial void OnIsBusyChanged(bool value)
        {
            SaveItemCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanInteract));
        }

        private void RefreshItems()
        {
            var selectedBox = SelectedItem?.Box;

            Items.Clear();
            if (_profile is null)
                return;

            // Sem busca, cada item conta como achado no que o card mostra.
            var term = IsSearching ? SearchText : null;

            IEnumerable<SecretBox> boxes = _profile.Boxes;

            if (FilterFavoritesOnly)
                boxes = boxes.Where(b => b.Favorito);

            foreach (var box in boxes.OrderByDescending(b => b.Favorito).ThenBy(b => b.BoxName))
            {
                var hit = term is null ? VaultSearchHit.Visible : VaultSearch.Match(box, term);
                if (hit != VaultSearchHit.None)
                    Items.Add(new SecretBoxItemViewModel(box, this, hit == VaultSearchHit.NotesOnly));
            }

            OnPropertyChanged(nameof(HasSearchResultCount));
            OnPropertyChanged(nameof(SearchResultCountText));
            OnPropertyChanged(nameof(IsListEmpty));
            OnPropertyChanged(nameof(EmptyListTitle));
            OnPropertyChanged(nameof(EmptyListMessage));

            // Reaponta a seleção para o VM novo que embrulha o mesmo SecretBox. Se o item saiu da
            // lista (filtro/busca), não há o que mostrar no editor - fecha em vez de deixar vazio.
            // Isso não deve interromper um "Novo item" em andamento (SelectedItem já é null de
            // propósito nesse caso, e não é ele que saiu de uma lista).
            SelectedItem = selectedBox is null ? null : Items.FirstOrDefault(i => i.Box == selectedBox);

            if (SelectedItem is null && IsEditorOpen && !IsEditingItem)
                CloseEditor();
        }

        [RelayCommand]
        private Task GoHomeAsync()
        {
            _vaultSessionService.Clear();
            return _navigationService.GoHomeAsync();
        }

        [RelayCommand]
        private Task OpenVaultSettingsAsync()
        {
            if (_profile is null || _location is null || _password is null)
                return Task.CompletedTask;

            return _navigationService.NavigateToAsync("VaultSettingsPage", new Dictionary<string, object>
            {
                ["Profile"] = _profile,
                ["Location"] = _location,
                ["Password"] = _password,
            });
        }

        /// <summary>Devolve true só se o cofre foi realmente gravado em disco.</summary>
        private async Task<bool> PersistAsync()
        {
            if (_profile is null || _location is null || _password is null)
                return false;

            IsBusy = true;
            try
            {
                var location = _location;
                var password = _password;
                var profile = _profile;
                await Task.Run(() => _profileFileService.Save(location, profile, password));
                return true;
            }
            catch (Exception)
            {
                await _alertService.DisplayAlertAsync(null, Localization.Get("Vault_GenericSaveErrorMessage"), Localization.Get("Common_Ok"));
                return false;
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private void SetFilterAll() => FilterFavoritesOnly = false;

        [RelayCommand]
        private void SetFilterFavorites() => FilterFavoritesOnly = true;

        [RelayCommand]
        private async Task ToggleFavoriteAsync(SecretBoxItemViewModel item)
        {
            item.Box.Favorito = !item.Box.Favorito;
            await PersistAsync();
            RefreshItems();
        }

        [RelayCommand]
        private void OpenEditor(SecretBoxItemViewModel item)
        {
            SelectedItem = item;
            IsEditingItem = false;
            HideSecrets();
            IsConfirmingDelete = false;
            IsEditorOpen = true;
        }

        [RelayCommand]
        private void AddNewItem()
        {
            SelectedItem = null;
            EditBoxName = string.Empty;
            EditUrl = string.Empty;
            EditUser = string.Empty;
            EditPassword = string.Empty;
            EditObs = string.Empty;
            EditFavorito = false;
            ValidationError = null;
            IsConfirmingDelete = false;
            IsEditingItem = true;
            IsEditorOpen = true;
        }

        [RelayCommand]
        private void EditItem(SecretBoxItemViewModel item)
        {
            SelectedItem = item;
            EditBoxName = item.Box.BoxName;
            EditUrl = item.Box.Url;
            EditUser = item.Box.User;
            EditPassword = item.Box.Pass;
            EditObs = item.Box.Obs;
            EditFavorito = item.Box.Favorito;
            ValidationError = null;
            IsConfirmingDelete = false;
            IsEditingItem = true;
            IsEditorOpen = true;
        }

        [RelayCommand]
        private void CancelEditItem()
        {
            IsEditingItem = false;
            ValidationError = null;

            if (SelectedItem is null)
                IsEditorOpen = false;
        }

        [RelayCommand(CanExecute = nameof(CanSaveItem))]
        private async Task SaveItemAsync()
        {
            if (string.IsNullOrWhiteSpace(EditBoxName))
            {
                ValidationError = Localization.Get("Vault_NameValidationMessage");
                return;
            }

            if (string.IsNullOrWhiteSpace(EditPassword))
            {
                ValidationError = Localization.Get("Vault_PasswordValidationMessage");
                return;
            }

            ValidationError = null;

            var isNewItem = SelectedItem is null;

            if (SelectedItem is null)
            {
                var box = new SecretBox
                {
                    BoxName = EditBoxName.Trim(),
                    Url = EditUrl.Trim(),
                    User = EditUser.Trim(),
                    Pass = EditPassword,
                    Obs = EditObs.Trim(),
                    Favorito = EditFavorito,
                };
                _profile?.Boxes.Add(box);
            }
            else
            {
                var box = SelectedItem.Box;
                box.BoxName = EditBoxName.Trim();
                box.Url = EditUrl.Trim();
                box.User = EditUser.Trim();
                box.Pass = EditPassword;
                box.Obs = EditObs.Trim();
                box.Favorito = EditFavorito;
            }

            var saved = await PersistAsync();

            IsEditingItem = false;
            IsEditorOpen = false;
            RefreshItems();

            // Depois do RefreshItems: a animação passa por cima da lista já atualizada,
            // então o item novo aparece atrás do cadeado fechando.
            if (!saved)
                return;

            if (isNewItem)
                SecretCreated?.Invoke(this, EventArgs.Empty);
            else
                SecretUpdated?.Invoke(this, EventArgs.Empty);
        }

        // Idem justificativa de S2325 acima - CanExecute de [RelayCommand], não pode virar static
        // sem quebrar o CommunityToolkit.Mvvm.
#pragma warning disable S2325
        private bool CanSaveItem() => !IsBusy;
#pragma warning restore S2325

        [RelayCommand]
        private void CloseEditor()
        {
            IsEditorOpen = false;
            IsEditingItem = false;
            HideSecrets();
            IsConfirmingDelete = false;

            // No layout largo (tablet) o painel lateral fica visível enquanto ShowItemEditor for
            // true (HasSelectedItem || IsEditingItem) - sem limpar a seleção aqui, o "X" fechava
            // IsEditorOpen (que só controla o bottom-sheet do celular) e o painel do tablet, que
            // não depende disso, continuava aberto do mesmo jeito.
            SelectedItem = null;
        }

        // Só abre para um item em leitura que tenha senha.
        [RelayCommand]
        private void ToggleLargePassword() =>
            IsPasswordLarge = !IsPasswordLarge && !IsEditingItem && !string.IsNullOrEmpty(SelectedItem?.Pass);

        [RelayCommand]
        private void HideLargePassword() => HideSecrets();

        // Com o editor compacto por cima da lista, o campo de busca está coberto. Durante a edição,
        // buscar tiraria da lista o item que está sendo editado.
        [RelayCommand]
        private void FocusSearch()
        {
            if (!IsCompactEditorOpen && !IsEditingItem)
                FocusSearchRequested?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private void PromptDelete() => IsConfirmingDelete = true;

        [RelayCommand]
        private void CancelDelete() => IsConfirmingDelete = false;

        [RelayCommand]
        private async Task ConfirmDeleteAsync(SecretBoxItemViewModel item)
        {
            _profile?.Boxes.Remove(item.Box);

            if (SelectedItem == item)
                SelectedItem = null;

            HideSecrets();
            IsConfirmingDelete = false;
            IsEditorOpen = false;

            var saved = await PersistAsync();
            RefreshItems();

            if (saved)
                SecretDeleted?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private async Task CopyUserAsync(SecretBoxItemViewModel item)
        {
            if (string.IsNullOrEmpty(item.User))
                return;

            await _clipboardService.SetTextAsync(item.User);
            ToastRequested?.Invoke(this, CopiedMessage("Vault_UserCopiedToast", item));
        }

        [RelayCommand]
        private async Task CopyPasswordAsync(SecretBoxItemViewModel item)
        {
            if (string.IsNullOrEmpty(item.Pass))
                return;

            await _clipboardService.SetTextAsync(item.Pass);
            ToastRequested?.Invoke(this, CopiedMessage("Vault_PasswordCopiedToast", item));
        }

        // Diz de qual item é o que foi copiado e, se o cofre limpa a área de transferência, em
        // quanto tempo - a mesma configuração que o ClipboardService usa para limpar.
        private string CopiedMessage(string key, SecretBoxItemViewModel item)
        {
            var message = Localization.Format(key, NameForMessage(item));

            var settings = _vaultSessionService.Settings;
            return settings.ClipboardClearEnabled
                ? Localization.Format("Vault_CopiedClearSuffix", message, settings.ClipboardClearSeconds)
                : message;
        }

        // Item sem nome só vem de arquivo antigo (a tela exige nome ao salvar): identifica pelo
        // site ou usuário, e em último caso pelo mesmo "?" do avatar.
        private static string NameForMessage(SecretBoxItemViewModel item) =>
            new[] { item.BoxName, item.Url, item.User }.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
            ?? item.Initial;

        [RelayCommand]
        private async Task OpenUrlAsync(SecretBoxItemViewModel item)
        {
            if (string.IsNullOrEmpty(item.Url))
                return;

            try
            {
                var url = item.Url.Contains("://") ? item.Url : $"https://{item.Url}";
                await _appLauncherService.OpenAsync(new Uri(url));
            }
            catch (Exception ex)
            {
                await _alertService.DisplayAlertAsync(null, Localization.Format("Vault_OpenUrlErrorMessage", item.Url, ex.Message), Localization.Get("Common_Ok"));
            }
        }

        private enum EmptyListReason
        {
            None,
            EmptyVault,
            NoSearchResult,
            NoFavorites,
        }
    }
}
