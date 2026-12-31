using GDSB.MAUI.Services;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakePlatformClipboard : IPlatformClipboard
    {
        public string Content { get; set; } = string.Empty;

        public bool LastSensitive { get; private set; }

        public bool CanRead { get; set; } = true;

        public int FailingClears { get; set; }

        public int ClearCallCount { get; private set; }

        public Task SetTextAsync(string text, bool sensitive)
        {
            Content = text;
            LastSensitive = sensitive;
            return Task.CompletedTask;
        }

        public Task<string?> GetTextAsync() => Task.FromResult(CanRead ? Content : null);

        public Task ClearAsync()
        {
            if (FailingClears > 0)
            {
                FailingClears--;
                throw new InvalidOperationException("área de transferência em uso");
            }

            Content = string.Empty;
            ClearCallCount++;
            return Task.CompletedTask;
        }
    }
}
