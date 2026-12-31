namespace GDSB.MAUI.Services
{
    // Marca uma gravação em andamento para o bloqueio esperar por ela. O trecho protegido termina
    // só depois de a tela refletir o resultado, e nunca inclui pergunta ou aviso à pessoa.
    internal sealed class WriteGate
    {
        public Task Pending { get; private set; } = Task.CompletedTask;

        public IDisposable Enter()
        {
            var scope = new Scope();
            Pending = scope.Task;
            return scope;
        }

        private sealed class Scope : IDisposable
        {
            private readonly TaskCompletionSource _done = new();

            public Task Task => _done.Task;

            public void Dispose() => _done.TrySetResult();
        }
    }
}
