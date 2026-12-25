using GDSB.MAUI.Services;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeAlertService : IAlertService
    {
        public List<(string? Title, string Message, string Cancel)> Calls { get; } = new();

        public Task DisplayAlertAsync(string? title, string message, string cancel)
        {
            Calls.Add((title, message, cancel));
            return Task.CompletedTask;
        }

        public List<(string? Title, string Message, string Accept, string Cancel)> Confirmations { get; } = new();

        // "Não" por padrão: um teste que não espera pergunta não pode passar por ela sem querer.
        public bool ConfirmResult { get; set; }

        public Task<bool> ConfirmAsync(string? title, string message, string accept, string cancel)
        {
            Confirmations.Add((title, message, accept, cancel));
            return Task.FromResult(ConfirmResult);
        }
    }
}
