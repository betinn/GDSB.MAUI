using GDSB.Domain.Entities;
using GDSB.Domain.Merge;
using GDSB.Domain.Trash;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Services;
using System.Text.Json;

namespace GDSB.MAUI.ViewModels
{
    // O arquivo pode mudar por fora (outro aparelho, pela sincronização): recarregar sem perder o
    // que está na tela, e resolver o que não pôde ser gravado.
    public partial class VaultViewModel
    {
        private Task _outsideCheck = Task.CompletedTask;

        // O que está no editor é a própria alteração pendente do aviso de conflito.
        private bool _conflictOwnsEditor;

        // "Salvar e copiar senha" e "Salvar e sair" só acontecem depois de juntar.
        private Func<Task>? _afterMerge;

        // Diz que a versão daqui foi para os backups, enquanto o aviso de cópia ainda pode tomar o lugar
        // desse: aí os dois saem juntos.
        private string? _keptNotice;

        // O item em edição como estava, quando ele já não existe assim no cofre.
        private SecretBox? _orphanOriginal;

        /// <summary>O aviso de que o arquivo mudou por fora.</summary>
        public VaultConflictViewModel Conflict { get; }

        /// <summary>O aviso reapresentado ao reabrir um cofre com alteração pendente.</summary>
        public Task ConflictRestore { get; private set; } = Task.CompletedTask;

        /// <summary>As notas de uma mescla que o bloqueio não deixou mostrar.</summary>
        public Task NotesRestore { get; private set; } = Task.CompletedTask;

        /// <summary>
        /// A View chama ao voltar o foco e quando a página reaparece. Sem alteração pendente, um
        /// arquivo mudado é só recarregado; qualquer falha é silenciosa, porque pode ser uma
        /// sincronização pela metade e a próxima gravação confere de novo.
        /// </summary>
        public Task CheckOutsideChangeAsync()
        {
            // O dia pode ter virado com o app aberto.
            RefreshTrashText();

            // Quem chega no meio espera a que já começou, e o aviso aparece uma vez.
            if (_outsideCheck.IsCompleted)
                _outsideCheck = CheckOutsideNowAsync();

            return _outsideCheck;
        }

        private async Task CheckOutsideNowAsync()
        {
            if (_profile is not { } profile || _vault is not { } vault)
                return;

            try
            {
                if (await vault.CheckAsync(profile, _profileFileService) is { } read)
                    ToastRequested?.Invoke(this, Localization.Get(read.ReloadedToastKey));
            }
            catch (Exception)
            {
                // Intencional, ver CheckOutsideChangeAsync.
            }
        }

        // Chamado logo depois de _vaultEvents.Follow, que solta em OnVaultLeft a assinatura anterior.
        private void StartKeepingCurrent(OpenVault vault)
        {
            _idleLockService.ActivityNoticed += OnActivityNoticed;
            vault.KeepCurrentWhileInUse(_profileFileService);
        }

        private void OnActivityNoticed(object? sender, EventArgs e) =>
            _vault?.KeepCurrentWhileInUse(_profileFileService);

        // A sessão acabou, por qualquer caminho, ou a tela vai acompanhar o cofre de novo.
        private void OnVaultLeft()
        {
            _idleLockService.ActivityNoticed -= OnActivityNoticed;
            _vault?.StopKeepingCurrent();
            TrashNotice.Hide();
        }

        // Um bloqueio vem logo atrás e leva a memória embora, e o que o outro aparelho gravou pode não
        // ter a última versão daqui. Não dando para guardar, o bloqueio segue.
        private async Task KeepBaselineAsync(OpenVault vault)
        {
            try
            {
                await Task.Run(() => vault.KeepBaseline(_profileFileService));
            }
            catch (Exception)
            {
                // Intencional: ver acima.
            }
        }

        private void OnVaultReloaded(object? sender, VaultReloadedEventArgs e)
        {
            if (_profile is null)
                return;

            VaultName = _profile.Nome;
            ApplySessionSettings(_profile.Settings);
            RefreshItems(Rebase());
            OnPropertyChanged(nameof(EditorHeaderTitle));
            OnPropertyChanged(nameof(EditorHeaderInitial));
            OnPropertyChanged(nameof(ShowItemActions));
        }

        // Só quando mudaram: iniciar a sessão de novo recomeça a contagem de inatividade.
        private void ApplySessionSettings(VaultSettings settings)
        {
            if (_vaultSessionService.IsOpen
                && JsonSerializer.Serialize(_vaultSessionService.Settings) != JsonSerializer.Serialize(settings))
                _vaultSessionService.Start(settings, _vaultSessionService.File);
        }

