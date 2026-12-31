namespace GDSB.Domain.Entities
{
    public enum VaultCopyTestStatus
    {
        Opened,

        // O conteúdo já diz que não é um cofre legível (ver Kind), sem precisar de senha.
        IncompatibleFile,

        // Indistinguíveis de propósito (ver InvalidPasswordOrCorruptFileException).
        WrongPasswordOrCorrupt,

        Unreadable,
    }

    // VaultName, ItemCount e MayBeTheVaultItself só têm valor quando Status é Opened; Kind é nulo quando não
    // deu para ler. MayBeTheVaultItself: o sistema prova que é o cofre aberto, ou o conteúdo é igual ao dele
    // e nada prova que seja outro arquivo nem que o app tenha posto uma cópia ali.
    public sealed record VaultCopyTestResult(
        VaultCopyTestStatus Status,
        VaultFileKind? Kind = null,
        string? VaultName = null,
        int ItemCount = 0,
        bool MayBeTheVaultItself = false);
}
