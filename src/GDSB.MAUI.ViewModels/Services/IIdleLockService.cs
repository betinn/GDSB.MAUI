using GDSB.Domain.Entities;
using GDSB.MAUI.Interfaces;

namespace GDSB.MAUI.Services
{
    public enum LockReason
    {
        Idle,
        ScreenOff,

        /// <summary>A janela foi recriada com o processo vivo. Não há o que avisar na tela.</summary>
        WindowRecreated,
    }

    // UserIsBack: bloqueou com a pessoa voltando ao app ou à tela, e não com o aparelho parado sozinho.
    // File é o cofre que estava aberto: basta digitar a senha para voltar a ele.
    // SaveAsInterrupted: o bloqueio impediu a cópia que estava sendo salva como arquivo novo.
    public sealed record LockNotice(
        LockReason Reason, int Minutes, bool UserIsBack, PickedFile? File = null, bool SaveAsInterrupted = false);

    public sealed class LockingEventArgs : EventArgs
    {
        private readonly List<Task> _pending = [];

        public bool SaveAsInterrupted { get; private set; }

        /// <summary>O bloqueio espera este trabalho antes de encerrar a sessão.</summary>
        public void Defer(Task work) => _pending.Add(work);

        public void ReportSaveAsInterrupted() => SaveAsInterrupted = true;

        internal Task WhenReadyAsync() => Task.WhenAll(_pending);
    }

    /// <summary>Uma abertura em andamento (lendo o arquivo ou esperando a pessoa), sem cofre aberto para bloquear.</summary>
    public interface IPendingOpening : IDisposable
    {
        /// <summary>As regras do cofre já são conhecidas: a partir de agora o tempo parado também conta.</summary>
        void StartIdleCount(VaultSettings settings);

        /// <summary>Por que o cofre já estaria bloqueado; null enquanto pode abrir.</summary>
        LockReason? ExpiredReason { get; }

        /// <summary>Deixa para a tela de senha o motivo e o cofre que não chegou a abrir.</summary>
        void Discard(PickedFile file);
    }

    /// <summary>Quem bloqueia o cofre aberto. Cada método é chamado na thread de tela.</summary>
    public interface IIdleLockService
    {
        /// <summary>Toque, tecla ou mouse com o app em primeiro plano.</summary>
        void NotifyActivity();

        /// <summary>
        /// Um uso do cofre aberto que renovou a contagem. Sai a cada toque e a cada tecla, na thread de
        /// tela: quem ouve não pode demorar.
        /// </summary>
        event EventHandler? ActivityNoticed;

        void OnSleep();

        /// <summary>O app voltou ou a janela foi ativada. Pode ser chamado mais de uma vez.</summary>
        Task OnResumeAsync();

        /// <summary>Janela nova: encerra a sessão que houver, sem navegar.</summary>
        Task OnWindowCreatedAsync();

        /// <summary>A tela apagou (Android) ou a sessão foi travada (Windows).</summary>
        void NotifyScreenOff();

        /// <summary>"screenOffWasMissed": o sistema não entregou o "apagou" a tempo.</summary>
        Task NotifyScreenOnAsync(bool screenOffWasMissed = false);

        /// <summary>Segura a contagem de parado, por até 15 minutos, com um seletor do sistema aberto.</summary>
        IDisposable PauseIdleCount();

        /// <summary>O bloqueio está em andamento ou já venceu e só espera a vez.</summary>
        bool IsLockPending { get; }

        /// <summary>Começa antes de ler o arquivo: conta a tela apagada enquanto ainda não há sessão.</summary>
        IPendingOpening TrackOpening();

        /// <summary>Antes de encerrar a sessão: é a hora de guardar o que foi digitado.</summary>
        event EventHandler<LockingEventArgs>? Locking;

        /// <summary>O motivo do último bloqueio, entregue uma vez só.</summary>
        LockNotice? TakeNotice();
    }
}
