using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Domain.Merge;
using GDSB.Domain.Trash;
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
        private readonly IIdleLockService _idleLockService;
        private readonly EditorDraftStore _drafts;
        private readonly ExternalCopyTracker _externalCopies;
        private readonly IIncomingVaultFileService _incomingFiles;
        private readonly WriteGate _writes = new();

        // O bloqueio começou: nada mais grava, pergunta ou leva a outra tela.
        private bool _isLocking;

        private Profile? _profile;
        private OpenVault? _vault;

        // O cofre cujas recargas esta tela está acompanhando.
        private readonly OpenVaultEvents _vaultEvents;

        // O item em edição é guardado à parte da seleção: a busca ou o filtro podem tirá-lo da
        // lista sem que a edição deixe de ser dele. Null com IsEditingItem é um item novo.
        private SecretBox? _editingBox;

        // O que a pessoa queria fazer quando a pergunta de alterações pendentes apareceu, e se
        // isso fecha o app.
        private Func<Task>? _pendingExit;
        private bool _pendingExitClosesApp;

        public VaultViewModel(
            VaultInteractions interactions,
            VaultAccess vaultAccess,
            INavigationService navigationService,
            VaultLifecycle lifecycle,
            ILocalizationService localizationService,
            ItemEditorViewModel editor,
            VaultConflictViewModel conflict)
            : base(localizationService)
        {
            _clipboardService = interactions.ClipboardService;
            _alertService = interactions.AlertService;
            _appLauncherService = interactions.AppLauncherService;
            _profileFileService = vaultAccess.ProfileFileService;
            _navigationService = navigationService;
            _vaultSessionService = lifecycle.VaultSessionService;
            _idleLockService = lifecycle.IdleLockService;
            _drafts = lifecycle.Drafts;
            Editor = editor;
            _externalCopies = vaultAccess.ExternalCopies;
            _incomingFiles = vaultAccess.IncomingVaultFileService;
            Conflict = conflict;
            TrashNotice = new UndoNoticeViewModel(
                conflict.Clock, interactions.UiDispatcher, localizationService, UndoTrashAsync);
            _vaultEvents = new OpenVaultEvents(_vaultSessionService, _idleLockService, OnLocking, OnVaultReloaded, OnVaultLeft);
            // O teclado virtual do Android não passa pelos toques da janela: digitar conta aqui.
            Editor.PropertyChanged += (_, _) => _idleLockService.NotifyActivity();
        }

        public ItemEditorViewModel Editor { get; }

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
        /// Disparado quando um item foi apagado de vez e o cofre gravado com sucesso. Mandar para a
        /// Lixeira não passa por aqui: quem avisa é o TrashNotice.
        /// </summary>
        public event EventHandler? SecretDeleted;

        /// <summary>Pedido para a View levar o foco ao campo de busca (Ctrl+F).</summary>
        public event EventHandler? FocusSearchRequested;

        /// <summary>
        /// A pessoa mandou fechar o app, foi perguntada sobre o que não salvou e já respondeu: a
        /// View pode fechar. Ver CanCloseApp.
        /// </summary>
        public event EventHandler? CloseAppRequested;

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
        private bool isBusy;

        [ObservableProperty]
        private bool isConfirmingClose;

        /// <summary>O editor foi reaberto com o que se digitava quando o cofre bloqueou.</summary>
        [ObservableProperty]
        private bool isDraftRecovered;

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

        public bool HasSearchResultCount => _profile is not null && IsSearching && !IsTrashSelected;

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

        public bool IsListEmpty => _profile is not null && Items.Count == 0 && !IsTrashSelected;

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

                if (VaultTrash.Live(_profile!.Boxes).Count == 0)
                    return EmptyListReason.EmptyVault;

                if (IsSearching)
                    return EmptyListReason.NoSearchResult;

                return FilterFavoritesOnly ? EmptyListReason.NoFavorites : EmptyListReason.None;
            }
        }

        // Item novo, ou que já não existe no cofre, não tem o que excluir.
        public bool ShowItemActions => PanelBox is not null;

        public bool IsCompactLayout => !IsWideLayout;

        // O bottom-sheet do editor só existe no layout compacto (celular): no layout largo (tablet)
        // o mesmo editor já aparece no painel lateral, indexado por ShowItemEditor.
        public bool IsCompactEditorOpen => IsEditorOpen && IsCompactLayout;

        public bool IsAllFilterSelected => !FilterFavoritesOnly && !IsTrashSelected;

        public bool HasSelectedItem => SelectedItem is not null;

        public bool HasNoSelection => SelectedItem is null;

        public bool IsViewingItem => !IsEditingItem;

        public bool CanInteract => !IsBusy;

        // No layout largo o painel lateral mostra o editor tanto pra um item selecionado quanto
        // pra um item novo sendo criado (que ainda não tem SelectedItem) - por isso não dá pra usar
        // só HasSelectedItem aqui, senão "Novo item" cairia direto na mensagem de "nada selecionado".
        public bool ShowItemEditor => HasSelectedItem || IsEditingItem;

        public bool ShowEmptyState => !ShowItemEditor;

        public string EditorHeaderTitle => HeaderBox?.BoxName ?? Localization.Get("Vault_NewItemTitle");

        public string EditorHeaderInitial => HeaderBox is { } box ? SecretBoxItemViewModel.InitialOf(box) : "+";

        private SecretBox? HeaderBox => IsEditingItem ? _editingBox ?? _orphanOriginal : SelectedItem?.Box;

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

            // O cofre anterior, se houver, não pode seguir em uso com a senha dele.
            _vault?.StopKeepingCurrent();
            _vault = OpenVault.From(query, _vault, Conflict.Clock);

            if (_profile is null || _vault is null)
                return;

            _vault.TrackBaseline(_profile);
            _vaultEvents.Follow(_vault);
            StartKeepingCurrent(_vault);

            if (_drafts.Take(_vault.Location) is { } draft)
                Recover(draft);

            NotesRestore = ShowKeptNotesAsync();

            if (!Conflict.IsOpen && _drafts.Pending(_vault.Location) is { } pending)
                ConflictRestore = ShowConflictAsync(pending);
        }

        /// <summary>Guarda em memória o que está no editor e ainda não foi gravado.</summary>
        public void CaptureDraft()
        {
            // Com o aviso de conflito aberto sobre o editor, o digitado já está na pendência.
            if (_vault is not null && IsEditingItem && Editor.IsDirty && !_conflictOwnsEditor)
                _drafts.Save(_vault.Location, Editor.Capture(isNewItem: _editingBox is null && _orphanOriginal is null));
        }

        // Sem o item como estava, o rascunho volta como item novo: nunca é descartado.
        private void Recover(EditorDraft draft)
        {
            var box = draft.Original is { } original ? Match(original) : null;

            // A busca ou o filtro podem estar escondendo o item.
            StartEdit(box is null
                ? null
                : Items.FirstOrDefault(i => i.Box == box) ?? new SecretBoxItemViewModel(box, this));
            if (box is null && draft.Original is { } gone)
            {
                _orphanOriginal = gone;
                Editor.Load(gone);
                OnPropertyChanged(nameof(EditorHeaderTitle));
                OnPropertyChanged(nameof(EditorHeaderInitial));
            }

            Editor.Restore(draft);
            IsDraftRecovered = true;
        }

        private static bool SameContent(SecretBox stored, SecretBox snapshot) =>
            (stored.BoxName ?? string.Empty) == (snapshot.BoxName ?? string.Empty)
            && (stored.Url ?? string.Empty) == (snapshot.Url ?? string.Empty)
            && (stored.User ?? string.Empty) == (snapshot.User ?? string.Empty)
            && (stored.Pass ?? string.Empty) == (snapshot.Pass ?? string.Empty)
            && (stored.Obs ?? string.Empty) == (snapshot.Obs ?? string.Empty)
            && stored.Favorito == snapshot.Favorito;

        private void OnLocking(object? sender, LockingEventArgs e)
        {
            _isLocking = true;
            _vault?.Freeze();
            TrashNotice.Hide();
            if (Conflict.IsChoosingDestination)
                e.ReportSaveAsInterrupted();

            Conflict.Lock();
            e.Defer(PrepareForLockAsync());
        }

        private async Task PrepareForLockAsync()
        {
            HideSecrets();
            await _writes.Pending;
            await Conflict.Pending;
            CaptureDraft();

            // Mesmo que o aviso tenha achado essa versão inteira no arquivo: ele pode ter mudado de novo
            // desde então.
            if (Conflict.IsOpen && _vault is { IsBaselineKept: false } vault)
                await KeepBaselineAsync(vault);

            Conflict.Close();
        }

        // Idem justificativa de S2325 acima - escreve em IsWideLayout ([ObservableProperty]).
