using GDSB.Domain.Entities;

namespace GDSB.MAUI.ViewModels
{
    // Chave da mensagem para um arquivo que não dá para abrir; todas recebem o nome do arquivo.
    internal static class VaultFileKindMessages
    {
        public static string KeyFor(VaultFileKind kind) => kind switch
        {
            VaultFileKind.NewerVersion => "Unlock_FileNewerVersionMessage",
            VaultFileKind.Truncated => "Unlock_FileTruncatedMessage",
            VaultFileKind.Empty => "Unlock_FileEmptyMessage",
            _ => "Unlock_FileNotAVaultMessage",
        };
    }
}
