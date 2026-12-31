using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;

namespace GDSB.Infrastructure.Backup
{
    // Store único de backups nas duas plataformas: root é sempre um diretório privado do app
    // (FileSystem.AppDataDirectory/vault-backups, ver MauiProgram) - nunca mais "ao lado" do
    // cofre, nem no Windows. O hash da origin vira o nome da pasta, o que mantém a estabilidade
    // por cofre que o Android já tinha antes (dois cofres de mesmo nome não colidem); o nome
    // legível (BuildName) fica só no arquivo em si e no meta.json, que é o que a tela de
    // recuperação (fase 5) mostra.
    public class FileSystemVaultBackupStore(string root, Func<DateTime>? utcNow = null) : IVaultBackupStore
    {
        private const string MetaFileName = "meta.json";
        private const string TemporarySuffix = ".tmp";

        // Conferir um backup custa uma derivação de chave. Quem atualiza o app com muitos sem prova não
        // espera por todos na primeira gravação, nem num celular modesto: o resto fica para as seguintes.
        private const int MaxChecksPerCommit = 3;

        // De quantas em quantas conferências o resultado vai para o disco, para quem fecha o app no meio não
        // pagar tudo de novo.
        private const int ChecksPerSavedStep = 5;

        private static readonly TimeSpan BurstWindow = TimeSpan.FromHours(1);

        // Injetável só em teste - é o que torna a poda por dias testável sem depender do relógio
        // real da máquina.
        private readonly Func<DateTime> _utcNow = utcNow ?? (() => DateTime.UtcNow);

        private readonly Lock _sync = new();

        // Cópias transitórias de gravações em andamento. Uma .pending que não está aqui sobrou de um
        // processo que morreu e vira backup.
        private readonly HashSet<string> _activeTransients = new();

        public VaultBackupInfo Store(
            string originLocation,
            string vaultName,
            byte[] previousBytes,
            VaultBackupKind kind,
            BackupStoreMode mode = BackupStoreMode.Coalesce,
            string? copySource = null,
            string? replacedSignature = null)
        {
            lock (_sync)
            {
                var folder = FolderFor(originLocation);
                Directory.CreateDirectory(folder);

                var meta = LoadMeta(folder) ?? new FolderMeta(originLocation, new Dictionary<string, EntryMeta>());
                meta = meta with { OriginLocation = originLocation };

                if (mode == BackupStoreMode.Replaced)
                    return StoreReplaced(folder, meta, vaultName, previousBytes, replacedSignature);

                if (mode == BackupStoreMode.Foreign)
                    return StorePermanent(folder, meta, vaultName, previousBytes, kind, isForeign: true);

                // O original importado de um v1 é permanente: não há versão transitória dele.
                if (kind == VaultBackupKind.LegacyV1)
                    return StorePermanent(folder, meta, vaultName, previousBytes, kind, isForeign: false, mode == BackupStoreMode.FromElsewhere);

                return mode == BackupStoreMode.Transient
                    ? StoreTransient(folder, meta, vaultName, previousBytes)
                    : StoreRolling(folder, meta, vaultName, previousBytes, mode, copySource);
            }
        }

        public void Commit(VaultBackupInfo stored, BackupRetentionPolicy retention, Func<byte[], bool> isSameVault)
        {
            lock (_sync)
            {
                if (IsPending(stored.Id))
                {
                    _activeTransients.Remove(stored.Id);
                    File.Delete(stored.Id);
                    return;
                }

                var folder = Path.GetDirectoryName(stored.Id);
                if (folder is null || !Directory.Exists(folder))
                    return;

                var meta = LoadMeta(folder);
                if (meta is null)
                    return;

                var storedName = Path.GetFileName(stored.Id);
                var checks = new OwnerChecks(isSameVault, MaxChecksPerCommit);
                try
                {
                    if (meta.Entries.TryGetValue(storedName, out var entry) && entry.IsReplaced)
                    {
                        TrimReplaced(folder, meta, checks);
                    }
                    else
                    {
                        Coalesce(folder, meta, storedName, checks);
                        Prune(folder, meta, retention, storedName, checks);
                    }
                }
                finally
                {
                    // Um arquivo que não se deixa apagar não pode fazer as conferências já pagas se repetirem.
                    SaveMeta(folder, meta);
                }
            }
        }

        public void Abandon(VaultBackupInfo stored)
        {
            lock (_sync)
            {
                if (!IsPending(stored.Id) || !_activeTransients.Remove(stored.Id))
                    return;

                var folder = Path.GetDirectoryName(stored.Id);
                if (folder is not null)
                    LoadMeta(folder);
            }
        }

