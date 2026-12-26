using GDSB.Domain.Interfaces;

namespace GDSB.MAUI.Tests.Fakes
{
    // Só a data de modificação importa aos ViewModels; ler e gravar passam por IProfileFileService.
    internal sealed class FakeVaultFileSystem : IVaultFileSystem
    {
        public DateTime? LastModifiedUtc { get; set; }

        public DateTime? GetLastModifiedUtc(string location) => LastModifiedUtc;

        public bool Exists(string location) => throw new NotSupportedException();

        public long? ReportedSize(string location) => throw new NotSupportedException();

        public byte[] ReadAllBytes(string location) => throw new NotSupportedException();

        public byte[] ReadPrefix(string location, int maxBytes) => throw new NotSupportedException();

        public void WriteAllBytes(string location, byte[] data) => throw new NotSupportedException();
    }
}
