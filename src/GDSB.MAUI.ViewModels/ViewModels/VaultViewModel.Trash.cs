using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Trash;
using GDSB.MAUI.Services;
using System.Collections.ObjectModel;

namespace GDSB.MAUI.ViewModels
{
    // Excluir manda para a Lixeira, com volta. Nada é apagado de vez sem a pessoa pedir ou sem o prazo
    // vencer; do backup antes disso cuida o OpenVault.
    public partial class VaultViewModel
    {
        /// <summary>O aviso "movido para a Lixeira", com o "Desfazer".</summary>
        public UndoNoticeViewModel TrashNotice { get; }

        /// <summary>Só os excluídos, do mais recente ao mais antigo. A busca não os alcança.</summary>
        public ObservableCollection<TrashItemViewModel> TrashItems { get; } = new();

        /// <summary>O filtro "Lixeira" está escolhido. Volta sozinho para "Todos" ao esvaziar.</summary>
        [ObservableProperty]
        private bool isTrashSelected;

        // Mesma justificativa de S2325 das demais propriedades calculadas desta tela.
#pragma warning disable S2325
        /// <summary>Busca, "Novo item" e a lista normal: tudo o que some na Lixeira.</summary>
        public bool IsVaultListVisible => !IsTrashSelected;
#pragma warning restore S2325

        public int TrashCount => TrashItems.Count;

        /// <summary>O chip só existe quando há o que mostrar nele.</summary>
        public bool HasTrash => TrashCount > 0;

        public string TrashChipText => Localization.Format("Trash_ChipFormat", TrashCount);

        // O item existente que o painel mostra, em leitura ou em edição.
        private SecretBox? PanelBox => IsEditingItem ? _editingBox : SelectedItem?.Box;

        private DateTime UtcNow => Conflict.Clock.GetUtcNow().UtcDateTime;

        // Vencido só sai quando a pessoa salva um item: até lá, "hoje" seria uma promessa falsa.
        internal string DescribeDaysLeft(SecretBox box) => VaultTrash.DaysLeft(box, UtcNow) switch
        {
            <= 0 => Localization.Get("Trash_DueOnNextSave"),
            1 => Localization.Get("Trash_DaysLeftOne"),
            var days => Localization.Format("Trash_DaysLeftMany", days),
        };

        partial void OnIsTrashSelectedChanged(bool value)
        {
            if (value && !IsEditingItem)
                ClosePanel();

            OnPropertyChanged(nameof(IsVaultListVisible));
            OnPropertyChanged(nameof(IsAllFilterSelected));
            OnPropertyChanged(nameof(HasSearchResultCount));
            OnPropertyChanged(nameof(SearchResultCountText));
            NotifyEmptyList();
        }

        [RelayCommand]
        private void SetFilterTrash()
        {
            if (!HasTrash)
                return;

            FilterFavoritesOnly = false;
            IsTrashSelected = true;
            RefreshTrashText();
        }

        /// <summary>Sem parâmetro, é o item que está no painel, em leitura ou em edição.</summary>
        [RelayCommand]
        private async Task DeleteItemAsync(SecretBoxItemViewModel? item)
        {
            if (IsBusy || Conflict.IsOpen || _isLocking)
                return;

            var box = item?.Box ?? PanelBox;
            if (box is null || !IsLive(box))
                return;

            // Vai o item como está gravado; o que se digitava nele só volta com o "Desfazer".
            var draft = IsEditingItem && box == _editingBox && Editor.IsDirty
                ? Editor.Capture(isNewItem: false)
                : null;

            HideSecrets();
            var deletedAt = UtcNow;
            var trashed = new TrashedItem(Copy(box), draft);
            trashed.Box.ExcluidoEm = deletedAt;

            // Falhou: o item segue na lista e o painel continua aberto nele, com o que se digitava.
            var saved = await PersistAsync(() =>
            {
                box.ExcluidoEm = deletedAt;
                return new AppliedChange(() => box.ExcluidoEm = null, () => AfterTrashing(box))
                {
                    AfterMerge = () => AnnounceMergedTrashAsync(trashed),
                };
            });

            if (saved && !_isLocking)
                TrashNotice.Show(trashed);
        }

