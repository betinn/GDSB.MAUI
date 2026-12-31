namespace GDSB.Domain.Entities
{
    // O que o conteúdo de um arquivo diz sobre ele, sem depender de nome, extensão ou MIME: o Google
    // Drive, por exemplo, já rotulou um cofre v2 válido como video/mp2t.
    public enum VaultFileKind
    {
        // Cabeçalho GDSB completo, na versão que este app lê e grava.
        CurrentV2,

        // JSON do formato antigo: abre e migra para v2.
        LegacyV1,

        // Cabeçalho GDSB de uma versão (ou KDF) que este app ainda não conhece.
        NewerVersion,

        // Começa como um cofre, mas acaba antes da hora (download ou sincronização pela metade).
        Truncated,

        Empty,

        NotAVault,
    }
}
