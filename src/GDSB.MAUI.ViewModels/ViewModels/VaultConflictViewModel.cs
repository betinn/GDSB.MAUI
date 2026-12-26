using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Domain.Merge;
using GDSB.Domain.Trash;
using GDSB.MAUI.Interfaces;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;

namespace GDSB.MAUI.ViewModels
{
    /// <summary>Uma linha da lista do aviso: o item e o que mudou nele, nunca o valor.</summary>
    public sealed record ConflictChange(string Name, string Description);

    internal enum ConflictResolution
    {
        Merged,
        SavedElsewhere,
        Discarded,

        // O arquivo não abre com a senha que se tem: só dá para voltar à tela de senha.
        UnlockAgain,
    }

    // Atualiza a tela do cofre e guarda as notas ainda dentro do trecho protegido; devolve o que falta
    // fazer depois.
    internal delegate Func<Task> ConflictResolved(ConflictOutcome outcome);

    // KeptMine: o cofre como estava aqui, sem as alterações pendentes, foi para os backups.
    internal sealed record ConflictOutcome(
        ConflictResolution Resolution, IReadOnlyList<MergeNote> Notes, bool KeptMine = false);

    internal sealed record PendingConflict(Profile Profile, OpenVault Vault, IReadOnlyList<VaultChange> Changes)
    {
        public override string ToString() => nameof(PendingConflict);
    }

    // O aviso de que o arquivo mudou por fora, com as três saídas. Não há saída lateral: fechar o
    // aviso sem escolher descartaria o que a pessoa fez.
    public partial class VaultConflictViewModel : LocalizedObject
    {
        private const int MergeAttempts = 3;

        // Uma gravação daqui deu erro, e o arquivo não se deixa ler.
        private const string WriteUncertainKey = "Conflict_WriteUncertainMessage";

        private readonly IProfileFileService _profileFileService;
        private readonly ExternalCopyTracker _externalCopies;
        private readonly IVaultFileSystem _fileSystem;
        private readonly IFilePickerService _filePickerService;
        private readonly IAlertService _alertService;
        private readonly IIdleLockService _idleLockService;
        private readonly WriteGate _writes = new();

        private PendingConflict? _conflict;
        private ConflictResolved? _resolved;
        private TimeSpan? _age;
        private string? _errorKey;
        private bool _isLocking;

        // A última versão boa que se leu do arquivo de fora. Uma gravação interrompida daqui pode ter
        // deixado o arquivo sem ela.
        private OutsideVersion? _outside;

        // As notas do que já foi gravado no outro arquivo, quando só falta deixar o cofre em ordem.
        private IReadOnlyList<MergeNote>? _savedElsewhere;

        // Com o aviso aberto, só ele troca o conteúdo do cofre.
        private VaultEdit? _edit;

        public VaultConflictViewModel(
            VaultAccess vaultAccess,
            IVaultFileSystem fileSystem,
            IFilePickerService filePickerService,
            IAlertService alertService,
            IIdleLockService idleLockService,
            TimeProvider timeProvider,
            ILocalizationService localizationService)
            : base(localizationService)
        {
            _profileFileService = vaultAccess.ProfileFileService;
            _externalCopies = vaultAccess.ExternalCopies;
            _fileSystem = fileSystem;
            _filePickerService = filePickerService;
            _alertService = alertService;
            _idleLockService = idleLockService;
            Clock = timeProvider;
        }

        [ObservableProperty]
        private bool isOpen;

        [ObservableProperty]
        private bool isBusy;

        /// <summary>
        /// False enquanto o arquivo de fora não abre com a senha. Juntar continua à mão: ele pode só
        /// não ter terminado de sincronizar, e a tentativa seguinte o lê de novo.
        /// </summary>
        [ObservableProperty]
        private bool canMerge = true;

        internal TimeProvider Clock { get; }

        internal Task Pending => _writes.Pending;

