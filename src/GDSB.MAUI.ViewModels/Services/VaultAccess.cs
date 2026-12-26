using GDSB.Domain.Interfaces;

namespace GDSB.MAUI.Services
{
    // Agrupa os serviços por onde se chega a um cofre - ler/gravar o arquivo, acompanhar a sessão
    // corrente e receber o arquivo que veio de fora do app - só para manter os construtores de
    // UnlockViewModel/VaultSettingsViewModel dentro do limite de parâmetros do analisador estático
    // (eles já passavam de 7 antes deste agrupamento).
    public sealed class VaultAccess(
        IProfileFileService profileFileService,
        IVaultSessionService vaultSessionService,
        IIncomingVaultFileService incomingVaultFileService,
        ExternalCopyTracker externalCopies)
    {
        public IProfileFileService ProfileFileService { get; } = profileFileService;

        public IVaultSessionService VaultSessionService { get; } = vaultSessionService;

        public IIncomingVaultFileService IncomingVaultFileService { get; } = incomingVaultFileService;

        public ExternalCopyTracker ExternalCopies { get; } = externalCopies;
    }
}
