namespace GDSB.MAUI.Services
{
    /// <summary>A área de transferência do sistema. Usada só na thread de tela.</summary>
    public interface IPlatformClipboard
    {
        /// <param name="sensitive">Fora das sugestões do teclado, do histórico e da sincronização.</param>
        Task SetTextAsync(string text, bool sensitive);

        /// <summary>Null quando não dá para ler; vazio quando não há texto.</summary>
        Task<string?> GetTextAsync();

        Task ClearAsync();
    }
}