        private void AfterTrashing(SecretBox box)
        {
            if (box == _editingBox)
                EndEdit();

            if (!IsEditingItem)
            {
                IsEditorOpen = false;
                if (SelectedItem?.Box == box)
                    SelectedItem = null;
            }

            RefreshItems();
        }

        // A mescla pode ter mantido o item, por ele ter mudado no outro aparelho: aí não há o que avisar,
        // e o que se digitava continua no editor.
        private Task AnnounceMergedTrashAsync(TrashedItem trashed)
        {
            if (_isLocking || FindTrashed(trashed.Box) is null)
                return Task.CompletedTask;

            if (IsEditingItem && _orphanOriginal is { } original && SameContent(original, trashed.Box))
                CloseEditor();

            TrashNotice.Show(trashed);
            return Task.CompletedTask;
        }

        [RelayCommand]
        private Task RestoreItemAsync(TrashItemViewModel item)
        {
            CloseTrashMenu();

            // Restaurar pela lista o que o aviso ainda oferece desfazer devolve também o rascunho.
            var trashed = TrashNotice.Target is { } last && FindTrashed(last.Box) == item.Box
                ? last
                : new TrashedItem(Copy(item.Box), null);
            return UndoTrashAsync(trashed);
        }

        private Task UndoTrashAsync(TrashedItem trashed)
        {
            if (IsBusy || Conflict.IsOpen || _isLocking)
                return Task.CompletedTask;

            // Reabrir o rascunho tomaria o lugar de outra edição: ela passa pela pergunta de sempre.
            return trashed.Draft is null
                ? RestoreAsync(trashed)
                : LeaveEditorAsync(() => RestoreAsync(trashed));
        }

        private async Task RestoreAsync(TrashedItem trashed)
        {
            // A ação pode ter esperado a pergunta do editor.
            if (IsBusy || Conflict.IsOpen || _isLocking || FindTrashed(trashed.Box) is not { } box)
                return;

            var draft = trashed.Draft;
            var keepsOffer = draft is not null || ReferenceEquals(TrashNotice.Target, trashed);

            var saved = await PersistAsync(() =>
            {
                var mark = box.ExcluidoEm;
                box.ExcluidoEm = null;
                return new AppliedChange(
                    () => box.ExcluidoEm = mark,
                    () =>
                    {
                        RefreshItems();
                        if (draft is not null)
                            Recover(draft);
                    })
                {
                    // O editor reabre como o de um item que já não existe; juntando, ele reencontra o dele.
                    KeepTyped = draft is null ? null : () => Recover(draft),
                };
            });

            if (saved || _isLocking)
                return;

            if (Conflict.IsOpen)
                TrashNotice.Hide();
            else if (keepsOffer)
                TrashNotice.Show(trashed);
        }

        [RelayCommand]
        private void ToggleTrashMenu(TrashItemViewModel item)
        {
            var open = !item.IsMenuOpen;
            CloseTrashMenu();
            item.IsMenuOpen = open;
        }

        /// <summary>A View chama no toque fora do menu. Devolve false quando não havia menu aberto.</summary>
        public bool CloseTrashMenu()
        {
            var open = TrashItems.FirstOrDefault(i => i.IsMenuOpen);
            if (open is null)
                return false;

            open.IsMenuOpen = false;
            return true;
        }

        [RelayCommand]
        private Task DeleteForeverAsync(TrashItemViewModel item) => AskAndRemoveAsync(
            [item.Box],
            Localization.Get("Trash_DeleteForeverTitle"),
            Localization.Format("Trash_DeleteForeverMessage", item.Name),
            Localization.Get("Trash_DeleteForeverButton"));

