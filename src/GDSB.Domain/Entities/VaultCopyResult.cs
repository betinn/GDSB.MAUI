namespace GDSB.Domain.Entities
{
    public enum VaultCopyStatus
    {
        // Gravada, relida, igual ao que se gravou e abrindo com a senha.
        Copied,

        // O destino já tinha exatamente o que a última cópia gravou nele: nada foi gravado.
        AlreadyUpToDate,

        // O destino tem o mesmo conteúdo, mas não foi o app que o gravou ali: pode ser o próprio cofre
        // por outro endereço, e então não existe cópia nenhuma. Nada foi gravado nem registrado.
        MayBeTheVaultItself,

        SameAsSource,

        SourceUnreadable,

        // A origem foi lida, mas não abre com a senha informada (ou não é um cofre).
        SourceNotOpened,

        // O arquivo da origem já não tem o que está aberto na tela: outro aparelho o trocou. Nada foi
        // gravado nem registrado.
        SourceChanged,

        DestinationUnreadable,

        // Não deu para guardar o que o destino tinha, então nada foi gravado.
        BackupFailed,

        WriteFailed,

        // A gravação não acusou erro, mas o que se releu não confere ou não abre.
        VerificationFailed,
    }

    // O que ficou no destino depois da operação.
    public enum VaultCopyDestinationState
    {
        Untouched,

        // Tem a cópia nova, já conferida.
        Written,

        // A cópia falhou e o destino tem o conteúdo que tinha antes.
        PreviousContentKept,

        // A cópia falhou e o destino pode ter um arquivo pela metade, ou o vazio que o seletor criou.
        Incomplete,
    }

    public sealed record VaultCopyResult(VaultCopyStatus Status, VaultCopyDestinationState Destination)
    {
        public bool Succeeded => Status is VaultCopyStatus.Copied or VaultCopyStatus.AlreadyUpToDate;
    }
}
