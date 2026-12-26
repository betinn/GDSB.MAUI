using GDSB.MAUI.Services;

namespace GDSB.MAUI.Tests.Fakes
{
    internal sealed class FakeUiDispatcher : IUiDispatcher
    {
        public List<Task> Posted { get; } = new();

        public void Post(Func<Task> work) => Posted.Add(work());
    }
}
