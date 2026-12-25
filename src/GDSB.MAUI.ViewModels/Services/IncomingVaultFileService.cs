using GDSB.MAUI.Interfaces;

namespace GDSB.MAUI.Services
{
    public class IncomingVaultFileService : IIncomingVaultFileService
    {
        public event EventHandler? Arrived;

        public PickedFile? Pending { get; private set; }

        public void Publish(PickedFile file)
        {
            Pending = file;
            Arrived?.Invoke(this, EventArgs.Empty);
        }

        public PickedFile? Take()
        {
            var file = Pending;
            Pending = null;
            return file;
        }
    }
}
