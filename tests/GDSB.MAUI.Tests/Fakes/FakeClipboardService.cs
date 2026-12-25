using GDSB.MAUI.Services;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeClipboardService : IClipboardService
    {
        public List<string> Calls { get; } = new();

        public Exception? SetException { get; set; }

        public Task SetTextAsync(string text)
        {
            if (SetException is not null)
                throw SetException;

            Calls.Add(text);
            return Task.CompletedTask;
        }
    }
}
