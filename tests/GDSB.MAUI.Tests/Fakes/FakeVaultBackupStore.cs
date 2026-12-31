using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeVaultBackupStore : IVaultBackupStore
    {
        public List<VaultBackupInfo> Items { get; } = new();

        public List<string> DeleteAllForCalls { get; } = new();

        public VaultBackupInfo Store(
            string originLocation,
            string vaultName,
            byte[] previousBytes,
            VaultBackupKind kind,
            BackupStoreMode mode = BackupStoreMode.Coalesce,
            string? copySource = null,
            string? replacedSignature = null)
        {
            var info = new VaultBackupInfo(
                Id: $"{originLocation}::backup",
                DisplayName: $"BKP - {vaultName}.GDSBX.bak",
                VaultName: vaultName,
                OriginLocation: originLocation,
                Kind: kind,
                CreatedAtUtc: DateTime.UtcNow,
                SizeBytes: previousBytes.Length)
            {
                IsReplaced = mode == BackupStoreMode.Replaced,
            };
            Items.Add(info);
            return info;
        }

        public void Commit(VaultBackupInfo stored, BackupRetentionPolicy retention, Func<byte[], bool> isSameVault)
        {
            // A lista do fake não tem rajada nem retenção.
        }

        public void Abandon(VaultBackupInfo stored)
        {
            // Idem.
        }

        public void RecordCopy(string destination, string source, byte[] content)
        {
            // O fake não acompanha cópias.
        }

        public bool IsLastCopy(string destination, string source, byte[] content) => false;

        public void ProtectHistory(string originLocation, string? copySource = null, bool onlyProven = false)
        {
            // O fake não distingue de que cofre é cada backup.
        }

        public IReadOnlyList<VaultBackupInfo> ProvenHistoryOf(string originLocation) =>
            Items.Where(i => i.OriginLocation == originLocation).ToList();

        public void ProveHistory(string originLocation, Func<byte[], bool> isSameVault)
        {
            // Idem.
        }

        public void RecordContent(string originLocation, byte[] content)
        {
            // Idem.
        }

        public bool IsKnownContent(string originLocation, byte[] content) => false;

        public Exception? ListException { get; set; }

        public IReadOnlyList<VaultBackupInfo> List() => ListException is null ? Items : throw ListException;

        public byte[] Read(VaultBackupInfo info) => Array.Empty<byte>();

        public void Delete(VaultBackupInfo info) => Items.Remove(info);

        public Exception? DeleteAllForException { get; set; }

        public void DeleteAllFor(string originLocation)
        {
            if (DeleteAllForException is not null)
                throw DeleteAllForException;

            DeleteAllForCalls.Add(originLocation);
            Items.RemoveAll(i => i.OriginLocation == originLocation && !i.IsForeign);
        }
    }
}
