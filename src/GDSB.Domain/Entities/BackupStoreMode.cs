namespace GDSB.Domain.Entities
{
    // Como o conteúdo de antes de uma gravação é guardado pelo IVaultBackupStore.
    public enum BackupStoreMode
    {
        // Numa rajada de gravações, o backup pode ser substituído pelo seguinte (ver Commit).
        Coalesce,

        // Nunca é substituído por outro; só a retenção escolhida pela pessoa o apaga.
        Keep,

        // Versão deste cofre que outro aparelho pôs no arquivo. Como Keep, mas o DeleteAllFor a poupa:
        // quem manda apagar não sabe que ela existe.
        FromElsewhere,

        // Versão deste cofre que saiu da tela porque o arquivo mudou por fora. Ocupa vagas próprias: fica
        // fora da rajada e da retenção escolhida pela pessoa, sem contar nela.
        Replaced,

        // Cópia de segurança de uma gravação que não merece backup: apagada quando a gravação dá
        // certo, vira backup quando ela falha ou o processo morre no meio.
        Transient,

        // Conteúdo que o app não sabe ser do cofre que gravou por cima, ainda que abra com a mesma
        // senha: pode ser de outro. Fica fora da rajada, da retenção (sem ocupar vaga) e do
        // DeleteAllFor; só Delete o remove.
        Foreign,
    }
}