        public IReadOnlyList<VaultBackupInfo> List()
        {
            lock (_sync)
            {
                var results = new List<VaultBackupInfo>();

                if (!Directory.Exists(root))
                    return results;

                foreach (var folder in Directory.GetDirectories(root))
                {
                    var meta = LoadMeta(folder);
                    if (meta is null)
                        continue;

                    results.AddRange(meta.Entries
                        .Where(e => File.Exists(Path.Combine(folder, e.Key)))
                        .Select(e => InfoFor(folder, meta, e.Key)));
                }

                return results;
            }
        }

        public byte[] Read(VaultBackupInfo info) => File.ReadAllBytes(info.Id);

        public void Delete(VaultBackupInfo info)
        {
            lock (_sync)
            {
                if (File.Exists(info.Id))
                    File.Delete(info.Id);

                var folder = Path.GetDirectoryName(info.Id);
                if (folder is null || !Directory.Exists(folder))
                    return;

                var meta = LoadMeta(folder);
                if (meta is null)
                    return;

                meta.Entries.Remove(Path.GetFileName(info.Id));
                SaveMeta(folder, meta);
            }
        }

        public void DeleteAllFor(string originLocation)
        {
            lock (_sync)
            {
                // A pasta só sai quando fica vazia: um arquivo que o app não reconhece pode ser um backup.
                var own = FolderFor(originLocation);
                if (Directory.Exists(own) && LoadMeta(own) is { } ownMeta)
                    DeleteEntries(own, ownMeta, e => e.IsDisposable);

                foreach (var (folder, meta) in OtherFolders(originLocation))
                    DeleteEntries(folder, meta, e => e.IsDisposable && e.CopySource == originLocation);
            }
        }

        public void ProveHistory(string originLocation, Func<byte[], bool> isSameVault)
        {
            lock (_sync)
            {
                var folder = FolderFor(originLocation);
                if (!Directory.Exists(folder) || LoadMeta(folder) is not { } meta)
                    return;

                var unproven = InfosByRecency(folder, meta, e => !e.IsForeign && !e.IsProven);
                var checks = new OwnerChecks(isSameVault, unproven.Count);
                foreach (var step in unproven.Chunk(ChecksPerSavedStep))
                {
                    foreach (var backup in step)
                        Prove(folder, meta, backup.DisplayName, checks);

                    SaveMetaFile(folder, meta);
                }
            }
        }

        public void ProtectHistory(string originLocation, string? copySource = null, bool onlyProven = false)
        {
            lock (_sync)
            {
                var folder = FolderFor(originLocation);
                if (Directory.Exists(folder) && LoadMeta(folder) is { } meta)
                    MarkAsForeign(folder, meta with { OriginLocation = originLocation }, copySource, onlyProven);

                // As cópias que saíram deste lugar também são do dono anterior.
                foreach (var (otherFolder, other) in OtherFolders(originLocation))
                    ForgetCopiesFrom(originLocation, otherFolder, other);
            }
        }

        public IReadOnlyList<VaultBackupInfo> ProvenHistoryOf(string originLocation)
        {
            lock (_sync)
            {
                var folder = FolderFor(originLocation);
                var own = Directory.Exists(folder) && LoadMeta(folder) is { } meta
                    ? InfosByRecency(folder, meta, e => !e.IsForeign && e.IsProven)
                    : [];

                var fromCopies = OtherFolders(originLocation)
                    .SelectMany(other => InfosByRecency(other.Folder, other.Meta, e => !e.IsForeign && e.IsProven && e.CopySource == originLocation))
                    .OrderByDescending(info => info.CreatedAtUtc);

                return [.. own, .. fromCopies];
            }
        }

        public void RecordContent(string originLocation, byte[] content)
        {
            lock (_sync)
            {
                var folder = FolderFor(originLocation);
                Directory.CreateDirectory(folder);

                var meta = LoadMeta(folder) ?? new FolderMeta(originLocation, new Dictionary<string, EntryMeta>());
                SaveMetaFile(folder, meta with { OriginLocation = originLocation, LastContentSha256 = HashOf(content) });
            }
        }

        public bool IsKnownContent(string originLocation, byte[] content)
        {
            lock (_sync)
            {
                var folder = FolderFor(originLocation);
                if (!Directory.Exists(folder) || LoadMeta(folder) is not { } meta)
                    return false;

                return meta.LastContentSha256 == HashOf(content)
                    || meta.Entries.Any(e => !e.Value.IsForeign && e.Value.IsProven && HasContent(Path.Combine(folder, e.Key), content));
            }
        }

        public void RecordCopy(string destination, string source, byte[] content)
        {
            lock (_sync)
            {
                var folder = FolderFor(destination);
                Directory.CreateDirectory(folder);

                var meta = LoadMeta(folder) ?? new FolderMeta(destination, new Dictionary<string, EntryMeta>());
                SaveMetaFile(folder, meta with
                {
                    OriginLocation = destination,
                    LastCopy = new CopyMeta(source, HashOf(content)),
                    LastContentSha256 = HashOf(content),
                });
            }
        }

