using System.Runtime.CompilerServices;

namespace GDSB.MAUI.Views;

public partial class VaultConflictView : ContentView
{
    // O foco só pega depois de a plataforma ter tornado o elemento visível.
    private static readonly TimeSpan FocusDelay = TimeSpan.FromMilliseconds(50);

    public VaultConflictView()
    {
        InitializeComponent();
    }

    protected override void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);

        // A primeira mudança pode vir de dentro do InitializeComponent, sem Handler ainda.
        if (propertyName == IsVisibleProperty.PropertyName && IsVisible)
            Dispatcher.DispatchDelayed(FocusDelay, OnShown);
    }

    private async void OnShown()
    {
        if (!IsVisible || Handler is null)
            return;

        TakeFocus();

        // O aviso é o mesmo elemento a cada abertura e guardaria a rolagem da anterior.
        await CardScroll.ScrollToAsync(0, 0, false);
    }

#if WINDOWS
    // O foco vai para o aviso, e não para um botão: um Enter que ainda vinha do editor escolheria
    // uma das saídas sem a pessoa ler.
    private void TakeFocus()
    {
        if (Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement element)
            return;

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, TitleLabel.Text);
        element.IsTabStop = true;
        element.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);

        // Desligado durante a operação, o botão perderia o foco para o que está atrás do aviso.
        foreach (var button in new[] { MergeButton, SaveElsewhereButton, DiscardButton })
        {
            if (button.Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement platformButton)
                platformButton.AllowFocusWhenDisabled = true;
        }
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        // O Tab fica preso no aviso: o que está atrás dele não pode ser acionado pelo teclado.
        if (Handler?.PlatformView is Microsoft.UI.Xaml.UIElement element)
            element.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle;
    }
#else
    // Só elemento nomeado do XAML, que o Sonar não resolve: falso positivo de S2325.
#pragma warning disable S2325
    private void TakeFocus()
    {
        // O leitor de tela começa pelo título, e não pelo que ficou atrás do aviso.
        if (TitleLabel.Handler is not null)
            TitleLabel.SetSemanticFocus();
    }
#pragma warning restore S2325
#endif
}
