using GDSB.Domain.Entities;
using GDSB.MAUI.Services;
using GDSB.MAUI.Tests.Fakes;
using Xunit;

namespace GDSB.MAUI.Tests
{
    public sealed class ClipboardServiceTests
    {
        private const string Copied = "t7#Kq9-vRm2xWp4eLz";

        private readonly FakePlatformClipboard _clipboard = new();
        private readonly FakeTimeProvider _time = new();
        private readonly VaultSessionService _session = new();
        private readonly ClipboardService _service;

        public ClipboardServiceTests()
        {
            _service = new ClipboardService(_clipboard, _session, new FakeUiDispatcher(), _time);
            _session.Start(new VaultSettings { ClipboardClearSeconds = 20 });
        }

        private void Wait(int seconds) => _time.Advance(TimeSpan.FromSeconds(seconds));

        [Fact]
        public async Task ACopiedPasswordIsMarkedSensitiveAndErasedAfterTheChosenTime()
        {
            await _service.SetTextAsync(Copied, sensitive: true);

            Assert.True(_clipboard.LastSensitive);
            Wait(19);
            Assert.Equal(Copied, _clipboard.Content);
            Wait(1);
            Assert.Empty(_clipboard.Content);
        }

        [Fact]
        public async Task SomethingElseCopiedInTheMeantimeIsLeftAlone()
        {
            await _service.SetTextAsync(Copied);
            _clipboard.Content = "lista de compras";

            Wait(20);

            Assert.Equal("lista de compras", _clipboard.Content);
        }

        [Fact]
        public async Task WhenTheClipboardCannotBeReadItIsErasedAsPromised()
        {
            await _service.SetTextAsync(Copied);
            _clipboard.CanRead = false;

            Wait(20);

            Assert.Empty(_clipboard.Content);
        }

        [Fact]
        public async Task WhenAnotherProgramHoldsTheClipboardTheErasingIsTriedAgain()
        {
            await _service.SetTextAsync(Copied);
            _clipboard.FailingClears = 2;

            Wait(20);
            Assert.Equal(Copied, _clipboard.Content);

            Wait(1);
            Wait(1);
            Assert.Empty(_clipboard.Content);
        }

        [Fact]
        public async Task LockingTheVaultDoesNotCancelTheErasing()
        {
            await _service.SetTextAsync(Copied);
            _session.Clear();

            Wait(20);

            Assert.Empty(_clipboard.Content);
        }

        [Fact]
        public async Task ComingBackAfterTheDeadlineErasesEvenIfTheTimerNeverRan()
        {
            await _service.SetTextAsync(Copied);
            _time.Jump(TimeSpan.FromMinutes(5));

            await _service.OnResumeAsync();

            Assert.Empty(_clipboard.Content);
        }

        [Fact]
        public async Task ComingBackBeforeTheDeadlineKeepsTheCopy()
        {
            await _service.SetTextAsync(Copied);
            _time.Jump(TimeSpan.FromSeconds(5));

            await _service.OnResumeAsync();

            Assert.Equal(Copied, _clipboard.Content);
        }

        [Fact]
        public async Task ANewCopyStartsItsOwnCount()
        {
            await _service.SetTextAsync("maria");
            Wait(15);
            await _service.SetTextAsync(Copied, sensitive: true);
            Wait(15);

            Assert.Equal(Copied, _clipboard.Content);
            Wait(5);
            Assert.Empty(_clipboard.Content);
        }

        [Fact]
        public async Task WithTheErasingTurnedOffTheCopyStays()
        {
            _session.Start(new VaultSettings { ClipboardClearEnabled = false });

            await _service.SetTextAsync(Copied);
            Wait(300);

            Assert.Equal(Copied, _clipboard.Content);
            Assert.Equal(0, _clipboard.ClearCallCount);
        }
    }
}