        public bool IsLastCopy(string destination, string source, byte[] content)
        {
            lock (_sync)
            {
                var folder = FolderFor(destination);
                var last = Directory.Exists(folder) ? LoadMeta(folder)?.LastCopy : null;
                return last is not null && last.Source == source && last.ContentSha256 == HashOf(content);
            }
        }

        private static void DeleteEntries(string folder, FolderMeta meta, Func<EntryMeta, bool> shouldDelete)
        {
            var names = meta.Entries.Where(e => shouldDelete(e.Value)).Select(e => e.Key).ToList();
            if (names.Count == 0)
                return;

            foreach (var name in names)
            {
                File.Delete(Path.Combine(folder, name));
                meta.Entries.Remove(name);
            }

            SaveMeta(folder, meta);
        }

        private List<(string Folder, FolderMeta Meta)> OtherFolders(string originLocation)
        {
            var others = new List<(string, FolderMeta)>();
            if (!Directory.Exists(root))
                return others;

            var own = Path.GetFileName(FolderFor(originLocation));
            foreach (var folder in Directory.GetDirectories(root).Where(folder => Path.GetFileName(folder) != own))
            {
                if (LoadMeta(folder) is { } meta)
                    others.Add((folder, meta));
            }

            return others;
        }

        // Responde se o backup é comprovadamente deste cofre: só assim ocupa uma vaga, ou pode sair. Null
        // quando não há mais conferência disponível. Um sem prova é conferido uma vez só: o resultado fica no
        // meta.json, que quem chama grava. Sem conseguir lê-lo, vale a dúvida.
        private static bool? Prove(string folder, FolderMeta meta, string name, OwnerChecks checks)
        {
            var entry = meta.Entries[name];
            if (entry.IsProven)
                return true;

            if (checks.AreSpent)
                return null;

            bool isProven;
            try
            {
                isProven = checks.IsSameVault(File.ReadAllBytes(Path.Combine(folder, name)));
            }
            catch (Exception)
            {
                isProven = false;
            }

            if (isProven)
            {
                meta.Entries[name] = entry with { IsProven = true };
                return true;
            }

            meta.Entries.Remove(name);
            meta.Entries[MarkFileAsForeign(folder, name)] = entry with { IsForeign = true };
            return false;
        }

        // O lugar mudou de dono, ou não dá para provar que não mudou. Ficam de fora as versões de cópias
        // de copySource, que são de quem entra. Sem nada a marcar, o disco não é tocado.
        private static void MarkAsForeign(string folder, FolderMeta meta, string? copySource, bool onlyProven)
        {
            var own = meta.Entries
                .Where(e => !e.Value.IsForeign && (e.Value.IsProven || !onlyProven) && (e.Value.CopySource is null || e.Value.CopySource != copySource))
                .ToList();

            if (own.Count == 0 && meta.LastContentSha256 is null)
                return;

            foreach (var (name, entry) in own)
            {
                meta.Entries.Remove(name);
                meta.Entries[MarkFileAsForeign(folder, name)] = entry with { IsForeign = true };
            }

            SaveMetaFile(folder, meta with { LastContentSha256 = null });
        }

