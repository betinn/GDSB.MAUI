using System.Runtime.InteropServices;
using GDSB.MAUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace GDSB.MAUI.Platforms.Windows
{
    // O que o bloqueio precisa ouvir da janela: atividade da pessoa e sessão travada ou destravada.
    // Tudo chega na thread de tela.
    internal sealed class LockTriggers
    {
        private const uint SessionChangeMessage = 0x02B1;
        private const int SessionLock = 0x7;
        private const int SessionUnlock = 0x8;
        private const long PointerMoveThrottleMs = 1000;

        // Segura o delegate que o Windows chama enquanto a janela existir.
        private static readonly HashSet<LockTriggers> Attached = [];

        private readonly IIdleLockService _idleLockService;
        private readonly IntPtr _handle;
        private readonly SubclassProc _subclass;

        private long _lastMoveTick;
        private global::Windows.Foundation.Point _lastPosition;

        private LockTriggers(Microsoft.UI.Xaml.Window window, IIdleLockService idleLockService)
        {
            _idleLockService = idleLockService;
            _handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            _subclass = OnWindowMessage;

            if (window.Content is UIElement root)
                ListenToInput(root);

            if (SetWindowSubclass(_handle, _subclass, UIntPtr.Zero, UIntPtr.Zero))
                WTSRegisterSessionNotification(_handle, 0);

            window.Closed += OnClosed;
        }

        public static void Attach(Microsoft.Maui.Controls.Window window, IIdleLockService idleLockService)
        {
            if (window.Handler?.PlatformView is Microsoft.UI.Xaml.Window platformWindow)
                Attached.Add(new LockTriggers(platformWindow, idleLockService));
        }

        // handledEventsToo: botões, listas e campos consomem o evento antes de ele chegar à raiz.
        // S2325: os tratadores são métodos desta instância.
#pragma warning disable S2325
        private void ListenToInput(UIElement root)
        {
            var pointer = new PointerEventHandler(OnPointer);
            root.AddHandler(UIElement.PointerPressedEvent, pointer, true);
            root.AddHandler(UIElement.PointerWheelChangedEvent, pointer, true);
            root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
            root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), true);
        }
#pragma warning restore S2325

        private void OnPointer(object sender, PointerRoutedEventArgs e) => _idleLockService.NotifyActivity();

        private void OnKeyDown(object sender, KeyRoutedEventArgs e) => _idleLockService.NotifyActivity();

        // Uma vez por segundo basta para prazos em minutos. A posição é conferida para um evento
        // sem movimento de verdade (conteúdo mudando sob o mouse parado) não renovar a contagem.
        private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
        {
            var now = Environment.TickCount64;
            if (now - _lastMoveTick < PointerMoveThrottleMs)
                return;

            var position = e.GetCurrentPoint(null).Position;
            if (position == _lastPosition)
                return;

            _lastMoveTick = now;
            _lastPosition = position;
            _idleLockService.NotifyActivity();
        }

        private IntPtr OnWindowMessage(
            IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
        {
            if (message == SessionChangeMessage)
            {
                if (wParam == SessionLock)
                    _idleLockService.NotifyScreenOff();
                else if (wParam == SessionUnlock)
                    _ = _idleLockService.NotifyScreenOnAsync();
            }

            return DefSubclassProc(hWnd, message, wParam, lParam);
        }

        private void OnClosed(object sender, WindowEventArgs args)
        {
            WTSUnRegisterSessionNotification(_handle);
            RemoveWindowSubclass(_handle, _subclass, UIntPtr.Zero);
            Attached.Remove(this);
        }

        private delegate IntPtr SubclassProc(
            IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

        [DllImport("wtsapi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int flags);

        [DllImport("wtsapi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

        [DllImport("comctl32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);

        [DllImport("comctl32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);

        [DllImport("comctl32.dll")]
        private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);
    }
}
