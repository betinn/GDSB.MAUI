using GDSB.MAUI.Services;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeScreenCaptureBlocker : IScreenCaptureBlocker
    {
        public bool IsSupported { get; set; } = true;

        public List<bool> Applied { get; } = new();

        public void Apply(bool block) => Applied.Add(block);
    }
}