#pragma warning disable S2325
        public void OnSizeChanged(double width) => IsWideLayout = width >= ResponsiveBreakpoints.TabletMinWidth;

        /// <summary>A View chama quando a página some ou o app sai do primeiro plano.</summary>
        public void HideSecrets()
        {
            IsPasswordLarge = false;
            Editor.HideSecrets();
        }
#pragma warning restore S2325

        /// <summary>
        /// A View pergunta antes de fechar a janela. Devolve false quando o fechamento tem de
        /// esperar: há alteração não salva (a pergunta abre e, respondida, dispara
        /// CloseAppRequested), o arquivo está sendo gravado ou o aviso de conflito está aberto.
        /// </summary>
        public bool CanCloseApp()
        {
            if (IsBusy || Conflict.IsOpen)
                return false;

            if (!IsEditingItem || !Editor.IsDirty)
                return true;

            AskBeforeLeaving(() =>
            {
                CloseAppRequested?.Invoke(this, EventArgs.Empty);
                return Task.CompletedTask;
            }, closesApp: true);
            return false;
        }

        // Os itens são objetos à parte e não ouvem a troca de idioma: o "tudo mudou" que o
        // LocalizedObject emite aqui precisa ser repassado a eles.
        protected override void OnPropertyChanged(PropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);

            if (!string.IsNullOrEmpty(e.PropertyName))
                return;

            foreach (var item in Items)
                item.RefreshLocalizedText();

            RefreshTrashText();
            OnPropertyChanged(nameof(PasswordDisplay));
        }

        partial void OnSearchTextChanged(string value)
        {
            _idleLockService.NotifyActivity();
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
            OnPropertyChanged(nameof(EditorHeaderTitle));
            OnPropertyChanged(nameof(EditorHeaderInitial));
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
            OnPropertyChanged(nameof(ShowItemActions));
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

        partial void OnIsBusyChanged(bool value)
        {
            SaveItemCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanInteract));
        }

        private void RefreshItems() => RefreshItems(IsEditingItem ? _editingBox : SelectedItem?.Box);

        private void RefreshItems(SecretBox? selectedBox)
        {
            Items.Clear();
            if (_profile is null)
                return;

            // Sem busca, cada item conta como achado no que o card mostra.
            var term = IsSearching ? SearchText : null;

            IEnumerable<SecretBox> boxes = VaultTrash.Live(_profile.Boxes);

            if (FilterFavoritesOnly)
                boxes = boxes.Where(b => b.Favorito);

            foreach (var box in boxes.OrderByDescending(b => b.Favorito).ThenBy(b => b.BoxName))
            {
                var hit = term is null ? VaultSearchHit.Visible : VaultSearch.Match(box, term);
                if (hit != VaultSearchHit.None)
                    Items.Add(new SecretBoxItemViewModel(box, this, hit == VaultSearchHit.NotesOnly));
            }

            RefreshTrash();
            OnPropertyChanged(nameof(HasSearchResultCount));
            OnPropertyChanged(nameof(SearchResultCountText));
            NotifyEmptyList();

            // Reaponta a seleção para o VM novo que embrulha o mesmo SecretBox. Se o item saiu da
            // lista (filtro/busca), não há o que mostrar em leitura - fecha em vez de deixar vazio.
            // Uma edição em andamento continua: o item dela está em _editingBox.
            SelectedItem = selectedBox is null ? null : Items.FirstOrDefault(i => i.Box == selectedBox);

            if (SelectedItem is null && IsEditorOpen && !IsEditingItem)
                ClosePanel();
        }

        private void NotifyEmptyList()
        {
            OnPropertyChanged(nameof(IsListEmpty));
            OnPropertyChanged(nameof(EmptyListTitle));
            OnPropertyChanged(nameof(EmptyListMessage));
        }

        [RelayCommand]
        private Task GoBackAsync()
        {
            // O aviso de conflito só sai por uma das três ações.
            if (IsBusy || Conflict.IsOpen || CloseTrashMenu())
                return Task.CompletedTask;

            // Voltar com a pergunta aberta é "Continuar editando".
            if (IsConfirmingClose)
            {
                KeepEditing();
                return Task.CompletedTask;
            }

            if (IsEditingItem)
                return LeaveEditorAsync(() => Task.CompletedTask);

            return IsCompactEditorOpen ? RequestCloseEditorAsync() : GoHomeAsync();
        }

        [RelayCommand]
        private Task RequestCloseEditorAsync() => LeaveEditorAsync(() =>
        {
            ClosePanel();
            return Task.CompletedTask;
        });

        [RelayCommand]
        private Task OpenVaultSettingsAsync()
        {
            if (_profile is null || _vault is null)
                return Task.CompletedTask;

            return LeaveEditorAsync(() => _navigationService.NavigateToAsync("VaultSettingsPage", new Dictionary<string, object>
            {
                ["Profile"] = _profile,
                [OpenVault.NavigationKey] = _vault,
            }));
        }

        [RelayCommand]
        private void KeepEditing()
        {
            _pendingExit = null;
            _pendingExitClosesApp = false;
            IsConfirmingClose = false;
        }

        [RelayCommand]
        private Task SaveAndCloseAsync() => IsConfirmingClose ? SaveEditorAsync() : Task.CompletedTask;

        [RelayCommand]
        private Task DiscardAndCloseAsync()
        {
            if (!IsConfirmingClose)
                return Task.CompletedTask;

            var exit = _pendingExit;
            EndEdit();
            return exit?.Invoke() ?? Task.CompletedTask;
        }

        private Task GoHomeAsync()
        {
            _vaultSessionService.Clear();
            return _navigationService.GoHomeAsync();
        }

        // Qualquer caminho que abandonaria a edição passa por aqui. Gravando, ninguém sai: o que
        // acontece com o editor depende de a gravação dar certo.
        private Task LeaveEditorAsync(Func<Task> exit)
        {
            if (IsBusy || Conflict.IsOpen)
                return Task.CompletedTask;

            if (IsEditingItem && Editor.IsDirty)
            {
                AskBeforeLeaving(exit);
                return Task.CompletedTask;
            }

            EndEdit();
            return exit();
        }

        // Um lugar só para a ação pendente: perguntar de novo troca a ação, nunca empilha.
        private void AskBeforeLeaving(Func<Task> exit, bool closesApp = false)
        {
            _pendingExit = exit;
            _pendingExitClosesApp = closesApp;
            IsConfirmingClose = true;
        }

        // Sai do modo de edição e esvazia os campos. Item existente volta para a leitura; item
        // novo, ou que a busca tirou da lista, não tem para onde voltar. Na Lixeira não há leitura: a
        // edição pode ter começado antes de ela ser escolhida.
        private void EndEdit()
        {
            KeepEditing();
            IsDraftRecovered = false;
            _orphanOriginal = null;

            if (!IsEditingItem)
                return;

            var box = _editingBox;
            _editingBox = null;
            IsEditingItem = false;
            Editor.Load(null);

            SelectedItem = box is null || IsTrashSelected ? null : Items.FirstOrDefault(i => i.Box == box);
            if (SelectedItem is null)
                IsEditorOpen = false;
        }

        private void ClosePanel()
        {
            IsEditorOpen = false;
            HideSecrets();

            // No layout largo (tablet) o painel lateral fica visível enquanto ShowItemEditor for
            // true (HasSelectedItem || IsEditingItem) - sem limpar a seleção aqui, o "X" fechava
            // IsEditorOpen (que só controla o bottom-sheet do celular) e o painel do tablet, que
            // não depende disso, continuava aberto do mesmo jeito.
            SelectedItem = null;
        }

        private void StartEdit(SecretBoxItemViewModel? item)
        {
            _orphanOriginal = null;
            _editingBox = item?.Box;
            SelectedItem = item;
            Editor.Load(_editingBox);
            IsEditingItem = true;
            IsEditorOpen = true;
        }

        // A ação pendente pode rodar depois de a lista ter sido recriada, ou o conteúdo recarregado.
        private SecretBoxItemViewModel? Current(SecretBoxItemViewModel item)
        {
            var box = IsLive(item.Box) ? item.Box : Match(item.Box);
            if (box is null)
                return null;

            return Items.FirstOrDefault(i => i.Box == box) ?? new SecretBoxItemViewModel(box, this);
        }

        /// <summary>
        /// "apply" faz a alteração em memória, já protegida de uma recarga. Devolve true só se o cofre
        /// foi realmente gravado em disco; se não foi, a memória volta ao que está no arquivo antes de
        /// qualquer aviso aparecer.
        /// </summary>
        private async Task<bool> PersistAsync(Func<AppliedChange> apply)
        {
            if (_profile is not { } profile || _vault is not { } vault || _isLocking)
                return false;

            AppliedChange change;
            var saved = false;
            IReadOnlyList<VaultChange>? refused = null;
            using (_writes.Enter())
            using (vault.BeginChange())
            {
                change = apply();
                IsBusy = true;

                var putExpiredBack = TakeOutExpired(profile, change);
                try
                {
                    await Task.Run(() => WriteToVault(vault, profile, change));
                    saved = true;
                }
                catch (VaultChangedOutsideException)
                {
                    putExpiredBack();
                    refused = await UndoRefusedAsync(vault, profile, change);
                }
                catch (Exception)
                {
                    putExpiredBack();
                    change.Undo();
                    if (_isLocking)
                        change.KeepTyped?.Invoke();
                }
                finally
                {
                    IsBusy = false;
                }

                // Se não gravou, a busca pode ter refeito a lista no meio, sem o que voltou agora.
                if (saved)
                    change.OnSaved();
                else
                    RefreshItems();
            }

            // Bloqueando, o rascunho ou a pendência guardam o que não gravou: um aviso aqui seguraria
            // o bloqueio.
            if (saved || _isLocking)
                return saved;

            if (refused is not null)
                return await ResolveRefusedAsync(refused, change);

            await _alertService.DisplayAlertAsync(null, Localization.Get("Vault_GenericSaveErrorMessage"), Localization.Get("Common_Ok"));
            return false;
        }

        // Desfaz a alteração que o arquivo mudado por fora não deixou gravar, e devolve o que a pessoa
        // queria gravar. Os vencidos ela não pediu: já têm de ter voltado, e esperam a próxima gravação.
        private async Task<IReadOnlyList<VaultChange>> UndoRefusedAsync(
            OpenVault vault, Profile profile, AppliedChange change)
        {
            var refused = VaultMerge.Diff(vault.Baseline, profile.Boxes);
            change.Undo();

            // Antes de o trecho protegido acabar: um bloqueio em espera já encontra a pendência guardada.
            if (!change.FavoriteOnly || _isLocking)
                KeepRefused(refused, change);

            change.KeepTyped?.Invoke();
            if (_isLocking)
                await KeepBaselineAsync(vault);

            return refused;
        }

        private void WriteToVault(OpenVault vault, Profile profile, AppliedChange change) =>
            vault.Write(profile, change.FavoriteOnly ? SaveBackup.Transient : SaveBackup.Default, (secret, options) =>
            {
                var signature = _profileFileService.Save(vault.Location, profile, secret, options);
                if (!change.FavoriteOnly)
                    _externalCopies.RecordChange(vault.Location, change.Changes);

                return signature;
            });

        // Uma alteração já feita em memória. OnSaved roda antes de um bloqueio em espera prosseguir.
        private sealed record AppliedChange(Action Undo, Action OnSaved)
        {
            // Alteração sem valor de histórico: não gera backup nem conta como alteração sem cópia.
            public bool FavoriteOnly { get; init; }

            // Um item salvo no editor: leva junto os vencidos da Lixeira.
            public bool RemovesExpired { get; init; }

            // Quantas alterações conta para a cópia externa.
            public int Changes { get; init; } = 1;

            // O que está no editor é a própria alteração.
            public bool OwnsEditor { get; init; }

            // O que resta fazer se a gravação esperar pelo aviso de conflito.
            public Func<Task>? AfterMerge { get; init; }

            // Guarda no editor o que se digitou, quando não haverá outra chance de devolvê-lo.
            public Action? KeepTyped { get; init; }
        }

        [RelayCommand]
        private void SetFilterAll()
        {
            IsTrashSelected = false;
            FilterFavoritesOnly = false;
        }

        [RelayCommand]
        private void SetFilterFavorites()
        {
            IsTrashSelected = false;
            FilterFavoritesOnly = true;
        }

        [RelayCommand]
        private async Task ToggleFavoriteAsync(SecretBoxItemViewModel item)
        {
            var box = item.Box;
            if (IsBusy || Conflict.IsOpen || !IsLive(box))
                return;

            await PersistAsync(() =>
            {
                box.Favorito = !box.Favorito;
                return new AppliedChange(
                    () => box.Favorito = !box.Favorito,
                    () =>
                    {
                        if (box == _editingBox)
                            Editor.SyncFavorite(box.Favorito);
                    })
                {
                    FavoriteOnly = true,
                };
            });

            RefreshItems();
        }

        [RelayCommand]
        private Task OpenEditorAsync(SecretBoxItemViewModel item)
        {
            // Tocar no próprio item que está sendo editado não é sair dele.
            if (IsEditingItem && Editor.IsDirty && item.Box == _editingBox)
                return Task.CompletedTask;

            return LeaveEditorAsync(() =>
            {
                if (Current(item) is not { } target)
                    return Task.CompletedTask;

                SelectedItem = target;
                HideSecrets();
                IsEditorOpen = true;
                return Task.CompletedTask;
            });
        }

        [RelayCommand]
        private Task AddNewItemAsync() => IsTrashSelected
            ? Task.CompletedTask
            : LeaveEditorAsync(() =>
            {
                StartEdit(null);
                return Task.CompletedTask;
            });

        [RelayCommand]
        private Task EditItemAsync(SecretBoxItemViewModel item)
        {
            if (IsEditingItem && item.Box == _editingBox)
                return Task.CompletedTask;

            return LeaveEditorAsync(() =>
            {
                if (Current(item) is { } target)
                    StartEdit(target);

                return Task.CompletedTask;
            });
        }

        [RelayCommand(CanExecute = nameof(CanSaveItem))]
        private Task SaveItemAsync() => SaveEditorAsync();

        // Idem justificativa de S2325 acima - CanExecute de [RelayCommand], não pode virar static
        // sem quebrar o CommunityToolkit.Mvvm.
