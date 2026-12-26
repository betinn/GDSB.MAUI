using GDSB.Domain.Entities;

namespace GDSB.Domain.Interfaces
{
    // Cópia do cofre para um destino escolhido pela pessoa (nuvem, pendrive) e conferência de uma
    // cópia já feita. Nenhuma das duas lança: o que aconteceu vem no resultado.
    public interface IVaultCopyService
    {
        // Nunca grava na origem. A cópia sai sempre no formato atual, mesmo de um cofre v1.
        // opened é o cofre como está na tela: se o arquivo da origem já não tem os mesmos itens e nome,
        // nada é copiado.
        VaultCopyResult Copy(string sourceLocation, string destinationLocation, string password, Profile opened);

        // Só leitura. openVault é o endereço do cofre aberto, para avisar quando a pessoa pode ter escolhido
        // o próprio cofre em vez de uma cópia dele.
        VaultCopyTestResult Test(string location, string password, string? openVault = null);
    }
}
