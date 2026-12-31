namespace GDSB.MAUI.Services
{
    public class UiDispatcher : IUiDispatcher
    {
        public void Post(Func<Task> work) => MainThread.BeginInvokeOnMainThread(() => _ = work());
    }
}
