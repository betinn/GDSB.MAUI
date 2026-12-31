namespace GDSB.Domain.Interfaces
{
    // Abstrai onde e como os bytes de um cofre são lidos/gravados. ProfileFileService nunca sabe
    // se "location" é um caminho de arquivo real (Windows, ou qualquer path comum) ou algo
    // específico de plataforma (no Android, um content:// URI persistido do Storage Access
    // Framework) — só assim uma gravação depois de abrir um arquivo sincronizado (Google Drive,
    // OneDrive) chega de fato no arquivo original, e não numa cópia local perdida.
    public interface IVaultFileSystem
    {
        // false SÓ quando o arquivo comprovadamente não existe. Se não der para saber (nuvem fora do
        // ar, permissão revogada, erro de E/S), lança IOException: responder false nesse caso faz o
        // Save sobrescrever um cofre sem backup.
        bool Exists(string location);

        // O tamanho que quem guarda o arquivo informa, ou null quando ele não informa. Nunca lança.
        // Zero serve apenas para um destino recém-criado pelo seletor, que alguns provedores não deixam
        // ler antes da primeira gravação: não é prova de que um cofre já aberto está vazio. Maior que
        // zero desmente uma leitura que veio vazia.
        long? ReportedSize(string location);

        // Quando quem guarda o arquivo diz que ele foi modificado. Null quando não informa (ou informa
        // zero): nunca uma data inventada. Nunca lança.
        DateTime? GetLastModifiedUtc(string location);

        byte[] ReadAllBytes(string location);

        // Até maxBytes bytes do começo do arquivo. Devolve menos SÓ quando o arquivo acaba antes:
        // quem implementa precisa ler em laço, porque uma leitura de stream pode vir incompleta.
        // Falha de leitura lança, como em ReadAllBytes.
        byte[] ReadPrefix(string location, int maxBytes);

        void WriteAllBytes(string location, byte[] data);

        // Dois endereços podem levar ao mesmo arquivo. True: provado que é o mesmo; false: provado que
        // são arquivos diferentes; null: não dá para saber. Nunca lança.
        bool? IsSameFile(string first, string second) => null;

        // True quando a leitura pode entregar uma versão velha sem avisar, como o provedor de nuvem que só
        // busca a nova depois de alguém ler. Quem vai gravar por cima relê antes. Nunca lança.
        bool MayServeStaleContent(string location) => false;
    }
}
