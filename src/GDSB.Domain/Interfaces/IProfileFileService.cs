using GDSB.Domain.Entities;

namespace GDSB.Domain.Interfaces
{
    // Ponto único de acesso a arquivo .GDSBX: esconde do resto do app se o arquivo lido é v1 (legado)
    // ou v2, e garante que tudo que é salvo vai sempre no formato novo (AES-GCM + PBKDF2).
    // "location" é opaco de propósito: um caminho de arquivo real (Windows) ou algo específico de
    // plataforma (no Android, um content:// URI do Storage Access Framework) - ver IVaultFileSystem.
    public interface IProfileFileService
    {
        // Diz o que o arquivo é, só pelo conteúdo, sem senha e sem alterar nada. Lança se a leitura
        // em si falhar (arquivo ausente, nuvem fora do ar, permissão revogada).
        VaultFileKind Inspect(string location);

        // Lança IncompatibleVaultFileException quando o conteúdo não é um cofre legível, antes de
        // tentar qualquer senha.
        ProfileOpenResult Open(string location, string password);

        // Só olha: abre como Open, com as mesmas exceções, sem que o cofre lido passe a ser o aberto desse
        // endereço. Para comparar o que está no arquivo sem mudar de quem são os backups dali.
        ProfileOpenResult Peek(string location, string password);

        // Grava sempre em v2, guardando antes o que havia no destino. options nulo é SaveOptions.Default.
        // Lança se não der para ler o destino, para guardar a cópia ou para gravar, e
        // VaultChangedOutsideException se o destino não tiver o conteúdo de options.ExpectedSignature.
        // Devolve a assinatura do que foi gravado.
        string Save(string location, Profile profile, string password, SaveOptions? options = null);

        // Assinatura do conteúdo que está no destino agora, sem senha e sem alterar nada. Lança
        // IOException se a leitura falhar.
        string ReadSignature(string location);

        // Como ReadSignature, mas só responde knownSignature depois de dar tempo de a versão nova chegar,
        // num lugar que pode entregar a velha (ver IVaultFileSystem.MayServeStaleContent). Pode levar
        // segundos: nunca na thread de tela.
        string ReadLatestSignature(string location, string knownSignature) => ReadSignature(location);

        // Faz antes a espera que Save faria num lugar que pode entregar a versão velha, para a próxima
        // gravação não a fazer com a pessoa olhando. Só lê, não lança, e volta na hora se ainda não é preciso
        // conferir de novo. knownSignature é a do conteúdo que o app conhece: com outra coisa no arquivo, a
        // espera de Save continua valendo. Pode levar segundos: nunca na thread de tela.
        void KeepCurrent(string location, string knownSignature)
        {
        }

        // Guarda como backup a versão que vai sair da tela porque o arquivo mudou por fora, sem ler nem
        // gravar o cofre (ver BackupStoreMode.Replaced). signature é a do conteúdo do arquivo de que
        // profile saiu: a mesma versão, sem alterações, não é guardada duas vezes. Nunca apaga um backup
        // comum. Se lançar, a versão não foi guardada.
        void KeepVersion(string location, Profile profile, string password, string signature);

        // Diz se o que está no destino agora é resto de uma gravação do próprio app que deu erro, sem
        // senha e sem alterar nada. Lança IOException se a leitura falhar.
        OwnWriteState InspectOwnWrite(string location);

        // Confere, com a senha que ainda abre os backups, quais dos guardados por versões anteriores do app
        // são deste cofre. Chame ANTES do Save que troca a senha: depois dele os antigos não abrem mais, e
        // IVaultBackupStore.DeleteAllFor não apaga o que não foi provado. profile é o cofre aberto e
        // password, a senha atual, que não é guardada. Demora uma derivação de chave por backup ainda sem
        // prova, uma única vez. Lança se não der para gravar o resultado; nenhum backup se perde.
        void ProveBackups(string location, Profile profile, string password);
    }
}