        // Bloqueando agora, o arquivo novo não sai, e o seletor pode ter deixado um vazio.
        internal bool IsChoosingDestination { get; private set; }

        // S2325 ("make static") é falso positivo: todas leem estado por instância e precisam ser de
        // instância para o binding do XAML.
#pragma warning disable S2325
        public string Title => Localization.Get("Conflict_Title");

        public string MessageText =>
            _conflict is null
                ? string.Empty
                : $"{DescribeLastSave()} {Counted("Conflict_PendingOne", "Conflict_PendingMany")}";

        // S2365: o binding pede propriedade, e a lista só é relida quando o aviso ou o idioma muda.
#pragma warning disable S2365
        public IReadOnlyList<ConflictChange> Changes =>
            _conflict is null ? [] : _conflict.Changes.Select(Describe).ToList();
#pragma warning restore S2365

        public string MergeText => Localization.Get("Conflict_MergeButton");

        public string MergeSubtitle => Counted("Conflict_MergeSubtitleOne", "Conflict_MergeSubtitleMany");

        public string SaveElsewhereText => Localization.Get("Conflict_SaveElsewhereButton");

        public string SaveElsewhereSubtitle => Localization.Get("Conflict_SaveElsewhereSubtitle");

        public string DiscardText => Counted("Conflict_DiscardButtonOne", "Conflict_DiscardButtonMany");

        public string DiscardHint => Localization.Get("Conflict_DiscardHint");

        public string FooterText => Localization.Get("Conflict_Footer");

        public bool CanInteract => !IsBusy;

        public string MergeUnavailableText => CanMerge ? string.Empty : Localization.Get("Conflict_MergeUnavailableText");

        public bool HasMergeUnavailableText => !CanMerge;

        public string ErrorMessage
        {
            get
            {
                if (_errorKey is null)
                    return string.Empty;

                var message = Localization.Get(_errorKey);
                return _savedElsewhere is null ? message : $"{Localization.Get("Conflict_SavedElsewhereToast")} {message}";
            }
        }

        public bool HasErrorMessage => _errorKey is not null;

        internal string ThisDeviceSuffix => Localization.Get("Conflict_ThisDeviceSuffix");
#pragma warning restore S2325

        internal async Task OpenAsync(PendingConflict conflict, ConflictResolved resolved)
        {
            ForgetAttempts();
            _conflict = conflict;
            _resolved = resolved;
            _edit = conflict.Vault.BeginChange();
            _age = null;
            _errorKey = null;
            CanMerge = true;
            IsBusy = true;
            IsOpen = true;
            OnPropertyChanged(string.Empty);

            var probe = await Task.Run(() => Probe(conflict.Vault));

            // Bloqueou enquanto se olhava o arquivo.
            if (!ReferenceEquals(_conflict, conflict))
                return;

            _age = probe.Age;
            _outside = probe.Outside;
            CanMerge = probe.Opens;
            IsBusy = false;
            OnPropertyChanged(string.Empty);
        }

        // O bloqueio começou: nenhuma tentativa nova, nenhum aviso.
        internal void Lock() => _isLocking = true;

        // Fecha sem resolver: a pendência continua guardada com quem abriu o aviso.
        internal void Close()
        {
            _conflict = null;
            _resolved = null;
            ForgetAttempts();
            IsOpen = false;
            IsBusy = false;
        }

        private void ForgetAttempts()
        {
            _outside = null;
            _savedElsewhere = null;
            _edit?.Dispose();
            _edit = null;
        }

