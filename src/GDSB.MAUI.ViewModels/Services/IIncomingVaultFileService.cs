using GDSB.MAUI.Interfaces;

namespace GDSB.MAUI.Services
{
    // Caixa de entrada de um arquivo que chegou de fora do app ("Abrir com" no Android). Guarda um
    // só, o mais recente, até a tela de desbloqueio retirar.
    public interface IIncomingVaultFileService
    {
        // Avisa que Pending mudou. Pode disparar antes de qualquer tela existir (app aberto pelo
        // próprio arquivo): por isso Pending guarda o arquivo, e a tela consulta ao aparecer.
        event EventHandler? Arrived;

        PickedFile? Pending { get; }

        void Publish(PickedFile file);

        // Devolve o pendente e esvazia a caixa.
        PickedFile? Take();
    }
}
