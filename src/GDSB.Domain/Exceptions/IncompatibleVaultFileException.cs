using GDSB.Domain.Entities;

namespace GDSB.Domain.Exceptions
{
    // O arquivo não é um cofre que este app consiga ler, e isso é visível sem senha nenhuma. Não se
    // confunde com InvalidPasswordOrCorruptFileException: aqui não há segredo a proteger, então a
    // tela pode dizer exatamente o que aconteceu.
    public class IncompatibleVaultFileException(VaultFileKind kind)
        : Exception($"O arquivo não é um cofre compatível ({kind}).")
    {
        public VaultFileKind Kind { get; } = kind;
    }
}