        // Depois de o conteúdo trocar por baixo, reencontra o que estava na tela. Devolve o item que
        // deve continuar selecionado; os objetos antigos seguem com o conteúdo de antes.
        private SecretBox? Rebase()
        {
            if (Conflict.IsOpen && _conflictOwnsEditor)
            {
                CloseEditor();
                return null;
            }

            if (!IsEditingItem)
                return SelectedItem is { } item ? Match(item.Box) : null;

            if ((_editingBox is null ? _orphanOriginal : Editor.Original()) is not { } original)
                return null;

            _editingBox = Match(original);
            _orphanOriginal = _editingBox is null ? original : null;
            if (_editingBox is null && !Editor.IsDirty)
                CloseEditor();

            return _editingBox;
        }

        // Na Lixeira não se lê nem se edita: o item que foi para lá conta como não achado.
        private SecretBox? Match(SecretBox wanted) =>
            VaultTrash.Live(_profile?.Boxes ?? []).FirstOrDefault(b => SameContent(b, wanted));

        private void CloseEditor()
        {
            EndEdit();
            ClosePanel();
        }

        // A gravação foi recusada: guarda o que não entrou. Sem nada a guardar, não há pendência.
        private void KeepRefused(IReadOnlyList<VaultChange> changes, AppliedChange change)
        {
            if (changes.Count == 0)
                return;

            _drafts.KeepPending(_vault!.Location, changes);
            _conflictOwnsEditor = change.OwnsEditor;
            _afterMerge = change.AfterMerge;
        }

        // Devolve true só se acabou gravado (o favorito, reaplicado sem perguntar).
        private async Task<bool> ResolveRefusedAsync(IReadOnlyList<VaultChange> changes, AppliedChange change)
        {
            // Nada a guardar (salvar sem mudar nada): basta recarregar.
            if (changes.Count == 0)
            {
                await ReloadRefusedAsync();
                return false;
            }

            if (change.FavoriteOnly)
                return await ReapplyFavoriteAsync(changes, change);

            await ShowConflictAsync(changes);
            return false;
        }

        // A pessoa mandou salvar: aqui a falha não pode ser silenciosa.
        private async Task ReloadRefusedAsync()
        {
            string toastKey;
            try
            {
                toastKey = (await _vault!.ReloadAsync(_profile!, _profileFileService))?.ReloadedToastKey
                    ?? "Conflict_SettingsUnreadableMessage";
            }
            catch (Exception ex)
            {
                toastKey = OpenVault.CannotBeOpened(ex)
                    ? "Conflict_SettingsUnopenableMessage"
                    : "Conflict_SettingsUnreadableMessage";
            }

            if (IsEditingItem && !Editor.IsDirty)
                CloseEditor();

            if (!_isLocking)
                ToastRequested?.Invoke(this, Localization.Get(toastKey));
        }

        // Só o favorito: sem aviso. Recarrega, reaplica e grava uma vez.
        private async Task<bool> ReapplyFavoriteAsync(IReadOnlyList<VaultChange> changes, AppliedChange change)
        {
            var vault = _vault!;
            OutsideVersion? read = null;
            var applied = false;

            using (_writes.Enter())
            using (var edit = vault.BeginChange())
            {
                IsBusy = true;
                try
                {
                    read = await vault.ReloadAsync(_profile!, _profileFileService, edit);
                    if (_isLocking)
                        _drafts.KeepPending(vault.Location, changes);
                    else if (read is not null)
                        applied = await TryApplyStarAsync(vault, _profile!, changes, change);
                }
                catch (Exception)
                {
                    // Não deu para reler: o favorito fica sem gravar, e o aviso abaixo diz.
                }
                finally
                {
                    IsBusy = false;
                }
            }

            if (!_isLocking)
                ToastRequested?.Invoke(this, Localization.Get(StarToastKey(read, applied)));

            return applied;
        }

        // Sem "read" o cofre continua na tela como estava.
        private static string StarToastKey(OutsideVersion? read, bool applied) => read switch
        {
            not null when applied => read.ReloadedToastKey,
            { KeptMine: true } => "Conflict_FavoriteNotSavedKeptToast",
            _ => "Conflict_FavoriteNotSavedToast",
        };

