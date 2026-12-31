namespace GDSB.MAUI.Services
{
    /// <summary>A parte de plataforma do "Impedir capturas de tela".</summary>
    public interface IScreenCaptureBlocker
    {
        /// <summary>Só é verdadeiro onde o bloqueio é cumprido de fato.</summary>
        bool IsSupported { get; }

        void Apply(bool block);
    }

    public interface IScreenProtectionService
    {
        bool IsSupported { get; }

        bool IsEnabled { get; }

        void SetEnabled(bool enabled);

        /// <summary>Reaplica a escolha gravada, na abertura do app.</summary>
        void Apply();
    }
}
