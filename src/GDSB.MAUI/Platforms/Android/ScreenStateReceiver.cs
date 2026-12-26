using Android.App;
using Android.Content;
using Android.OS;
using GDSB.MAUI.Services;

namespace GDSB.MAUI.Platforms.Android
{
    // Tela apagada e a volta da pessoa. SCREEN_ON não é desbloqueio: com a tela de bloqueio à
    // frente a tolerância continua correndo, e só conta a volta quando ela sai (USER_PRESENT, ou o
    // app ganhando foco). Sem tela de bloqueio o USER_PRESENT pode nem vir, e o SCREEN_ON já vale.
    // Com o app parado, o Android 14 segura estes avisos e pode entregar só o último: um SCREEN_ON
    // sem SCREEN_OFF, ou um SCREEN_OFF com a tela já acesa, conta como "apagou" perdido.
    internal sealed class ScreenStateReceiver : BroadcastReceiver
    {
        private readonly IIdleLockService _idleLockService;
        private readonly KeyguardManager? _keyguard;
        private readonly PowerManager? _power;

        // Só há o que avisar depois de a tela ter apagado.
        private bool _isAway;
        private bool _screenOffWasMissed;

        // Avisos que ainda podem vir de uma volta já conhecida, e por isso não indicam "apagou" perdido.
        private bool _expectsScreenOn;
        private bool _expectsUserPresent;

        private ScreenStateReceiver(IIdleLockService idleLockService, KeyguardManager? keyguard, PowerManager? power)
        {
            _idleLockService = idleLockService;
            _keyguard = keyguard;
            _power = power;
        }

        // Registrado no contexto da Application: vale com o app atrás de outro ou com a tela apagada.
        public static ScreenStateReceiver Register(Context context, IIdleLockService idleLockService)
        {
            var receiver = new ScreenStateReceiver(
                idleLockService,
                context.GetSystemService(Context.KeyguardService) as KeyguardManager,
                context.GetSystemService(Context.PowerService) as PowerManager);

            var filter = new IntentFilter();
            filter.AddAction(Intent.ActionScreenOff);
            filter.AddAction(Intent.ActionScreenOn);
            filter.AddAction(Intent.ActionUserPresent);
            context.RegisterReceiver(receiver, filter);

            MainActivity.WindowFocusChanged += receiver.OnWindowFocusChanged;
            return receiver;
        }

        public void Unregister(Context context)
        {
            MainActivity.WindowFocusChanged -= OnWindowFocusChanged;
            context.UnregisterReceiver(this);
        }

        public override void OnReceive(Context? context, Intent? intent)
        {
            switch (intent?.Action)
            {
                case Intent.ActionScreenOff:
                    _expectsScreenOn = true;
                    _expectsUserPresent = true;
                    OnScreenOff();
                    break;

                case Intent.ActionScreenOn:
                    OnReturn(wasExpected: _expectsScreenOn);
                    _expectsScreenOn = false;
                    _expectsUserPresent = true;
                    break;

                case Intent.ActionUserPresent:
                    OnReturn(wasExpected: _expectsUserPresent);
                    _expectsUserPresent = false;
                    break;
            }
        }

        private void OnScreenOff()
        {
            // Atrasado: a tela já voltou, e contar a partir de agora bloquearia quem está usando.
            if (_power is { IsInteractive: true })
            {
                OnReturn(wasExpected: false);
                return;
            }

            _isAway = true;
            _idleLockService.NotifyScreenOff();
        }

        private void OnReturn(bool wasExpected)
        {
            if (!wasExpected)
            {
                _isAway = true;
                _screenOffWasMissed = true;
            }

            ReportReturn();
        }

        private void OnWindowFocusChanged(bool hasFocus)
        {
            if (hasFocus)
                ReportReturn();
        }

        private void ReportReturn()
        {
            if (!_isAway || _keyguard is { IsKeyguardLocked: true })
                return;

            var screenOffWasMissed = _screenOffWasMissed;
            _isAway = false;
            _screenOffWasMissed = false;
            _ = _idleLockService.NotifyScreenOnAsync(screenOffWasMissed);
        }
    }
}
