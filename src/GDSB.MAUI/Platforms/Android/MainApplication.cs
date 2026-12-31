using Android.App;
using Android.Runtime;
using GDSB.MAUI.Platforms.Android;
using GDSB.MAUI.Services;

namespace GDSB.MAUI
{
    [Application]
    public class MainApplication : MauiApplication
    {
        public MainApplication(IntPtr handle, JniHandleOwnership ownership)
            : base(handle, ownership)
        {
        }

        private ScreenStateReceiver? _screenState;

        public override void OnCreate()
        {
            base.OnCreate();
            _screenState = ScreenStateReceiver.Register(this, ((IPlatformApplication)this).Services.GetRequiredService<IIdleLockService>());
        }

        // O Android só chama isto em emulador; num aparelho o registro morre com o processo.
        public override void OnTerminate()
        {
            _screenState?.Unregister(this);
            base.OnTerminate();
        }

        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
