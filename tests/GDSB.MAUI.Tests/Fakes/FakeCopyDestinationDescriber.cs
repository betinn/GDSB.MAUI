using GDSB.MAUI.Services;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeCopyDestinationDescriber : ICopyDestinationDescriber
    {
        public string Label { get; set; } = "Google Drive";

        public bool? IsOffDevice { get; set; } = true;

        public Exception? Exception { get; set; }

        public CopyDestination Describe(string location) =>
            Exception is null
                ? new CopyDestination(Label, IsOffDevice, Path.GetFileName(location))
                : throw Exception;
    }
}