        internal async Task ShowNotesAsync(IReadOnlyList<MergeNote> notes)
        {
            if (notes.Count == 0)
                return;

            var lines = notes.Select(note => Localization.Format(NoteKey(note.Kind), note.BoxName, ThisDeviceSuffix));
            await _alertService.DisplayAlertAsync(
                Localization.Get("Conflict_NotesTitle"),
                string.Join(Environment.NewLine, lines),
                Localization.Get("Common_Ok"));
        }

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task MergeAsync()
        {
            if (Actionable() is not { } conflict)
                return;

            await ResolveAsync(() => TryMergeAsync(conflict));
        }

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task SaveElsewhereAsync()
        {
            if (Actionable() is not { } conflict)
                return;

            if (_savedElsewhere is { } notes)
            {
                await ResolveAsync(() => LeaveTheirsAsync(conflict, notes, isRetry: true));
                return;
            }

            var destination = await PickDestinationAsync(conflict);
            if (destination is null)
                return;

            await ResolveAsync(() => SaveMineAsync(conflict, destination));
        }

        [RelayCommand(CanExecute = nameof(CanInteract))]
        private async Task DiscardAsync()
        {
            if (Actionable() is not { } conflict)
                return;

            // Já está tudo no outro arquivo: não há o que perder, nem o que confirmar.
            if (_savedElsewhere is { } notes)
            {
                await ResolveAsync(() => LeaveTheirsAsync(conflict, notes, isRetry: true));
                return;
            }

            var question = CanMerge
                ? Counted("Conflict_DiscardConfirmOne", "Conflict_DiscardConfirmMany")
                : Counted("Conflict_DiscardUnopenableOne", "Conflict_DiscardUnopenableMany");
            if (await ConfirmAsync(
                conflict,
                "Conflict_DiscardConfirmTitle",
                question,
                "Conflict_DiscardConfirmAccept",
                "Conflict_DiscardConfirmStay"))
                await ResolveAsync(() => DiscardMineAsync(conflict));
        }

        // False também quando o bloqueio fechou o aviso com a pergunta na tela. Fechar a pergunta sem
        // escolher é o mesmo que o botão de ficar.
        private async Task<bool> ConfirmAsync(
            PendingConflict conflict, string titleKey, string message, string acceptKey, string stayKey)
        {
            bool confirmed;
            IsBusy = true;
            try
            {
                confirmed = await _alertService.ConfirmAsync(
                    Localization.Get(titleKey), message, Localization.Get(acceptKey), Localization.Get(stayKey));
            }
            finally
            {
                IsBusy = false;
            }

            return confirmed && ReferenceEquals(Actionable(), conflict);
        }

        private PendingConflict? Actionable() => IsBusy || _isLocking ? null : _conflict;

        // O bloqueio espera o que está dentro daqui; o que vem depois pode perguntar à pessoa.
        private async Task ResolveAsync(Func<Task<Func<Task>?>> step)
        {
            Func<Task>? followUp;
            using (_writes.Enter())
            {
                IsBusy = true;
                ShowError(null);
                try
                {
                    followUp = await step();
                }
                finally
                {
                    IsBusy = false;
                }
            }

            if (followUp is not null && !_isLocking)
                await followUp();
        }

        // A tela do cofre é atualizada com o aviso ainda aberto, que é como ela sabe de onde veio.
        private Func<Task> Finish(ConflictOutcome outcome)
        {
            var followUp = _resolved!(outcome);
            Close();
            return followUp;
        }

        // Mudou de novo no meio: junta com a versão mais nova, algumas vezes.
        private async Task<Func<Task>?> TryMergeAsync(PendingConflict conflict)
        {
            var vault = conflict.Vault;
            for (var attempt = 0; attempt < MergeAttempts; attempt++)
            {
                if (await ReadForMergeAsync(vault) is not { } read || _isLocking)
                    return null;

                var merged = VaultMerge.Apply(read.Profile.Boxes, conflict.Changes, ThisDeviceSuffix);
                var result = WithBoxes(read.Profile, merged);
                try
                {
                    var signature = await Task.Run(() => WriteMerged(vault, read.Signature, result, Applied(conflict, merged)));

                    // Antes de trocar: depois, a versão daqui já é a juntada. Sem poder trocar, o arquivo
                    // está certo do mesmo jeito, e a próxima conferência o recarrega.
                    var keptMine = vault.IsBaselineKept;
                    vault.TryAdopt(conflict.Profile, read with { Profile = result, Signature = signature }, _edit);
                    return Finish(new ConflictOutcome(ConflictResolution.Merged, merged.Notes, keptMine));
                }
                catch (VaultChangedOutsideException)
                {
                    // Próxima volta, com o que chegou agora.
                }
                catch (Exception)
                {
                    ShowError(await Task.Run(() => DescribeFailure(vault, "Vault_GenericSaveErrorMessage")));
                    return null;
                }
            }

            ShowError("Conflict_StillChangingMessage");
            return null;
        }

