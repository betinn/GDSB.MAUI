using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace GDSB.MAUI.Interfaces
{
    // Location é opaca de propósito - um caminho de arquivo real (Windows) ou algo específico de
    // plataforma (no Android, um content:// URI persistido do Storage Access Framework) - quem
    // consome só repassa pra IProfileFileService, nunca interpreta o valor. DisplayName já vem
    // pronto pra mostrar na UI (no Android, Location não é legível).
    //
    // CanWrite e IsPersistent só ficam falsos no Android: um arquivo recebido por "Abrir com" pode
    // vir sem permissão de escrita, ou com uma permissão que morre junto com o processo - e aí não
    // serve de alvo para o atalho de biometria, que precisa reabrir o mesmo arquivo amanhã.
    //
    // RequiresPassword marca um arquivo devolvido à tela de desbloqueio porque a senha que o app
    // tinha não o abre mais: nem o atalho de biometria serve para ele.
    public record PickedFile(
        string Location,
        string DisplayName,
        bool CanWrite = true,
        bool IsPersistent = true,
        bool RequiresPassword = false);

    public interface IFilePickerService
    {
        Task<PickedFile?> PickFileNameAsync();

        Task<string> PickSaveLocationAsync(string suggestedName);
    }
}
