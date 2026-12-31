using GDSB.MAUI.Services;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeClipboardService : IClipboardService
    {
        public List<string> Calls { get; } = new();

        public Exception? SetException { get; set; }

        public List<bool> SensitiveCalls { get; } = new();

        public Task OnResumeAsync() => Task.CompletedTask;

        public Task SetTextAsync(string text, bool sensitive = false)
        {
            if (SetException is not null)
                throw SetException;

            Calls.Add(text);
            SensitiveCalls.Add(sensitive);
            return Task.CompletedTask;
        }
    }
}