        private async Task<OutsideVersion?> ReadForMergeAsync(OpenVault vault)
        {
            try
            {
                _outside = await Task.Run(() =>
                    _outside is { } known && HoldsOwnLeftover(vault) ? known : vault.Reopen(_profileFileService));
                CanMerge = true;
                return _outside;
            }
            catch (Exception ex)
            {
                if (OpenVault.CannotBeOpened(ex))
                    ShowUnopenable();
                else
                    ShowError(await Task.Run(() => DescribeFailure(vault, "Conflict_ReadFailedMessage")));

                return null;
            }
        }

        // O arquivo tem uma gravação daqui que deu erro, e não o que o outro aparelho salvou. Lança se
        // alguma falhou e agora não dá para ler.
        private bool HoldsOwnLeftover(OpenVault vault) =>
            _profileFileService.InspectOwnWrite(vault.Location) != OwnWriteState.None;

        private string DescribeFailure(OpenVault vault, string otherwise)
        {
            try
            {
                return _profileFileService.InspectOwnWrite(vault.Location) == OwnWriteState.Partial
                    ? "Conflict_WriteInterruptedMessage"
                    : otherwise;
            }
            catch (Exception)
            {
                return WriteUncertainKey;
            }
        }

        // Quem não vai juntar não pode deixar no cofre o resto da tentativa de juntar. Devolve o erro a
        // mostrar quando não deu para pôr de volta a versão de fora, ou null.
        private async Task<string?> RestoreOutsideAsync(OpenVault vault)
        {
            try
            {
                await Task.Run(() => RestoreOutside(vault));
                return null;
            }
            catch (VaultChangedOutsideException)
            {
                // Outra versão acabou de chegar no lugar do resto.
                return null;
            }
            catch (Exception)
            {
                return await Task.Run(() => DescribeFailure(vault, "Vault_GenericSaveErrorMessage"));
            }
        }

        private void RestoreOutside(OpenVault vault)
        {
            if (_outside is not { } outside || !HoldsOwnLeftover(vault))
                return;

            WriteOutside(vault, outside, outside.Signature);
        }

        private void WriteOutside(OpenVault vault, OutsideVersion outside, string expectedSignature)
        {
            var signature = vault.WriteOver(
                expectedSignature,
                (secret, options) => _profileFileService.Save(vault.Location, outside.Profile, secret, options));
            _outside = outside with { Signature = signature };
        }

        private async Task<Func<Task>?> DiscardMineAsync(PendingConflict conflict)
        {
            if (await RestoreOutsideAsync(conflict.Vault) is { } failure)
            {
                ShowError(failure);
                return null;
            }

            var (opens, keptMine) = await TryReloadAsync(conflict);
            if (opens)
                return Finish(new ConflictOutcome(ConflictResolution.Discarded, [], keptMine));

            try
            {
                // O arquivo não abre: o cofre como estava só existe na memória, e ela vai embora.
                await Task.Run(() => conflict.Vault.KeepBaseline(_profileFileService));
            }
            catch (Exception)
            {
                ShowError("Vault_GenericSaveErrorMessage");
                return null;
            }

            return Finish(new ConflictOutcome(ConflictResolution.UnlockAgain, []));
        }