#pragma warning disable S2325
        private bool CanSaveItem() => !IsBusy;
#pragma warning restore S2325

        // Usado pelo botão do rodapé e pelo "Salvar e sair" da pergunta. A ação pendente é tirada
        // do lugar antes de qualquer espera: roda no máximo uma vez, e é esquecida se não salvar.
        private async Task SaveEditorAsync()
        {
            if (IsBusy || Conflict.IsOpen || !IsEditingItem || _profile is null)
                return;

            var exit = _pendingExit;
            var closesApp = _pendingExitClosesApp;
            KeepEditing();

            if (!Editor.Validate())
                return;

            var copiesPassword = Editor.HasPasswordChanged;
            EditedItem? edit = null;
            SecretBox? typed = null;

            var saved = await PersistAsync(() =>
            {
                var applied = ApplyEditor(_profile.Boxes);

                // Cópia: se a gravação for recusada, o item volta ao que era.
                var copy = Copy(applied.Box);
                edit = applied;
                typed = copy;
                return new AppliedChange(
                    applied.Undo,
                    () =>
                    {
                        _drafts.KeepNotes(_vault!.Location, applied.Notes);
                        IsEditorOpen = false;
                        RefreshItems();
                        EndEdit();
                    })
                {
                    FavoriteOnly = applied.FavoriteOnly,
                    RemovesExpired = !applied.FavoriteOnly,
                    OwnsEditor = true,
                    AfterMerge = () => FinishSaveAsync(copy, copiesPassword, exit, closesApp),
                };
            });

            // Editor aberto com tudo digitado, para tentar de novo. Bloqueando, não há mais tela
            // para animar, copiar ou seguir. S2583 é falso positivo: o Sonar não vê que edit e typed são
            // preenchidos pela função passada a PersistAsync.
#pragma warning disable S2583
            if (!saved || _isLocking || edit is null || typed is null)
                return;
#pragma warning restore S2583

            // Fechando o app não há onde animar (a animação rodaria sobre uma janela já desfeita).
            // Depois do RefreshItems: a animação passa por cima da lista já atualizada,
            // então o item novo aparece atrás do cadeado fechando.
            if (!closesApp || exit is null)
            {
                if (edit.IsNew)
                    SecretCreated?.Invoke(this, EventArgs.Empty);
                else
                    SecretUpdated?.Invoke(this, EventArgs.Empty);
            }

            await ShowKeptNotesAsync();
            await FinishSaveAsync(typed, copiesPassword, exit, closesApp);
        }

        // Põe o que está no editor na lista, em memória.
        private EditedItem ApplyEditor(List<SecretBox> boxes)
        {
            if (_orphanOriginal is { } original)
            {
                if (Match(original) is not { } back)
                    return ApplyOrphan(boxes, original);

                // Voltou a existir como era: a estrela foi tirada na lista, por exemplo.
                _editingBox = back;
                _orphanOriginal = null;
            }

            if (_editingBox is not { } existing)
            {
                var created = new SecretBox();
                Editor.ApplyTo(created);
                boxes.Add(created);
                return new EditedItem(created, true, () => boxes.Remove(created), false, []);
            }

            var before = Copy(existing);
            Editor.ApplyTo(existing);
            return new EditedItem(
                existing,
                false,
                () => CopyFields(before, existing),
                ItemEditorViewModel.SameContentButFavorite(before, existing),
                []);
        }

        // O item como estava já não existe: a mescla decide, e na dúvida ficam os dois. O que está na
        // Lixeira não é um deles.
        private EditedItem ApplyOrphan(List<SecretBox> boxes, SecretBox original)
        {
            var typed = new SecretBox();
            Editor.ApplyTo(typed);
            var live = VaultTrash.Live(boxes);
            var merged = VaultMerge.Apply(live, [new VaultChange(original, typed)], Conflict.ThisDeviceSuffix);
            var notes = WithTrashInMind(merged.Notes, boxes, original);

            SecretBox added;
            if (merged.Boxes.Count > live.Count)
            {
                added = merged.Boxes[^1];
            }
            else if ((Match(typed) ?? Match(Marked(typed))) is { } same)
            {
                // Já está lá, como foi digitado ou como a mescla o acrescentaria.
                return new EditedItem(same, false, () => { }, false, notes);
            }
            else
            {
                // A mescla deixa de fora o que só mudou de estrela. Aqui isso seria dizer que salvou
                // sem ter salvo.
                added = Marked(typed);
                notes = [new MergeNote(MergeNoteKind.EditedUnsureWhich, typed.BoxName)];
            }

            boxes.Add(added);
            return new EditedItem(added, true, () => boxes.Remove(added), false, notes);
        }

        // A mescla não viu a Lixeira: o que ela não achou pode estar lá. Vencido não conta, porque sai
        // nesta mesma gravação.
        private IReadOnlyList<MergeNote> WithTrashInMind(
            IReadOnlyList<MergeNote> notes, List<SecretBox> boxes, SecretBox original)
        {
            var trashed = VaultTrash.Trashed(boxes)
                .Where(box => (box.BoxName ?? string.Empty) == (original.BoxName ?? string.Empty))
                .ToList();
            if (trashed.Count != 1 || VaultTrash.Expired(trashed, UtcNow).Count > 0)
                return notes;

            return notes
                .Select(note => note.Kind == MergeNoteKind.EditedItemNotFound
                    ? note with { Kind = MergeNoteKind.EditedButTrashed }
                    : note)
                .ToList();
        }

        // O nome que a mescla dá ao item deste aparelho quando ficam os dois.
        private SecretBox Marked(SecretBox box)
        {
            var marked = Copy(box);
            marked.BoxName += Conflict.ThisDeviceSuffix;
            return marked;
        }

        private async Task FinishSaveAsync(SecretBox saved, bool copiesPassword, Func<Task>? exit, bool closesApp)
        {
            if (_isLocking)
                return;

            // Fechando o app não há onde avisar, e a limpeza automática da área de transferência não
            // chegaria a rodar.
            if (closesApp && exit is not null)
            {
                await exit();
                return;
            }

            // Antes da ação pendente: depois de trocar de tela já não há onde mostrar o aviso de cópia.
            if (copiesPassword)
                await CopyPasswordAsync(new SecretBoxItemViewModel(saved, this));

            if (exit is not null)
                await exit();
        }

        private sealed record EditedItem(
            SecretBox Box, bool IsNew, Action Undo, bool FavoriteOnly, IReadOnlyList<MergeNote> Notes)
        {
            public override string ToString() => nameof(EditedItem);
        }

        private static SecretBox Copy(SecretBox source)
        {
            var copy = new SecretBox();
            CopyFields(source, copy);
            return copy;
        }

        private static void CopyFields(SecretBox source, SecretBox target)
        {
            target.BoxName = source.BoxName;
            target.Url = source.Url;
            target.User = source.User;
            target.Pass = source.Pass;
            target.Obs = source.Obs;
            target.Favorito = source.Favorito;
            target.ExcluidoEm = source.ExcluidoEm;
        }

        // Só abre para um item em leitura que tenha senha.
        [RelayCommand]
        private void ToggleLargePassword() =>
            IsPasswordLarge = !IsPasswordLarge && !IsEditingItem && !string.IsNullOrEmpty(SelectedItem?.Pass);

        [RelayCommand]
        private void HideLargePassword() => HideSecrets();

        // Com o editor compacto ou a pergunta de alterações pendentes por cima da lista, o campo de
        // busca está coberto.
        [RelayCommand]
        private void FocusSearch()
        {
            if (!IsCompactEditorOpen && !IsConfirmingClose && !Conflict.IsOpen && !IsTrashSelected)
                FocusSearchRequested?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private async Task CopyUserAsync(SecretBoxItemViewModel item)
        {
            if (string.IsNullOrEmpty(item.User))
                return;

            if (await TryCopyAsync(item.User, sensitive: false))
                ToastRequested?.Invoke(this, CopiedMessage("Vault_UserCopiedToast", item));
        }

        [RelayCommand]
        private async Task CopyPasswordAsync(SecretBoxItemViewModel item)
        {
            if (string.IsNullOrEmpty(item.Pass))
                return;

            if (await TryCopyAsync(item.Pass, sensitive: true))
                ToastRequested?.Invoke(this, AfterKeptNotice(CopiedMessage("Vault_PasswordCopiedToast", item)));
        }

        // Outro programa pode estar com a área de transferência aberta: a pessoa precisa saber que
        // o que ela vai colar não é o que pediu.
        private async Task<bool> TryCopyAsync(string text, bool sensitive)
        {
            try
            {
                await _clipboardService.SetTextAsync(text, sensitive);
                return true;
            }
            catch (Exception)
            {
                ToastRequested?.Invoke(this, AfterKeptNotice(Localization.Get("Vault_CopyFailedToast")));
                return false;
            }
        }

        // Diz de qual item é o que foi copiado e, se o cofre limpa a área de transferência, em
        // quanto tempo - a mesma configuração que o ClipboardService usa para limpar.
        private string CopiedMessage(string key, SecretBoxItemViewModel item)
        {
            var message = Localization.Format(key, NameForMessage(item.Box));

            var settings = _vaultSessionService.Settings;
            return settings.ClipboardClearEnabled
                ? Localization.Format("Vault_CopiedClearSuffix", message, settings.ClipboardClearSeconds)
                : message;
        }

        // Item sem nome só vem de arquivo antigo (a tela exige nome ao salvar): identifica pelo
        // site ou usuário, e em último caso pelo mesmo "?" do avatar.
        internal static string NameForMessage(SecretBox box) =>
            new[] { box.BoxName, box.Url, box.User }.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
            ?? SecretBoxItemViewModel.InitialOf(box);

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