        // A marca no nome sobrevive à perda do meta.json. Sem conseguir renomear, ela fica só nele. No
        // Windows, um nome com ":" é um fluxo dentro de outro arquivo, que não se renomeia.
        private static string MarkFileAsForeign(string folder, string name)
        {
            if (VaultBackupNaming.IsForeignName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return name;

            try
            {
                var (foreignName, suffix) = VaultBackupNaming.ToForeignName(name);
                var freeName = UniqueFileName(folder, foreignName, suffix);
                File.Move(Path.Combine(folder, name), Path.Combine(folder, freeName));
                return freeName;
            }
            catch (Exception)
            {
                return name;
            }
        }

        private static void ForgetCopiesFrom(string source, string folder, FolderMeta meta)
        {
            var versions = meta.Entries.Where(e => e.Value.CopySource == source).ToList();
            var isLastCopy = meta.LastCopy?.Source == source;
            if (versions.Count == 0 && !isLastCopy)
                return;

            foreach (var (name, entry) in versions)
                meta.Entries[name] = entry with { CopySource = null };

            SaveMeta(folder, isLastCopy ? meta with { LastCopy = null } : meta);
        }

        // O que nenhuma regra automática apaga: o original v1 e o conteúdo de outro cofre. O mesmo
        // conteúdo não duplica; um diferente vai para outro nome, sem nunca sobrescrever o que já está
        // lá.
        private VaultBackupInfo StorePermanent(
            string folder, FolderMeta meta, string vaultName, byte[] bytes, VaultBackupKind kind, bool isForeign, bool isFromElsewhere = false)
        {
            var same = meta.Entries.FirstOrDefault(e =>
                e.Value.Kind == kind && e.Value.IsForeign == isForeign && HasContent(Path.Combine(folder, e.Key), bytes));
            if (same.Key is not null)
            {
                if (!isForeign && !same.Value.IsProven)
                {
                    meta.Entries[same.Key] = same.Value with { IsProven = true };
                    SaveMetaFile(folder, meta);
                }

                return InfoFor(folder, meta, same.Key);
            }

            var createdAtUtc = _utcNow();
            var isLegacy = kind == VaultBackupKind.LegacyV1;
            var suffix = (isForeign ? VaultBackupNaming.ForeignMark : string.Empty)
                + (isLegacy ? VaultBackupNaming.LegacySuffix : VaultBackupNaming.RollingSuffix);
            var fileName = isLegacy
                ? VaultBackupNaming.BuildName($"{vaultName}.GDSBX", suffix)
                : VaultBackupNaming.BuildName($"{vaultName}.GDSBX", suffix, createdAtUtc);

            return Add(
                folder,
                meta,
                UniqueFileName(folder, fileName, suffix),
                bytes,
                new EntryMeta(vaultName, kind, createdAtUtc)
                {
                    IsForeign = isForeign,
                    IsFromElsewhere = isFromElsewhere,
                    IsProven = !isForeign,
                });
        }

        private VaultBackupInfo StoreRolling(
            string folder, FolderMeta meta, string vaultName, byte[] bytes, BackupStoreMode mode, string? copySource)
        {
            var isFromElsewhere = mode == BackupStoreMode.FromElsewhere;
            var keep = isFromElsewhere || mode == BackupStoreMode.Keep;

            // Gravação que falhou sem mudar o cofre é repetida com o mesmo conteúdo: sem isso, cada
            // nova tentativa ocuparia uma vaga da retenção com uma cópia idêntica.
            var newest = RollingByRecency(folder, meta).FirstOrDefault();
            if (newest.Key is not null && HasContent(Path.Combine(folder, newest.Key), bytes))
            {
                // O mesmo conteúdo que acaba de ser provado.
                meta.Entries[newest.Key] = newest.Value with { IsProven = true };
                if (keep)
                {
                    meta.Entries[newest.Key] = meta.Entries[newest.Key] with
                    {
                        Replaceable = false,
                        AwaitingWrite = false,
                        Kept = true,
                        CopySource = copySource ?? newest.Value.CopySource,
                        IsFromElsewhere = isFromElsewhere || newest.Value.IsFromElsewhere,
                    };
                }

                SaveMeta(folder, meta);
                return InfoFor(folder, meta, newest.Key);
            }

            var createdAtUtc = _utcNow();
            var fileName = NewRollingFileName(folder, vaultName, createdAtUtc);
            var entry = new EntryMeta(vaultName, VaultBackupKind.Rolling, createdAtUtc, AwaitingWrite: !keep, Kept: keep)
            {
                CopySource = copySource,
                IsFromElsewhere = isFromElsewhere,
                IsProven = true,
            };

            return Add(folder, meta, fileName, bytes, entry);
        }

        // Sem signature não se sabe de quem são os backups dali: provada, a entrada responderia por eles na
        // próxima vez que o app abrisse.
        private VaultBackupInfo StoreReplaced(string folder, FolderMeta meta, string vaultName, byte[] bytes, string? signature)
        {
            var createdAtUtc = _utcNow();
            var same = meta.Entries.FirstOrDefault(e =>
                e.Value.IsReplaced && e.Value.IsProven && !e.Value.IsForeign && HasContent(Path.Combine(folder, e.Key), bytes));
            if (same.Key is not null)
            {
                meta.Entries[same.Key] = same.Value with { CreatedAtUtc = createdAtUtc, Sequence = NextSequence(meta) };
                SaveMetaFile(folder, meta);
                return InfoFor(folder, meta, same.Key);
            }

            const string suffix = VaultBackupNaming.ReplacedMark + VaultBackupNaming.RollingSuffix;
            var fileName = VaultBackupNaming.BuildName($"{vaultName}.GDSBX", suffix, createdAtUtc);
            var entry = new EntryMeta(vaultName, VaultBackupKind.Rolling, createdAtUtc)
            {
                IsReplaced = true,
                ReplacedSignature = signature,
                IsProven = signature is not null,
            };

            return Add(folder, meta, UniqueFileName(folder, fileName, suffix), bytes, entry);
        }

        private VaultBackupInfo StoreTransient(string folder, FolderMeta meta, string vaultName, byte[] bytes)
        {
            var createdAtUtc = _utcNow();
            var fileName = NewRollingFileName(folder, vaultName, createdAtUtc) + VaultBackupNaming.PendingSuffix;
            var path = Path.Combine(folder, fileName);

            // O meta vai junto para a pasta saber de que cofre é, caso o processo morra agora: o nome no
            // arquivo pode não ser o verdadeiro.
            SaveMetaFile(folder, meta with { PendingVaultName = vaultName });
            WriteAtomically(path, bytes);
            _activeTransients.Add(path);

            return new VaultBackupInfo(
                path, fileName, vaultName, meta.OriginLocation, VaultBackupKind.Rolling, createdAtUtc, bytes.LongLength);
        }

        private static VaultBackupInfo Add(string folder, FolderMeta meta, string fileName, byte[] bytes, EntryMeta entry)
        {
            WriteAtomically(Path.Combine(folder, fileName), bytes);
            meta.Entries[fileName] = entry with { Sequence = NextSequence(meta) };
            SaveMetaFile(folder, meta);

            return InfoFor(folder, meta, fileName);
        }

        // Numa rajada ficam o estado de antes dela e o mais recente: o backup anterior ao novo (L) só
        // sai se o que veio antes dele (P) ainda é da última hora. Só sai o que esta regra marcou
        // como substituível, e só depois de o novo estar no disco e o cofre gravado. L e P precisam ser
        // comprovadamente deste cofre: o backup de outro não é o estado de antes da rajada.
        private static void Coalesce(string folder, FolderMeta meta, string storedName, OwnerChecks checks)
        {
            if (!meta.Entries.TryGetValue(storedName, out var stored) || !stored.AwaitingWrite)
                return;

            meta.Entries[storedName] = stored with { AwaitingWrite = false, Replaceable = true };

            var others = RollingByRecency(folder, meta).Where(e => e.Key != storedName).ToList();

            // Relógio que andou para trás: o intervalo entre as versões deixa de ser confiável, então não
            // se apaga.
            if (others.Count < 2 || others.Take(2).Any(e => e.Value.CreatedAtUtc > stored.CreatedAtUtc))
                return;

            var (latestName, latest) = others[0];
            var (anchorName, anchor) = others[1];

            // Um Keep guarda o que havia antes de uma sobrescrita: não marca o começo desta rajada.
            if (!latest.Replaceable || anchor.Kept || stored.CreatedAtUtc - anchor.CreatedAtUtc >= BurstWindow)
                return;

            if (Prove(folder, meta, latestName, checks) != true || Prove(folder, meta, anchorName, checks) != true)
                return;

            File.Delete(Path.Combine(folder, latestName));
            meta.Entries.Remove(latestName);
        }

        // Regras: só entradas Rolling comprovadamente deste cofre ocupam vaga e só elas saem; LegacyV1, o
        // que é de outro cofre e as versões substituídas (ver TrimReplaced) não entram. Nos dois modos vale
        // o teto rígido (HardCeiling) e o piso de nunca apagar a versão mais recente, que é a recém-guardada
        // mesmo que o relógio diga outra coisa. Nada sai antes de as vagas estarem cheias: se as conferências
        // acabarem primeiro, o que é mais velho espera a próxima gravação, e a lista pode passar do limite
        // até lá.
        private void Prune(string folder, FolderMeta meta, BackupRetentionPolicy retention, string storedName, OwnerChecks checks)
        {
            ForgetMissing(folder, meta);

            // OrderBy é estável: a recém-guardada vai para a frente e o resto fica como estava.
            var rollingByRecency = RollingByRecency(folder, meta).OrderByDescending(e => e.Key == storedName).ToList();

            bool IsInTime(EntryMeta entry) =>
                retention.Mode == BackupRetentionMode.Days && entry.CreatedAtUtc >= _utcNow() - TimeSpan.FromDays(retention.Days);

            // Dentro do prazo ninguém empurra ninguém, e não há o que conferir, a não ser no teto.
            var isCeilingAtStake = rollingByRecency.Count(e => IsInTime(e.Value)) > BackupRetentionPolicy.HardCeiling;

            LeaveOnly(
                folder,
                meta,
                rollingByRecency.Where(e => e.Value.IsProven || isCeilingAtStake || !IsInTime(e.Value)),
                entry => PlacesFor(retention, IsInTime(entry)),
                checks);
        }

        // A recém-guardada é a de maior Sequence: nunca é ela que sai.
        private static void TrimReplaced(string folder, FolderMeta meta, OwnerChecks checks)
        {
            ForgetMissing(folder, meta);
            LeaveOnly(
                folder,
                meta,
                ByRecency(folder, meta, e => e.IsReplaced && !e.IsForeign).ToList(),
                _ => BackupRetentionPolicy.ReplacedLimit,
                checks);
        }

        private static void ForgetMissing(string folder, FolderMeta meta)
        {
            foreach (var orphan in meta.Entries.Where(e => !File.Exists(Path.Combine(folder, e.Key))).Select(e => e.Key).ToList())
                meta.Entries.Remove(orphan);
        }

        // candidates vem do mais novo para o mais velho; placesUpTo diz quantas vagas há até cada um.
        private static void LeaveOnly(
            string folder,
            FolderMeta meta,
            IEnumerable<KeyValuePair<string, EntryMeta>> candidates,
            Func<EntryMeta, int> placesUpTo,
            OwnerChecks checks)
        {
            var kept = 0;
            foreach (var (fileName, entry) in candidates)
            {
                var hasPlace = kept < placesUpTo(entry);
                var isProven = Prove(folder, meta, fileName, checks);
                if (isProven is null && hasPlace)
                    return;

                if (isProven != true)
                    continue;

                if (hasPlace)
                {
                    kept++;
                    continue;
                }

                File.Delete(Path.Combine(folder, fileName));
                meta.Entries.Remove(fileName);
            }
        }

        // Quantas vagas há até um backup, contando os mais novos que ele. O vencido só fica se for o mais
        // novo de todos.
        private static int PlacesFor(BackupRetentionPolicy retention, bool isInTime)
        {
            if (retention.Mode == BackupRetentionMode.Days)
                return isInTime ? BackupRetentionPolicy.HardCeiling : 1;

            return Math.Clamp(retention.Count, 1, BackupRetentionPolicy.HardCeiling);
        }

        // Os backups comuns: os que a rajada e a retenção enxergam.
        private static IEnumerable<KeyValuePair<string, EntryMeta>> RollingByRecency(string folder, FolderMeta meta) =>
            ByRecency(folder, meta, e => e.Kind == VaultBackupKind.Rolling && !e.IsForeign && !e.IsReplaced);

        private static List<VaultBackupInfo> InfosByRecency(string folder, FolderMeta meta, Func<EntryMeta, bool> isWanted) =>
            ByRecency(folder, meta, isWanted).Select(e => InfoFor(folder, meta, e.Key)).ToList();

        // A ordem é a de gravação; a data só decide entre entradas de versões anteriores do app, que não
        // a registravam.
        private static IEnumerable<KeyValuePair<string, EntryMeta>> ByRecency(
            string folder, FolderMeta meta, Func<EntryMeta, bool> isWanted) =>
            meta.Entries
                .Where(e => isWanted(e.Value) && File.Exists(Path.Combine(folder, e.Key)))
                .OrderByDescending(e => e.Value.Sequence)
                .ThenByDescending(e => e.Value.CreatedAtUtc);

        private static long NextSequence(FolderMeta meta) =>
            meta.Entries.Values.Select(e => e.Sequence).DefaultIfEmpty().Max() + 1;

        private static VaultBackupInfo InfoFor(string folder, FolderMeta meta, string fileName)
        {
            var path = Path.Combine(folder, fileName);
            var entry = meta.Entries[fileName];

            return new VaultBackupInfo(
                path, fileName, entry.VaultName, meta.OriginLocation, entry.Kind, entry.CreatedAtUtc, new FileInfo(path).Length)
            {
                IsForeign = entry.IsForeign,
                IsFromElsewhere = entry.IsFromElsewhere,
                IsReplaced = entry.IsReplaced,
                ReplacedSignature = entry.ReplacedSignature,
            };
        }

        private static bool HasContent(string path, byte[] bytes) =>
            File.Exists(path) && new FileInfo(path).Length == bytes.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes);

