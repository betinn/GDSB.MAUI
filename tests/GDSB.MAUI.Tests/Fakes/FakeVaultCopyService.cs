using GDSB.Domain.Entities;
using GDSB.Domain.Interfaces;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeVaultCopyService : IVaultCopyService
    {
        public VaultCopyResult CopyResult { get; set; } =
            new(VaultCopyStatus.Copied, VaultCopyDestinationState.Written);

        public VaultCopyTestResult TestResult { get; set; } =
            new(VaultCopyTestStatus.Opened, VaultFileKind.CurrentV2, "Cofre", 0);

        public List<(string Source, string Destination)> CopyCalls { get; } = new();

        public List<string> TestCalls { get; } = new();

        // Roda dentro da cópia: para segurá-la em andamento.
        public Action? DuringCopy { get; set; }

        public VaultCopyResult Copy(string sourceLocation, string destinationLocation, string password, Profile opened)
        {
            CopyCalls.Add((sourceLocation, destinationLocation));
            DuringCopy?.Invoke();
            return CopyResult;
        }

        public VaultCopyTestResult Test(string location, string password, string? openVault = null)
        {
            TestCalls.Add(location);
            return TestResult;
        }
    }
}
