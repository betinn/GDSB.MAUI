namespace GDSB.MAUI.Services
{
    public interface IClipboardService
    {
        Task SetTextAsync(string text, bool sensitive = false);

        /// <summary>Executa a limpeza que venceu enquanto o app estava fora.</summary>
        Task OnResumeAsync();
    }
}
