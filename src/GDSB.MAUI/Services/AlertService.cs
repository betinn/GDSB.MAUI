namespace GDSB.MAUI.Services
{
    public class AlertService : IAlertService
    {
        public Task DisplayAlertAsync(string? title, string message, string cancel) =>
            Shell.Current?.DisplayAlertAsync(title, message, cancel) ?? Task.CompletedTask;

        // Sem tela para perguntar, a resposta é a que não muda nada.
        public Task<bool> ConfirmAsync(string? title, string message, string accept, string cancel) =>
            Shell.Current?.DisplayAlertAsync(title, message, accept, cancel) ?? Task.FromResult(false);
    }
}