        private static string NewRollingFileName(string folder, string vaultName, DateTime createdAtUtc) =>
            UniqueFileName(
                folder,
                VaultBackupNaming.BuildName($"{vaultName}.GDSBX", VaultBackupNaming.RollingSuffix, createdAtUtc),
                VaultBackupNaming.RollingSuffix);

        // Dois saves no mesmo segundo geram o mesmo nome (timestamp com granularidade de
        // segundo) - sufixa "(2)", "(3)"... antes da extensão até achar um nome livre.
        private static string UniqueFileName(string folder, string fileName, string suffix)
        {
            var stem = fileName[..^suffix.Length];
            var candidate = fileName;
            var attempt = 1;
            while (IsTaken(Path.Combine(folder, candidate)))
            {
                attempt++;
                candidate = $"{stem} ({attempt}){suffix}";
            }

            return candidate;
        }

        private static bool IsTaken(string path) => File.Exists(path) || File.Exists(path + VaultBackupNaming.PendingSuffix);

        private static bool IsPending(string path) => path.EndsWith(VaultBackupNaming.PendingSuffix, StringComparison.Ordinal);

        private string FolderFor(string originLocation) =>
            Path.Combine(root, HashOf(Encoding.UTF8.GetBytes(originLocation)));

        private static string HashOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

