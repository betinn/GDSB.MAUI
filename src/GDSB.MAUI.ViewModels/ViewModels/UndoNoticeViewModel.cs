using CommunityToolkit.Mvvm.Input;
using GDSB.Domain.Entities;
using GDSB.MAUI.Localization;
using GDSB.MAUI.Services;

namespace GDSB.MAUI.ViewModels
{
    // O item como foi para a Lixeira (cópia, com a data) e o que se digitava nele sem salvar.
    internal sealed record TrashedItem(SecretBox Box, EditorDraft? Draft)
    {
        public override string ToString() => nameof(TrashedItem);
    }

    // O aviso "movido para a Lixeira" com o "Desfazer". Um por vez: vale o último item excluído.
    public partial class UndoNoticeViewModel : LocalizedObject
    {
        internal static readonly TimeSpan Duration = TimeSpan.FromSeconds(8);

        private readonly TimeProvider _clock;
        private readonly Func<TrashedItem, Task> _undo;
        private readonly ITimer _timer;

        private DateTimeOffset _shownAt;
        private bool _isHeld;

        internal UndoNoticeViewModel(
            TimeProvider clock,
            IUiDispatcher uiDispatcher,
            ILocalizationService localizationService,
            Func<TrashedItem, Task> undo)
            : base(localizationService)
        {
            _clock = clock;
            _undo = undo;
            _timer = clock.CreateTimer(
                _ => uiDispatcher.Post(HideIfDueAsync), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        /// <summary>
        /// Um aviso novo entrou, mesmo que outro já estivesse à vista (IsVisible não muda nesse caso).
        /// </summary>
        public event EventHandler? Shown;

        public bool IsVisible => Target is not null;

        public string Text => Target is { } target
            ? Localization.Format("Trash_MovedNotice", VaultViewModel.NameForMessage(target.Box))
            : string.Empty;

        internal TrashedItem? Target { get; private set; }

        /// <summary>A View chama quando o foco ou o leitor de tela entra no aviso: ele não some.</summary>
        public void Hold() => _isHeld = true;

        /// <summary>O foco saiu: o tempo de leitura recomeça.</summary>
        public void Release()
        {
            _isHeld = false;
            if (Target is not null)
                RestartCount();
        }

        internal void Show(TrashedItem target)
        {
            Target = target;
            RestartCount();
            NotifyChanged();
            Shown?.Invoke(this, EventArgs.Empty);
        }

        // Solta também a cópia do item e o rascunho, que têm senha.
        internal void Hide()
        {
            _isHeld = false;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (Target is null)
                return;

            Target = null;
            NotifyChanged();
        }

        [RelayCommand]
        private Task UndoAsync() => Target is { } target ? _undo(target) : Task.CompletedTask;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _timer.Dispose();

            base.Dispose(disposing);
        }

        private void RestartCount()
        {
            _shownAt = _clock.GetUtcNow();
            _timer.Change(Duration, Timeout.InfiniteTimeSpan);
        }

        // O disparo de um aviso anterior pode chegar à tela depois de outro ter tomado o lugar.
        private Task HideIfDueAsync()
        {
            if (Target is null || _isHeld)
                return Task.CompletedTask;

            var now = _clock.GetUtcNow();
            var due = _shownAt + Duration;
            if (now >= _shownAt && now < due)
                _timer.Change(due - now, Timeout.InfiniteTimeSpan);
            else
                Hide();

            return Task.CompletedTask;
        }

        private void NotifyChanged()
        {
            OnPropertyChanged(nameof(IsVisible));
            OnPropertyChanged(nameof(Text));
        }
    }
}