        private string WriteMerged(OpenVault vault, string readSignature, Profile merged, int applied)
        {
            var signature = vault.WriteOver(
                readSignature,
                (secret, options) => _profileFileService.Save(vault.Location, merged, secret, options));

            if (applied > 0)
                _externalCopies.RecordChange(vault.Location, applied);

            return signature;
        }

        private async Task<string?> PickDestinationAsync(PendingConflict conflict)
        {
            string? destination;
            IsBusy = true;
            IsChoosingDestination = true;
            try
            {
                // Escolher a pasta pode demorar, e os toques no seletor não chegam ao app.
                using (_idleLockService.PauseIdleCount())
                    destination = await _filePickerService.PickSaveLocationAsync(VaultFileNaming.For(conflict.Profile.Nome));
            }
            catch (Exception)
            {
                ShowError("Vault_ChoosePathErrorMessage");
                return null;
            }
            finally
            {
                IsChoosingDestination = false;
                IsBusy = false;
            }

            if (string.IsNullOrEmpty(destination) || !ReferenceEquals(Actionable(), conflict))
                return null;

            return destination;
        }

        // O arquivo novo vem primeiro: ele não depende de o cofre se deixar ler ou gravar.
        private async Task<Func<Task>?> SaveMineAsync(PendingConflict conflict, string destination)
        {
            var merged = VaultMerge.Apply(conflict.Profile.Boxes, conflict.Changes, ThisDeviceSuffix);
            var mine = WithBoxes(conflict.Profile, merged);
            try
            {
                // Gravar "o meu" no próprio cofre seria passar por cima do que o outro aparelho salvou.
                if (!await Task.Run(() => TryWriteElsewhere(conflict.Vault, mine, destination)))
                {
                    ShowError("Conflict_SameFileMessage");
                    return null;
                }
            }
            catch (Exception)
            {
                ShowError("Vault_SaveToLocationErrorMessage");
                return null;
            }

            _savedElsewhere = merged.Notes;
            return await LeaveTheirsAsync(conflict, merged.Notes, isRetry: false);
        }

        // False se o destino é o próprio cofre.
        private bool TryWriteElsewhere(OpenVault vault, Profile mine, string destination)
        {
            if (vault.IsStoredAt(destination, _profileFileService))
                return false;

            var signature = string.Empty;
            vault.Use(secret => signature = _profileFileService.Save(destination, mine, secret, SaveOptions.NewFile));

            // Uma gravação daqui pode ter deixado o cofre vazio, e aí não dava para reconhecê-lo sob
            // outro endereço: a versão de fora volta para o lugar dela.
            if (_outside is { } outside && IsNowInTheVault(vault, signature))
            {
                WriteOutside(vault, outside, signature);
                return false;
            }

            _externalCopies.Forget(destination);
            return true;
        }