        // meta.json ausente, ilegível ou atrasado não perde backup nenhum: o que falta nele é refeito a
        // partir dos nomes dos arquivos. Devolve null só quando a pasta não tem o que listar.
        private FolderMeta? LoadMeta(string folder)
        {
            var meta = ReadMeta(folder) ?? EmptyMetaFor(folder);
            if (meta is null)
                return null;

            RecoverMarks(meta);
            AdoptUnlisted(folder, meta);
            PromoteAbandonedTransients(folder, meta);
            return meta;
        }

        // Falha de leitura (E/S) lança de propósito: só o conteúdo comprovadamente ilegível é posto
        // de lado.
        private FolderMeta? ReadMeta(string folder)
        {
            var path = Path.Combine(folder, MetaFileName);
            if (!File.Exists(path))
                return null;

            try
            {
                var meta = JsonSerializer.Deserialize<FolderMeta>(File.ReadAllText(path));
                if (meta?.Entries is not null && meta.Entries.Values.All(e => e is not null))
                    return meta with { OriginLocation = meta.OriginLocation ?? string.Empty };
            }
            catch (JsonException)
            {
                // Segue para a quarentena abaixo.
            }

            var stamp = _utcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            File.Move(path, Path.Combine(folder, UniqueFileName(folder, $"meta.corrompido-{stamp}.json", ".json")));
            return null;
        }

