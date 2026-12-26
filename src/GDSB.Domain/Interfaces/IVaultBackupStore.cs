using GDSB.Domain.Entities;

namespace GDSB.Domain.Interfaces
{
    // Store único de backups, fora da pasta do cofre nas duas plataformas (ver
    // FileSystemVaultBackupStore, em GDSB.Infrastructure). Quem grava um cofre chama Store antes de
    // gravar e depois Commit (deu certo) ou Abandon (falhou); a tela de recuperação usa
    // List/Read/Delete/DeleteAllFor.
    public interface IVaultBackupStore
    {
        // Guarda previousBytes (o conteúdo de antes da sobrescrita) como backup de originLocation.
        // Só acrescenta, nunca apaga: até a gravação dar certo, o que já existe pode ser a única
        // cópia íntegra. LegacyV1 é sempre permanente, qualquer que seja o mode. copySource só tem
        // valor quando previousBytes é uma versão anterior da cópia do cofre dessa origem (ver
        // IsLastCopy): é o que deixa DeleteAllFor(copySource) alcançá-la. replacedSignature só tem valor
        // em Replaced: a assinatura do arquivo de que a versão saiu, ou nulo quando não se sabe de quem são
        // os backups dali, e então ela fica sem prova de dono. O mesmo conteúdo, já guardado e provado como
        // Replaced, passa a ser o mais recente em vez de ocupar outra vaga.
        VaultBackupInfo Store(
            string originLocation,
            string vaultName,
            byte[] previousBytes,
            VaultBackupKind kind,
            BackupStoreMode mode = BackupStoreMode.Coalesce,
            string? copySource = null,
            string? replacedSignature = null);

        // A gravação que motivou o Store deu certo: junta a rajada, aplica a retenção e descarta a
        // cópia transitória. O próprio stored nunca sai aqui, nem o que é Foreign. isSameVault recebe o
        // conteúdo de um backup sem prova de dono (guardado por uma versão anterior do app, ou achado na
        // pasta sem registro): false, ou uma falha, o torna Foreign. Só o provado ocupa vaga na retenção.
        // É consultado no máximo três vezes; se não bastar para encher as vagas, o que é mais velho fica
        // até a próxima gravação, ainda que passe do limite. O que é Replaced não conta nem sai aqui; quando o
        // próprio stored é Replaced, é o contrário: retention não se aplica, e só as mais antigas entre as
        // Replaced além de BackupRetentionPolicy.ReplacedLimit saem.
        void Commit(VaultBackupInfo stored, BackupRetentionPolicy retention, Func<byte[], bool> isSameVault);

        // A gravação falhou: nada é apagado e a cópia transitória vira backup.
        void Abandon(VaultBackupInfo stored);

        IReadOnlyList<VaultBackupInfo> List();

        byte[] Read(VaultBackupInfo info);

        void Delete(VaultBackupInfo info);

        // Apaga os backups desse cofre e, nas pastas de outros destinos, as versões anteriores das
        // cópias dele. Nunca o que é Foreign ou FromElsewhere, nem o que está sem prova de dono: para
        // alcançar os guardados por versões anteriores, chame antes IProfileFileService.ProveBackups.
        void DeleteAllFor(string originLocation);

        // Confere cada backup desse endereço ainda sem prova de dono, do mais novo para o mais velho, e
        // grava o resultado aos poucos, para uma interrupção não o perder: com isSameVault true fica provado, senão vira Foreign.
        void ProveHistory(string originLocation, Func<byte[], bool> isSameVault);

        // Outro cofre passa a morar em originLocation, ou não há prova de que seja o mesmo: tudo o que já
        // está guardado ali vira Foreign, menos as versões de cópias de copySource, e as cópias que saíram
        // dali deixam de contar como dele. Vem antes do Store da mesma gravação: os backups marcados
        // podem mudar de Id. Lança se não der para marcar. onlyProven deixa como está o que não tem prova
        // de dono: pode ser de quem entra, e será conferido antes de sair.
        void ProtectHistory(string originLocation, string? copySource = null, bool onlyProven = false);

        // Os backups desse endereço que são comprovadamente do dono dele, do mais novo para o mais velho, e
        // depois as versões anteriores das cópias que saíram dali.
        IReadOnlyList<VaultBackupInfo> ProvenHistoryOf(string originLocation);

        // Registra que content está em originLocation e é do dono dos backups próprios dali.
        void RecordContent(string originLocation, byte[] content);

        // true só se content é o último registrado ali, ou é igual a um backup provado dali: o arquivo
        // ainda é do dono desses backups. Sobrevive a fechar o app.
        bool IsKnownContent(string originLocation, byte[] content);

        // Registra que a cópia do cofre de source acabou de gravar content em destination. Vale também
        // como RecordContent do destino.
        void RecordCopy(string destination, string source, byte[] content);

        // true só se content é exatamente o que a última cópia registrada em destination gravou, e ela
        // veio de source: é do próprio cofre, mesmo que a senha tenha mudado desde então.
        bool IsLastCopy(string destination, string source, byte[] content);
    }
}
