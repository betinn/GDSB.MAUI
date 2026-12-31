using GDSB.Domain.Entities;
using GDSB.MAUI.Interfaces;

namespace GDSB.MAUI.Services
{
    // Portador da configuração do cofre atualmente aberto - ClipboardService e IdleLockService são
    // singletons e não conhecem o Profile, então precisam de algo que sobreviva entre chamadas e
    // reflita o VaultSettings do cofre corrente. Start é chamado ao entrar na VaultPage (abrir ou
    // criar); Clear ao voltar pro Unlock, inclusive quando o auto-lock estoura.
    public interface IVaultSessionService
    {
        VaultSettings Settings { get; }

        bool IsOpen { get; }

        /// <summary>O arquivo do cofre aberto, para a tela de senha não o esquecer num bloqueio.</summary>
        PickedFile? File { get; }

        event EventHandler? Changed;

        void Start(VaultSettings settings, PickedFile? file = null);

        void Clear();
    }
}