        // O nome da pasta é um hash: a origem só volta na próxima gravação desse cofre.
        private static FolderMeta? EmptyMetaFor(string folder) =>
            Array.Exists(Directory.GetFiles(folder), path => IsBackupFile(path) || IsPending(path))
                ? new FolderMeta(string.Empty, new Dictionary<string, EntryMeta>())
                : null;

        // Uma versão anterior do app regrava o meta.json sem as marcas que não conhece; a do nome fica.
        private static void RecoverMarks(FolderMeta meta)
        {
            foreach (var (name, entry) in meta.Entries.ToList())
            {
                meta.Entries[name] = entry with
                {
                    IsForeign = entry.IsForeign || VaultBackupNaming.IsForeignName(name),
                    IsReplaced = entry.IsReplaced || VaultBackupNaming.IsReplacedName(name),
                };
            }
        }

        // Processo que morreu, ou disco que encheu, entre pôr um backup na pasta e registrá-lo: pode ser
        // a única versão íntegra. Entra logo acima do que é mais velho que ela, para a retenção não a
        // levar antes deles, e nunca como substituível. Não grava o meta.json: com o disco cheio a lista
        // ainda precisa aparecer, e a próxima leitura chega ao mesmo resultado.
        private static void AdoptUnlisted(string folder, FolderMeta meta)
        {
            var unlisted = Directory.GetFiles(folder)
                .Where(IsBackupFile)
                .Select(path => Path.GetFileName(path))
                .Where(name => !meta.Entries.ContainsKey(name))
                .Select(name => (Name: name, Entry: EntryFromFile(folder, name, name)))
                .OrderBy(e => e.Entry.CreatedAtUtc)
                .ToList();

            foreach (var (name, entry) in unlisted)
            {
                var sequence = meta.Entries.Values
                    .Where(e => e.CreatedAtUtc <= entry.CreatedAtUtc)
                    .Select(e => e.Sequence)
                    .DefaultIfEmpty()
                    .Max();
                meta.Entries[name] = entry with { Sequence = sequence };
            }
        }

        private static bool IsBackupFile(string path) =>
            path.EndsWith(VaultBackupNaming.RollingSuffix, StringComparison.OrdinalIgnoreCase);

        private static EntryMeta EntryFromFile(string folder, string fileName, string currentFileName)
        {
            var (vaultName, createdAtUtc) = VaultBackupNaming.Parse(fileName);
            var kind = fileName.EndsWith(VaultBackupNaming.LegacySuffix, StringComparison.OrdinalIgnoreCase)
                ? VaultBackupKind.LegacyV1
                : VaultBackupKind.Rolling;

            return new EntryMeta(vaultName, kind, createdAtUtc ?? File.GetLastWriteTimeUtc(Path.Combine(folder, currentFileName)))
            {
                IsForeign = VaultBackupNaming.IsForeignName(fileName),
                IsReplaced = VaultBackupNaming.IsReplacedName(fileName),
            };
        }

