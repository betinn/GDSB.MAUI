namespace GDSB.Domain.Entities
{
    public enum SaveBackup
    {
        // Backup comum, um por rajada de alterações.
        Default,

        // Backup que nenhum outro substitui.
        Keep,

        // Alteração sem valor de histórico (favoritar): só cópia de segurança durante a gravação.
        Transient,
    }

    public sealed record SaveOptions
    {
        public SaveBackup Backup { get; init; } = SaveBackup.Default;

        // Só para gravar num destino que a pessoa acabou de escolher no seletor (cofre novo,
        // "Salvar como", restauração). Sem isso, um destino que o provedor entrega vazio ou não
        // deixa ler é tratado como um cofre que não pode ser sobrescrito.
        public bool IsNewFile { get; init; }

        // O backup que está sendo restaurado saiu deste endereço. Os outros backups dali só seguem como
        // do mesmo cofre, e o que está no arquivo só conta como versão dele, com prova.
        public bool IsSameVault { get; init; }

        // Assinatura do conteúdo que o app leu ou gravou por último: se o destino tiver outra, o Save
        // lança VaultChangedOutsideException. Nulo não confere (cofre novo, "Salvar como").
        public string? ExpectedSignature { get; init; }

        public static SaveOptions Default { get; } = new();

        public static SaveOptions Keep { get; } = new() { Backup = SaveBackup.Keep };

        public static SaveOptions Transient { get; } = new() { Backup = SaveBackup.Transient };

        public static SaveOptions NewFile { get; } = new() { IsNewFile = true };

        // Restaurar um backup por cima do cofre de que ele saiu.
        public static SaveOptions RestoreOverItself { get; } = new() { IsNewFile = true, IsSameVault = true };
    }
}
