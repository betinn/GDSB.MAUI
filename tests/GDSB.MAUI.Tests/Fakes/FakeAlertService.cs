using GDSB.MAUI.Services;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeAlertService : IAlertService
    {
        public List<(string? Title, string Message, string Cancel)> Calls { get; } = new();

        public Exception? AlertException { get; set; }

        public Task DisplayAlertAsync(string? title, string message, string cancel)
        {
            Calls.Add((title, message, cancel));
            return AlertException is null ? Task.CompletedTask : Task.FromException(AlertException);
        }

        public List<(string? Title, string Message, string Accept, string Cancel)> Confirmations { get; } = new();

        // "Não" por padrão: um teste que não espera pergunta não pode passar por ela sem querer.
        public bool ConfirmResult { get; set; }

        // Preenchida, a pergunta fica na tela até o teste responder.
        public TaskCompletionSource<bool>? OpenConfirmation { get; set; }

        public Task<bool> ConfirmAsync(string? title, string message, string accept, string cancel)
        {
            Confirmations.Add((title, message, accept, cancel));
            return OpenConfirmation?.Task ?? Task.FromResult(ConfirmResult);
        }
    }
}
