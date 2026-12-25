namespace GDSB.Domain.Interfaces
{
    // Abstrai onde e como os bytes de um cofre são lidos/gravados. ProfileFileService nunca sabe
    // se "location" é um caminho de arquivo real (Windows, ou qualquer path comum) ou algo
    // específico de plataforma (no Android, um content:// URI persistido do Storage Access
    // Framework) — só assim uma gravação depois de abrir um arquivo sincronizado (Google Drive,
    // OneDrive) chega de fato no arquivo original, e não numa cópia local perdida.
    public interface IVaultFileSystem
    {
        // false SÓ quando o arquivo comprovadamente não existe (ou é um documento recém-criado, ainda
        // vazio). Se não der para saber (nuvem fora do ar, permissão revogada, erro de E/S), lança
        // IOException: responder false nesse caso faz o Save sobrescrever um cofre sem backup.
        bool Exists(string location);

        byte[] ReadAllBytes(string location);

        // Até maxBytes bytes do começo do arquivo. Devolve menos SÓ quando o arquivo acaba antes:
        // quem implementa precisa ler em laço, porque uma leitura de stream pode vir incompleta.
        // Falha de leitura lança, como em ReadAllBytes.
        byte[] ReadPrefix(string location, int maxBytes);

        void WriteAllBytes(string location, byte[] data);
    }
}
