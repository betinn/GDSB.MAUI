using GDSB.MAUI.Services;

namespace GDSB.MAUI.Platforms.Windows.Services
{
    // SetWindowDisplayAffinity não tira a janela das miniaturas do Alt+Tab e da Visão de Tarefas,
    // então a promessa inteira não se cumpre aqui e a opção não é oferecida.
    public class ScreenCaptureBlocker : IScreenCaptureBlocker
    {
        public bool IsSupported => false;

        public void Apply(bool block)
        {
            // Sem suporte não há o que aplicar.
        }
    }
}