        [RelayCommand]
        private Task EmptyTrashAsync() => AskAndRemoveAsync(
            TrashItems.Select(i => i.Box).ToList(),
            Localization.Get("Trash_EmptyTitle"),
            TrashCount == 1
                ? Localization.Get("Trash_EmptyMessageOne")
                : Localization.Format("Trash_EmptyMessageMany", TrashCount),
            Localization.Get("Trash_EmptyButton"));

        private async Task AskAndRemoveAsync(
            IReadOnlyList<SecretBox> asked, string title, string message, string accept)
        {
            if (IsBusy || Conflict.IsOpen || _isLocking || asked.Count == 0)
                return;

            CloseTrashMenu();
            if (!await _alertService.ConfirmAsync(title, message, accept, Localization.Get("Common_Cancel")))
                return;

            // Com a pergunta aberta o cofre pode ter bloqueado, ou o arquivo ter sido recarregado: só sai
            // o que foi perguntado e continua na Lixeira.
            if (IsBusy || Conflict.IsOpen || _isLocking || _profile is not { } profile)
                return;

            var gone = asked.Select(FindTrashed).OfType<SecretBox>().ToHashSet();
            if (gone.Count == 0)
                return;

            var saved = await PersistAsync(() =>
                new AppliedChange(TakeOut(profile, gone), RefreshItems) { Changes = gone.Count });

            // O selo fala de um item só.
            if (saved && !_isLocking && asked.Count == 1)
                SecretDeleted?.Invoke(this, EventArgs.Empty);
        }

        // Os vencidos só saem quando a pessoa salva um item no editor, como o card diz. Quem restaura ou
        // apaga um deles pode ainda querer os outros.
        private Action TakeOutExpired(Profile profile, AppliedChange change) => change.RemovesExpired
            ? TakeOut(profile, VaultTrash.Expired(profile.Boxes, UtcNow).ToHashSet())
            : () => { };

        // Devolve como desfazer. Os objetos e a ordem são os mesmos de antes.
        private static Action TakeOut(Profile profile, IReadOnlySet<SecretBox> gone)
        {
            var boxes = profile.Boxes;
            var before = boxes.ToList();
            boxes.RemoveAll(gone.Contains);
            return () =>
            {
                boxes.Clear();
                boxes.AddRange(before);
            };
        }

        private bool IsLive(SecretBox box) =>
            _profile?.Boxes.Contains(box) == true && !VaultTrash.IsInTrash(box);

        // Uma recarga troca os objetos: sem o mesmo, vale o de mesmo conteúdo, de preferência com a mesma
        // data de exclusão.
        private SecretBox? FindTrashed(SecretBox wanted)
        {
            var trashed = VaultTrash.Trashed(_profile?.Boxes ?? []);
            return trashed.FirstOrDefault(b => b == wanted)
                ?? trashed.Where(b => SameContent(b, wanted))
                    .OrderByDescending(b => b.ExcluidoEm == wanted.ExcluidoEm)
                    .FirstOrDefault();
        }

        private void RefreshTrash()
        {
            TrashItems.Clear();
            foreach (var box in VaultTrash.Trashed(_profile?.Boxes ?? [])
                .OrderByDescending(b => b.ExcluidoEm)
                .ThenBy(b => b.BoxName))
                TrashItems.Add(new TrashItemViewModel(box, this));

            if (!HasTrash)
                IsTrashSelected = false;

            // O item do aviso foi restaurado ou apagado de vez por outro caminho.
            if (!IsBusy && TrashNotice.Target is { } target && FindTrashed(target.Box) is null)
                TrashNotice.Hide();

            OnPropertyChanged(nameof(TrashCount));
            OnPropertyChanged(nameof(HasTrash));
            OnPropertyChanged(nameof(TrashChipText));
        }

        private void RefreshTrashText()
        {
            foreach (var item in TrashItems)
                item.RefreshText();
        }
    }
}
