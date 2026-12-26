// Cópia literal de src/GDSB.Domain/Entities/VaultSettings.cs no commit fdc8b94 (versão publicada 1.1.0).
// Congelada: só o namespace mudou. Não atualize junto com o app.
namespace GDSB.Infrastructure.Tests.Published110
{
    // Proteções configuráveis por cofre, gravadas dentro do próprio arquivo (Profile.Settings) - não
    // em Preferences do aparelho. Os defaults reproduzem exatamente o comportamento fixo da rodada
    // anterior, então um arquivo v2 antigo (ou um v1 migrado) sem a chave "Settings" no JSON abre com
    // este mesmo comportamento, via inicializador de propriedade do System.Text.Json.
    public class VaultSettings
    {
        public bool ClipboardClearEnabled { get; set; } = true;

        public int ClipboardClearSeconds { get; set; } = 20;

        public bool AutoLockEnabled { get; set; } = true;

        public int AutoLockMinutes { get; set; } = 2;

        public BackupRetentionMode BackupRetentionMode { get; set; } = BackupRetentionMode.Count;

        public int BackupRetentionCount { get; set; } = 10;

        public int BackupRetentionDays { get; set; } = 5;
    }
}
