using GDSB.Domain.Entities;
using GDSB.Domain.Exceptions;
using GDSB.Domain.Interfaces;
using GDSB.Domain.Trash;
using GDSB.Infrastructure.Backup;
using GDSB.Infrastructure.Encryption.V2;
using System.Text.Json;

namespace GDSB.Infrastructure
{
    // Cópia do cofre para fora do app. A origem só é lida; o que havia no destino vai para os backups
    // antes da gravação; o sucesso só é declarado depois de reler e abrir o que ficou no destino.
    public class VaultCopyService(
        IFileDecryptionService legacyFileDecryptionService,
        IFileCryptoServiceV2 fileCryptoServiceV2,
        IVaultFileSystem fileSystem,
        IVaultBackupStore backupStore,
        LatestContentReader? latestContent = null) : IVaultCopyService
    {
        private readonly LatestContentReader _latest = latestContent ?? new LatestContentReader(fileSystem);

        private static readonly BackupRetentionPolicy OnlyTheCeiling =
            new(BackupRetentionMode.Count, BackupRetentionPolicy.HardCeiling, 0);

        public VaultCopyResult Copy(string sourceLocation, string destinationLocation, string password, Profile opened)
        {
            if (IsSameLocation(sourceLocation, destinationLocation))
                return Refused(VaultCopyStatus.SameAsSource);

            // O mesmo arquivo pode ter dois endereços. Só recusa aqui o que o sistema prova; sem prova, quem
            // protege o cofre é a comparação de conteúdo abaixo.
            var isSameFile = IsSameFile(sourceLocation, destinationLocation);
            if (isSameFile == true)
                return Refused(VaultCopyStatus.SameAsSource);

            byte[] sourceBytes;
            try
            {
                sourceBytes = ReadWithinLimit(sourceLocation);
            }
            catch (Exception)
            {
                return NothingToCopy(VaultCopyStatus.SourceUnreadable, destinationLocation);
            }

            var source = TryOpen(sourceBytes, password);
            if (source is null)
                return NothingToCopy(VaultCopyStatus.SourceNotOpened, destinationLocation);

            if (!HasSameContent(source.Profile, opened))
                return NothingToCopy(VaultCopyStatus.SourceChanged, destinationLocation);

            // Um v1 nunca é gravado de novo: a cópia dele já nasce em v2, como num Save.
            var payload = source.WasLegacyFormat
                ? fileCryptoServiceV2.Encrypt(JsonSerializer.Serialize(source.Profile), password)
                : sourceBytes;

            byte[]? previous;
            try
            {
                previous = _latest.Read(
                    destinationLocation,
                    () => VaultContentReader.ReadIfPresent(
                        fileSystem, destinationLocation, SaveOptions.NewFile, ReadWithinLimit),
                    content => content.Length == 0).Content;
            }
            catch (Exception)
            {
                return Refused(VaultCopyStatus.DestinationUnreadable);
            }

            // Um v1 é comparado também como está no disco: o payload dele nunca é igual ao arquivo.
            if (previous is not null
                && (previous.AsSpan().SequenceEqual(payload) || previous.AsSpan().SequenceEqual(sourceBytes)))
            {
                return Refused(isSameFile == false || IsKnownCopy(destinationLocation, sourceLocation, previous)
                    ? VaultCopyStatus.AlreadyUpToDate
                    : VaultCopyStatus.MayBeTheVaultItself);
            }

            var copy = new CopyRequest(sourceLocation, sourceBytes, source.Profile, payload, password);
            return Overwrite(destinationLocation, previous is { Length: > 0 } ? previous : null, copy);
        }

        public VaultCopyTestResult Test(string location, string password, string? openVault = null)
        {
            VaultFileKind kind;
            byte[] fileBytes;
            try
            {
                kind = VaultContentReader.Inspect(fileSystem, location);
                if (kind is not (VaultFileKind.CurrentV2 or VaultFileKind.LegacyV1))
                    return new VaultCopyTestResult(VaultCopyTestStatus.IncompatibleFile, kind);

                fileBytes = fileSystem.ReadAllBytes(location);
            }
            catch (Exception)
            {
                return new VaultCopyTestResult(VaultCopyTestStatus.Unreadable);
            }

            try
            {
                var profile = Open(fileBytes, password).Profile;
                return new VaultCopyTestResult(
                    VaultCopyTestStatus.Opened, kind, profile.Nome, VaultTrash.Live(profile.Boxes).Count,
                    openVault is not null && MayBeTheVaultItself(location, openVault, fileBytes));
            }
            catch (IncompatibleVaultFileException ex)
            {
                return new VaultCopyTestResult(VaultCopyTestStatus.IncompatibleFile, ex.Kind);
            }
            catch (Exception)
            {
                // O leitor v1 acusa senha errada com exceções de padding ou de JSON.
                return new VaultCopyTestResult(VaultCopyTestStatus.WrongPasswordOrCorrupt, kind);
            }
        }

        private bool MayBeTheVaultItself(string location, string openVault, byte[] content)
        {
            // Antes do conteúdo: o cofre pode ser regravado, ou deixar de ser lido, entre uma leitura e outra.
            if (IsSameFile(location, openVault) is { } isSameFile)
                return isSameFile;

            try
            {
                return ReadWithinLimit(openVault).AsSpan().SequenceEqual(content) && !IsKnownCopy(location, openVault, content);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private VaultCopyResult Overwrite(string destination, byte[]? previous, CopyRequest copy)
        {
            VaultBackupInfo? backup = null;
            var retention = OnlyTheCeiling;
            var replaced = previous is null ? null : TryOpen(previous, copy.Password)?.Profile;
            try
            {
                // Os backups do destino são de quem morava ali, mesmo que o arquivo já não exista.
                SettleSource(destination, previous, replaced, copy);
                backupStore.ProtectHistory(destination, copy.SourceLocation);
                if (previous is not null)
                    (backup, retention) = BackUp(destination, previous, replaced, copy);
            }
            catch (Exception)
            {
                return Refused(VaultCopyStatus.BackupFailed);
            }

            var failure = VaultCopyStatus.WriteFailed;
            try
            {
                fileSystem.WriteAllBytes(destination, copy.Payload);
                failure = VaultCopyStatus.VerificationFailed;

                if (Holds(destination, copy.Payload) && TryOpen(copy.Payload, copy.Password) is not null)
                {
                    _latest.MarkCurrent(destination);

                    // A cópia já foi gravada e conferida: daqui em diante uma falha só deixa backup a mais.
                    IgnoringFailure(() => backupStore.RecordCopy(destination, copy.SourceLocation, copy.Payload));
                    if (backup is not null)
                        IgnoringFailure(() => backupStore.Commit(
                            backup, retention, NewOwnership().ProofFor(destination, copy.Profile, copy.Password)));

                    return new VaultCopyResult(VaultCopyStatus.Copied, VaultCopyDestinationState.Written);
                }
            }
            catch (Exception)
            {
                // O status já diz em que passo parou.
            }

            return new VaultCopyResult(failure, PutBack(destination, previous));
        }

        // As cópias anteriores são reconhecidas pelo endereço da origem: se outro cofre tomou esse lugar,
        // deixam de ser dele antes de esta cópia começar. replaced é o que se abriu de previous.
        private void SettleSource(string destination, byte[]? previous, Profile? replaced, CopyRequest copy)
        {
            if (backupStore.IsKnownContent(copy.SourceLocation, copy.SourceBytes))
                return;

            // Um cofre editado só em outro aparelho nunca tem o conteúdo registrado aqui: a cópia anterior
            // dele é a prova.
            var isNextVersionOfTheLastCopy = replaced is not null
                && new SeenVault(replaced).IsSameVault(copy.Profile)
                && backupStore.IsLastCopy(destination, copy.SourceLocation, previous!);

            if (!isNextVersionOfTheLastCopy)
                NewOwnership().Claim(copy.SourceLocation, copy.Profile, copy.Password);

            IgnoringFailure(() => backupStore.RecordContent(copy.SourceLocation, copy.SourceBytes));
        }

        // Um por cópia: o que se viu numa não vale na seguinte, porque o cofre é gravado por outro serviço.
        private VaultHistoryOwnership NewOwnership() =>
            new(backupStore, (content, password) => TryOpen(content, password)?.Profile);

        // O arquivo pode ter sido trocado, por outro aparelho, depois de aberto: a cópia seria de um
        // cofre que a pessoa não está vendo.
        private static bool HasSameContent(Profile file, Profile opened)
        {
            static List<(string, string, string, string, string, bool, DateTime?)> ItemsOf(Profile profile) =>
                (profile.Boxes ?? [])
                    .Select(b => (b.BoxName ?? "", b.Url ?? "", b.User ?? "", b.Pass ?? "", b.Obs ?? "", b.Favorito, b.ExcluidoEm))
                    .ToList();

            var unmatched = ItemsOf(opened);
            return (file.Nome ?? "") == (opened.Nome ?? "")
                && ItemsOf(file).TrueForAll(unmatched.Remove)
                && unmatched.Count == 0;
        }

        // Guarda o que há no destino e diz que retenção vale para os backups dele. Só o que a última
        // cópia deste cofre deixou ali é dele, mesmo com a senha antiga. O resto pode ser de outro cofre
        // com a mesma senha, e nada é podado pela escolha de quem copiou.
        private (VaultBackupInfo Backup, BackupRetentionPolicy Retention) BackUp(
            string destination, byte[] previous, Profile? replaced, CopyRequest copy)
        {
            var kind = VaultFileInspector.Classify(previous) == VaultFileKind.LegacyV1
                ? VaultBackupKind.LegacyV1
                : VaultBackupKind.Rolling;

            if (!backupStore.IsLastCopy(destination, copy.SourceLocation, previous))
            {
                var name = replaced?.Nome ?? VaultBackupNaming.NameFromLocation(destination);
                return (backupStore.Store(destination, name, previous, kind, BackupStoreMode.Foreign), OnlyTheCeiling);
            }

            var version = replaced ?? copy.Profile;
            var backup = backupStore.Store(
                destination, version.Nome, previous, kind, BackupStoreMode.Keep, copy.SourceLocation);

            return (backup, BackupRetentionPolicy.From(version.Settings));
        }

        // Uma consulta que falha vale como "não dá para saber": não derruba a cópia nem o teste.
        private bool? IsSameFile(string first, string second)
        {
            try
            {
                return fileSystem.IsSameFile(first, second);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Sem conseguir consultar o registro, a resposta é a que não promete uma cópia.
        private bool IsKnownCopy(string destination, string source, byte[] content)
        {
            try
            {
                return backupStore.IsLastCopy(destination, source, content);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void IgnoringFailure(Action backupHousekeeping)
        {
            try
            {
                backupHousekeeping();
            }
            catch (Exception)
            {
                // Intencional: a pasta de backups não muda o resultado de uma cópia já conferida.
            }
        }

        private VaultCopyDestinationState PutBack(string destination, byte[]? previous)
        {
            if (previous is null)
                return VaultCopyDestinationState.Incomplete;

            try
            {
                if (!Holds(destination, previous))
                    fileSystem.WriteAllBytes(destination, previous);
            }
            catch (Exception)
            {
                // A releitura abaixo diz o que de fato ficou.
            }

            return Holds(destination, previous)
                ? VaultCopyDestinationState.PreviousContentKept
                : VaultCopyDestinationState.Incomplete;
        }

        private bool Holds(string location, byte[] expected)
        {
            try
            {
                return fileSystem.ReadAllBytes(location).AsSpan().SequenceEqual(expected);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private byte[] ReadWithinLimit(string location)
        {
            var content = fileSystem.ReadPrefix(location, VaultFileInspector.MaxVaultSizeBytes + 1);
            return content.Length > VaultFileInspector.MaxVaultSizeBytes
                ? throw new IOException($"O arquivo em {location} é grande demais para ser um cofre.")
                : content;
        }

        private ProfileOpenResult Open(byte[] fileBytes, string password) =>
            VaultContentReader.Open(fileBytes, password, legacyFileDecryptionService, fileCryptoServiceV2);

        private ProfileOpenResult? TryOpen(byte[] fileBytes, string password) =>
            VaultContentReader.TryOpen(fileBytes, password, legacyFileDecryptionService, fileCryptoServiceV2);

        // Nada foi gravado, mas o seletor de salvar pode já ter criado o arquivo de destino, vazio.
        private VaultCopyResult NothingToCopy(VaultCopyStatus status, string destination) =>
            VaultContentReader.IsKnownToBeEmpty(fileSystem, destination)
                ? new VaultCopyResult(status, VaultCopyDestinationState.Incomplete)
                : Refused(status);

        private static VaultCopyResult Refused(VaultCopyStatus status) =>
            new(status, VaultCopyDestinationState.Untouched);

        // Ignorar maiúsculas só pode recusar a mais, nunca deixar a cópia cair sobre a origem.
        private static bool IsSameLocation(string source, string destination)
        {
            static string Normalize(string location) =>
                Path.IsPathFullyQualified(location) ? Path.GetFullPath(location) : location;

            return string.Equals(Normalize(source), Normalize(destination), StringComparison.OrdinalIgnoreCase);
        }

        private sealed record CopyRequest(
            string SourceLocation, byte[] SourceBytes, Profile Profile, byte[] Payload, string Password);
    }
}