        private bool IsNowInTheVault(OpenVault vault, string signature)
        {
            try
            {
                return _profileFileService.ReadSignature(vault.Location) == signature;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // O outro arquivo já tem tudo daqui: falta o cofre ficar com a versão de fora. Não dando agora,
        // o aviso continua aberto só para isso.
        private async Task<Func<Task>?> LeaveTheirsAsync(
            PendingConflict conflict, IReadOnlyList<MergeNote> notes, bool isRetry)
        {
            if (await RestoreOutsideAsync(conflict.Vault) is { } failure)
            {
                var isUncertain = isRetry && failure == WriteUncertainKey;

                // O aviso não pode prender a pessoa. A versão de fora foi para os backups antes da gravação
                // que falhou.
                if (isUncertain && await Task.Run(() => IsGone(conflict.Vault.Location)))
                    return LeaveIncomplete(notes);

                // A pergunta vem depois do trecho que o bloqueio espera, com o erro ainda à vista.
                ShowError(failure);
                return isUncertain ? () => AskToLeaveIncompleteAsync(conflict, notes) : null;
            }

            var (opens, _) = await TryReloadAsync(conflict);
            return Finish(new ConflictOutcome(
                opens ? ConflictResolution.SavedElsewhere : ConflictResolution.UnlockAgain, notes));
        }

        private Func<Task> LeaveIncomplete(IReadOnlyList<MergeNote> notes) =>
            Finish(new ConflictOutcome(ConflictResolution.UnlockAgain, notes));

        private async Task AskToLeaveIncompleteAsync(PendingConflict conflict, IReadOnlyList<MergeNote> notes)
        {
            if (await ConfirmAsync(
                conflict,
                "Conflict_LeaveIncompleteTitle",
                Localization.Get("Conflict_LeaveIncompleteMessage"),
                "Conflict_LeaveIncompleteAccept",
                "Conflict_LeaveIncompleteStay"))
                await ResolveAsync(() => Task.FromResult<Func<Task>?>(LeaveIncomplete(notes)));
        }

        // Num pendrive retirado ou numa unidade de rede desligada, Exists também responde false: só a
        // pasta ainda à vista prova que foi o arquivo que sumiu. Num content:// do Android, Exists lança.
        private bool IsGone(string location)
        {
            try
            {
                return !_fileSystem.Exists(location)
                    && Path.GetDirectoryName(location) is { Length: > 0 } folder
                    && _fileSystem.Exists(folder);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Opens é false quando o arquivo não abre. Uma falha passageira de leitura deixa a tela com o que
        // já tinha: a assinatura continua a antiga, e a próxima gravação confere de novo.
        private async Task<(bool Opens, bool KeptMine)> TryReloadAsync(PendingConflict conflict)
        {
            var vault = conflict.Vault;
            try
            {
                var read = await vault.ReloadAsync(conflict.Profile, _profileFileService, _edit);
                return (true, read?.KeptMine ?? vault.IsBaselineKept);
            }
            catch (Exception ex)
            {
                return (!OpenVault.CannotBeOpened(ex), vault.IsBaselineKept);
            }
        }

        private (TimeSpan? Age, bool Opens, OutsideVersion? Outside) Probe(OpenVault vault)
        {
            var age = AgeOfLastSave(vault);
            try
            {
                return (age, true, vault.Reopen(_profileFileService));
            }
            catch (Exception ex)
            {
                // Não dar para ler agora não diz nada sobre a senha.
                return (age, !OpenVault.CannotBeOpened(ex), null);
            }
        }

        // Data desconhecida, futura ou anterior ao que se leu não vira tempo nenhum.
        private TimeSpan? AgeOfLastSave(OpenVault vault)
        {
            if (_fileSystem.GetLastModifiedUtc(vault.Location) is not { } modified)
                return null;

            var savedAt = new DateTimeOffset(DateTime.SpecifyKind(modified, DateTimeKind.Utc));
            var now = Clock.GetUtcNow();
            return savedAt > now || savedAt < vault.SyncedAtUtc ? null : now - savedAt;
        }

        private string DescribeLastSave()
        {
            if (_age is not { } age)
                return Localization.Get("Conflict_SavedUnknownTime");

            if (age < TimeSpan.FromMinutes(1))
                return Localization.Get("Conflict_SavedJustNow");

            if (age < TimeSpan.FromHours(1))
                return SavedAgo((int)age.TotalMinutes, "Conflict_SavedMinuteAgo", "Conflict_SavedMinutesAgo");

            if (age < TimeSpan.FromDays(1))
                return SavedAgo((int)age.TotalHours, "Conflict_SavedHourAgo", "Conflict_SavedHoursAgo");

            return SavedAgo((int)age.TotalDays, "Conflict_SavedDayAgo", "Conflict_SavedDaysAgo");
        }

        private string SavedAgo(int amount, string one, string many) =>
            amount == 1 ? Localization.Get(one) : Localization.Format(many, amount);

        private string Counted(string one, string many)
        {
            var count = _conflict?.Changes.Count ?? 0;
            return count == 1 ? Localization.Get(one) : Localization.Format(many, count);
        }

        private ConflictChange Describe(VaultChange change)
        {
            var name = (change.Before ?? change.After!).BoxName;
            return new ConflictChange(
                string.IsNullOrWhiteSpace(name) ? Localization.Get("Conflict_UnnamedItem") : name,
                DescribeWhat(change));
        }

        private string DescribeWhat(VaultChange change)
        {
            if (change.Before is not { } before)
                return Localization.Get("Conflict_ChangeNewItem");

            if (change.After is not { } after)
                return Localization.Get("Trash_ChangeDeletedForever");

            var isInTrash = VaultTrash.IsInTrash(after);
            var fields = new (bool Changed, string Key)[]
            {
                (isInTrash != VaultTrash.IsInTrash(before), isInTrash ? "Trash_ChangeMoved" : "Trash_ChangeRestored"),
                (Differs(before.Pass, after.Pass), "Conflict_ChangePassword"),
                (Differs(before.User, after.User), "Conflict_ChangeUser"),
                (Differs(before.BoxName, after.BoxName), "Conflict_ChangeName"),
                (Differs(before.Url, after.Url), "Conflict_ChangeUrl"),
                (Differs(before.Obs, after.Obs), "Conflict_ChangeNotes"),
                (before.Favorito != after.Favorito, "Conflict_ChangeFavorite"),
            };

            return string.Join(", ", fields.Where(f => f.Changed).Select(f => Localization.Get(f.Key)));
        }

        private static bool Differs(string? first, string? second) => (first ?? string.Empty) != (second ?? string.Empty);

        private static string NoteKey(MergeNoteKind kind) => kind switch
        {
            MergeNoteKind.EditedOnBothSides => "Conflict_NoteEditedOnBothSides",
            MergeNoteKind.EditedItemNotFound => "Conflict_NoteEditedItemNotFound",
            MergeNoteKind.EditedUnsureWhich => "Conflict_NoteEditedUnsure",
            MergeNoteKind.EditedButTrashed => "Conflict_NoteEditedButTrashed",
            MergeNoteKind.RemovalSkippedChangedOutside => "Conflict_NoteRemovalChangedOutside",
            MergeNoteKind.RemovalSkippedNotFound => "Conflict_NoteRemovalNotFound",
            MergeNoteKind.RemovalUnsureWhich => "Conflict_NoteRemovalUnsure",
            _ => "Conflict_NoteFavoriteNotApplied",
        };

        // O que ficou de fora da mescla não foi gravado e não conta.
        private static int Applied(PendingConflict conflict, MergeResult merged) =>
            conflict.Changes.Count - merged.Notes.Count(n => n.Kind
                is MergeNoteKind.RemovalSkippedChangedOutside
                or MergeNoteKind.RemovalSkippedNotFound
                or MergeNoteKind.RemovalUnsureWhich
                or MergeNoteKind.FavoriteNotApplied);

        private static Profile WithBoxes(Profile source, MergeResult merged) => new()
        {
            Nome = source.Nome,
            Boxes = merged.Boxes.ToList(),
            Settings = source.Settings,
        };

        private void ShowUnopenable()
        {
            CanMerge = false;
            OnPropertyChanged(string.Empty);
        }

        private void ShowError(string? key)
        {
            _errorKey = key;
            OnPropertyChanged(nameof(ErrorMessage));
            OnPropertyChanged(nameof(HasErrorMessage));
        }

        partial void OnIsBusyChanged(bool value) => NotifyCommands();

        partial void OnCanMergeChanged(bool value)
        {
            OnPropertyChanged(nameof(MergeUnavailableText));
            OnPropertyChanged(nameof(HasMergeUnavailableText));
        }

        private void NotifyCommands()
        {
            MergeCommand.NotifyCanExecuteChanged();
            SaveElsewhereCommand.NotifyCanExecuteChanged();
            DiscardCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanInteract));
        }
    }
}