        private void PromoteAbandonedTransients(string folder, FolderMeta meta)
        {
            var abandoned = Directory.GetFiles(folder, $"*{VaultBackupNaming.PendingSuffix}")
                .Where(path => IsPending(path) && !_activeTransients.Contains(path))
                .ToList();

            foreach (var path in abandoned)
            {
                var newest = RollingByRecency(folder, meta).FirstOrDefault();
                if (newest.Key is not null && HasContent(Path.Combine(folder, newest.Key), File.ReadAllBytes(path)))
                {
                    File.Delete(path);
                    continue;
                }

                var pendingName = Path.GetFileName(path);
                var originalName = pendingName[..^VaultBackupNaming.PendingSuffix.Length];
                var entry = EntryFromFile(folder, originalName, pendingName);

                // Só esta versão do app deixa um .pending, e só depois de provar de quem é o endereço.
                if (meta.PendingVaultName is not null)
                    entry = entry with { VaultName = meta.PendingVaultName, IsProven = true };

                var fileName = File.Exists(Path.Combine(folder, originalName))
                    ? UniqueFileName(folder, originalName, VaultBackupNaming.RollingSuffix)
                    : originalName;

                File.Move(path, Path.Combine(folder, fileName));
                meta.Entries[fileName] = entry with { Sequence = NextSequence(meta) };
                SavePromotion(folder, meta);
            }
        }

        // Com o disco cheio a lista ainda precisa aparecer: o backup já está na pasta, e a próxima leitura o
        // encontra ali, só que sem prova de dono e com o nome que está no arquivo.
        private static void SavePromotion(string folder, FolderMeta meta)
        {
            try
            {
                SaveMetaFile(folder, meta);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Intencional, ver o comentário do método.
            }
        }

        // A pasta só é removida quando não sobrou nada nela além do próprio meta.json, e ele não guarda
        // o registro do que o app gravou ali.
        private static void SaveMeta(string folder, FolderMeta meta)
        {
            var onlyMeta = Directory.GetFileSystemEntries(folder)
                .All(path => Path.GetFileName(path) == MetaFileName);

            if (meta.Entries.Count == 0 && meta.LastCopy is null && meta.LastContentSha256 is null && onlyMeta)
            {
                Directory.Delete(folder, recursive: true);
                return;
            }

            SaveMetaFile(folder, meta);
        }

        private static void SaveMetaFile(string folder, FolderMeta meta) =>
            WriteAtomically(Path.Combine(folder, MetaFileName), JsonSerializer.SerializeToUtf8Bytes(meta));

        // Quem lê encontra o arquivo anterior ou o novo inteiro, nunca um pela metade.
        private static void WriteAtomically(string path, byte[] bytes)
        {
            var temporary = path + TemporarySuffix;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        // As conferências de dono que uma operação ainda pode pagar.
        private sealed class OwnerChecks(Func<byte[], bool> isSameVault, int available)
        {
            private int _left = available;

            public bool AreSpent => _left == 0;

            public bool IsSameVault(byte[] content)
            {
                _left--;
                return isSameVault(content);
            }
        }

        private sealed record FolderMeta(
            string OriginLocation,
            Dictionary<string, EntryMeta> Entries,
            string? PendingVaultName = null,
            CopyMeta? LastCopy = null)
        {
            // O que o app gravou ou conferiu por último neste endereço: enquanto o arquivo for este, o
            // dono dos backups não mudou. Falta nos meta.json de versões anteriores.
            public string? LastContentSha256 { get; init; }
        }

        // O que a última cópia gravou neste destino, e de que cofre ela saiu.
        private sealed record CopyMeta(string Source, string ContentSha256);

        // Num meta.json de versões anteriores tudo a partir de Replaceable falta e vale o padrão: esses
        // backups nunca são substituídos.
        private sealed record EntryMeta(
            string VaultName,
            VaultBackupKind Kind,
            DateTime CreatedAtUtc,
            bool Replaceable = false,
            bool AwaitingWrite = false,
            bool Kept = false)
        {
            // Conteúdo que pode ser de outro cofre (ver BackupStoreMode.Foreign).
            public bool IsForeign { get; init; }

            // Versão deste cofre que outro aparelho pôs no arquivo (ver BackupStoreMode.FromElsewhere).
            public bool IsFromElsewhere { get; init; }

            // Versão que saiu da tela porque o arquivo mudou por fora (ver BackupStoreMode.Replaced).
            public bool IsReplaced { get; init; }

            // Assinatura do arquivo de que a versão substituída saiu.
            public string? ReplacedSignature { get; init; }

            // O backup é comprovadamente do dono do endereço. Falta no que versões anteriores guardaram, por
            // endereço e sem conferir, e no que só se achou na pasta: esses são conferidos antes de sair.
            public bool IsProven { get; init; }

            // O que o DeleteAllFor pode apagar.
            [JsonIgnore]
            public bool IsDisposable => IsProven && !IsForeign && !IsFromElsewhere;

            // Origem da cópia de que esta é uma versão anterior.
            public string? CopySource { get; init; }

            // Ordem de gravação na pasta, que não depende do relógio.
            public long Sequence { get; init; }
        }
    }
}
