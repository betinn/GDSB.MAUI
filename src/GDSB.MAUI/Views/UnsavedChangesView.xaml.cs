using System.Runtime.CompilerServices;

namespace GDSB.MAUI.Views;

public partial class UnsavedChangesView : ContentView
{
    // O foco só pega depois de o WinUI ter tornado o elemento visível.
    private static readonly TimeSpan FocusDelay = TimeSpan.FromMilliseconds(50);

    public UnsavedChangesView()
    {
        InitializeComponent();
    }

    protected override void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);

        if (propertyName != IsVisibleProperty.PropertyName || !IsVisible)
            return;

#if ANDROID
        // Com o teclado aberto a pergunta ficaria espremida no que sobra da tela.
        Platforms.Android.KeyboardDismissal.Hide();
#endif

        // "Continuar editando" é a resposta padrão: é nela que o Enter cai.
        Dispatcher.DispatchDelayed(FocusDelay, () => KeepButton?.Focus());
    }

#if WINDOWS
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        if (Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement element)
            return;

        // O Tab fica preso na pergunta: o que está atrás dela não pode ser acionado pelo teclado.
        element.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle;
        element.KeyDown += OnKeyDown;
    }

    private void OnKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != global::Windows.System.VirtualKey.Escape || BindingContext is not ViewModels.VaultViewModel viewModel)
            return;

        e.Handled = true;
        viewModel.KeepEditingCommand.Execute(null);
    }
#endif
}