        private async Task<bool> TryApplyStarAsync(
            OpenVault vault, Profile profile, IReadOnlyList<VaultChange> changes, AppliedChange change)
        {
            var merged = VaultMerge.Apply(profile.Boxes, changes, Conflict.ThisDeviceSuffix);
            var applied = merged.Notes.Count == 0 && await TryWriteStarAsync(vault, profile, merged.Boxes, change);
            if (applied)
                change.OnSaved();

            RefreshItems();
            return applied;
        }

        // Os objetos continuam os mesmos, para a seleção e o editor seguirem apontando para eles.
        private async Task<bool> TryWriteStarAsync(
            OpenVault vault, Profile profile, IReadOnlyList<SecretBox> merged, AppliedChange change)
        {
            var boxes = profile.Boxes;
            var previous = boxes.Select(Copy).ToList();
            var editedStar = _editingBox?.Favorito;

            for (var i = 0; i < previous.Count; i++)
                CopyFields(merged[i], boxes[i]);

            boxes.AddRange(merged.Skip(previous.Count));

            try
            {
                await Task.Run(() => WriteToVault(vault, profile, change));
            }
            catch (Exception)
            {
                boxes.RemoveRange(previous.Count, boxes.Count - previous.Count);
                for (var i = 0; i < previous.Count; i++)
                    CopyFields(previous[i], boxes[i]);

                return false;
            }

            if (_editingBox is { } edited && edited.Favorito != editedStar)
                Editor.SyncFavorite(edited.Favorito);

            return true;
        }

        private Task ShowConflictAsync(IReadOnlyList<VaultChange> changes)
        {
            HideSecrets();
            return Conflict.OpenAsync(new PendingConflict(_profile!, _vault!, changes), OnConflictResolved);
        }

        // Guardadas até aqui, e não passadas adiante: o bloqueio pode chegar antes de elas aparecerem.
        private Task ShowKeptNotesAsync() =>
            _isLocking ? Task.CompletedTask : Conflict.ShowNotesAsync(_drafts.TakeNotes(_vault!.Location));

        private Func<Task> OnConflictResolved(ConflictOutcome outcome)
        {
            var ownedEditor = _conflictOwnsEditor;
            var afterMerge = _afterMerge;
            _conflictOwnsEditor = false;
            _afterMerge = null;
            _drafts.ForgetPending(_vault!.Location);
            _drafts.KeepNotes(_vault.Location, outcome.Notes);

            if (ownedEditor)
                CloseEditor();

            // O que se digitava e não fazia parte da alteração volta depois da senha.
            if (outcome.Resolution == ConflictResolution.UnlockAgain)
                CaptureDraft();

            RefreshItems();

            var next = AfterConflict(outcome, afterMerge);
            return async () =>
            {
                await ShowKeptNotesAsync();
                if (!_isLocking)
                    await next();
            };
        }

        private Func<Task> AfterConflict(ConflictOutcome outcome, Func<Task>? afterMerge) =>
            outcome.Resolution switch
            {
                ConflictResolution.Merged => () => FinishMergeAsync(outcome.KeptMine, afterMerge),
                ConflictResolution.SavedElsewhere => () =>
                {
                    ToastRequested?.Invoke(this, Localization.Get("Conflict_SavedElsewhereToast"));
                    return Task.CompletedTask;
                },
                ConflictResolution.Discarded when outcome.KeptMine => () =>
                {
                    ToastRequested?.Invoke(this, Localization.Get("Conflict_DiscardedKeptToast"));
                    return Task.CompletedTask;
                },
                ConflictResolution.UnlockAgain => ReturnToUnlockAsync,
                _ => () => Task.CompletedTask,
            };

        private async Task FinishMergeAsync(bool keptMine, Func<Task>? afterMerge)
        {
            var notice = Localization.Get(keptMine ? "Conflict_MergedKeptToast" : "Conflict_MergedToast");
            ToastRequested?.Invoke(this, notice);
            if (afterMerge is null)
                return;

            _keptNotice = keptMine ? notice : null;
            try
            {
                await afterMerge();
            }
            finally
            {
                _keptNotice = null;
            }
        }

        private string AfterKeptNotice(string message) =>
            _keptNotice is null ? message : $"{_keptNotice}\n{message}";

        // A tela de senha recebe o arquivo como um que chegou de fora, para pedir a senha dele mesmo
        // que a biometria o abra: a senha selada já não serve.
        private Task ReturnToUnlockAsync()
        {
            var file = _vaultSessionService.File ?? new PickedFile(_vault!.Location, VaultName);
            _incomingFiles.Publish(file with { RequiresPassword = true });
            return GoHomeAsync();
        }
    }
}
