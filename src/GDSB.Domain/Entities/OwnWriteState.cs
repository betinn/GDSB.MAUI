namespace GDSB.Domain.Entities
{
    // O que o arquivo tem das gravações do próprio app que deram erro ali, desde a última que deu
    // certo.
    public enum OwnWriteState
    {
        // Nada delas: o conteúdo é o de antes ou veio de fora.
        None,

        // Só o começo de uma delas, ou o vazio que alguma pode ter deixado: o arquivo não tem nenhuma
        // versão íntegra.
        Partial,

        // Uma delas chegou inteira, apesar do erro.
        Complete,
    }
}
