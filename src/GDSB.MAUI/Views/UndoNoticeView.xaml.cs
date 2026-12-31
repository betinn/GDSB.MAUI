using System.Runtime.CompilerServices;
using GDSB.MAUI.ViewModels;

namespace GDSB.MAUI.Views;

public partial class UndoNoticeView : ToastView
{
    // Fechar o painel do item move o leitor de tela, e essa fala cortaria a do aviso.
    private static readonly TimeSpan AnnounceDelay = TimeSpan.FromMilliseconds(300);

    // Quem está no aviso agora. O ponteiro pode sair com o foco ainda nele, daí não bastar um sim ou não.
    [Flags]
    private enum Holders
    {
        None = 0,
        Focus = 1,
        Pointer = 2,
        ScreenReader = 4,
    }

    private UndoNoticeViewModel? _viewModel;
    private Holders _holders;

    public UndoNoticeView()
    {
        InitializeComponent();
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();

        if (_viewModel is not null)
            _viewModel.Shown -= OnShown;

        _viewModel = BindingContext as UndoNoticeViewModel;

        if (_viewModel is not null)
            _viewModel.Shown += OnShown;
    }

    protected override void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);

        // Escondido, o aviso pode não receber a saída do foco ou do leitor.
        if (propertyName == IsVisibleProperty.PropertyName && !IsVisible)
            _holders = Holders.None;
    }

#pragma warning disable S2325 // falso positivo: usa membros de instância que o Sonar não vê
    private void OnShown(object? sender, EventArgs e) => Dispatcher.DispatchDelayed(AnnounceDelay, Announce);
#pragma warning restore S2325

    // O nome do botão vai junto: diz que dá para voltar atrás antes de o aviso sumir.
    private void Announce()
    {
        if (_viewModel is { IsVisible: true } notice)
            SemanticScreenReader.Announce($"{notice.Text}. {UndoButton.Text}");
    }

    private void OnUndoFocused(object? sender, FocusEventArgs e)
    {
#if WINDOWS
        // Ao fechar o painel, o Windows passa o foco sozinho para cá: só segura quem veio pelo teclado,
        // senão o aviso não sairia mais.
        if (UndoButton.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Control
            {
                FocusState: not Microsoft.UI.Xaml.FocusState.Keyboard
            })
            return;
#endif
        SetHolder(Holders.Focus, true);
    }

    private void OnUndoUnfocused(object? sender, FocusEventArgs e) => SetHolder(Holders.Focus, false);

    private void SetHolder(Holders source, bool present)
    {
        var now = present ? _holders | source : _holders & ~source;
        if (now == _holders)
            return;

        _holders = now;
        if (now == Holders.None)
            _viewModel?.Release();
        else
            _viewModel?.Hold();
    }

#if WINDOWS
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        if (Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement element)
            return;

        element.PointerEntered += (_, _) => SetHolder(Holders.Pointer, true);
        element.PointerMoved += (_, _) => SetHolder(Holders.Pointer, true);
        element.PointerExited += (_, _) => SetHolder(Holders.Pointer, false);
    }
#elif ANDROID
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        if (Handler?.PlatformView is global::Android.Views.View view)
            view.SetAccessibilityDelegate(new ReaderFocusDelegate(this));
    }

    // O foco do TalkBack não é o foco do teclado: só aparece nos eventos que os filhos mandam ao pai.
    private sealed class ReaderFocusDelegate(UndoNoticeView owner) : global::Android.Views.View.AccessibilityDelegate
    {
        public override bool OnRequestSendAccessibilityEvent(
            global::Android.Views.ViewGroup host,
            global::Android.Views.View child,
            global::Android.Views.Accessibility.AccessibilityEvent e)
        {
            if (e.EventType == global::Android.Views.Accessibility.EventTypes.ViewAccessibilityFocused)
                owner.SetHolder(Holders.ScreenReader, true);
            else if (e.EventType == global::Android.Views.Accessibility.EventTypes.ViewAccessibilityFocusCleared)
                owner.SetHolder(Holders.ScreenReader, false);

            return base.OnRequestSendAccessibilityEvent(host, child, e);
        }
    }
#endif
}
